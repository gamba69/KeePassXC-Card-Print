# KPC Archive Protocol 1.0 — core implementation (12.5.0)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

Implementation baseline: Card Print 12.4.9 (`45d68f4`). Technical Design 1.2
and TZ 2.2 define the target. This is the **core** profile, not a completed paper
archive or a final compatibility promise for all service payloads. Printing,
fragment planning, scanner routing, multi-record recovery, Reed–Solomon,
descriptor/manifest contents, history, safe exact reprint and persistent identity
resolution are subsequent stages. Existing human-readable printing and application
QR behavior are unchanged; archive UI controls remain inactive.

## Selection and identities

The detached `ArchiveDatabase` is read-only. A `KpcSourceIdentity` binds exactly
one open snapshot. A new binding generates a random Database ID and per-entry
Record IDs; a caller may explicitly confirm an existing Database ID, root UUID
and Record ID mapping. The root UUID alone never identifies a reopened or cloned
vault. The binding indexes live nodes once, rejects duplicate/empty UUIDs and
wrong parents, and must be disposed before releasing the source. Only confirmed
identity metadata may later be persisted by the history subsystem. A new
container gets a fresh random Revision ID; exact reprint must retain original
bytes and IDs rather than regenerate a revision. The core does not automatically
reuse unchanged revisions.

`Full` selects all represented entry fields/properties and the root-to-parent
path. `PrintedFields` and `SelectedFields` require the caller's exact original
field names (not derived display labels); matching is ordinal/case-sensitive,
and unknown or duplicate names are refused. Partial selection retains structural
properties, group names, UUIDs, times, colors and standard icon IDs but omits
entry custom data, tags, override URL, Auto-Type content and group notes, tags,
custom data and default Auto-Type sequence. This is an explicit privacy policy
for the initial partial-selection profile. History, attachments and custom icons
are independent opt-ins, off by default; enabling history in a partial selection
uses the same field-name filter on each historical revision. Explicitly enabled
attachments may themselves contain arbitrary secrets. Only referenced custom
icons are included. Missing referenced icons in icon-enabled mode, nested history
and known opaque/unrepresented source properties are refused. Unselected sibling
entries/groups, database-wide metadata, header custom data and deleted-object
records are not part of a per-record archive. No implicit loss of an included
field is permitted. Source-level optional/opaque distinctions not represented by
the KDBX library remain outside this profile.

All IDs are 16-byte RFC 4122/network-order binary UUIDs, not .NET mixed-endian
`Guid.ToByteArray()`. Empty UUIDs are allowed only in optional reference/icon
fields, never as a live identity. Revision ID is stored in the envelope, and
Record ID/Revision ID are checked against the DATA identity at core open.

## Deterministic CBOR schema 1

RFC 8949 deterministic definite-length CBOR. The top-level map has exactly 14
integer keys in order 0..13. All nested sequences are definite-length arrays;
no tags, floats, indefinite lengths, duplicate keys or trailing bytes. Unknown
schemas are refused. Integers use the shortest CBOR representation; strings
are exact strict UTF-8, without normalization. `null` is distinct from empty
text/bytes and false. Date = UTC .NET ticks (100 ns since 0001-01-01); unspecified
source dates are interpreted as UTC, local source dates converted to UTC. This
preserves represented precision; KDBX 4.1 export may reject subsecond dates.
The archive also preserves timestamps on custom data of groups, entries and
historical entries. KeePassXC.Kdbx 0.4.5 rejects those timestamps on KDBX
export (`Xml.CustomDataTimeUnsupported`); database metadata custom-data
and custom-icon timestamps are distinct supported KDBX 4.1 properties.
Recovery must refuse incompatible records without dropping timestamps or
rounding dates. The archived data remains intact.
Arrays preserve source order. UUID fields are bstr(16); flags/modes are integers.
All listed arrays have exact fixed arity except arrays explicitly written as
`[X ...]`.

| Key | Value |
|---:|---|
| 0 | schema = 1 |
| 1 | Database ID |
| 2 | Entry UUID |
| 3 | Record ID |
| 4 | `[Group ...]`, root first, then direct descendants, no sibling children |
| 5 | `[Field ...]` |
| 6 | Times |
| 7 | tags text |
| 8 | AutoType |
| 9 | `[Icon ...]` |
| 10 | `[Attachment ...]` |
| 11 | `[History ...]` |
| 12 | Properties |
| 13 | `[mode, flags]` (0 full, 1 printed, 2 selected; bits 1 attachments, 2 history, 4 icons) |

