# Hardware interface registry (12.2.21)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

This change establishes the extension boundary, not new hardware decoders.
CPU and D3D11VA remain the only runnable paths. The installed pinned FFmpeg
runtime and its ABI, transport, queue, pixel conversion and scanner paths
are unchanged. The existing D3D11VA ID and live-setup key are retained.

## Inventory and support levels

In Settings → FFmpeg → Interfaces, inspect the installed runtime on demand.
The report distinguishes registered AVHWDeviceTypes, AVCodecHWConfig pixel
formats/method flags, named codec registration, Card Print implementation
status and D3D11 device initialization/driver advertisement. None of those
is a verified live decode or performance measurement. Use the existing live
setup for that. No planned interface is offered for selection or calibration.
No attempt is made to open unimplemented hardware devices or install drivers.

| Path | Card Print implementation |
| --- | --- |
| CPU | Existing software path |
| D3D11VA | Existing per-DXGI-adapter context, staging and FFmpeg readback |
| D3D12VA, DXVA2, QSV, CUDA/NVDEC, CUVID, Vulkan Video, AMF | Not implemented; runtime advertisement only |
| VAAPI | Not implemented; future Linux platform work |

A registration needs an explicit device identity and selector mapping, a
hardware context factory, verified pixel-format negotiation, readback modes,
and tests. A DXGI ordinal is not a CUDA/QSV/Vulkan device index. Do not infer
support from the existence of a device type, a vendor name, or a decoder
registration. CUDA and CUVID can share a device type without sharing a decoder.
The registry deliberately does not create candidates for these future paths.

## Verification

- Run the full Windows build and scanner self-tests. The existing live setup
  regression now exercises registry identity and readback validation without
  requiring a GPU or the optional FFmpeg installation.
- Open Interfaces with FFmpeg installed; compare advertised types and codec
  registrations with the pinned runtime. Verify an absent interface is not
  reported as verified, and planned interfaces never appear in live setup.
- Verify CPU-only, one-GPU and multi-GPU Windows systems where available.
  Existing D3D11VA configurations should retain their saved primary/reserve
  selections across restart, including staging and FFmpeg transfer modes.
- Repeat H.264, HEVC Main and Main10 live tests over SRT, RTSP and WebRTC where
  supported. Verify full-resolution QR pixels, recovery, readback and preview
  performance against 12.2.20. No physical validation is claimed by this change.
