#!/usr/bin/env bash
set -euo pipefail

SOAP_URL="${SOAP_URL:-http://127.0.0.1:8081/soap/availability}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ACTION="http://scm-4108.local/events/availability/GetAvailability"

echo "=== WSDL Check (${SOAP_URL}?wsdl) ==="
curl -sS -o /dev/null -w "HTTP %{http_code}\n" "${SOAP_URL}?wsdl"

echo ""
echo "=== Valid SOAP 1.1 Request (4108-R1) ==="
curl -sS -w "\nHTTP %{http_code}\n" \
  -H "Content-Type: text/xml; charset=utf-8" \
  -H "SOAPAction: \"${ACTION}\"" \
  --data-binary "@${SCRIPT_DIR}/get-availability-valid.xml" \
  "${SOAP_URL}"

echo ""
echo "=== Invalid SOAP 1.1 Request (4108-INVALID -> Expect SOAP Fault) ==="
curl -sS -w "\nHTTP %{http_code}\n" \
  -H "Content-Type: text/xml; charset=utf-8" \
  -H "SOAPAction: \"${ACTION}\"" \
  --data-binary "@${SCRIPT_DIR}/get-availability-invalid.xml" \
  "${SOAP_URL}"