Nested schema in exact array order (question mark denotes nullable):

- Field = `[name:text, value:text, protected:bool]` (type is implicit string).
- Times = `[creation:date, modification:date, access:date, expiry:date,
  locationChanged:date, expires:bool, usageCount:uint64]`.
- CustomData = `[key:text, value:text, modified:date?]`.
- Icon = `[uuid, name:text, modified:date?, bytes:bstr]`.
- Attachment = `[name:text, protected:bool, bytes:bstr]`.
- AutoTypeAssociation = `[window:text, sequence:text]`.
- AutoType = `[enabled:bool, obfuscation:int32, defaultSequence:text,
  [AutoTypeAssociation ...]]`.
- Group = `[uuid, parent:uuid?, iconId:int32, customIcon:uuid, Times,
  [CustomData ...], name:text, notes:text, expanded:bool, autoType:bool?,
  searching:bool?, defaultSequence:text?, lastVisibleEntry:uuid?,
  previousParent:uuid?, tags:text?]`.
- Properties = `[parent:uuid?, iconId:int32, customIcon:uuid, [CustomData ...],
  foreground:text, background:text, overrideUrl:text, qualityCheck:bool?,
  previousParent:uuid?]`.
- History = `[entryUuid, [Field ...], Times, tags:text, AutoType,
  [Attachment ...], Properties]`; nested history is prohibited.

## Envelope and cryptography

All fixed-width numbers below are unsigned big-endian. Header offsets:

| Offset | Bytes | Meaning |
|---:|---:|---|
| 0 | 4 | ASCII KPRE |
| 4 | 1 | envelope version 1 |
| 5 | 1 | flags 0 |
| 6 | 1 | compression profile 1 (Brotli) |
| 7 | 1 | encryption 0 none, 1 AES-256-GCM |
| 8 | 16 | Revision ID |
| 24 | 4 | raw CBOR size |
| 28 | 4 | compressed size |
| 32 | 16 | encrypted only: Argon2 salt |
| 48 | 4 | encrypted only: memory KiB |
| 52 | 4 | encrypted only: iterations |
| 56 | 1 | encrypted only: lanes |
| 57 | 1 | encrypted only: Argon2 version 0x13 |
| 58 | 12 | encrypted only: nonce |

Plain body at offset 32 = Brotli stream; encrypted body at offset 70 =
AES-256-GCM ciphertext of identical length, followed by a 16-byte tag. Both
profiles end in SHA-256 of every preceding byte. Overhead 64 or 118 bytes.
No extra bytes. Brotli encoder uses quality 6, window 22; decoder verifies full
consumption and exact declared output. Compressed output may differ across
encoder versions; canonical CBOR is not a guarantee of identical compression.
SHA-256 is corruption detection, not authentication.

New jobs use random 16-byte salt, Argon2id v1.3, 64 MiB, 3 passes, 4 lanes,
32-byte master key. Password = nonempty strict UTF-8, no normalization. Job
context derives master once. Each record key is RFC 5869 HKDF-SHA256 with 32-byte
zero salt, info = ASCII `KPC-1/record-key` followed by the 16-byte Revision ID,
L=32. AES-GCM uses random 12-byte nonce, 16-byte tag, all 70 header bytes as AAD.
Context refuses repeat encryption of a Revision ID, and imported decryption
contexts cannot encrypt. Authentication precedes decompression. No password,
key, payload or raw exception data goes to history or logs. Contexts are
memory-only and disposable; derived keys and owned buffers are cleared on exit.
Managed strings, CBOR and cryptographic library internals cannot be guaranteed
zeroized. A single KDF executes concurrently; cancellation is checked before
and after the synchronous library call, not within Argon2 or Brotli.

## Packet framing

Common header: `KPCARCH\0` (8), major 1 (1), minor 0 (1), type (1), flags 0 (1),
Card ID (16), side A=0/B=1 (1), reserved 0 (1), payload length (2), payload,
SHA-256 (32) of preceding bytes. Overhead 64. Unknown major/minor, flags and
packet types are incompatible, never application QR data. Common decoder max
2953 bytes (QR binary capacity); physical profile is stricter and not yet
approved. One DATA packet describes one record revision and one contiguous range.

