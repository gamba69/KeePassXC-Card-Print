# KPC 12.7 acceptance review — 12.7.23

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

## Scope and evidence

Static review against Roadmap 2.0 section 5.3 (M01–M15), Technical Design 3.0 and TZ 4.0, using the read-only upstream 12.7.16 source and the local patch chain through 12.7.22. The user reported successful Managed Regression for 12.7.22 and successful RELEASE for 12.7.20. The full Windows application and hardware were not executed during this review. This is a release candidate, not a signed-off acceptance report.

## Findings and corrections

- Cached confirmed archive identity was sufficient for admission even after another process cleared or replaced the state. Recheck the authenticated current source and live entry IDs before reusing persisted identifiers. A fresh initial allocation still requires a verified commit. An old preview must not authorize output after an external clear; refresh the vault to generate a new plan.
- A verified pre-replacement deferral could leave a newly pinned Ready delta, forcing subsequent ordinary jobs to wait for the writer. Release only the new pin from that invocation while still holding the writer gate; require exact slot equality and identical payload. Do not release inherited pins, uncertain replacements or conflicting results. The pending delta and its observations remain durable. No new journal or file format is introduced.
- Repeated manual status changes could generate a rejected empty delta. Equivalent state is now a no-op, invalid actions/part counts are rejected, and the asynchronous UI continuation does not refresh or retry against a newly opened vault.
- Confirmed parts are already scoped to the latest logical output job. The regression now explicitly guards against cross-job union, including when multiple jobs accumulate in one pending slot.

## Acceptance matrix

"Covered" means a code path or regression scenario was inspected; it does not mean the new Windows test has run successfully.

| ID | Review and remaining evidence |
|---|---|
| M01 | Read-only open/preview and source-hash cancellation checks covered. Verify ordinary/archive preview and scanning leave the synthetic database unchanged. |
| M02 | Persist-before-DATA and clear covered; added external-clear rejection. Verify reopen and move of the test database retain IDs. |
| M03 | Ordinary copies inherit stored IDs. A separate clone workflow is not implemented; deliberate clearing of the copy resets its tracking identity. Verify copies on separate paths; never silently assign a new identity to an existing archive. |
| M04 | Candidate Add/Replace/Remove and expected-value guards use KeePassXC.Kdbx 0.5.1. Existing regression coverage must pass again in RELEASE. |
| M05 | Encrypted candidate and backup verification, foreign metadata checks and independent CLI coverage exist. Actual KeePassXC interoperability and YubiKey/key-file combinations still need execution. |
| M06 | Optimistic local NTFS write, bounded retry, late-race detection and preservation of actual replaced bytes. This is the explicitly accepted best-effort policy, not external exclusion or CAS. Network/reparse/offline paths are not supported by the writer. |
| M07 | Touched-object expected-before and replay checks; incompatible changes defer/conflict. Verify concurrent disjoint and overlapping edits. |
| M08 | Candidate/backup verification, blocked replacement, injected late race and interrupted replay covered. Verify real filesystem failures and cancellation on Windows. |
| M09 | Ordinary/archive/combined outcomes, PDF, spool, rejection and partial confirmation covered. New tests guard latest-job part isolation and repeated manual marks. Verify physical/manual duplex and print cancellation on synthetic data. |
| M10 | DPAPI protected bounded slot, exact replay, earlier Ready retention during reservation, explicit checkpoint resolution. New test covers multiple jobs accumulated while a reader blocks replacement. Inherited pins and uncertain replacement backups remain protected. |
| M11 | Explicit ownership confirmation, matching UUIDs, preservation of newer facts, migration marker and no legacy cloud restoration covered. Legacy veto after clear is machine-local and root-based, not a distributed tombstone. |
| M12 | Reset and current-database-only clear are separate. Clear requires unresolved pending to be dealt with first; an encrypted prior copy is retained. Verify another database and foreign CustomData remain unchanged. |
| M13 | Bounded compact state, repeated ordinary output updates one entry; existing size fixtures and limits must pass. New archive releases intentionally create new revisions; individual archive management/reprint remain later work. |
| M14 | Metadata-only state, local DPAPI key and pending, HMAC verification, domain separation and unknown-key status covered. No exact reprint authorization or old nonce reuse. Re-run privacy checks and inspect synthetic portable archives. |
| M15 | Existing three-column footer, filter contracts and localized tracking UI retained. Verify all three languages and real UI layout, run full Managed/AOT and packaging/preflight. |

## Release gate

1. Run `build.bat release` on Windows, including Managed and Native AOT regressions and packaging checks. Keep the full log; compilation or a single regression host alone is not acceptance.
2. On synthetic copies only, open/preview without writes; print ordinary, archive and combined output, export PDF, cancel or reject a side, verify the latest facts and dates after reopening.
3. Hold the test KDBX open with a read handle denying deletion, accumulate ordinary results, release the handle, retry once and verify counts. Exercise a real concurrent KeePassXC edit and verify the encrypted prior copy remains recoverable if a race is detected.
4. Exercise the actual configured YubiKey/key-file factors, legacy import, clear, refresh, database switching, and RU/UK/EN status and management controls. Check the result with KeePassXC and a CLI read of the synthetic KDBX.
5. Record unresolved failures, and do not mark the entire roadmap matrix PASS without evidence. Exact archive reproduction, verification-key portability, and advanced archive management are not part of this patch.
