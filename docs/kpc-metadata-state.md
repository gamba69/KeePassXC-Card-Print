# KPC-META/1 compact state — 12.7.0 development candidate

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

Baseline `25b685f716011386e51a282cde63d7c2c425a092`. Dependency: KeePassXC.Kdbx 0.5.1, `f9cb52071baa5e7ab0bdb50bd9872ff9ef0ba2fc`.

This candidate implements the compact state codec, pure state mutations and verified encrypted candidate preparation. It is **not the complete 12.7 release** and is not connected to the active print ledger. Do not activate the store on a real database until the complete 12.7 writer, pending/retry, ownership, identity, migration/clear, localization and regression gate have been implemented and qualified. The old experimental store remains only to validate and explicitly convert its format. No source replacement is performed by this patch.

## Storage format

Key: `KeePassXCCardPrint/v1/state` in encrypted `Meta/CustomData`.

Value: canonical padded Base64 of `[uint32be raw CBOR byte length][single Brotli stream]`. Writer profile quality 6, window 22; reader requires exact output size, consumption of all bytes and canonical CBOR. The state codec's compression profile is independent of the already released archive QR wire format. CBOR uses definite arrays and minimal integer encodings. UUID bytes use network order. `null` means unavailable or not applicable, never a zero count or invented date. Unknown schema versions fail closed. No raw secrets, QR, ciphertext, keys or unhashed secret-derived verification data are stored.

Top-level array (10):

```
[1, databaseId, rootUuid, lastCommitId, migrated,
 fieldNameTable, profileTable, recordTable, revisionTable, cardTable]
```

- IDs: bstr(16). Records, revisions and cards are sorted by Guid's field ordering; field names are sorted ordinally; shared profiles are indexed in order of first appearance in the sorted revision list. All indexes are zero-based and refer only to the current snapshot. Unused table entries, duplicate IDs, noncanonical order and redundant encodings are rejected by canonical re-encoding.
- Record: `[entryUuid, recordId? , ordinary?]` with at least one optional element. When only ordinary state exists, the second item is an array and the unused archive ID is absent. Allocate the Record ID before the first tracked archive output, not for every entry on open.
- Ordinary: `[flags, totalParts, parts, lastUtcSeconds?, count?, verification?]`. `flags` bit 0 is tracked; bits 1–3 encode evidence: 0 unknown, 1 PDF, 2 submitted, 3 confirmed, 4 rejected, 5 partial. Parts are 1-based: `null` means all, empty bstr none, otherwise the smaller of a sorted integer array or a bitmap (LSB-first; unused high bits zero; array wins ties). Timestamp is Unix UTC seconds. Unknown historical count remains null. Verification, if present, is a full 32-byte safe keyed value; the caller must establish its provenance. This candidate does not implement the HMAC key lifecycle or a reprint verifier.
- Profile: `[density, fragmentCapacity, qrSideMmBits, kdf?]`. IEEE-754 bits as an unsigned integer preserve the exact dimension. `kdf` is null for open envelopes or `[memoryKib, iterations, parallelism, salt:bstr(16)]`. Identical profiles are stored once. No parameters from an archive password or key are retained apart from public salt, nonce and costs.
- Revision: `[revisionId, recordIndex, flags, fieldNameIndexes, rawLength, compressedLength, profileIndex, nonce?, utcSeconds?, verification?]`. Flags: bit 0 anonymized, bits 1–2 selection mode, bits 3–5 selection flags. Nonce is bstr(12) for encrypted envelopes, otherwise null. Archive CBOR schema 1, compression profile 1, quality 6/window 22 and protocol 1.0 are implicit in this schema; changes require versioned support. All fragments of each active revision must be accounted for, even when output evidence is unknown or rejected.
- Card: `[cardId, faceA?, faceB?]` (2 or 3 items). A missing A is null; B may be omitted. At least one side exists. Face `[revisionIndex, fragmentIndex, evidence]`; fragment count, offset, length and QR version are derived using the unchanged KPC-1 fragmentation and QR algorithms. Removing a revision drops only its sides, never renumbers the other side or assigns a new physical card ID.

