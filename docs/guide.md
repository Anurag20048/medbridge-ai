# Local setup and user guide

## Linux or macOS

Install .NET 10 SDK, Node.js 22+, Git and Python 3.10+. From the repository root:

```sh
python3 -m venv .venv
.venv/bin/python -m pip install -r ai-service/requirements-dev.txt
dotnet build backend/MedBridge.sln -m:1
npm --prefix frontend ci
(cd ai-service && ../.venv/bin/python train.py)
```

Set a first-run password with a local secret prompt, then initialize the database from the API directory. These commands use Bash.

```bash
read -rs -p 'MedBridge admin password (14+ characters): ' MEDBRIDGE_ADMIN_PASSWORD
export MEDBRIDGE_ADMIN_PASSWORD
(cd backend/MedBridge.Api && dotnet bin/Debug/net10.0/MedBridge.Api.dll --initialize)
unset MEDBRIDGE_ADMIN_PASSWORD
.venv/bin/python scripts/local.py start
```

Use `.venv/bin/python scripts/local.py stop` from a second terminal to stop the tracked services. If the launcher is forcibly killed, check any surviving services before clearing the stale `.local-run` marker. Run the same cleanup after an abrupt host shutdown if needed.

## Walkthrough

1. Sign in as `admin`. In **User management**, create separate Engineer, Analyst and Operations accounts if desired.
2. In **Integration sources**, register `demo-ehr` and `partner-ehr` as EHR sources and `demo-lab` as a Laboratory source. Identifier case matters for assigning authority.
3. In **Message inbox**, select `demo-ehr` and submit these two lines. Replace the control ID before submitting a different payload through the same source.

```hl7
MSH|^~\&|SIM|MEDBRIDGE|LOCAL|LOCAL|20261209||ADT^A04|demo-001|P|2.5
PID|1||SYNTHETIC-001||Fable^Zora||19920712
```

4. Submit another registration from `partner-ehr`. Use control ID `demo-002`, external ID `SYNTHETIC-002`, and given name `Zorah`. In **Identity reviews**, inspect evidence and approve, reject or reverse an approved link. Both patient source identities remain queryable.
5. Submit the following result using `demo-lab`. `demo-ehr` in PID-3 identifies the registered assigning authority.

```hl7
MSH|^~\&|SIM|MEDBRIDGE|LOCAL|LOCAL|20261209||ORU^R01|demo-lab-001|P|2.5
PID|1||SYNTHETIC-001^^^demo-ehr
OBR|1|||24323-8^Synthetic lab panel^LN
OBX|1|NM|2345-7^Synthetic glucose result^LN||94|mg/dL|||||F
```

6. Open **FHIR explorer** to inspect the Observation and DiagnosticReport, then **Operations overview** for counts and latency. The Operations CSV exports each matching message in the selected UTC date range.
7. Submit malformed text and inspect its preserved payload and error in **Dead-letter queue**. In **Audit history**, verify the chain.

For CLI workloads use `python simulators/send.py ehr SOURCE_ID`, replacing `python` with the virtual environment executable and `SOURCE_ID` with the registered internal ID. The commands `laboratory` and `appointment` also take `--external` and `--authority`. Run `python simulators/billing.py FHIR_PATIENT_ID` to create synthetic payer, coverage and claim resources using the FHIR API.

## Optional configuration

Set `MLLP_PORT` and `MLLP_SOURCE` to enable the local TCP listener for one registered source. Send one UTF-8 message per connection, using MLLP start byte 0x0B and terminators 0x1C and 0x0D. Loopback access is the trust boundary for this adapter.

Set `DeliveryUrl` and `DeliveryOrg` before starting the backend to enable outbound collection Bundle delivery for one organization. The URL must be an operator-controlled loopback endpoint. The recipient should persist and deduplicate `Idempotency-Key` before responding with success. Successful deliveries are preserved across message replay. Failed delivery is separate from input validation and transformation.

Provision a second synthetic organization from the API directory with the backend stopped. Set `MEDBRIDGE_ORG`, `MEDBRIDGE_ADMIN_NAME` and `MEDBRIDGE_ADMIN_PASSWORD` in the environment and run `dotnet bin/Debug/net10.0/MedBridge.Api.dll --add-tenant`. Remove the password from the shell environment afterward.

To run the SQLite-backed container configuration, copy `.env.example` to `.env`, set a password and run `docker compose -f docker-compose.dev.yml up --build`. Stop with `docker compose -f docker-compose.dev.yml down`. Docker image building and Compose runtime execution require a Docker host.

## Backup and recovery

```sh
python scripts/backup.py backend/MedBridge.Api/medbridge.db snapshot.db
python scripts/backup.py snapshot.db restored.db
```

Snapshots use SQLite's online backup API and verify integrity. To operate from a restored snapshot, stop the backend, point `ConnectionStrings__Store` at the new absolute database path, restart and verify message history and audit integrity. Keep snapshot access restricted to the local operator.

## Test commands

```sh
dotnet test backend/MedBridge.sln -m:1
npm --prefix frontend run build
(cd ai-service && ../.venv/bin/python -m pytest -q)
.venv/bin/python -m pytest -q tests
(cd frontend && npx playwright install chromium)
.venv/bin/python tests/browser.py
```

If a compatible Chromium already exists, set `MEDBRIDGE_CHROMIUM` to its executable to run the browser acceptance test with it.
