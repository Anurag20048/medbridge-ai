# MedBridge AI

MedBridge AI is a local healthcare interoperability lab for synthetic data. It turns inbound HL7 messages into queryable FHIR R4 resources, flags potential duplicate patient identities for human review, and tracks what happened to each message from acceptance through transformation and optional delivery.

| Component | Technology |
| --- | --- |
| Web application | React, TypeScript, Vite, Tailwind, TanStack Query, Zod, Recharts |
| API and workers | ASP.NET Core 10, EF Core, Firely FHIR R4 SDK, SignalR |
| Local data store | SQLite in WAL mode |
| Matching | FastAPI, RapidFuzz, scikit-learn |
| Verification | xUnit, Pytest, Playwright, GitHub Actions |

![Operations overview](docs/operations.png)

## Portals

| Portal | Workspace |
| --- | --- |
| Administrator | Account creation, activation and deactivation, scoped audit history and integrity verification |
| Integration engineer | Source registration, HL7 inbox, transformation and attempt history, replay, FHIR explorer and optional outbound delivery |
| Data quality analyst | Master patient index, completeness checks, duplicate evidence, approval, rejection and reversal |
| Operations manager | Message volume, latency and queue metrics, delivery status and CSV reporting |

## Start on Windows 11

Install .NET 10 SDK, Node.js 22+, Python 3.10+ with the Windows launcher, and Git. Run from the extracted project folder in Command Prompt.

```bat
setup_windows.bat
start_windows.bat
```

During setup, choose an administrator password of 14–128 characters. Sign in as `admin` with that password. Create the other three role accounts under **User management**. Keep the launcher window open while working. Stop the services with `stop_windows.bat`.

| Service | URL |
| --- | --- |
| Web app | [http://127.0.0.1:5173](http://127.0.0.1:5173) |
| API readiness | [http://127.0.0.1:5080/health/ready](http://127.0.0.1:5080/health/ready) |
| OpenAPI JSON after sign-in | [http://127.0.0.1:5173/openapi/v1.json](http://127.0.0.1:5173/openapi/v1.json) |
| Model health | [http://127.0.0.1:8010/health](http://127.0.0.1:8010/health) |

See the [walkthrough](docs/guide.md) for a synthetic registration, duplicate identity candidate, linked lab result, simulator commands, and backup. The walkthrough includes Linux setup and optional local Compose commands.
The [PostgreSQL integration overlay](docs/integration-mode.md) adds PostgreSQL, OpenTelemetry, Prometheus and Grafana.

## Data flow

```mermaid
flowchart LR
    Input["HL7 REST or local MLLP"] --> Queue["Durable SQLite queue"]
    Queue --> Worker["Transformation worker"]
    Worker --> Fhir["FHIR resources and history"]
    Worker --> Match["FastAPI matcher"]
    Match --> Review["Human review"]
    Worker --> Outbox["Delivery outbox"]
    Outbox --> Target["Synthetic destination"]
```

## Verification and project layout

- `backend/` contains the API, worker, migrations, and xUnit tests.
- `frontend/` contains the four role-based workspaces and browser acceptance tests.
- `ai-service/` contains the synthetic data generator, trainer, API and unit tests.
- `simulators/` contains EHR, lab, appointment and billing inputs.
- `tests/` contains live service tests, a browser launcher, and the benchmark runner.
- `docs/` contains architecture, security notes, screenshots and measured results.

Run `npx playwright install chromium` from `frontend/`, then run `run_tests.bat`. See [verification results](docs/verification.md), [architecture](docs/architecture.md), [security](docs/security.md), and [scope checklist](docs/scope.md).

**Author** Anurag Pareek · [GitHub profile](https://github.com/Anurag20048)
