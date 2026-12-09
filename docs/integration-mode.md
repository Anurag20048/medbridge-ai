# PostgreSQL and observability integration

The integration overlay runs the UI, API and matcher with PostgreSQL, an OpenTelemetry Collector, Prometheus and Grafana. It uses the same business rules and current local cookie authentication as SQLite mode. Use synthetic data and one API replica. The PostgreSQL queue and delivery workers have not been qualified for multi-replica deployment.

## Start the stack

1. Install Docker Desktop with Compose.
2. Copy `.env.example` to `.env`. Set `MEDBRIDGE_ADMIN_PASSWORD`, `MEDBRIDGE_POSTGRES_PASSWORD` and `MEDBRIDGE_GRAFANA_PASSWORD` to distinct secrets. Use a URL-safe value for the PostgreSQL password.
3. From the project folder, run the following.

```sh
docker compose -f docker-compose.dev.yml -f docker-compose.integration.yml up --build
```

Open [MedBridge](http://127.0.0.1:5173) and [Grafana](http://127.0.0.1:3000). Each service uses the username `admin` and its own password from step 2. Open the **MedBridge Operations** Grafana dashboard to see request rate, request latency, message outcomes and queue backlog. The Collector routes traces to its logs and exposes metrics to Prometheus on the private Compose network.

Stop the stack with:

```sh
docker compose -f docker-compose.dev.yml -f docker-compose.integration.yml down
```

The PostgreSQL volume is independent of the SQLite database. EF Core applies the migrations for the configured provider at startup. Existing SQLite workspaces can continue using the lightweight setup, and their data remains in their SQLite files.

## Run tests against PostgreSQL

Create a blank, disposable PostgreSQL database. Set `MEDBRIDGE_TEST_POSTGRES` to its Npgsql connection string. The suite creates and mutates synthetic records in that database, so allocate a fresh database for each run.

```sh
dotnet build backend/MedBridge.Api/MedBridge.Api.csproj
(cd ai-service && python train.py)
python -m pytest -q tests
```

The suite skips SQLite-specific file and snapshot tests when the PostgreSQL connection is set. Its OTLP case uses an isolated SQLite database to check the shared application instrumentation. GitHub Actions includes a separate PostgreSQL 17 service job for this path.

## Remaining integration work

Kafka transport and offset replay, Redis coordination and caching, Keycloak login and lifecycle, multi-replica delivery, and remote trace storage remain open. The integration overlay does not establish production security or healthcare conformance.
