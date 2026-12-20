# NVIDIA and QSV device paths (12.2.24)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

- `cuda`: generic `h264`/`hevc` with CUDA hardware acceleration (NVDEC).
- `cuvid`: `h264_cuvid`/`hevc_cuvid`, same CUDA device type but different decoder.
- `qsv`: unchanged saved ID, derived from an Intel D3D11 device.
- `qsv9`: independent Intel QSV session derived from a DXVA2/D3D9Ex device.

DXGI ordinals are not native CUDA or D3D9 indices. The Windows bridge maps
CUDA through `cuD3D11GetDevice` or a unique matching CUDA LUID, and D3D9Ex
through `GetAdapterLUID`. Missing libraries, unsupported interop or ambiguous
mapping fail the specific trial; never choose GPU zero implicitly. Device
creation is not proof of decoding; the existing live measurements are required.
All new paths use FFmpeg transfer, no D3D11 staging, and reopen on discontinuity.
QSV/CUDA use fresh CPU frames and serialize native decode and transfer calls.
Existing CPU and D3D11 paths and persisted working assignments are unchanged.

Device-initialization errors include `av_strerror` and bounded FFmpeg logs from
only the synchronous device creation thread; no camera URI, packet or frame is
provided to that operation. The oneVPL dispatcher may not expose additional
logs; an unknown error is still possible. Live failures retain the stage/code
and full details in tooltips. Native codec errors are not replaced by an HRESULT
from the color worker. No general FFmpeg transport logging is enabled.

## Windows acceptance

1. Rebuild the native bridge and full Native AOT package. Confirm the LinuxHelper
   ILC message is absent without lowering the warning policy. Test mDNS/ICE and
   WHEP/WebRTC; the Windows substitution must not change socket behavior.
2. Inspect the per-adapter inventory on mixed Intel/NVIDIA and CPU-only PCs.
   Validate QSV/D3D11 and QSV/DXVA2 independently, including older Intel hardware.
   If neither derives a device, record the actual FFmpeg/driver limitation.
3. Run remaining live tests and individual retests with H.264, HEVC Main/Main10
   on compatible GPUs. Verify CUDA/NVDEC and CUVID independently, and confirm
   native failures never pass a software frame as hardware output.
4. Verify full-resolution preview, freeze and QR, CPU/queue/drop telemetry,
   reserve on another physical GPU, reconnect, stop/start, cancellation, and
   device-local persistence. Run packaged self-tests and Regression.
5. Run prolonged 4K on supported hardware; check memory/handles and diagnostic
   privacy. Hardware or driver support is not established by static checks.
