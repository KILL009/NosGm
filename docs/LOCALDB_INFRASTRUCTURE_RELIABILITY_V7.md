# LocalDB Infrastructure Reliability 7.0 — PR #299

## Evidence from cb7e097

The Windows SQL integration job (run 50432746561, job 155610872551) failed before the economic workload. The native LocalDB parent reported 8192-byte physical sectors; the newly created runner-temp backing directory reported 512-byte logical and 4096-byte physical/effective sectors. The engine reported the current runner account and wrote its private error log, but SQL errors 17204 and 5120 with OS error 5 denied opening both master.mdf and mastlog.ldf. SqlLocalDB reported creation failure despite exit 0; exact private registration survived, and subsequent starts failed. Cleanup succeeded. This proves an OS-level access failure on the system files, not a specific ACL entry or an Antidupe regression.

## Narrow intervention

- Reuse PR #292's explicit current Windows SID, inheritable directory rule, effective create/read/write/delete probe, and per-system-file access repair; do not merge #292.
- Only the new random-token backing directory is eligible. The normal compatible native LocalDB path is not modified. The temporary backing path must match the exact runner-temp child; the VHD path must match the newly mounted image, pinned partition and volume GUID, and exact instance child. Reject reparse points along backing paths, file reparse points and hard links.
- Before redirected create, persist and verify the SID ACL; test effective access both directly and via the validated junction. Log ACL/attributes before and after changes. Existing rules are not replaced wholesale; no new broad principal grants, registry edits, global volume/LocalDB ACL changes, production settings or shared instance changes.
- On a failed initial start with the known SQL 17204/5120 + OS 5 + master/mastlog signature, stop only the exact registered instance and confirm name and stopped state. Repair at most once before any economic workload: explicit current SID rule, clear read-only if present, exclusive read/write open without modifying bytes, then retry the same instance. Only eight exact system-file names are eligible. Other failures retain bounded startup handling and diagnostics. Never repair after the test database may exist, never recreate on recovery, never rerun a failed workload.
- SQL readiness, sector classification, generated connection-string isolation, compiled assembly bindings, actual economic run/restart/verify/cleanup, and failure propagation remain in place.

## Regression gates

The existing Windows PowerShell 5.1 integration step always runs the new self-test before initializing LocalDB. A disposable synthetic fixture verifies actual SID rule persistence, read/write/delete, read-only system-file repair with bytes preserved, non-system file and hard-link rejection, private-path rejection, error classification, exact stopped-state validation and refusal after economic database creation. This is separate from the real SQL workload; passing the fixture alone does not prove engine recovery.

Acceptance requires the full Windows SQL job to pass the existing transaction/rollback/idempotency/Antidupe and restart assertions, with no suppressed checks. Where runner storage is compatible natively, only the synthetic regression is exercised; evidence of the original redirected startup path requires a runner that actually triggers it. If ACL/attributes are not the underlying cause, keep the failure and collect private diagnostics rather than broadening access.

No gameplay, SP12, Specialist 6.0, package versions, or economic harness source changes. No merge of either PR.