- DATA 1: Record ID(16), Revision ID(16), total envelope length(4), offset(4),
  index(2, zero-based), count(2), nonempty fragment. First and last ranges must
  agree with boundary indexes; every other fragment needs at least one byte.
- PARITY 2: Group ID(16), Segment ID(16), descriptor SHA-256(32), coding profile
  1(1), line A/B(1), k(1), row index(1), full width(2), offset(2), length(2),
  informational protection(1), nonempty row part. Row index >= k and <255.
- DESCRIPTOR 3 / DESCRIPTOR_PARITY 4: Group ID(16), Segment ID(16), descriptor
  SHA-256(32), descriptor length(4), stripe index(2), stripe count(2), stripe
  offset(4), stripe source length(4), coding profile 1(1), k(1), row index(1),
  row width(2), full row. Index < k for source, >= k for parity. Last source row
  may be zero-padded; k is minimal for the stripe width.
- MANIFEST 5: Manifest ID(16), complete manifest SHA-256(32), full length(4),
  offset(4), index(2), count(2), nonempty fragment.

Service packets here have structural validation only. Their inner CBOR schemas,
semantic cross-packet checks, assembly and RS recovery are explicitly deferred.

## Limits and recovery

Maximum raw CBOR 64 MiB; writer uses a conservative accounting budget including
maximum primitive overhead; decoder additionally bounds list counts (100,000),
items (1,000,000), and root-to-parent path (256). Fixed schema bounds nesting;
no recursive history. Maximum envelope 65,535 * 596 bytes; the smaller proposed
516-byte profile cannot represent every envelope of this size and print planning
must refuse unrepresentable records. Maximum KDF 256 MiB, 10 iterations, 16 lanes,
minimum memory 8 KiB per lane, maximum UTF-8 password 4096 bytes. The 256 MiB cap
is an initial conservative implementation decision, not the preliminary 1 GiB
upper limit in the design. Producer only uses the 64 MiB default. Whole-session
budgets, physical profile and long-operation tuning remain later gates.

`KpcRecoveryProjection.WriteSingle` proves the independent-record route to a
new KDBX with new database-wide defaults and the original entry/group identities.
It constructs an explicit root-to-entry graph, obtains reference diagnostics
from the KDBX library, and reuses the existing strict encrypted staging,
semantic readback, compatibility checks and non-overwriting commit. It does not
merge databases or resolve conflicting group versions; the multi-record recovery
workspace owns these later decisions. No plaintext staging file is used.

## Tests and acceptance

`tests/common/KpcCoreTests.cs` runs in the existing headless Regression and
Workbench hosts, including the managed and Native AOT release/CI gates. It uses
synthetic data only. Frozen independent vectors are generated by
`tests/vectors/kpc1.py` using Python's independent CBOR encoder, Brotli,
argon2-cffi and cryptography. Python is not a normal build dependency; the
public small KDF vector is only a test fixture, never the production profile.

The regression includes exact CBOR and packet bytes, external encrypted and
plain vectors, all single-byte mutations and truncation points for fixture
packets/envelopes, rehashed tampering (including AAD/ciphertext/tag), unsupported
versions, oversized declarations, canonical CBOR violations, 1,000 randomized
DATA ranges, service-header validation, 3,000 deterministic hostile decoder
invocations, field selection, history, optional binary ownership, clone binding,
revision uniqueness, reused derivation, cancellation, disposal and actual new
KDBX readback. The independent KeePassXC CLI inbound fixture additionally takes
the new archive route and checks the recovered record. Physical printing, RS
and scanner integration are not certified by these tests.

12.5.1 separates the representable successful recovery fixture from four
negative recovery cases: dated custom data on an entry, group and history
entry, and a subsecond entry timestamp. Each negative case traverses the
archive codec and asserts exact timestamp preservation, the expected strict
writer compatibility code, absence of output and absence of staging artifacts.
The success case also verifies valid custom-data values and a supported custom
icon timestamp after reopening the KDBX. Test diagnostics retain the writer's
structural error code and issue labels rather than only the exception type.

Do not publish a release unless the full Windows build (including both test
hosts' required regression path, existing product tests and CLI checks) passes.
No claim of a cryptographic audit or physical QR compatibility is made here.
