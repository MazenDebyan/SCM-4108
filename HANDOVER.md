# HANDOVER — SCM-4108 (Events Microservices & API Integration)

Last updated: **2026-12-21** (local UTC+02:00)

This document enables another developer or AI agent to pick up **SCM-4108** immediately without repeating completed work or guessing environment state.

---

## 1. Project Location & Exact Git Repository Root

- **Workspace parent folder:** `C:\Mazen\college\Project\SCM-4108-backup`
- **Git repository root:** `C:\Mazen\college\Project\SCM-4108-backup\SCM-4108`
- **WSL path:** `/mnt/c/Mazen/college/Project/SCM-4108-backup/SCM-4108`
- **Active branch:** `main`
- **Git config note:** `core.filemode` is set to `false` locally so Windows NTFS does not report spurious `100755 -> 100644` diffs. All bash scripts (`clients/soap/test-soap.sh`, `scripts/generate-token.sh`, `scripts/ci-cd.sh`, `scripts/verify-docker.sh`) remain `100755` in the Git index.

---

## 2. Assignment Requirements & Configuration

Source of truth: [`assignment-config.json`](assignment-config.json) (loaded by both services).

| Setting | Value |
|---|---|
| Student ID (last 4 digits) | `4107` |
| Assignment Number (`N`) | `4108` |
| Project | **Events** |
| Service A (`src/BookingService`) | Booking Management — REST/Swagger/WS on `:8080`, internal SOAP 1.1 on `:8081` |
| Service B (`src/CapacityService`) | Ticket Capacity — internal gRPC HTTP/2 (`h2c`) on `:50051` |
| Kubernetes Namespace | `scm-4108` |
| Business Rule | Reserve no more than **3 seats** per booking (`1..3`) |
| Seed Capacities | `4108-R1` = `4128`, `4108-R2` = `4133`, `4108-R3` = `4138` |
| Secrets Policy | **No secrets in Git.** `JWT_SECRET_KEY` (>= 32 bytes HS256) supplied at runtime via env var or Kubernetes Secret `scm-4108-secrets`. |

---

## 3. Completed Tasks vs. Remaining Tasks