Limits: encoded UTF-8 value 1 MiB, raw CBOR and expanded variable-data budget 16 MiB, 50,000 records/revisions/field names, 100,000 physical cards, 4,096 fields per revision, 4,096 UTF-8 bytes per field name, 2,000,000 decoder items. These are provisional admission ceilings, not targets. A failed limit check does not truncate data. Reassess limits against encrypted workloads with safe verification values. Do not increase the library's 1 MiB limit merely to pass a synthetic benchmark.

## Conditional updates

`KpcMetadataStateCandidate.Prepare` takes the exact previous encoded value (or null for absent), a root UUID and target snapshot (or null for removal). It verifies the current source and rejects unknown/experimental namespace items. It calls the 0.5.1 conditional API, never writes the original, and returns its transient encrypted-file SHA-256. `PrepareExperimentalMigration` requires the previously validated exact old object set, removes it and adds the compact state in one candidate. Experimental card evidence and missing historical counts are explicitly unknown. Root-keyed legacy JSON import requires externally confirmed ownership and known entry membership; only latest states are converted, not the job log.

`LastCommitId` supports immediate replay of the same mutation. It is not a history or a distributed compare-and-swap token. A later commit after an earlier one needs external expected-state reconciliation. Do not invoke pure mutations with an old commit ID as if it were new. Live pending ownership and compatible three-way merging remain to be integrated. No source replacement or cross-process coordination is claimed.

## Independent size measurements (2026-12-15)

`tests/vectors/kpc_meta_state_sizes.py` was executed with Python Brotli. This is an independently encoded **synthetic CBOR model**, not an execution of the .NET codec or KDBX library. The fixtures have random IDs, one fragment per archived entry, no encryption context or keyed verification values, one shared profile and ordinary status only where indicated. Real encrypted multi-card archives may be substantially larger.

| Entries | Mode | CBOR bytes | Brotli 6 bytes | Base64 bytes (incl. 4-byte length) | GZip of Base64 bytes |
|---:|---|---:|---:|---:|---:|
| 100 | ordinary | 2,960 | 1,773 | 2,372 | 1,836 |
| 100 | archive | 9,229 | 7,286 | 9,720 | 7,384 |
| 100 | mixed | 10,329 | 7,270 | 9,700 | 7,367 |
| 1,000 | ordinary | 29,061 | 16,135 | 21,520 | 16,321 |
| 1,000 | archive | 93,520 | 71,797 | 95,736 | 72,515 |
| 1,000 | mixed | 104,520 | 70,603 | 94,144 | 71,312 |
| 10,000 | ordinary | 290,061 | 159,610 | 212,820 | 161,187 |
| 10,000 | archive | 939,520 | 695,888 | 927,856 | 702,744 |
| 10,000 | mixed | 1,049,520 | 695,902 | 927,876 | 702,688 |

Quality 9 gave negligible savings relative to 6 in this fixture; quality 11 saved about 1–2% at 10,000 records but took substantially longer. Keep quality 6 provisionally for the frequently rewritten snapshot. GZip of Base64 is not the actual KDBX file-size delta. The new .NET tests measure real encrypted candidate size deltas with KDBX compression on and off; those tests have not been executed here. Tests also compare quality 6/9/11, verify an independent empty-state CBOR vector, round-trip, reject invalid inputs, check replay, revision deletion, legacy conversion, add/replace/remove, and unchanged original bytes.

## Remaining 12.7 release gate

The current source still uses `PrintTrackingLedger` as its active external JSON store. Remaining: connect the current state to opening and history projections; persist identity before tracked archive output; collect actual output outcomes including partial/cancel/uncertain; implement secure bounded DPAPI pending and idempotent compatible reconciliation, safe source replacement and backup verification in a qualified access mode; finish migration and prevent old configuration imports; implement settings size/status/retry/clear and RU/UK/EN; complete fault injection, real KDBX fixture and independent CLI/Managed/AOT gates. Do not claim the 12.7 acceptance matrix has passed. No KPC-1 QR bytes or crypto algorithms were changed.
