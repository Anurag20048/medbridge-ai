# Implementation and verification checklist

| Area | Status | Evidence or gap |
| --- | --- | --- |
| Local stack | Implemented, tested | ASP.NET Core, SQLite migrations, React and FastAPI |
| Role portals | Implemented, tested in part | Role policies exercised across live APIs. Browser scenarios cover Administrator, Engineer, Analyst and Operations. |
| HL7 | Implemented, tested in part | REST, loopback MLLP, acknowledgement and local event subset. General repetition, escaping and complete segment profiles remain incomplete. |
| FHIR | Implemented, tested in part | CRUD, model validation, history, local references and limited search verified. Atomic create-only transaction Bundles are supported. Other transaction methods, reverse and configurable mapping, terminology validation and complete profiles remain pending. |
| Durable message and delivery processing | Implemented, tested in part | SQLite queue, retry, replay, restart and one local outbox destination. Broker transport, multiprocess leases, per-destination rules and authorized offset replay remain pending. |
| MPI and matching | Implemented, tested in part | Independent synthetic evaluation, candidate evidence, approve/reject and unmerge. Golden-record policy, broader features, review assignments and all reconciliation categories remain pending. |
| Data quality | Implemented, tested in part | Live patient name and DOB completeness. Rule authoring, scheduler, versioning and exception workflow remain pending. |
| Simulators | Implemented, tested in part | EHR, lab and scheduling payloads exercised through live APIs. The billing simulator creates Coverage and Claim through the live API. Simulator control plane and fault workload UI remain pending. |
| Monitoring and exports | Implemented, tested in part | Database KPIs, reports, CSV and polling. SignalR hub exists, frontend subscription and full observability stack remain pending. |
| Identity and security | Implemented, tested in part | Cookie sessions, basic admin account management, role boundaries, organization isolation and audit checks. TOTP, password recovery, OIDC, active-session UI, external audit anchoring and deployment security review remain pending. |
| Backup | Implemented, tested | SQLite snapshot, restore to a new file and integrity verification. Encrypted or managed backup lifecycle remains pending. |
| Windows scripts | Implemented, unverified on Windows | Setup and launch scripts included. Execution environment is Linux. |
| Local Compose | Configured, execution blocked | Docker and Podman executables unavailable in this environment. |
| Integration mode | Partial | PostgreSQL provider and migrations, OTLP instrumentation, plus Collector, Prometheus and Grafana configuration. Kafka, Redis, Keycloak and multi-replica processing remain pending. |
| Advanced operational features | Pending | Webhooks, incident management, alerting, Excel/PDF reporting, DICOM metadata. |
| CI | Configured, remote execution pending | GitHub Actions workflow and GitHub-ready source tree. |
| Quality verification | Partial | Local tests and synthetic benchmarks executed. Formal WCAG, k6, ZAP, service failover and broader HL7/FHIR conformance testing remain pending. |
