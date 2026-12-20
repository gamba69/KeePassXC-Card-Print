# KDBX archive source snapshot (12.3.3)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

The source snapshot is a detached typed model built from the already opened
`KeePassXC.Kdbx` 0.4.5 database. The existing printable projection (`VaultRecord`)
is intentionally unchanged; it retains its old normalization, URL selection,
icon rendering, group path and recycle-bin exclusion. The archive graph is not
constructed from that lossy projection. It retains the root and every group and
entry, including the recycle-bin subtree. Mixed group/entry order and parent
UUIDs are retained; history entries use the owning entry's group context.

## Data inventory

- Source root UUID, exact KDBX version, cipher/KDF names, compression and inner
  stream names; raw public header custom data or legacy header comment, when
  exposed. No master password, composite key, challenge, KDF salt, source filename or
  open database handle is stored by the archive model.
- Every public stored metadata property of 0.4.5, including optional metadata,
  protection defaults, custom data, custom icon bytes/name/time and deleted
  object UUID/time. The unsigned maintenance-day and usage-count properties
  avoid the narrowing compatibility getters.
- Group properties, child order, UUIDs, timestamps, custom data and icon links.
- Entry properties, exact names and values of all string fields, their protection
  bits and string type, explicit empty fields (missing fields stay missing),
  binary bytes/name/protection, history, timestamps and Auto-Type associations.
  TOTP, passkey and browser extension fields are copied as source attributes,
  not as formatted QR, normalized URLs or derived display fields.

This is the typed public API projection, not a byte-for-byte KDBX or XML clone.
The library does not expose opaque XML or binary pool data and some optional XML
presence markers. `HasUnsupportedContent`, `HasPreservedContent` and
`HasKnownUnrepresentedContent` explicitly prevent treating known opaque material
as captured; the latter is not a certification of completeness when false.
`ReferenceIssues` retains the library's non-secret diagnostic codes without
repairing references. The eventual archive selection/writer must explicitly
surface these limitations before offering a complete archive. No archive UI,
serialization, recovery writing, stable Database ID registry, clone resolution
or selection policy is implemented here. Attachments, history and icons are
captured in RAM; their later inclusion in a printed archive remains opt-in.

## Ownership and limits

The internal archive property of a real `VaultSnapshot` is not a persisted
setting or a public serialization contract. The view model releases it on
close, refresh/replacement, demo switch and existing clear/reset/exit paths.
The library database and key are still disposed before import returns. No
archive file, temporary plaintext or persistent cache is created. Attachment
and icon buffers are copied and bounded by the library's binary resource policy;
header bytes returned by its defensive getters are owned by the archive.
The graph is bounded by the library's depth/node policy and rejects repeated
object references. This can increase peak RAM during import; no new hard
process-memory guarantee is made. Disposal zeroes owned binary buffers and
releases the graph. Managed strings and references borrowed by callers cannot
be guaranteed erased; do not keep borrowed objects beyond the snapshot lifetime.
The graph is not designed for concurrent disposal/use. Capture failure clears
owned buffers and fails import rather than returning a silently partial source.

## Automated tests

The new `KDBX archive source model` probe is registered in the existing
Regression and Workbench hosts. The release/clean product build and CI execute
Regression in managed and Native AOT modes; no new runner or manual step is
required. All fixtures use synthetic data and the new temporary test directory
is removed after the run. Each scenario is identified in the report; failures
fail the existing build gate. The eight scenarios are:

1. Typed graph: explicit property-by-property comparison against the source
   public model; mixed child order, duplicate group names, root/recycle groups,
   case-sensitive fields, Unicode, missing/empty fields, raw credentials,
   full timestamps and unsigned counts, history, binary protection and metadata.
2. Ownership: source mutation and disposal do not alter the captured values;
   owner release is idempotent, owned binary views are zeroed, source arrays
   are unchanged and disposed graph access fails.
3. Diagnostics: stale reference detection without repair; all four combinations
   of opaque/unsupported flags exercise the completeness policy.
4. Invalid graphs and limits: reject a history cycle and a binary budget overrun;
   source arrays remain unchanged and a later valid capture succeeds.
5–7. KDBX 3.1, 4.0 and 4.1: generate an encrypted synthetic fixture; compare
   the real Card Print import with an independently opened typed source graph;
   check print projection and SHA-256 of the unchanged input file.
8. Projection failure: a synthetic status observer cancels the operation;
   verify the source file's SHA-256 is unchanged.

Existing credential and round-trip regressions remain enabled, including the
simulated YubiKey. These are application integration tests against the same
NuGet implementation, not independent KeePassXC interoperability evidence.
Actual opaque-extension fixtures, full archive selection and new KDBX writing,
physical YubiKey and WebAuthn remain outside this step.
