# SCM-4108 — Events Microservices & API Integration

Practical Assignment for **Software Configuration Management** (Dr. Youssef Senousy | Lectures 4, 5, and 6).

## 1. Assignment Configuration

Loaded dynamically by both services from [`assignment-config.json`](assignment-config.json):

| Setting | Value |
|---|---|
| Student ID (last 4 digits) | `4107` |
| Assignment Number (`N`) | `4108` |
| Project | **Events** |
| Service A (`BookingService`) | Booking Management (REST, Swagger/OpenAPI, WebSocket, internal SOAP 1.1) |
| Service B (`CapacityService`) | Ticket Capacity (internal gRPC over HTTP/2 `h2c`) |
| Kubernetes Namespace | `scm-4108` |
| Business Rule | Reserve no more than **3 seats** per booking (`1..3`) |
| Docker Images | `scm-4108-booking-service:<tag>`, `scm-4108-capacity-service:<tag>` |

### Initial Seed Capacities

| Resource ID | Name | Initial Capacity |
|---|---|---|
| `4108-R1` | Event Hall A | `4128` |
| `4108-R2` | Event Hall B | `4133` |
| `4108-R3` | Event Hall C | `4138` |

## 2. Architecture

```text
  Client (JWT Bearer)
    ├── HTTP/1.1 REST  :8080/api/bookings       ──┐
    ├── HTTP/1.1 REST  :8080/api/admin/reset    ──┼──► BookingService (Service A)
    ├── HTTP/1.1 WS    :8080/ws/events          ──┤       │
    ├── HTTP/1.1 Docs  :8080/swagger            ──┤       │ gRPC HTTP/2 (h2c, internal)
    ├── HTTP/1.1 Probe :8080/health             ──┘       ▼
    └── SOAP 1.1 (internal only) :8081/soap/availability ─► CapacityService (Service B, :50051)
```

- **Internal-only endpoints:** SOAP (`:8081`) returns `403 Forbidden` if called on the public HTTP port (`:8080`). gRPC (`:50051`) is exposed only internally (`ClusterIP` in Kubernetes).
- **State consistency:** Service A calls Service B **before** mutating local booking state. Failed gRPC calls, invalid inputs, business-rule violations, insufficient capacity, duplicate releases, and `401`/`403` auth rejections leave both services unchanged.
- **No secrets in Git:** `JWT_SECRET_KEY` is required at runtime (minimum 32 bytes for HS256) and never committed to source control. See [`.env.example`](.env.example) and [`k8s/secret.example.yaml`](k8s/secret.example.yaml).

## 3. Repository Structure

| Path | Description |
|---|---|
| `assignment-config.json` | Shared assignment number, namespace, business rule, and seed capacities |
| `.env.example` | Runtime environment variable template (no real secrets) |
| `src/BookingService/` | Service A (REST, JWT/RBAC, Swagger, WebSocket, CoreWCF SOAP 1.1, `Dockerfile`) |
| `src/CapacityService/` | Service B (gRPC HTTP/2 server, in-memory store with duplicate-release protection, `Dockerfile`) |
| `contracts/capacity.proto` | Proto3 contract for `capacity.v1.TicketCapacity` |
| `contracts/availability.wsdl` | WSDL 1.1 contract for SOAP `GetAvailability` |
| `docs/openapi.json` | Generated OpenAPI 3 specification with request/response examples and `Bearer` JWT scheme |
| `clients/soap/` | Sample SOAP XML requests (`valid`/`invalid`) and `test-soap.sh` runner |
| `clients/WebSocketClient/` | .NET console client for persistent JWT-authenticated WebSocket subscriptions |
| `scripts/generate-token.sh` | Bash/Python3 HS256 JWT token generator |
| `scripts/generate-token.ps1` | PowerShell HS256 JWT token generator (Windows) |
| `scripts/verify-docker.sh` | Builds and verifies both Docker containers on a bridge network |
| `scripts/ci-cd.sh` | Automated build/test/image/kind-load/deploy pipeline (replaces Jenkins) |
| `k8s/` | Namespace, Deployments, internal Services, and Secret template (`scm-4108`) |
| `tests/Scm4108.Tests/` | xUnit unit, integration, SOAP, WebSocket, gRPC, and JWT/RBAC security tests (58 tests) |
| `logs/` | Labelled genuine test, live verification, and CI/CD preflight logs |

## 4. Dependency Versions

Target framework: **`net8.0`** (verified locally with **.NET SDK `8.0.428`**).

