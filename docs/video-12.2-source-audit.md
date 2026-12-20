# Video source audit — 12.2.41

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

Base: `4cca85ded905b4f0b2a3571c2cb14b90a636cfd6` (`main`, project version 12.2.40).

This is a source review and corrective patch, **not** a Windows hardware acceptance certificate. The source was inspected from the identified GitHub commit; no changes were written to GitHub. Full checkout/build, runtime execution, driver measurements and long runs are not claimed by this record.

## Corrected defects

| Area | Defect | Correction |
|---|---|---|
| Transport admission | H.264/HEVC counted color dequeue or synchronous decode as delivery, even for dropped frames | Count only after epoch/cap/security checks in RTSP, SRT and WebRTC |
| Trial isolation | Delayed pictures and pending UI/QR tasks acquired the current trial identity | Attach packet/window tokens to decoded and staged output; tag published bitmap; preview and Fast scan counters reject unrelated or old windows |
| GPU readback | Readback metric was captured at transfer time, potentially after trial change | Carry packet measurement token through pending frame, staging ring and completion |
| MJPEG | Pending work was invisible to queue age; stale ingress silently disappeared | Include oldest queued worker/native/output age; account freshness drops separately from intentional cap |
| HTTP MJPEG | Continuous compressed ingress could hide a stalled output pipeline | Enforce picture deadline and reuse existing trial recovery policy |
| FPS | Millisecond truncation rejected valid 33-ms intervals at 30 FPS | Share quantization-tolerant output admission across native transports |
| FFmpeg probe | Synchronous decode reported staging without running the staging worker | Exercise async staging and verify completed pictures and actual readback mode |
| FFmpeg diagnostics | A later driver failure erased previous results | Persist completed checks and label only missing checks unknown; run inventory in isolated child |
| Runtime integrity | Matching payload hash was reused after application changes; installed baseline not rehashed before testing | Isolated core test once per application version; integrity check before baseline probe |
| Ownership | Worker failure could wait for another AU to surface; deferred release failure could skip bitmap disposal | Wake decoder owner on failure and finalize cleanup in finally blocks |
| Diagnostics | Raw BGRA byte counts or current input packet bytes reported for reordered pictures | Use output PTS packet metadata; do not advertise frame-derived WebRTC bitrate |

## Remaining acceptance gates (must run on Windows)

- Native AOT compile and full scanner self-tests; verify the two actual UI themes, scaling, keyboard and RU/UK/EN on real windows.
- H.264, HEVC Main, Main10 and JPEG/MJPEG on CPU/Skia, all applicable hardware configurations; verify matching resolution, full/limited range, color and QR detail.
- D3D11 staging vs FFmpeg; D3D12VA, DXVA2, QSV D3D11/DXVA2, CUDA/NVDEC, CUVID, Vulkan Video and AMF, standard vs pooled where offered. A device or registration test is not a picture test. No unsupported interface is called verified here.
- HTTP/HTTPS snapshot and multipart; RTSP/RTSPS TCP and RTSP UDP; SRT encrypted/plain; WebRTC WHEP/Guardian Eye. Exercise connection loss, discontinuity, cancellation and certificate/pin/DTLS failures.
- Validate recovery at fresh random access, manual assignment, GPU-to-CPU fallback, baseline escalation, changed geometry/rate, interrupted and resumed calibration; compare recorded delivery/preview/QR counters to independent observations.
- Validate LGPL archive download, integrity, compatible/incompatible ABI, lost/new hardware support, failed worker, cancellation, rollback, offline startup and previously installed daily build. No automatic version update.
- 100 camera start/stop cycles, 100 decoder changes, ten complete optimization runs, 8–24 h continuous run; record RSS, native handles, GPU memory, threads, queue and timing trends. A bounded retained allocation is distinct from a leak.

## Residual risks / deferred evidence

- A driver may hang inside a native live decoding or readback call. Joining preserves ownership safety but does not supply a hard timeout for an in-process driver. Only candidate validation is process-isolated. No destructive thread-abort workaround is introduced.
- Packet PTS mapping is bounded and missing/duplicate PTS may make per-frame metadata unavailable. Missing metadata must not become evidence for another trial. Transport input FPS and displayed FPS are different metrics; the millisecond cap correction is not a general resampling scheduler.
- Real format support and GPU resource usage depend on drivers and the installed upstream build. Do not infer successful output from DLL exports, feature levels or profile enumeration alone.
- The exact upstream daily asset can disappear. Repair keeps the installed build identity; if unavailable, the user can manually select a supported monthly build. Reinstall/rollback storage policy should be validated for interruption and disk failures.
- Complete localization and full-repository source review were not established by a full local checkout. The application-wide UI/style, parser and native bridge audit remains subject to build and runtime verification.
