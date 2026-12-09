# Verification report

The local verification run used Linux, .NET SDK 10.0.100, Python 3.12, Node.js 24 and a local Chromium executable. Tests used disposable SQLite databases and synthetic data.

| Check | Result |
| --- | --- |
| ASP.NET Core build and xUnit | 5 passed |
| FastAPI matching unit tests | 2 passed |
| Live service and persistence tests | 8 passed |
| Chromium portal acceptance | 2 passed |
| TypeScript and Vite build | Passed |
| npm dependency audit | Zero findings returned |

The live tests cover role boundaries, ADT registration, ORU patient resolution, appointment transformation, identity evidence and unmerge, duplicate control handling, malformed input, retry and replay, MLLP ACK, restart persistence, tenant isolation, destination outage and recovery, FHIR creation and versioning, billing simulation, operations CSV, plus SQLite backup and restore.

The browser scenarios cover four role portals, account creation, source registration, HL7 submission and inspection, session refresh, mobile-width overflow, data quality and CSV downloads. Screenshots show the exercised local app. Raw successful test reports are in [test-results](test-results/).

Pytest in the test environment emitted a deprecation warning from a preinstalled AnyIO plugin. Vite emitted a bundle size warning for the frontend entry chunk. Windows scripts and Docker configuration were written but did not run in this Linux environment. Docker and Podman were unavailable. See the [scope checklist](scope.md) for implementation gaps.

## Local ingestion benchmark

| Messages | Elapsed (s) | Messages/s | P95 (ms) | P99 (ms) | Failed | Patient rows |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 100 | 1.62 | 61.9 | 186 | 199 | 0 | 100 |
| 1,000 | 8.58 | 116.5 | 383 | 408 | 0 | 1,000 |
| 10,000 | 70.71 | 141.4 | 1,437 | 1,540 | 0 | 10,000 |

The benchmark sent sequential REST ADT A04 messages to a single tenant and source on an AMD EPYC 9V74 Linux host, with SQLite WAL and no candidate comparisons or outbound delivery. The run used ordinary synthetic registrations, and the replay test separately injected a duplicate operation. The benchmark does not include 100,000 messages, resource utilization, or downtime recovery duration. [Machine-readable benchmark](benchmark.json)

## Matcher evaluation

The held-out synthetic pair set contained 500 matches and 500 nonmatches. At the 0.65 score threshold, the model flagged all 500 matches and 2 nonmatches. Precision was 0.996, recall was 1.0 and F1 was 0.998. The generator intentionally uses simplified identity variants, and these measurements describe its generated data. [Evaluation output](model-evaluation.json)

## PostgreSQL, OpenTelemetry and transaction Bundle update

| Final verification | Result |
| --- | --- |
| .NET solution build | Passed, no warnings |
| Backend xUnit | 5 passed |
| SQLite live integration and OTLP suite | 10 passed |
| PostgreSQL test matrix | 8 passed, 2 SQLite-file-specific cases skipped |

The PostgreSQL run used an embedded PostgreSQL 19 beta server on Linux and a fresh database. The CI job and Compose integration overlay specify PostgreSQL 17. This environment had no Docker runtime, so the Compose stack and Grafana dashboards were not run end to end. The OTLP test verified delivery of worker metrics and traces to a local HTTP receiver. The FHIR transaction test verified rollback on a broken reference and persistence of rewritten references on success.
