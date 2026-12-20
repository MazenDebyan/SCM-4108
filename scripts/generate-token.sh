#!/usr/bin/env bash
set -euo pipefail

# Local HS256 JWT token generator for SCM-4108 testing.
# Never commit real secrets to Git; pass JWT_SECRET_KEY in the environment or via --secret.

ROLE="User"
SUBJECT="demo-user"
TTL_SECONDS="3600"
ISSUER="${JWT_ISSUER:-scm-4108-auth}"
AUDIENCE="${JWT_AUDIENCE:-scm-4108-api}"
SECRET="${JWT_SECRET_KEY:-}"

usage() {
  cat <<'EOF'
Usage: scripts/generate-token.sh [options]

Options:
  --role <role>          Role claim value (default: User; use Admin for PUT/DELETE/reset)
  --sub <subject>        Subject claim value (default: demo-user)
  --ttl-seconds <secs>   Token lifetime in seconds; may be negative for expiry tests (default: 3600)
  --issuer <issuer>      Issuer claim (default: $JWT_ISSUER or scm-4108-auth)
  --audience <audience>  Audience claim (default: $JWT_AUDIENCE or scm-4108-api)
  --secret <secret>      HS256 signing secret, >= 32 bytes (default: $JWT_SECRET_KEY)
  -h, --help             Show this help text
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --role) ROLE="$2"; shift 2 ;;
    --sub) SUBJECT="$2"; shift 2 ;;
    --ttl-seconds) TTL_SECONDS="$2"; shift 2 ;;
    --issuer) ISSUER="$2"; shift 2 ;;
    --audience) AUDIENCE="$2"; shift 2 ;;
    --secret) SECRET="$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1" >&2; usage >&2; exit 1 ;;
  esac
done

if [[ -z "${SECRET}" ]]; then
  echo "Error: JWT_SECRET_KEY environment variable or --secret argument is required." >&2
  exit 1
fi

SECRET_BYTES=$(printf '%s' "${SECRET}" | wc -c | tr -d ' ')
if [[ "${SECRET_BYTES}" -lt 32 ]]; then
  echo "Error: Secret must be at least 32 bytes for HS256 (got ${SECRET_BYTES})." >&2
  exit 1
fi

python3 - "${SECRET}" "${ISSUER}" "${AUDIENCE}" "${SUBJECT}" "${ROLE}" "${TTL_SECONDS}" <<'PY'
import base64
import hashlib
import hmac
import json
import sys
import time
import uuid

secret, issuer, audience, subject, role, ttl_raw = sys.argv[1:7]
ttl = int(ttl_raw)
now = int(time.time())

def b64url(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")

header = {"alg": "HS256", "typ": "JWT"}
payload = {
    "sub": subject,
    "jti": str(uuid.uuid4()),
    "iss": issuer,
    "aud": audience,
    "role": role,
    "http://schemas.microsoft.com/ws/2008/06/identity/claims/role": role,
    "iat": now,
    "nbf": now if ttl >= 0 else now + ttl - 60,
    "exp": now + ttl,
}

header_b64 = b64url(json.dumps(header, separators=(",", ":")).encode("utf-8"))
payload_b64 = b64url(json.dumps(payload, separators=(",", ":")).encode("utf-8"))
signing_input = f"{header_b64}.{payload_b64}".encode("ascii")
signature = hmac.new(secret.encode("utf-8"), signing_input, hashlib.sha256).digest()
print(f"{header_b64}.{payload_b64}.{b64url(signature)}")
PY
