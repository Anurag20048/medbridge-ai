# Security and control mapping

The local deployment is for synthetic records. Run the API, matcher, MLLP port and browser application on a trusted workstation or private development network. The matcher uses a locally generated Joblib artifact. Replacing that artifact is a privileged operator action.

| Threat | Local control | Remaining control work |
| --- | --- | --- |
| Stolen or replayed session | HttpOnly same-site cookie, expiry, revision check and revision change on logout or deactivation | Global identity lifecycle, MFA, per-session revocation, managed encryption keys |
| Invalid access to another organization | Role policies, scoped database reads, redacted denied detail lookups, organization-isolated event groups | Broad access audit coverage, tenant policy tests across every operation |
| Cross-site unsafe request | Same-site cookie, required custom request header on API writes, same-origin proxy | TLS and deployment-specific origin policy verification |
| Duplicate or modified inbound message | Scoped unique control ID, payload checksum, durable ACK | Per-system cryptographic authentication and quotas |
| Destination redirection | Operator-defined loopback URL, redirects disabled, proxy disabled | Managed network egress and authenticated destination identity |
| Audit tampering | Per-organization linked hashes and integrity endpoint | External checkpoints and protected append-only storage |
| Unsafe storage access | Local OS account controls and restricted operator access | Encryption at rest and encrypted off-host backup lifecycle |
| False identity linkage | Visible evidence, role-gated human decision and reversible link | Validation on representative approved data and review governance |

An operator able to rewrite the database can recompute the hash chain or truncate its tail. Compare the verified head to a trusted external checkpoint to detect that class of modification. Keep audit and snapshot access restricted.

## Control references

- The U.S. HIPAA Security Rule technical safeguards address access control, audit controls, integrity, authentication and transmission security. The local controls below are engineering correspondences only. [HHS Technical Safeguards](https://www.hhs.gov/sites/default/files/ocr/privacy/hipaa/administrative/securityrule/techsafeguards.pdf)
- Review legal applicability, safeguards, retention, and breach response against India's applicable DPDP Act and Rules before using personal data. The official rules set phased commencement dates. [Digital Personal Data Protection Rules, 2025](https://www.meity.gov.in/static/uploads/2025/11/53450e6e5dc0bfa85ebd78686cadad39.pdf)

| Safeguard area | Related feature |
| --- | --- |
| Access control and authentication | Unique local accounts, password hashes, role and organization policies |
| Integrity | Input checksum, durable transaction, reversible identity workflow |
| Audit | Versioned FHIR records, mutation records and sequential integrity check |
| Transmission | Loopback software boundary for the local lab |
| Data minimization | Synthetic inputs and redacted operational event metadata |
