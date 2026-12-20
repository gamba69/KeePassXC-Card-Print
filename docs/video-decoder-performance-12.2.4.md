# Live decoder performance (12.2.4)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [scanner guide](scanner.md).

The decoder inventory is a compatibility check. Its 640 × 368 synthetic
fixture does not certify real-time performance at 1080p, 4K or any other size.
Live stream diagnostics now show a separate observation for the active
backend, source codec, resolution, known output bit depth and readback mode.
The decoder dialog shows those observations alongside the compatibility test.
Unknown output bit depth is shown as `?` in the dialog and `0` in the log.

## How to verify

1. Start a camera with a particular decoder selected and output FPS on Auto.
   Let it run for at least 15–20 seconds after the first frame. Stop the camera.
2. Copy the video stream diagnostic report. Open the decoder inventory to see
   the latest observed real-stream rates and the independent compatibility result.
3. Repeat with another backend and the same camera settings, codec, resolution
   and nominal input rate. Keep the process running to compare measurements.

Observations use windows of at least 5 seconds. Input is the compressed ingress
counter; decoded FPS is reported when the backend exposes decoded picture
counts; delivered FPS is the output to the transport owner (not actual display
FPS). The queue peak is sampled at the transport diagnostic interval, not a
continuous maximum. Explicit output limits are marked `limited`, not judged
as a decoder throughput failure. `adequate` means output is within 5% of the
observed paced input rate, with no skipped AUs and sampled queue age <=100 ms.
This is not proof of maximum throughput or spare capacity. A source with no
frames is unmeasured. `unstable` and `insufficient` are distinct from codec
incompatibility. The measurements are process-local and bounded; they do not
contain camera names, URLs, credentials, packet data or images.

Automatic selection with fallback enabled may advance from D3D11VA to the
next ranked candidate after two consecutive insufficient windows with source
rate >=10 FPS, observed queue pressure, skipped AUs and sampled queue age
>=250 ms. The switch requires a key AU with parameter sets and does not
change a manually selected decoder. Recovery and existing CPU tuning are
otherwise unchanged. This is not a cross-session calibration database.

## Isolate decode from readback

The existing controlled overrides remain available; see
[12.2.3 readback validation](video-d3d11-readback-12.2.3.md). In a new process
with `KPC_D3D11_READBACK=off`, manually select D3D11VA. A blank preview is
expected. Capture a report after a full five-second measurement window has
appeared (typically 6–8 seconds of connected input), before the normal
no-picture timeout. The status must be `decode-only`; compare the decoded
FPS, not the zero delivered FPS. Restore normal mode and compare with
`KPC_D3D11_READBACK=ffmpeg` in a separate process. These overrides do not
modify application settings. Automatic performance-based comparison between
staging and FFmpeg readback itself is not implemented; unsupported staging
APIs still use the existing compatibility fallback.
