# Repeat video source review — 12.2.42

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

Base: 12.2.41 corrective patch applied to source at GitHub commit `4cca85ded905b4f0b2a3571c2cb14b90a636cfd6` (12.2.40). No remote changes. Review of the cited source and patch is not a successful Native AOT build or physical hardware acceptance.

## Findings and fixes

- RTP and MPEG-TS PTS were normalized to the first timestamp using signed modular arithmetic. This reverses the clock after half a wrap, even in an uninterrupted 8–24 h test. Incremental unwrap now supports both wrap widths and short backwards PTS (B-frames); missing decoded PTS is not replaced by the current packet PTS in RTSP/WebRTC timing telemetry.
- P010 readback (hardware HEVC Main10) fell back to the expensive full BGRA path because the luma reader supported only low-aligned 10-bit samples. Explicit six-bit shift now supports P010 in original-Y analysis and deferred preview; unknown range still uses color conversion. Regression fixtures cover limited range, full range, negative stride and direct quality sampling.
- HTTP MJPEG with Content-Length unnecessarily allocated a growing stream and a second byte array. Read directly into a bounded owned packet and wipe on failure. Marker-framed MJPEG now bulk-copies entropy runs; marker grammar, stuffed bytes, restart markers and embedded APP thumbnails remain respected.
- SRT MPEG-TS compressed NAL assembly wrote every byte separately. Bulk-copy nonzero runs while retaining split start codes and deferred zeros across PES boundaries. Existing demux regression scenarios remain applicable.
- JPEG jobs queued before a measurement window could acquire a new window token when they began executing. Native decoder receives the immutable input token, including null. Readback remains attributed to the output packet. Frame evidence is allocated only in measured windows.
- A zero-exit validation child without mandatory CPU evidence could activate a build; require a successful row for every mandatory fixture. Tighten the executable version token boundary. Hardware warnings remain non-blocking.

## Reviewed paths and remaining issues

The repeat pass inspected CPU/GPU decode, D3D11 staging, pooled readback, device binding and runtime validation, JPEG workers, timestamp handling, RTSP/SRT/WebRTC delivery, HTTP image framing, source identity, trial attribution, original-pixel leases, and update catalogue/validation. It does not claim that all source files were independently read line by line. The full checkout and Windows toolchain are unavailable in the review environment. No driver calls or actual performance benchmark results are claimed.

- In-process driver calls can still hang; bounded native ownership requires joining, not forcibly abandoning a native thread. A hard live watchdog would require process isolation, outside this corrective patch.
- Hardware support must be measured on each physical GPU; unsupported readback geometry may reject a pooled candidate, which is intentional. Unknown pixel range must not be guessed.
- SRT supports MPEG-TS H.264/HEVC, not arbitrary MJPEG-in-TS. WebRTC negotiation currently supports H.264/HEVC, and HTTP snapshots remain Skia-only. This is not a new transport implementation.
- A prolonged RTP source clock reset without reconnect/discontinuity is not equivalent to ordinary wrap; real sender reset/reorder behaviour must be tested. No new frame scheduling policy is introduced.
- Benchmark P95 queue/readback still measures receiver-side timings, not camera-to-display latency. Verify actual throughput, CPU/GPU memory and scan rate on Windows, including P010 and slow/fast JPEG producers. Do not infer numeric speedups from removing copies and per-byte calls.
- Complete Native AOT build, regression tests, UI/theme/localization inspection, real TLS/SRT/DTLS interoperability, all applicable hardware modes, update interruption and 100-cycle / 8–24 h soak tests remain acceptance gates from `video-12.2-acceptance.md` and `video-12.2-source-audit.md`.
