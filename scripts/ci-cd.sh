#!/usr/bin/env bash
set -euo pipefail

# Automated local CI/CD pipeline for SCM-4108 (replaces Jenkins).
# Runs from the current Git commit, builds and tests the solution, builds version-tagged
# Docker images, loads them into a local kind cluster, deploys to namespace scm-4108,
# and verifies rollout. Fails fast on any missing tool or failed step.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
cd "${REPO_ROOT}"

NAMESPACE="${K8S_NAMESPACE:-scm-4108}"
KIND_CLUSTER_NAME="${KIND_CLUSTER_NAME:-scm-4108}"
KUBE_CONTEXT="kind-${KIND_CLUSTER_NAME}"
IMAGE_TAG="${IMAGE_TAG:-$(git rev-parse --short HEAD)}"
BOOKING_IMAGE="scm-4108-booking-service:${IMAGE_TAG}"
CAPACITY_IMAGE="scm-4108-capacity-service:${IMAGE_TAG}"
SECRET_NAME="scm-4108-secrets"

LOG_DIR="${REPO_ROOT}/logs"
mkdir -p "${LOG_DIR}"
TIMESTAMP="$(date -u +%Y%m%dT%H%M%SZ)"
LOG_FILE="${LOG_DIR}/ci-cd-${TIMESTAMP}.log"

exec > >(tee -a "${LOG_FILE}") 2>&1

log() {
  echo ""
  echo "=================================================================="
  echo "[$(date -u +%Y-%m-%dT%H:%M:%SZ)] $*"
  echo "=================================================================="
}

require_cmd() {
  local cmd="$1"
  if ! command -v "${cmd}" >/dev/null 2>&1; then
    echo "ERROR: Required command '${cmd}' is not installed or not in PATH." >&2
    return 1
  fi
}

log "SCM-4108 CI/CD Pipeline Start"
GIT_COMMIT="$(git rev-parse HEAD)"
GIT_BRANCH="$(git rev-parse --abbrev-ref HEAD)"
echo "Repository : ${REPO_ROOT}"
echo "Branch     : ${GIT_BRANCH}"
echo "Commit     : ${GIT_COMMIT}"
echo "Image tag  : ${IMAGE_TAG}"
echo "Namespace  : ${NAMESPACE}"
echo "Kind name  : ${KIND_CLUSTER_NAME}"
echo "Log file   : ${LOG_FILE}"

log "Stage 1: Verify required tools"
MISSING=0
for tool in git dotnet docker kubectl kind; do
  if command -v "${tool}" >/dev/null 2>&1; then
    echo "  [OK] ${tool} -> $(command -v "${tool}")"
  else
    echo "  [MISSING] ${tool}"
    MISSING=1
  fi
done

if [[ "${MISSING}" -ne 0 ]]; then
  echo "ERROR: One or more required tools are missing. Pipeline stopped before deployment." >&2
  exit 2
fi

log "Stage 2: Check Git commit state"
if [[ -n "$(git status --porcelain)" ]]; then
  echo "WARNING: Working tree has uncommitted changes (proceeding only if ALLOW_DIRTY=1)."
  if [[ "${ALLOW_DIRTY:-0}" != "1" ]]; then
    echo "ERROR: Commit or stash changes before running CI/CD, or set ALLOW_DIRTY=1." >&2
    exit 3
  fi
fi

log "Stage 3: Restore and Build (.NET Release)"
dotnet restore SCM-4108.sln
dotnet build SCM-4108.sln --configuration Release --no-restore

log "Stage 4: Run Automated Test Suite"
dotnet test SCM-4108.sln --configuration Release --no-build --verbosity normal

log "Stage 5: Build Version-Tagged Docker Images"
docker build -f src/CapacityService/Dockerfile -t "${CAPACITY_IMAGE}" .
docker build -f src/BookingService/Dockerfile -t "${BOOKING_IMAGE}" .
docker images --format "table {{.Repository}}\t{{.Tag}}\t{{.ID}}\t{{.Size}}" | grep -E "REPOSITORY|scm-4108-"

log "Stage 6: Load Images into kind Cluster (${KIND_CLUSTER_NAME})"
if ! kind get clusters | grep -qx "${KIND_CLUSTER_NAME}"; then
  echo "ERROR: kind cluster '${KIND_CLUSTER_NAME}' does not exist. Create it first: kind create cluster --name ${KIND_CLUSTER_NAME}" >&2
  exit 4
fi
kind load docker-image "${CAPACITY_IMAGE}" "${BOOKING_IMAGE}" --name "${KIND_CLUSTER_NAME}"

log "Stage 7: Deploy to Kubernetes Namespace (${NAMESPACE}) on ${KUBE_CONTEXT}"
CURRENT_CONTEXT="$(kubectl config current-context)"
if [[ "${CURRENT_CONTEXT}" != "${KUBE_CONTEXT}" ]]; then
  echo "ERROR: Refusing to deploy to unexpected context '${CURRENT_CONTEXT}' (expected local '${KUBE_CONTEXT}')." >&2
  exit 6
fi
KUBECTL=(kubectl --context "${KUBE_CONTEXT}")

"${KUBECTL[@]}" apply -f k8s/namespace.yaml

if ! "${KUBECTL[@]}" -n "${NAMESPACE}" get secret "${SECRET_NAME}" >/dev/null 2>&1; then
  if [[ -z "${JWT_SECRET_KEY:-}" ]]; then
    echo "ERROR: Secret '${SECRET_NAME}' does not exist and JWT_SECRET_KEY env var is not set." >&2
    echo "Create it at runtime or export JWT_SECRET_KEY (>= 32 bytes) before running ci-cd.sh." >&2
    exit 5
  fi
  "${KUBECTL[@]}" -n "${NAMESPACE}" create secret generic "${SECRET_NAME}" \
    --from-literal=JWT_SECRET_KEY="${JWT_SECRET_KEY}" \
    --from-literal=JWT_ISSUER="${JWT_ISSUER:-scm-4108-auth}" \
    --from-literal=JWT_AUDIENCE="${JWT_AUDIENCE:-scm-4108-api}" \
    --dry-run=client -o yaml | "${KUBECTL[@]}" apply -f -
else
  echo "Secret '${SECRET_NAME}' already exists in namespace '${NAMESPACE}'."
fi

"${KUBECTL[@]}" apply -f k8s/capacity-deployment.yaml
"${KUBECTL[@]}" apply -f k8s/booking-deployment.yaml

"${KUBECTL[@]}" -n "${NAMESPACE}" set image deployment/capacity-service "capacity-service=${CAPACITY_IMAGE}"
"${KUBECTL[@]}" -n "${NAMESPACE}" set image deployment/booking-service "booking-service=${BOOKING_IMAGE}"

log "Stage 8: Wait for Rollout & Verify Cluster State"
"${KUBECTL[@]}" -n "${NAMESPACE}" rollout status deployment/capacity-service --timeout=120s
"${KUBECTL[@]}" -n "${NAMESPACE}" rollout status deployment/booking-service --timeout=120s

"${KUBECTL[@]}" -n "${NAMESPACE}" get pods,svc,deployments,secrets

log "SCM-4108 CI/CD Pipeline Succeeded (log saved to ${LOG_FILE})"
