# KeePassXC Card Print — Workbench

Run `build.bat`, then `run.bat` in `tests/workbench/`. The standalone Native AOT
GUI is `obj/publish/KeePassXCCardPrint.Workbench.exe`. It uses the real product
project as a one-way dependency and shares the probes in `tests/common/` with
Regression. The product has no reference to Workbench, no test startup mode and
no test-specific compilation configuration. The normal executable is not started.

The test scripts build an isolated reference assembly with test-only friend access;
normal product artifacts never receive these attributes. No production source is
copied or rewritten. All test build outputs and reports are under ignored `obj/`
paths. Workbench reuses the same pinned native video/SRT cache as the product.
The build opens the Workbench output folder; normal `publish/` and `dist/` are
not changed. Product cleanup does not erase Workbench result sessions. Move any
historical root-level `techbuild/` results outside the checkout before privacy
validation; no old data is migrated or deleted.

Regression is separate: `../regression/run.bat` runs unattended tests. Workbench
is never built or launched by the normal release pipeline or CI. It keeps all 12
technology probes, manual camera/print/photo trials and external KeePassXC checks.

Run all automated tests or individual tests. The report is written after each
completed test; cancellation is cooperative between operations, not an abort
of a KDF operation. Working-set numbers are process measurements, not exact
per-test allocation. Argon2 measurements are single samples and larger cases
may be skipped according to the memory budget.

For PDF print use actual size (100%) with no scale-to-fit. Each page is one
54 x 85.6 mm card, including a 50 mm QR with quiet zone. The PDF is synthetic
and is not KPC-1. Photograph one printed card and use the photo test; the
scanner checks the exact expected bytes without storing the photo or payload.
Record printer, resolution, lighting, scan attempts and manual outcome in notes.
The normal application's existing scanner can also be used for additional live-camera trials.

The generated KDBX files use a publicly known synthetic fixture password shown
in the window. Never add real credentials to them. Compare source/restored in
KeePassXC. The automated test does not certify external interoperability,
real WebAuthn authentication, all KDBX properties, or full protocol limits.
The Reed–Solomon reference probe is not the production library or a proof of
physical descriptor placement. No final protocol is frozen by this patch.

## Extended Stage 0 (12.0.4)

Run all 12 technology probes from the GUI. The KDBX fixture now includes timestamps, expiry,
Auto-Type associations, custom icon metadata and history with an attachment.
Both databases use password `123`. The KDBX test compares actual reopened
files with the original fixture, not just with each other. A failure is useful
and must not be ignored. External KeePassXC interoperability remains manual.

The new compression test uses provisional CBOR for synthetic typical records,
reports q4/q6/q9 and estimated card-side counts with the proposed envelope
sizes. Repeated KDF tests take three samples per memory profile; memory after
forced GC is diagnostic only, not proof of secure cleanup. RS checks compare
field products and candidate parity arithmetic against the reference and
enumerate losses in a small standard physical placement; this does not select
an external production library. The fragmentation and AAD checks are probes,
not a finalized parser or protocol implementation.

Create a NEW PDF; old PDFs use different synthetic payloads. The new PDF and
camera window use the same 13 M/Q/H fixture payloads. Print at 100% actual size.
For screen tests choose `Экран` and point the camera at the displayed QR. For
paper choose `Бумага` and the matching page of the new PDF. Select camera,
resolution, target and medium. Reposition the camera/card before each attempt;
perform 10 attempts per selected profile/condition, including failures. Each
attempt opens the stream, analyzes frames for up to five seconds from the first
received frame (15-second capture deadline, cooperative), and finishes on exact
byte match. No frame, cancellation and incomplete windows are recorded separately
and excluded from the recognition success rate. Connection startup is not part
of the first-recognition timing. The reported module size is an estimate from
scanner diagnostics. Screen DPI and camera geometry are not paper geometry.
Record lighting, distance, printer/DPI, angle, monitor scaling and any change
of test conditions in manual notes. Do not compare aggregate rates across
changed conditions without keeping these notes.

Local camera discovery uses the existing Media Foundation backend. For network
cameras explicitly select the existing device-local `scanner-network.dpapi`
file using the import button (same Windows account). Nothing is saved back to
that file. Existing network transport validation still applies. The test build uses the same verified native video and SRT cache recipes as
the ordinary build, including the native runtime DLLs. Optional FFmpeg remains
a separate runtime component; its availability is not guaranteed by Workbench. Do not
use actual credentials on screen or paper. No camera frames, raw QR, network
addresses or camera credentials are written to the test report.
