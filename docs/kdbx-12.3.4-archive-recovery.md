# KDBX archive recovery writer (12.3.4)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

The internal `KdbxArchiveWriter.Write` operation accepts a detached
`ArchiveDatabase`, an explicit new nonempty password, a new `.kdbx` path,
optional cancellation and a structural progress observer. It is a service for
the future recovery workflow, not a new UI action. Opening/printing a vault does
not invoke it. No source database is opened or modified by the writer, and the
source snapshot is not consumed or disposed. The caller must keep it alive and
serialize its use against disposal. The operation does not store credentials.

## Output policy

- The explicit profile from Technical Design 1.2 is KDBX 4.1, AES-256-CBC,
  Argon2id v1.3, 64 MiB, three iterations, two lanes, compressed data and
  ChaCha20 for protected XML strings. The KDF parameters are a provisional
  service default, not a UI setting or a measured security calibration. Each
  operation has a freshly generated KDF salt and library-generated encryption
  material. Only the new password is used as a file credential; original key
  files and hardware keys are neither required nor copied. The original entry
  passwords and other record contents remain unchanged.
- The entire supplied graph is reconstructed, including the root, ordered
  children, recycle bin, optional metadata, exact case-sensitive field names,
  protected flags, empty versus absent fields, Auto-Type, custom data, UUIDs,
  attachments (including protection bits), history, custom icons and deleted
  objects. The source must already represent the intended selection. Selection,
  merging, revision resolution, opt-in history/attachment/icon policy and the
  recovery UI are deferred; this service does not choose or silently omit data.
- MasterKeyChanged is deliberately set to the current UTC whole second because
  a new master credential is being established. Source settings are retained
  as source information only; the destination uses the explicit security
  profile. Other typed metadata is preserved. Dates are interpreted as UTC when
  unspecified (including the public API's default MinValue); local dates are
  converted to UTC. No fractional seconds are rounded. The library's
  compatibility preflight rejects timestamps not representable in KDBX 4.1,
  legacy header comments requiring KDBX 3, and other incompatible properties.
- Known unsupported/opaque content blocks writing. Ambiguous UUIDs, duplicate
  tombstones, nested history and invalid graph structures are refused. Stale
  UI/reference targets are retained and the same reference diagnostics must be
  returned after reconstruction and reopening. No automatic repair or lossy
  export is performed. The public API cannot represent every XML presence
  marker or opaque extension; this is typed semantic fidelity, not byte-level
  identity or independent KeePassXC interoperability certification.

## Verification and commit

The writer constructs a new library database, checks format compatibility and
reference diagnostics, writes to a unique encrypted staging file in the
chosen destination directory, disposes the writer's database and clears its
owned binary copies. It reopens staging with the new password, compares the
actual reopened typed model directly with the supplied source and checks the
output encryption profile. A mismatch refuses the operation with structural
codes, without field values. Only after successful comparison and a final
cancellation check is the verified file moved into place with overwrite=false.
Existing files and directories are never replaced. A destination appearing
concurrently wins; the operation fails instead. The caller must use a trusted
output directory (not one controlled by an adversarial process).

On failure the owned staging file is deleted on a best-effort basis; any orphan
is encrypted. Library I/O errors and cancellation are propagated; future UI
callers must translate them without displaying raw paths or exception details.
The writer and reopened library binary buffers are cleared after use. Managed
strings cannot be reliably erased. No XML, JSON, CSV or plaintext temporary file
is produced by this service. It cannot guarantee erase of library-internal
buffers, process memory, OS caches, or abrupt process termination.

## Automated regression coverage

`KDBX archive recovery writer` runs under the existing Regression and Workbench
hosts. Release/clean and CI invoke managed and Native AOT Regression; no extra
manual action is required. Existing tests and the privacy guard are unchanged.
The new suite reports each case separately and fails the build on any failure:

- KDBX 3.1, 4.0, 4.1 source to new KDBX 4.1, unchanged source SHA-256,
  old password rejected, exact case/empty/absent fields, history and recycle bin.
- Rich encrypted fixture: hierarchy/ordering/UUIDs, protection, distinct binary
  protection flags for identical bytes, metadata, custom icons, tombstones,
  timestamps and unsigned usage count, stale references, public header,
  RFC TOTP vector and signature with reconstructed passkey private key.
- Empty database and fresh KDF salts/ciphertexts; source-owned binary arrays
  remain unchanged.
- Refuse unsupported/opaque flags, fractional timestamp, legacy header comment,
  unsupported custom-data time, ambiguous UUID and nested history.
- Existing file/directory, source overwrite attempt, destination appearing
  during verification, pre-cancel and cancel after write, observer failure,
  truncated staging, and a valid encrypted staging file with changed field
  protection; no commit and no owned staging artifacts after failures.
- Missing password, invalid extension and disposed source.

All files and credentials are synthetic. The test work directory is deleted in
finally. These tests use the same NuGet library to create and independently open
fixtures and do not claim external KeePassXC, hardware YubiKey, or actual WebAuthn
interoperability. Independent compatibility automation is the next step.
