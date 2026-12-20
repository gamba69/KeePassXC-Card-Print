# D3D12VA, DXVA2 and CUDA driver diagnostics (12.2.25)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

## Live decoder paths

- D3D12VA: native `h264` / `hevc` decoders, `d3d12va` device type and `d3d12` hardware pixel format. The pinned FFmpeg uses the DXGI ordinal and requires a D3D12 feature-level 12_0 device. Device creation alone does not prove video decode support.
- DXVA2: native `h264` / `hevc`, `dxva2` device type and `dxva2_vld` hardware pixel format. Resolve the selected DXGI adapter to the D3D9Ex adapter ordinal using the adapter LUID; never assume those ordinals are identical. QSV/DXVA2 still requires an Intel adapter.
- Both paths use FFmpeg hardware-frame transfer with serialized native decode/transfer calls and fresh CPU-backed readback frames. D3D11VA staging and its existing IDs, saved selections and recovery path are unchanged. No CPU fallback is accepted as a successful hardware path. As before, other hardware paths reopen after a stream discontinuity.

## CUDA driver incompatibility

An independent test of the pinned FFmpeg executable on the reference GTX 860M returned `Cannot load cuMemAllocAsync`, followed by `Could not dynamically load CUDA` and `-1 (Operation not permitted)`. This is a missing driver API export, not proof of a Windows permission problem. The stream-ordered allocation APIs were introduced in CUDA 11.2.

FFmpeg Interfaces reports System32 driver DLL loading, the CUDA Driver API version and async allocation exports. `nvcuvid.dll` inspection is informational and is not a decode test. Missing required async exports in `nvcuda.dll` reject both CUDA/NVDEC and CUVID before FFmpeg device creation; neither elevation nor a primary CUDA context can add missing functions. If the exports are present, the actual FFmpeg loader must still succeed. A device creation failure specifically reporting `cuCtxCreate ... failed` allows one attempt using `primary_ctx=1` on the same mapped GPU; there is no retry for missing symbols or CUDA initialization failure. The successful mode is reported in the interface inventory. Native error-only logs remain bounded and local to device creation. No runtime replacement, driver installation, cache of compatibility results, or change to the FFmpeg pin is made.

## Windows acceptance (not yet executed)

1. Publish Windows x64 Native AOT and run scanner self-tests. Inspect FFmpeg Interfaces without starting a camera; verify D3D12VA and DXVA2 per-adapter device results and CUDA export/version results.
2. On the reference system repeat the standalone command from the installed FFmpeg directory: `ffmpeg.exe -hide_banner -loglevel debug -init_hw_device cuda=probe:0 -f lavfi -i nullsrc=s=16x16 -frames:v 1 -f null -`. Compare the missing export with the application report; confirm both CUDA paths fail explicitly and D3D11VA/CPU remain selectable.
3. On a modern NVIDIA system verify normal CUDA device creation and live NVDEC/CUVID, and exercise the primary-context retry only when the ordinary context creation actually fails. On a D3D12-capable system verify H.264, HEVC Main/Main10 where supported. On older Intel and NVIDIA adapters verify DXVA2 H.264 and available HEVC profiles, plus QSV/DXVA2 and QSV/D3D11 as independent paths.
4. Use the same real source for all supported live configurations. Check original-resolution QR, preview, color, frame cadence, CPU, queue, readback, fallback, stop/restart, recovery and a prolonged 4K run. Verify a saved primary/reserve from 12.2.24 is preserved and only measured passing configurations can be assigned.