### Completed
- **Task 1 — REST API (3/3 marks parts):** Both services, personalized seed data, `POST`/`GET`/`PUT`/`DELETE` JSON CRUD, input validation, business rule (`1..3` seats), Swagger/OpenAPI with examples and `Bearer` JWT scheme ([`docs/openapi.json`](docs/openapi.json)).
- **Task 2 — gRPC API (2/2):** [`contracts/capacity.proto`](contracts/capacity.proto), Service B gRPC server, typed client in Service A, reserve/adjust/release/reset, duplicate-release rejection, fail-safe rollback when gRPC fails.
- **Task 3 — SOAP API (2/2):** CoreWCF SOAP 1.1 on internal port `8081` (blocked with `403` on public port `8080`), [`contracts/availability.wsdl`](contracts/availability.wsdl), XML client/samples (`clients/soap/`), live SOAP response reflecting REST booking and SOAP Fault on invalid resource ID.
- **Task 4 — WebSocket API (2/2):** Persistent `/ws/events`, JSON subscription ack/validation, live `BOOKING_CREATED`/`BOOKING_UPDATED`/`BOOKING_CANCELLED` broadcasts on one open connection, console client ([`clients/WebSocketClient/Program.cs`](clients/WebSocketClient/Program.cs)).
- **Task 5 — API Security (2/2):** HS256 JWT validation (signature, expiry, issuer, audience, `ClockSkew = Zero`) on REST & WS handshake (`Authorization: Bearer` or `?access_token=` for WS only), `Admin`-only `PUT`/`DELETE`/`POST /api/admin/reset` (`403` for valid `User` token), token scripts ([`scripts/generate-token.sh`](scripts/generate-token.sh), [`scripts/generate-token.ps1`](scripts/generate-token.ps1)), automated tests in [`tests/Scm4108.Tests/SecurityTests.cs`](tests/Scm4108.Tests/SecurityTests.cs).
- **Task 6a — Docker (1/1):** Multi-stage Dockerfiles ([`src/BookingService/Dockerfile`](src/BookingService/Dockerfile), [`src/CapacityService/Dockerfile`](src/CapacityService/Dockerfile)), `.dockerignore`, version-tagged images built with `4108` in both names, interservice bridge-network verification passed ([`logs/04-docker-verification.log`](logs/04-docker-verification.log)).
- **Task 6b — Kubernetes (1/1):** Deployed to local `kind-scm-4108` in namespace `scm-4108` with runtime Secret `scm-4108-secrets`, Deployments, internal `ClusterIP` Services, REST → gRPC → SOAP → JWT verification via port-forward, rolling update / pod replacement demonstrated ([`logs/05-kubernetes-deployment-and-rollout.log`](logs/05-kubernetes-deployment-and-rollout.log)).
- **Task 6c — CI/CD Script (partial):** [`scripts/ci-cd.sh`](scripts/ci-cd.sh) authored, syntax-checked (`bash -n`), and hardened with an explicit `kubectl --context kind-scm-4108` safety guard so it can never target a remote cluster. Preflight failure logs captured ([`logs/ci-cd-20261220T220735Z.log`](logs/ci-cd-20261220T220735Z.log), [`logs/ci-cd-20261220T220808Z.log`](logs/ci-cd-20261220T220808Z.log)).
- **Task 7a — Automated Tests & Docs:** **58/58 xUnit tests passing** (`0` warnings, `0` errors) — [`logs/01-dotnet-test-results.log`](logs/01-dotnet-test-results.log). Live REST/SOAP/JWT evidence — [`logs/02-live-api-soap-security-verification.log`](logs/02-live-api-soap-security-verification.log). Live WS console client evidence — [`logs/03-websocket-live-console.log`](logs/03-websocket-live-console.log). Comprehensive [`README.md`](README.md).

### Remaining Tasks
1. **Run a full successful end-to-end execution of `scripts/ci-cd.sh` from a clean Git commit** and save its passing log in `logs/` (requires `dotnet`, `docker`, `kubectl`, `kind` all available in the **same** bash environment — e.g., Git Bash on Windows or WSL Ubuntu with `.NET 8 SDK` + Docker Desktop WSL integration enabled).
2. **(Optional but recommended) Update [`README.md`](README.md) Section 9** so it references [`logs/04-docker-verification.log`](logs/04-docker-verification.log) and [`logs/05-kubernetes-deployment-and-rollout.log`](logs/05-kubernetes-deployment-and-rollout.log) and removes the old "Pending container/cluster execution" note.
3. **(Optional) Verify WebSocket live notifications against the Kubernetes port-forward** (`ws://127.0.0.1:8080/ws/events`) and capture screenshots if desired by the instructor.
4. **Submission:** Create private GitHub repository `SCM-4108`, push `main` (never commit secrets), grant course team access, and submit your GitHub profile URL.
5. **Task 7b (live demo):** During the individual demonstration, make the requested code/config change and run the relevant test.

---

## 4. Git History & Working-Tree Status

Prior commits on `main`:
```text
790c834 Task 7: add comprehensive README, updated OpenAPI with Bearer auth, and verified evidence logs
4a00290 Task 6: add Dockerfiles, K8s manifests (scm-4108), CI/CD and Docker verification scripts
e984b4e Task 5: implement HS256 JWT auth, Admin RBAC, token scripts, and security tests
35bf5b9 Phase 6: implement persistent WebSocket endpoint, event notifications, console client, and tests
9629055 Phase 5: implement CoreWCF SOAP 1.1 endpoint on internal port 8081, WSDL contract, XML test client, and tests
f28c2de Phase 4: wire typed gRPC client in Service A to Service B with fail-safe rollback and dual-service reset
220cda8 Phase 3: implement Service A (Booking Management) REST API, validation, Swagger/OpenAPI examples, and CRUD tests
60ebfb4 Phase 2: initialize SCM-4108 repo, shared config, proto3 contract, and Service B (Ticket Capacity)
```