- **BookingService:** `Microsoft.AspNetCore.Authentication.JwtBearer 8.0.11`, `Swashbuckle.AspNetCore 6.9.0`, `CoreWCF.Http 1.6.0`, `Grpc.Net.ClientFactory 2.67.0`, `Google.Protobuf 3.29.2`, `Grpc.Tools 2.68.1`
- **CapacityService:** `Grpc.AspNetCore 2.67.0`
- **Scm4108.Tests:** `Microsoft.NET.Test.Sdk 17.12.0`, `xunit 2.9.2`, `xunit.runner.visualstudio 2.8.2`, `Microsoft.AspNetCore.Mvc.Testing 8.0.11`, `Grpc.Net.Client 2.67.0`, `Google.Protobuf 3.29.2`, `Grpc.Tools 2.68.1`

## 5. Local Setup & Running

### 1. Restore and Build
```bash
dotnet restore SCM-4108.sln
dotnet build SCM-4108.sln
```

### 2. Start Service B (Ticket Capacity gRPC)
```bash
CAPACITY_GRPC_PORT=50051 dotnet run --project src/CapacityService
```

### 3. Generate a Runtime Secret & Start Service A (Booking Management)
**Bash / Linux / WSL:**
```bash
export JWT_SECRET_KEY="$(openssl rand -base64 32)"
export JWT_ISSUER="scm-4108-auth"
export JWT_AUDIENCE="scm-4108-api"
CAPACITY_GRPC_URL=http://localhost:50051 BOOKING_HTTP_PORT=8080 BOOKING_SOAP_PORT=8081 \
  dotnet run --project src/BookingService
```

**PowerShell (Windows):**
```powershell
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$env:JWT_SECRET_KEY = [Convert]::ToBase64String($bytes)
$env:JWT_ISSUER = "scm-4108-auth"
$env:JWT_AUDIENCE = "scm-4108-api"
$env:CAPACITY_GRPC_URL = "http://localhost:50051"
$env:BOOKING_HTTP_PORT = "8080"
$env:BOOKING_SOAP_PORT = "8081"
dotnet run --project src/BookingService
```

Swagger UI is available at `http://localhost:8080/swagger`. Click **Authorize** and paste `Bearer <token>`.

## 6. Generating JWT Tokens

**Bash / WSL:**
```bash
USER_TOKEN="$(bash scripts/generate-token.sh --role User --sub alice)"
ADMIN_TOKEN="$(bash scripts/generate-token.sh --role Admin --sub admin-1)"
EXPIRED_TOKEN="$(bash scripts/generate-token.sh --role Admin --ttl-seconds -60)"
```

**PowerShell:**
```powershell
$USER_TOKEN  = .\scripts\generate-token.ps1 -Role User  -Subject alice
$ADMIN_TOKEN = .\scripts\generate-token.ps1 -Role Admin -Subject admin-1
```

Both scripts read `JWT_SECRET_KEY` from the environment (or `--secret` / `-Secret`) and enforce a minimum 32-byte HS256 secret.

## 7. Testing Commands

### Automated Test Suite (58 xUnit tests)
```bash
dotnet test SCM-4108.sln
```
Covers REST CRUD, business-rule boundaries (`0`, `-1`, `1`, `3`, `4`, `100`), insufficient capacity, duplicate release rejection, gRPC unavailability rollback, SOAP response/fault, WebSocket validation/events, JWT signature/expiry/issuer/audience/tampering rejection (`401`), and non-admin `403` restrictions on `PUT`, `DELETE`, and `/api/admin/reset`.

### Manual REST / JWT / SOAP Verification
```bash
# Unauthenticated -> 401
curl -i http://localhost:8080/api/bookings

# Valid User POST -> 201
curl -i -X POST http://localhost:8080/api/bookings \
  -H "Authorization: Bearer ${USER_TOKEN}" \
  -H "Content-Type: application/json" \
  -d '{"resourceId":"4108-R1","customerName":"Alex Rivera","seats":2}'

# Non-admin DELETE -> 403
curl -i -X DELETE http://localhost:8080/api/bookings/<ID> \
  -H "Authorization: Bearer ${USER_TOKEN}"

# Admin DELETE -> 200
curl -i -X DELETE http://localhost:8080/api/bookings/<ID> \
  -H "Authorization: Bearer ${ADMIN_TOKEN}"

# Admin Reset -> 200
curl -i -X POST http://localhost:8080/api/admin/reset \
  -H "Authorization: Bearer ${ADMIN_TOKEN}"

# SOAP 1.1 WSDL, valid response, and invalid-resource SOAP Fault (internal port 8081)
SOAP_URL=http://127.0.0.1:8081/soap/availability bash clients/soap/test-soap.sh
```

### WebSocket Console Client
```bash
dotnet run --project clients/WebSocketClient -- \
  --url ws://127.0.0.1:8080/ws/events \
  --resource 4108-R1 \
  --token "${USER_TOKEN}" \
  --count 3 --timeout 30
```
Browser/CLI clients that cannot attach an `Authorization` header may pass `?access_token=<jwt>` on `/ws/events`.

## 8. Docker, Kubernetes & CI/CD

