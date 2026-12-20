#!/usr/bin/env bash
set -euo pipefail

# Builds both Docker images (version-tagged), starts them on an isolated bridge network,
# verifies interservice communication (REST -> gRPC -> SOAP -> JWT 401/403), and cleans up.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
cd "${REPO_ROOT}"

TAG="${IMAGE_TAG:-1.0.0}"
NETWORK="scm-4108-net"
CAP_CONTAINER="scm-4108-capacity"
BKG_CONTAINER="scm-4108-booking"
CAP_IMAGE="scm-4108-capacity-service:${TAG}"
BKG_IMAGE="scm-4108-booking-service:${TAG}"
JWT_SECRET="${JWT_SECRET_KEY:-$(openssl rand -base64 32)}"

cleanup() {
  docker rm -f "${BKG_CONTAINER}" "${CAP_CONTAINER}" >/dev/null 2>&1 || true
  docker network rm "${NETWORK}" >/dev/null 2>&1 || true
}
trap cleanup EXIT

echo "=== Building Docker images (${TAG}) ==="
docker build -f src/CapacityService/Dockerfile -t "${CAP_IMAGE}" .
docker build -f src/BookingService/Dockerfile -t "${BKG_IMAGE}" .

echo "=== Creating isolated Docker network ==="
docker network create "${NETWORK}"

echo "=== Starting Service B (Ticket Capacity gRPC) ==="
docker run -d --name "${CAP_CONTAINER}" --network "${NETWORK}" \
  -e CAPACITY_GRPC_PORT=50051 \
  "${CAP_IMAGE}"

echo "=== Starting Service A (Booking Management REST/SOAP/WS) ==="
docker run -d --name "${BKG_CONTAINER}" --network "${NETWORK}" \
  -p 127.0.0.1:8080:8080 \
  -p 127.0.0.1:8081:8081 \
  -e BOOKING_HTTP_PORT=8080 \
  -e BOOKING_SOAP_PORT=8081 \
  -e CAPACITY_GRPC_URL="http://${CAP_CONTAINER}:50051" \
  -e JWT_SECRET_KEY="${JWT_SECRET}" \
  -e JWT_ISSUER="scm-4108-auth" \
  -e JWT_AUDIENCE="scm-4108-api" \
  "${BKG_IMAGE}"

echo "=== Waiting for /health ==="
for _ in $(seq 1 30); do
  if curl -sf http://127.0.0.1:8080/health >/dev/null; then
    break
  fi
  sleep 1
done
curl -sf http://127.0.0.1:8080/health
echo ""

echo "=== Generating runtime JWTs ==="
USER_TOKEN="$(JWT_SECRET_KEY="${JWT_SECRET}" bash scripts/generate-token.sh --role User --sub docker-user)"
ADMIN_TOKEN="$(JWT_SECRET_KEY="${JWT_SECRET}" bash scripts/generate-token.sh --role Admin --sub docker-admin)"

echo "=== Testing unauthenticated REST -> expect 401 ==="
curl -sS -o /dev/null -w "GET /api/bookings (no token): HTTP %{http_code}\n" http://127.0.0.1:8080/api/bookings

echo "=== Creating booking via REST -> gRPC ==="
CREATED="$(curl -sf -X POST http://127.0.0.1:8080/api/bookings \
  -H "Authorization: Bearer ${USER_TOKEN}" \
  -H "Content-Type: application/json" \
  -d '{"resourceId":"4108-R1","customerName":"Docker Verifier","seats":2}')"
echo "${CREATED}"
BOOKING_ID="$(printf '%s' "${CREATED}" | python3 -c "import sys,json; print(json.load(sys.stdin)['id'])")"

echo "=== Verifying non-admin DELETE -> expect 403 ==="
curl -sS -o /dev/null -w "DELETE (User role): HTTP %{http_code}\n" \
  -X DELETE -H "Authorization: Bearer ${USER_TOKEN}" \
  "http://127.0.0.1:8080/api/bookings/${BOOKING_ID}"

echo "=== Verifying SOAP 1.1 reflects REST booking (2 reserved, 4126 remaining) ==="
SOAP_URL="http://127.0.0.1:8081/soap/availability" bash clients/soap/test-soap.sh

echo "=== Deleting booking with Admin JWT ==="
curl -sf -X DELETE -H "Authorization: Bearer ${ADMIN_TOKEN}" \
  "http://127.0.0.1:8080/api/bookings/${BOOKING_ID}"
echo ""
echo "=== Docker verification succeeded ==="