Changes being committed alongside this `HANDOVER.md`:
- Modified: `scripts/ci-cd.sh` (added `KUBE_CONTEXT="kind-${KIND_CLUSTER_NAME}"` guard and `--context` on all `kubectl` commands)
- Added: `logs/04-docker-verification.log`
- Added: `logs/05-kubernetes-deployment-and-rollout.log`
- Added: `HANDOVER.md`

After committing this handover, `git status` should be clean.

---

## 5. Installed Tools & Docker Images

### Host Toolchain (Verified)
- **Windows:** `.NET SDK 8.0.428`, Docker Desktop **`29.10.2`**, `kubectl 1.36.1`, `kind 0.33.0`
- **WSL Ubuntu:** `git 2.43.0`, `python3`, `curl` (`.NET 8 SDK` was not installed inside WSL previously; Docker Desktop WSL integration may or may not be enabled — check before running `ci-cd.sh` in WSL).

### Local Docker Images (Built & Loaded into `kind-scm-4108`)
| Image | Tag | Image ID | Size |
|---|---|---|---|
| `scm-4108-capacity-service` | `1.0.0` | `f6bb6a0ca45a` | `324MB` |
| `scm-4108-booking-service` | `1.0.0` | `81d55aa70651` | `340MB` |

*(Docker test containers `scm-4108-booking-verify`, `scm-4108-capacity-verify`, and network `scm-4108-verify-net` were cleanly removed after verification.)*

---

## 6. Local Kubernetes Cluster & Current Deployment Status

- **Cluster name:** `scm-4108` (`kind-scm-4108` context)
- **Control plane URL:** `https://127.0.0.1:65499` (local loopback — **NOT remote**)
- **Namespace:** `scm-4108`
- **Secret:** `secret/scm-4108-secrets` (`Opaque`, 3 keys: `JWT_SECRET_KEY`, `JWT_ISSUER`, `JWT_AUDIENCE` — created dynamically at runtime; value NOT committed or logged)

### Live Resources (After Rolling Update)
| Resource | Name | Status / Ports | Image |
|---|---|---|---|
| Deployment | `capacity-service` | `1/1` Ready, `1` Available | `scm-4108-capacity-service:1.0.0` |
| Deployment | `booking-service` | `1/1` Ready, `1` Available | `scm-4108-booking-service:1.0.0` |
| Service (`ClusterIP`) | `capacity-service` | `50051/TCP` (`10.96.199.16`) — internal only | — |
| Service (`ClusterIP`) | `booking-service` | `8080/TCP,8081/TCP` (`10.96.224.161`) — use `kubectl port-forward` | — |
| Pod (active) | `capacity-service-7776d6c98c-kv7z9` | `1/1 Running` (`10.244.0.5`) | `scm-4108-capacity-service:1.0.0` |
| Pod (replacement) | `booking-service-58bd4c69dc-rhsvq` | `1/1 Running` (`10.244.0.7`, UID `95a11b7f-8c66-4f73-a84d-ed33c9218be4`) | `scm-4108-booking-service:1.0.0` |
| Pod (replaced) | `booking-service-7c8c95dffc-gfr8q` | `Terminating` at capture time (UID `0dad9c5c-3acf-4405-b616-7aa91558ba6f`) | `scm-4108-booking-service:1.0.0` |

*(No remote clusters exist in `~/.kube/config`; always pass `--context kind-scm-4108`.)*

---

## 7. Commands Already Executed & Verified Results