### Prerequisites
- Docker Engine / Docker Desktop (with WSL 2 backend on Windows)
- `kubectl`
- `kind` (for local Kubernetes cluster `scm-4108`)

### Build & Verify Containers Locally
```bash
bash scripts/verify-docker.sh
```
Builds `scm-4108-capacity-service:1.0.0` and `scm-4108-booking-service:1.0.0` on an isolated bridge network, tests interservice REST → gRPC → SOAP communication and JWT `401`/`403`, and cleans up.

### Deploy to Local Kubernetes (`kind` + namespace `scm-4108`)
```bash
kind create cluster --name scm-4108

# Build and load version-tagged images
docker build -f src/CapacityService/Dockerfile -t scm-4108-capacity-service:1.0.0 .
docker build -f src/BookingService/Dockerfile -t scm-4108-booking-service:1.0.0 .
kind load docker-image scm-4108-capacity-service:1.0.0 scm-4108-booking-service:1.0.0 --name scm-4108

# Namespace + runtime Secret (never committed to Git)
kubectl apply -f k8s/namespace.yaml
kubectl -n scm-4108 create secret generic scm-4108-secrets \
  --from-literal=JWT_SECRET_KEY="$(openssl rand -base64 32)" \
  --from-literal=JWT_ISSUER="scm-4108-auth" \
  --from-literal=JWT_AUDIENCE="scm-4108-api"

# Deploy internal services and verify rollout
kubectl apply -f k8s/capacity-deployment.yaml
kubectl apply -f k8s/booking-deployment.yaml
kubectl -n scm-4108 rollout status deployment/capacity-service
kubectl -n scm-4108 rollout status deployment/booking-service

# Demonstrate rolling update / pod replacement
kubectl -n scm-4108 rollout restart deployment/booking-service
kubectl -n scm-4108 get pods -w

# Port-forward locally for testing (SOAP & gRPC remain internal ClusterIP)
kubectl -n scm-4108 port-forward svc/booking-service 8080:8080 8081:8081
```

### Automated CI/CD Pipeline (`scripts/ci-cd.sh`)
```bash
export JWT_SECRET_KEY="$(openssl rand -base64 32)"
bash scripts/ci-cd.sh
```
Runs from the current Git commit, verifies required tools and clean Git state, restores/builds Release, runs all tests, builds commit-tagged Docker images, loads them into `kind`, deploys to `scm-4108`, waits for rollout, stops on any failure, and writes a timestamped log to `logs/ci-cd-<timestamp>.log`.

## 9. Evidence Logs

| File | Contents |
|---|---|
| [`logs/01-dotnet-test-results.log`](logs/01-dotnet-test-results.log) | Full verbose `dotnet test` output (**58/58 passed**, `0` warnings, `0` errors) |
| [`logs/02-live-api-soap-security-verification.log`](logs/02-live-api-soap-security-verification.log) | Live local HTTP/SOAP/JWT verification (`401`, `400`, `201`, `200`, `403`, SOAP valid & Fault, `409`, reset) |
| [`logs/03-websocket-live-console.log`](logs/03-websocket-live-console.log) | Live `clients/WebSocketClient` receiving `SUBSCRIBED`, `BOOKING_CREATED`, `BOOKING_UPDATED`, and `BOOKING_CANCELLED` on one persistent connection |
| [`logs/ci-cd-20261220T220735Z.log`](logs/ci-cd-20261220T220735Z.log) | Honest CI/CD preflight log on a host without `dotnet`/`docker`/`kubectl`/`kind` in WSL PATH |

### Current Environment Verification Notes
- **Verified on this machine:** `.NET 8.0.428` build, Release `dotnet publish`, all 58 automated tests, live REST/gRPC/SOAP/WebSocket/JWT/RBAC runs, bash syntax checks (`bash -n`), and Kubernetes YAML validation (PyYAML).
- **Pending container/cluster execution:** `docker`, `kubectl`, and `kind` were not installed on this machine, so container image builds, `kind` cluster deployment, rolling update demonstration, and full end-to-end `ci-cd.sh` deployment have **not yet been executed**. Run `scripts/verify-docker.sh` and `scripts/ci-cd.sh` once Docker Desktop, `kubectl`, and `kind` are installed.

## 10. Sources of External Code & Libraries

- Official Microsoft ASP.NET Core 8.0, Kestrel, JWT Bearer Authentication, and gRPC documentation (`https://learn.microsoft.com/aspnet/core`)
- CoreWCF (`https://github.com/CoreWCF/CoreWCF`) for SOAP 1.1 hosting on .NET 8
- Swashbuckle.AspNetCore (`https://github.com/domaindrivendev/Swashbuckle.AspNetCore`) for OpenAPI/Swagger generation
- xUnit (`https://xunit.net`) for automated unit and integration testing
