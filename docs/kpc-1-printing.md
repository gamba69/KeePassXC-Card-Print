# KPC-1 archive printing

Select records, switch the print representation to Archive or All, and explicitly prepare the job. The selection is made from the detached KDBX source, not formatted print text. Full record, printed fields (with ambiguous source mapping refused), or selected original names are supported. History, attachments and custom icons are opt-in. Encryption is optional, with a separate recovery password; anonymization requires encryption and never hides ordinary cards in All mode. The job is RAM-only. New preparation creates new revisions. Preview navigation, PDF and printing reuse its matrices and Card IDs. Closing the vault or changing selected records/representation discards it. Archive identities and output status are tracked separately in the KDBX. See [recovery](scanner.md#recover-an-archive) for the DATA workflow.

## Unified card template

Both card types use the same physical dimensions, margins, header, footer,
frame, background, fonts, palette and sheet settings. Archive-specific controls
select the binary contents, preferred QR size, optional visible captions and
one-record pairing. The QR profile reserves the actual shared header, footer
and caption area before fragmentation. Mandatory DATA and side identifiers
remain visible independently of optional header/footer controls. The QR quiet
zone and mandatory caption strip remain white with black ink.

Use the synthetic archive sample in the template editor to check the design.
Switch to actual preview and prepare the selected entries before output.
Verify each DATA face and the fragment number within its entry. A decorative
back can retain the DATA badge without adding a fragment. A blank back stays
blank. Inspect the revised sheet layout after changing duplex or pairing.
The database root is omitted from displayed group paths only.

Anonymization suppresses original titles, groups, icons and optional captions.
Protected or excluded optional field values are not printed. Old template
archive-only geometry and style keys are ignored in favor of common settings.
The KPC-1 wire format and calibration remain unchanged.

## Profiles

At 50 mm including the four-module quiet zone, ECC Q:

| Profile | Maximum version | Minimum module (mm) | Packet bytes | DATA fragment bytes |
|---|---:|---:|---:|---:|
| Very low | 15 | 0.588235 | 292 | 184 |
| Low | 18 | 0.515464 | 394 | 286 |
| Medium (archive default) | 20 | 0.476190 | 482 | 374 |
| High | 24 | 0.413223 | 624 | 516 |
| Very high | 25 | 0.400000 | 704 | 596 |

Smaller symbols reduce the maximum QR version and capacity; the module floor cannot be bypassed. All limits are provisional pending physical tests. Application QR profiles are a separate global minimum module size; an existing mapping's stricter rule wins. Existing profiles default to legacy template behavior (no new minimum), so old templates retain their prior geometry. The same five levels are available explicitly. Application codes are never fragmented. A layout which cannot fit an unsplit code fails. ECC remains the field's setting.

Each DATA packet is 108 bytes of overhead plus one nonempty contiguous envelope fragment. The balanced fragment algorithm in the technical design minimizes fragment count and then maximum fragment length. One QR per physical face. Different records can share opposite faces only if the one-record-per-card option is off. Single-sided jobs never contain a reverse. Duplex archive jobs must use both faces of the same sheet, not sequential simplex printing. Archival cards use black/white vector runs, not a textual representation of packet bytes. Both card types always use the same template dimensions and physical sheet grid. Archive cards are not marked as ordinary printed record parts; the [tracking session](kpc-output-tracking.md) records archive revisions and physical sides. Inspect the paper to confirm output. Use a separate recovery test to verify completeness.

## Calibration

Open Settings → QR. Print or export text-only (5), binary-only (5), or extended (30, both modes and M/Q/H). All symbols are 50 mm including the quiet zone on 54 × 85.6 mm cards. Use actual-size printing, not Fit to page. Calibration uses full byte capacity of the indicated QR version/ECC, rather than the slightly reduced archive packet cap. The calibration payload namespace `KPCQRT:` (ASCII text) and `KPCQRT\0` (binary) is separate from `KPCARCH\0`. It consists of a seven-byte prefix, ASCII density digit and ECC letter, followed by deterministic xorshift32 test bytes (lowercase ASCII for text); the exact payload is compared on scan. This is a synthetic test, not cryptographic authentication. The scanner recognizes valid test symbols even when application-only filtering is active; malformed reserved payloads are invalid. Test results expose declared version, ECC, physical size, byte count and scanner measurements in expandable panels, with no copy/save/OTP/URL/Passkey actions. The declared physical size refers to this test print, not a camera measurement. The scan list is in-memory; per-camera aggregated success-rate/P95 persistence and recommendations are not yet implemented. Count failed scans manually during physical qualification; the scanner cannot infer which unread code is in view.

## Test acceptance

The KPC-1 archive printing regression probe runs in the existing Managed/Native AOT regression hosts and Workbench. It checks profile/byte boundaries, 10,000 seeded fragment plans, application sizing and legacy behavior, A/B pairing, encrypted KDBX record → actual QR pixels → binary scanner → archive record, physical sheet mirroring and ordinary ledger isolation, all 30 synthetic calibration combinations including corruption, PDFium rendering of five binary profile pages, cancellation/disposal, and printed-field source ambiguity. No tests use a real vault, external printer, or camera. Real 300/600/1200 DPI printer and camera trials remain required before choosing a denser default. Do not treat successful software decoding as a physical guarantee.