1. **Automated .NET Test Suite:**
   - `dotnet test SCM-4108.sln --no-restore --verbosity normal -m:1 --disable-build-servers`
   - Result: **58 passed, 0 failed, 0 skipped** (`0` warnings, `0` errors). Log: [`logs/01-dotnet-test-results.log`](logs/01-dotnet-test-results.log).
2. **Live Local Host Verification (REST, SOAP, gRPC, JWT, WS):**
   - Verified `/health` (`200`), OpenAPI (`200`, updated `docs/openapi.json`), all 6 JWT rejection cases (`401`), business rule `seats=4` (`400`), User `POST` (`201`, `4126`), `GET` (`200`), User `PUT`/`DELETE`/`reset` (`403`), SOAP blocked on HTTP port (`403`), SOAP WSDL (`200`), valid SOAP (`ReservedSeats=2`, `RemainingCapacity=4126`), invalid SOAP Fault (`500` `s:Client`), Admin `PUT`/`DELETE`/`dup DELETE 409`/`reset 200`. Log: [`logs/02-live-api-soap-security-verification.log`](logs/02-live-api-soap-security-verification.log).
   - Verified `clients/WebSocketClient` persistent JWT connection received `SUBSCRIBED`, `BOOKING_CREATED`, `BOOKING_UPDATED`, `BOOKING_CANCELLED` on one connection. Log: [`logs/03-websocket-live-console.log`](logs/03-websocket-live-console.log).
3. **Docker Image Builds:**
   - `docker build -f src/CapacityService/Dockerfile -t scm-4108-capacity-service:1.0.0 .` → succeeded (`f6bb6a0ca45a`, `324MB`).
   - `docker build -f src/BookingService/Dockerfile -t scm-4108-booking-service:1.0.0 .` → succeeded (`81d55aa70651`, `340MB`).
4. **Docker Container Interservice Verification:**
   - Bridge network `scm-4108-verify-net` (`CAPACITY_GRPC_URL=http://scm-4108-capacity-verify:50051`).
   - Verified `/health 200`, unauth `401`, User `POST 201` (`BKG-D5221B6B`, `4126`), User `DELETE 403`, SOAP valid (`2`/`4126`), SOAP Fault (`4108-INVALID`), Admin `PUT 200` (`4125`), Admin `DELETE 200` (`4128`), Admin `reset 200`, plus matching Service B gRPC logs. Log: [`logs/04-docker-verification.log`](logs/04-docker-verification.log).
5. **Kubernetes Deployment, Interservice & Rollout Verification (`kind-scm-4108`):**
   - `kind load docker-image scm-4108-capacity-service:1.0.0 scm-4108-booking-service:1.0.0 --name scm-4108` → succeeded.
   - Applied `k8s/namespace.yaml`, runtime Secret `scm-4108-secrets`, `k8s/capacity-deployment.yaml`, `k8s/booking-deployment.yaml`.
   - Port-forwarded `svc/booking-service` (`38080:8080`, `38081:8081`): verified `/health 200`, unauth `401`, User `POST 201` (`BKG-C0EA039C`, `4126`), User `DELETE 403`, SOAP valid (`2`/`4126`), Admin `PUT 200` (`4125`), Admin `DELETE 200` (`4128`), Admin `reset 200`, plus matching `capacity-service` pod gRPC logs.
   - `kubectl --context kind-scm-4108 -n scm-4108 rollout restart deployment/booking-service` → replaced `booking-service-7c8c95dffc-gfr8q` (`0dad9c5c-3acf-4405-b616-7aa91558ba6f`) with `booking-service-58bd4c69dc-rhsvq` (`95a11b7f-8c66-4f73-a84d-ed33c9218be4`), post-rollout `/health` returned `200`.
   - Log: [`logs/05-kubernetes-deployment-and-rollout.log`](logs/05-kubernetes-deployment-and-rollout.log).

---

## 8. Errors Encountered & Fixes Applied

