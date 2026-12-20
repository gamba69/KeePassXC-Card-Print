# 12.2.37 video acceptance checklist

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

The following is a test plan, not a record of completed hardware tests. Use the published Windows x64 Native AOT build with its matching native bridge. Do not treat registration or a successful device creation as proof of actual decoding.

## Build and fixtures

- Build and run the existing scanner self-tests and release CI; inspect warnings and Native AOT output.
- Run the candidate runtime worker with `--verify-ffmpeg-runtime <runtime-directory> <report-file> core`. Require exit 0 and CPU H.264, HEVC Main, Main10 and MJPEG BGRA fixture results. Compare report with the existing installed runtime. Never point the worker at untrusted, unverified DLLs.
- Test each eligible hardware candidate and readback on actual Intel, AMD and NVIDIA hardware. Check actual delivered pixels and compare with software, including grayscale and color range, dimensions, Main10 and MJPEG. Missing hardware is not a failure of mandatory installation checks.
- For the Intel HD 4600 / GTX 860M test machine, collect the D3D12 device, profile, format, tier, decoder and heap HRESULT report and the actual decode/readback outcome separately.

## Component management

- Clean installation, offline and canceled installation, legacy GPL installation, verified LGPL installation, corrupted payload, wrong digest, wrong ABI, missing software decoder, hung/crashing mandatory worker, optional GPU warning and decline, manual daily install, monthly notification without installation, repair, and rollback.
- Interrupt directory switching and restart. Verify a working component survives and the candidate cannot be used before validation. Exercise installation attempts during an active decode.
- Confirm an existing compatible runtime is never automatically updated; monthly/daily selection is explicit and no update invalidates the saved live assignment solely because the FFmpeg version changed.

## Live pipeline

- For H.264, HEVC Main, Main10 and MJPEG, verify initial software settings, bounded bootstrap escalation, restoration of saved selections, assigned CPU fallback and reset to baseline. Verify no automatic tuning replaces an assigned CPU plan.
- For each available hardware interface exercise all supported codecs/readbacks; ensure no software fallback is counted as hardware success. Check queue freshness, FPS cap, cancellation, repeated scans, exact result ownership and resource release.
- Check HTTP/HTTPS JPEG/MJPEG, RTSP/RTSPS TCP and RTSP UDP, SRT with/without encryption, WebRTC WHEP and Guardian Eye on real streams. Test authentication, TLS validation, disconnect/reconnect, timeout and shutdown; do not weaken transport security to pass a test.
- Compare optimizer reports, QR/s Fast, FPS, CPU, queue and percentile measurements under identical conditions. Inspect UI with RU/UK/EN and narrow windows.

## Stability gates

- 100 camera start/stop cycles; 100 decoder switches; 10 optimization cycles; 8–24 hours continuous playback. Record memory, GPU memory, handles, native allocations, threads, queue depth and latency. Check for sustained growth, deadlocks, stale frames and crashes.
- Do not mark 12.2 acceptance complete until Windows build, automated tests, required real-camera tests and hardware/soak results are recorded. Hardware not available for testing must be explicitly marked untested.
