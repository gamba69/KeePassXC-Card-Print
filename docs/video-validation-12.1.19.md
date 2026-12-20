# Video subsystem validation before 12.2.0

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

## Scope and status

This is a release gate, not a record of successful Windows tests. The 12.1.19 changes address calibration state transitions, source identity, prompt admission and one color-queue cleanup path. Review was limited to available source and the incremental patches. Windows Native AOT, native codec execution, real cameras, and prolonged operation still require validation. Do not remove an existing decoder or FFmpeg CLI until the equivalent coverage is demonstrated.

## Static review and regression checks

- Source identity: distinguish nominal PTS cadence from measured input rate; reject uncertain cadence; tolerate 29.97/30 and 59.94/60; require three consistent changed windows before replacing a known identity. Keep different resolutions and pixel formats separate.
- Saved calibration: first identify the stream, then apply on a parameter-set-complete random-access picture. Ordinary transport recovery preserves the requested plan. Three consecutive deficient/pressured comparable windows enter reserve; hard decoder failure enters reserve immediately. Three healthy windows and at least 30 seconds in reserve permit one return. Failure after that return remains in reserve for the session. No automatic deletion of persisted calibration.
- All three native transport owners consume ready frames independently, with queue epoch checks. WebRTC additionally verifies DTLS/peer state before ready-frame publication. Existing security and compressed-frame recovery policies are unchanged.
- Review deferred frame lifetime, bounded original retention, runtime lease protection, preview/QR separation, and pool wiping on last release. The color worker now disposes a displaced ready frame before invoking its wake callback. No hardware decoder or CLI backend removed.
- `AvCodecThreadTuning.Verify()` includes deterministic saved-plan discovery under low input rate, reopen, transient pressure/cadence, sustained overload, one controlled retry, immediate decoder failure, and bounded retry. These tests are wired through the existing self-test path; execute them on the Windows build.

## Required Windows test matrix (not yet executed)

| Transport | H.264 | HEVC 8-bit | HEVC Main10 |
|---|---|---|---|
| Native SRT, encrypted and permitted plaintext | Pending | Pending | Pending |
| SharpRTSP TCP and UDP (where allowed) | Pending | Pending | Pending |
| RTSPS TCP with valid and invalid certificate | Pending | Pending | Pending |
| WebRTC WHEP / Guardian Eye | Pending | If negotiated | If negotiated |
| FFmpeg CLI fallback | Pending | Pending | Pending |

Also test HTTP JPEG/MJPEG and USB capture; calibration must not be offered for unsupported backends. Run available hardware decoders and existing fallback policies on compatible machines. Use non-secret demo cards for plaintext tests.

## Acceptance checks

1. Build/publish Windows x64 Native AOT with existing warning policy. Run all scanner self-tests. Retain build output and diagnostic logs.
2. For each supported matrix cell, verify correct source format, color/range, original QR geometry, preview zoom/pan/rotation, full-resolution freeze, and manual region scanning. Compare 12.1.18 and 12.1.19 on identical camera/scene/settings.
3. Run 4K30 for at least 30 minutes on the reference CPU-only computer; repeat on a hardware-capable computer. Aim for at least 95% of nominal preview FPS where the baseline can sustain it, no increasing queue age, no decoder resets on stable transport, and no sustained memory growth. Record CPU, P95 frame interval, decoder latency and actual QR success; these are acceptance targets, not measured results. Measure glass-to-glass latency separately.
4. Save a calibration, restart the application, repeat camera starts and ordinary reconnects. A transient overload or FPS fluctuation must not discard it. Verify pending, optimized, reserve indicators and diagnostic reasons. After an actual decoder failure, ensure baseline recovery and bounded retry; repeat after program restart. Verify "don't ask again", "not now", cancellation, resetting and changing actual source format/cadence. Check that saved plans remain intact in local storage and are never synced to the cloud.
5. Exercise rapid start/stop, disconnect/reconnect, changes of resolution, switching camera, freeze during recovery, cancellation during each trial, application close with pending frames, and repeated calibration switches. Watch private bytes, retained originals, handles, and queue depth. Ensure cache bounds, no stale QR results, and no sensitive payloads/URLs in exported diagnostics.
6. Verify valid encrypted transport is green only when confirmed; known plaintext is yellow; unverified protection is grey. Ensure failed TLS/DTLS/SRT encryption cannot be bypassed by decoder fallback.

If a backend or codec cannot be tested, mark it explicitly unsupported or pending; do not claim functional parity or remove it on the basis of this checklist.
