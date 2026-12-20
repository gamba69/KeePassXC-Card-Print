# Intel QSV live decoding (12.2.23)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

QSV is an additional configuration of the existing live scanner, not a
transport or a replacement for D3D11VA. It uses the pinned FFmpeg runtime's
`h264_qsv` and `hevc_qsv` decoders. Only Intel DXGI adapters are enumerated.
The DXGI ordinal selects the child D3D11VA device; FFmpeg derives the QSV
hardware session from that device. Do not treat the ordinal as a oneVPL
implementation index. No default-device or CPU fallback inside the QSV
candidate is accepted. `AV_PIX_FMT_QSV` surfaces and a hardware frames
context are required. Main10 is subject to driver and implementation support.

Live decoding uses async_depth=1 and the existing bounded GPU worker and
original-resolution color/QR pipeline. QSV only offers FFmpeg transfer, not
D3D11 staging; transfer uses freshly allocated CPU frames initially. Native
send/receive and transfer calls for a QSV context are serialized. A verified
random-access epoch reopens the QSV decoder; D3D11 retains its existing flush
path. Transport security, compressed queue, output cap, selection and fallback
policy are unchanged. Old saved CPU and D3D11 settings remain usable; explicitly
run the remaining live tests to measure the new QSV configuration.

## Required validation on Windows

1. Build and publish with the existing AOT/trim policy. Run the packaged
   scanner self-tests and Regression. Check the interface inventory: Intel
   has a QSV device-creation result, NVIDIA/AMD do not get Intel candidates.
2. Test H.264, HEVC Main and Main10 on Intel devices that actually support
   them. A registered codec or successful device creation is not a decode test.
   An older Intel GPU or missing oneVPL/Media SDK driver may fail; retain the
   CPU/D3D11 alternatives and report the QSV trial failure. Never mark it passed.
3. With the same live camera/source, compare QSV with CPU and D3D11VA in the
   live setup. Verify correct original dimensions, QR recognition, preview FPS,
   colors, CPU, queue age, and measured delivery rate. Test output caps, freeze,
   source changes, cancellation, rapid stop/start and transport reconnects.
4. Exercise QSV as primary and reserve; verify selection persistence, failure
   at a random-access boundary, and distinct-device reserve preference.
   Test D3D11 diagnostic overrides; they must not affect QSV.
5. Run a prolonged 4K stream on capable hardware. Monitor native memory,
   retained frames and handles, and check that no secrets enter reports.

This patch adds an implementation and deterministic regression assertions;
real Intel hardware performance and compatibility require the above tests.
