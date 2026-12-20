# D3D11VA readback validation (12.2.3)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

Default live path: three CPU-readable staging textures, asynchronous copy,
nonblocking Map, and one row-wise CPU copy directly into the reusable AVFrame
pool. Synchronous decoder verification still uses FFmpeg transfer. NV12/P010
coded height and row pitch are respected; the original resolution is retained.
The existing full-resolution color fallback remains for P010 scanner luma.

The device mutex is held only for immediate-context calls. Drivers can still
serialize work internally or block inside a driver call, so nonblocking Map
is not a guarantee of real-time decoding. The three staging textures increase
GPU memory usage. Unsupported staging formats or APIs use FFmpeg; device
errors/timeouts are not silently classified as successful hardware decoding.

## Validation

- Repeat identical live 4K HEVC/30 FPS tests for each adapter, at least 30 s.
- Check H.264, HEVC Main and Main10 where supported, fixed and auto output FPS,
  and SRT/RTSP/WebRTC. Check stop, restart, stream discontinuity, and QR quality.
- Compare decoded AU count and displayed FPS, not only the time of a decoder
  call. `staging latency per frame` includes time until the worker observes a
  completed map; `staging map total` includes device mutex acquisition;
  `staging copy total` includes CPU allocation/reference/metadata operations.
  `readback per frame` measures CPU copy in staging mode, but includes GPU
  synchronization in FFmpeg mode. These counters are not GPU engine timings.
- `staging busy` counts unsuccessful nonblocking polls, not dropped frames.
  `staging stale` includes old surfaces discarded at recovery or on expiry.

## Optional diagnostic overrides (PowerShell)

Close all running application instances before launching a new one. Replace
`./KeePassXCCardPrint.exe` with the installed executable path if necessary.

```powershell
# Compare the previous FFmpeg live readback implementation:
$env:KPC_D3D11_READBACK = 'ffmpeg'
& ./KeePassXCCardPrint.exe
# After exiting, measure decode only:
$env:KPC_D3D11_READBACK = 'off'
& ./KeePassXCCardPrint.exe
```

In `off` mode no image is expected; select a D3D11VA decoder manually, start
live capture, collect the report after about five seconds of input and stop
before the normal no-picture timeout. This is a diagnostic, not a usable
camera mode. The compressed stream is still decoded normally. Software
backends and synchronous decoder probes are unaffected.

For readback throttling with the normal staging path, remove the mode variable
and set `KPC_D3D11_READBACK_FPS` to 5, 10 or 15 before launching the application.
All compressed reference pictures continue through the decoder; only readback
requests are limited. Remove both variables before returning to normal use:

```powershell
Remove-Item Env:KPC_D3D11_READBACK -ErrorAction SilentlyContinue
Remove-Item Env:KPC_D3D11_READBACK_FPS -ErrorAction SilentlyContinue
```
