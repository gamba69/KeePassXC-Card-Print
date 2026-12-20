# KPC metadata commit foundation (12.7.10)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

Baseline: 12.7.9 / 37391ec3e2820c33e5867f4ba859d2ec459e4434.

The read-only KDBX projection distinguishes absent metadata from invalid or
unknown metadata and loads validated persisted archive identities. This stage
still uses the previous print ledger for actual print outcomes; provisional
identities are not persisted by opening or previewing a vault.

The pending delta stores changed objects with their expected and desired values,
root/database/commit identities, source path, migration flags and a reservation
phase. When no state exists, the exact encrypted source fingerprint is required.
DPAPI CurrentUser and a dedicated LocalApplicationData directory with an owner
ACL protect the delta. The 4 MiB plaintext budget and one slot per path are
provisional. Pending writes flush encrypted data before publishing the slot;
reserved/uncertain phases cannot be committed. A new unresolved output is
refused rather than appended to an unbounded log. Compatible disjoint changes
are reconciled conservatively, and overlapping changes conflict. Actual print
outcome reservation/collection and combining subsequent compatible outputs are
not wired in this stage.

The offline commit primitive uses a caller-supplied qualified access policy,
strict local NTFS path checks, fresh authenticated reads, the library's verified
candidate and exact expected metadata, source hash recheck, File.Replace and an
encrypted backup. One previous backup and one inflight backup are reserved in the
qualified directory. Verification checks the published bytes/state and prior
backup; replay checks the commit and reconstructs it from the previous state.
On uncertain completion the code does not blindly restore the previous file.
One attempt per call; an explicit retry rereads fresh state. CommitStored loads
the durable slot and clears it only after verification. No automatic retry
of an external print effect occurs.

**No production offline access qualifier is enabled.** Hash plus replace is not
CAS; path checks do not exclude hard links or third-party writers. Windows
filesystem and external KeePassXC/cloud-client qualification is still required.
The commit primitive must not be connected to actual user vault writes until
this access mode and backup ownership are qualified. Clear, migration, UI and
permanent identity admission before archive output remain integration tasks.

Regression additions cover synthetic KDBX add/replace, protected pending,
reservation/uncertain states, source conflict, disjoint merge, retained backup,
pre/post replacement injected failure, replay and preservation of foreign data.
These are fault-injection tests, not a process-kill or power-loss qualification.
They run under the existing mandatory KPC-META group in Managed and Native AOT.

12.7.12: replay pins its prior file selection for the entire attempt, checks
both encrypted file fingerprints before backup rotation and retries only
Windows sharing/lock violations during rotation, with bounded backoff.
Failures expose fixed stage codes, exception type and numeric HRESULT only.
Regression checks distinguish the injected fault from an actual failure of
replacement, pending cleanup or replay. A wrong prior backup must never
clear pending or rewrite the committed source. Production qualification
remains disabled.

12.7.13: pending comparisons use explicit logical field equality, including
array contents and null/empty distinctions, independent of JSON serialization.
Compact-state validation includes the static check line number; regression
failures include the synthetic case and replay substage. Added roundtrip and
replay mismatch tests; production access qualification remains disabled.

12.7.14: the pending JSON context uses source-generated metadata mode rather
than the fast serialization path. The .NET 10 fast-path emitter can pass a
null byte array to WriteBase64String as an empty span. Optional verification
values must retain null distinctly from an invalid empty array and a valid
32-byte value. No normalization of previously malformed pending slots is
performed; production writes remain disabled.

## 12.7.15 — authenticated access and identity admission

The normal read-only vault opener captures the exact source path, root UUID,
validated compact state and encrypted-file SHA-256 while holding a read guard
that denies writes and deletion. The binding is internal and lives only with
its snapshot. No credential, key, challenge response or file fingerprint is
written to settings. Factor composition is shared by the read opener and the
identity session; a new caller-owned key is acquired and disposed on each
operation. Existing credential input is not persisted by this service.