| Issue | Cause | Fix |
|---|---|---|
| `dotnet test` exited with code 1 inside sandbox | MSBuild build servers / named pipes blocked | Use `-m:1 --disable-build-servers` when running sandboxed. |
| `SecurityTests` WebSocket assertion mismatch | `TestHost.WebSocketClient` throws `InvalidOperationException("Incomplete handshake, status code: 401")` instead of `WebSocketException` | Updated test to assert `InvalidOperationException` and `"401"` in the message. |
| PowerShell `Invoke-WebRequest` dropped SOAP Fault body | HTTP 500 stream handling in PowerShell 5.1 | Use `curl.exe` to capture verbatim SOAP Fault XML. |
| PowerShell `kind load` / `docker network rm` stderr error | `$ErrorActionPreference = "Stop"` aborts on stderr progress lines | Set `$ErrorActionPreference = "Continue"` around those calls and check `$LASTEXITCODE`. |
| `scripts/ci-cd.sh` lacked explicit context lock | Only checked `kind get clusters`, not active `kubectl` context | Added `KUBE_CONTEXT="kind-${KIND_CLUSTER_NAME}"` check and `--context` flag on all `kubectl` calls. |
| `git status` mode diff on `.sh` files on Windows | NTFS lacks POSIX execute bits while `core.filemode=true` | Set `git config core.filemode false` locally; index preserves `100755`. |

---

## 9. Exact Next Steps to Continue

1. **Confirm local cluster health (read-only):**
   ```powershell
   kubectl --context kind-scm-4108 -n scm-4108 get deployments,pods,svc,secrets
   ```
   Confirm `booking-service-58bd4c69dc-rhsvq` is `1/1 Running` and the old `Terminating` pod is gone.

2. **Run a full passing execution of `scripts/ci-cd.sh`** (from Git Bash on Windows where `dotnet`, `docker`, `kubectl`, and `kind` are all on `PATH`, OR in WSL after installing `dotnet-sdk-8.0` and enabling Docker Desktop WSL integration):
   ```bash
   cd /c/Mazen/college/Project/SCM-4108-backup/SCM-4108
   export JWT_SECRET_KEY="$(kubectl --context kind-scm-4108 -n scm-4108 get secret scm-4108-secrets -o jsonpath='{.data.JWT_SECRET_KEY}' | base64 -d)"
   # Run from clean Git commit (or ALLOW_DIRTY=1 while testing)
   bash scripts/ci-cd.sh
   ```
   Verify exit code `0` and confirm the new `logs/ci-cd-<timestamp>.log` ends with `SCM-4108 CI/CD Pipeline Succeeded`.

3. **Verify WebSocket against Kubernetes (optional extra evidence):**
   ```powershell
   kubectl --context kind-scm-4108 -n scm-4108 port-forward svc/booking-service 8080:8080 8081:8081
   # In a second terminal (with $env:JWT_SECRET_KEY set from the secret):
   $USER_TOKEN = .\scripts\generate-token.ps1 -Role User -Subject k8s-ws
   dotnet run --project clients/WebSocketClient -- --url ws://127.0.0.1:8080/ws/events --resource 4108-R1 --token $USER_TOKEN --count 3 --timeout 30
   ```

4. **Update [`README.md`](README.md) Section 9** to list [`logs/04-docker-verification.log`](logs/04-docker-verification.log), [`logs/05-kubernetes-deployment-and-rollout.log`](logs/05-kubernetes-deployment-and-rollout.log), and the passing `ci-cd-*.log`, and remove the outdated "Pending container/cluster execution" note.

5. **Commit updated docs/logs and push to private GitHub repo `SCM-4108`:**
   ```bash
   git add README.md logs/
   git commit -m "Update README and add passing CI/CD pipeline execution log"
   git remote add origin https://github.com/<your-username>/SCM-4108.git
   git push -u origin main
   ```
   Grant course team access to the private repo and submit your GitHub profile URL.
