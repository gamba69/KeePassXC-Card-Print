# KPC freshness (12.7.21)

Freshness is independent of evidence of physical output. A current source does
not mean that a card exists. Comparison refers to the authenticated open
snapshot; reload/refresh after an external modification. The ordinary source
projection covers available field values, URL list, notes, group, icon IDs and
entry icon bytes, attachment presence. It is deliberately conservative, not a
rendered-layout digest; template changes and attachment contents not printed
by ordinary output are outside this check. Different part geometry is never
merged on the strength of a freshness tag. A manual print-status override does
not manufacture an authenticated tag for a physical card.

An archive revision is checked against exactly the original selected canonical
CBOR, with the same persisted Database ID, Record ID, entry UUID, selection
mode, fields and flags. A changed value or removed selected field is stale; an
absent entry in the identified source is deleted. Unrepresentable selections,
missing keys, foreign keys and legacy null tags are unknown. The exact CBOR
also includes group/entry metadata and timestamps; changes in included
metadata can therefore invalidate a revision without changing a visible value.
Each revision retains its own result. A record with mixed revision results
matches every applicable freshness filter; the full per-state count is visible
in the status tooltip. Right-click the existing reprint quick filter for
current, stale or unverified filters. Physical completeness filters remain
independent. Per-revision history/management UI follows in the next stage.

A random 256-bit local verification key is stored under LocalApplicationData
in a separate user-ACL directory, protected with DPAPI CurrentUser and a
versioned purpose. Never store it in KDBX, pending or synced settings. Create
only for a real authenticated open, and never overwrite a corrupt key. No
key is required to open or print; inability to load it means unknown freshness.
A different machine/key is distinguishable from changed content. Within the
existing 32-byte verification field, bytes 0..7 are the first 8 bytes of
SHA-256 of the independent random key, bytes 8..31 are the first 24 bytes of
HMAC-SHA256. This is a 192-bit tag with a 64-bit key identifier; it avoids a
new CBOR field or schema version. No raw digest of secrets is stored. Domains,
UUIDs (network byte order) and data are length-framed with 32-bit big-endian
lengths; comparisons use FixedTimeEquals. Returned CBOR and temporary UTF-8 buffers
are cleared after use. The key does not leave its DPAPI store except in
short-lived disposable memory during an authenticated source read or live
archive plan build. The in-memory index only retains UUIDs and tags.

This is the freshness portion of the technical design, not the separate
exact-reproduction cryptographic audit. A matching tag is NOT permission to
reuse an AES-GCM nonce: compressed plaintext, AAD and actual encryption key
must be verified by the later dedicated reprint mechanism. No changes to
archive encryption or nonce generation are made. Local key loss means older
tags cannot be validated; this limitation is intentional and must not block
recovery. Local DPAPI does not protect against an already-compromised user
session. A key identifier collision is a residual 64-bit identification risk,
not proof of matching data. Tests exercise key separation, DPAPI round-trip,
corrupt/missing keys, framing, field order, changed data, CBOR domain separation,
ordinary and archive persistence and identified deletion on synthetic vaults.