The identity-only coordinator checks the current authenticated database and
entry membership, rejects stale initial source bytes and changed persisted
identity, stages a bounded protected delta before commit, and refuses to
replace another unresolved slot. It never reports provisional IDs as verified.
Already persisted IDs can be read without authorizing any write. A separate
retry reloads the exact durable identity delta; output reservations, output
outcomes and migration are not executed by this coordinator. The writer also
checks new ID membership on its fresh read. Future output integration must
rebuild the final plan from the verified mapping and verify that the source
content used for the plan remains current. No writer is invoked by opening a
vault or rendering a preview.

**Qualification status: not established for real user databases.** The default
access policy is still null; only synthetic fixtures pass a test policy. The
read guard is not a commit lease. No new production policy, process-list
heuristic, distributed lock or Cloud Sync changes are introduced. Explicitly
closing KeePassXC or pausing a sync program is necessary in a controlled
scenario but is not by itself proof of exclusion. Do not enable real writes
until an operating mode with external exclusion has been qualified.

The additional Managed/AOT cases exercise real Windows file sharing (exclusive
writer, reader denying deletion), a stale authenticated same-root source,
password + key-file factors, missing entries, absent qualification, durable
identity retry, stable IDs and preservation of foreign metadata. These tests
are synthetic and do not establish external-process exclusion. The following
manual qualification remains required, using disposable KDBX copies only:

- KeePassXC GUI: open/save/close with password, key-file and actual YubiKey;
  verify the independent CLI and GUI reopen every candidate and prior backup.
- Windows: local fixed NTFS paths, ACL/alias/hard-link/reparse checks; test
  externally held handles, source replacement before and at the commit
  boundary, cancellation, termination and backup recovery. A racing replacement
  after the final hash is not protected by a hash comparison.
- Cloud clients: exercise actual sync replacement and conflict behavior with a
  disposable fixture. Never classify a synchronized path as safe merely because
  its drive reports NTFS or a process appears stopped.
- Record the exact environment, access restrictions, before/after encrypted
  fingerprints and preserved semantic fixture contents. If exclusion cannot be
  established, leave the policy unavailable and retain pending; do not permit
  a tracked archive output with unpersisted identity.

Actual Windows runs and external KeePassXC/cloud qualification are not claimed
by this patch. Live output admission, ordinary tracking and status UI remain
subsequent integration work.

## 12.7.17 — accepted optimistic local access policy

This section supersedes the previous requirement for a proof of exclusive
external writer access. The agreed operating policy accepts the residual
TOCTOU race between the last source hash and File.Replace in exchange for
normal nonblocking operation. This is not an atomic compare-and-swap and
must not be described as such. No TxF, process detection or additional service.
The identity session now defaults to this policy; explicit null still stages
without writing. Existing local fixed NTFS, same-directory, non-reparse path
checks remain. Other paths are deferred, not silently downgraded. The presence
of KeePassXC or a sync client alone is not a denial condition.

Only a detected pre-replacement source change gets one fresh attempt, with
reconciliation against the actual current state. Incompatible changes (including
initial identity with a changed exact source fingerprint), unavailable factors,
locks, unavailable files, denied access and repeat changes retain pending.
The writer gate is nonblocking. Uncertain replacement is not automatically
re-executed. A later explicit retry may verify a completed operation but may
not blindly replace a changed file. The DPAPI slot records the expected prior
encrypted fingerprint immediately before the final source check. This is a
bounded optional field, not another journal. A Ready-to-Ready update changes
only that fingerprint, never the intended outcome. Replay verifies the actual
prior file against the pinned fingerprint. If the replaced bytes differ, the
actual external version is retained in inflight, the earlier backup is kept,
and pending remains unresolved; do not blindly roll back or rotate away the
conflict. This detects a late race, but does not prevent overwriting a concurrent
change in the active file. External applications can also later overwrite our
metadata, including from a stale in-memory database. Backup and pending help
recovery, not mathematical exclusion.

Windows regression coverage includes the default policy, a held file and retry
after release, compatible fresh retry, two changes with bounded deferral,
replay of an interrupted commit, and a deliberately injected late race proving
that the replaced external bytes and pending survive. Real GUI/cloud clients,
actual hardware factors and power loss are not simulated by these tests.
The output lifecycle, merging multiple jobs into pending, background triggers,
status UI and migration still belong to the next integration stages. Nothing
writes during opening/preview, and the UI is not yet a caller of this session.
