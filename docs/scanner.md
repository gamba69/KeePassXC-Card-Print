# Scan QR codes and recover archive entries

Open the scanner without unlocking a vault. Use **Camera** to choose a source,
**QR codes** to review ordinary results and **Archive** for KPC-1 DATA. Switching
between these views does not by itself start a new camera session.

## Read ordinary codes

Start a camera, open an image or PDF, drop a file onto the preview or paste
an image or text. For a multi-page PDF, visit each required page. Review
TOTP and supported Passkey results in the bounded in-memory list. Enable
**All QR codes** for additional formats such as URLs and text. Duplicate
detections need not create new rows. Review the contents before copying,
saving or opening a link. Treat clipboard data and exported files as sensitive.

## Recover an archive

1. Collect the binary DATA symbols from all relevant faces. Include both sides
   of duplex cards. A decorative reverse without a QR adds no data.
2. Check progress per entry and revision. Scan missing fragments of the same
   revision. Ordinary QR results and calibration symbols do not fill gaps.
   Unsupported packet types cannot substitute for a missing DATA fragment.
3. Select the intended complete revision. For encrypted data, enter the
   separate archive password and authenticate before reviewing the fields.
4. Review the working copy and resolve group and icon conflicts. Edits leave
   the authenticated original intact. Check the selected revision again
   after making changes.
5. Export to a new KDBX file. Reopen it independently and check the expected
   fields and attachments before discarding any source material. Only data
   included at [archive preparation](kpc-1-printing.md) can be recovered.

The recovery session lives in memory. Finish export before closing it. Scanning
does not merge records into an existing vault. Keep a separate tested backup.

## Cameras and network streams

Select a local device and resolution, then start capture. Use camera management
to test and save network profiles. Use the stream address supplied by the
camera, not its administration page. Network credentials are device-local
and protected with Windows DPAPI. Enter credentials in the separate fields.
Do not paste stream addresses into reports. Do not remove an existing
certificate pin to make an incompatible RTSPS connection work.

- HTTP(S) JPEG/MJPEG and RTSP(S) require a compatible endpoint. Verify trust
  settings and the connection security indicator before showing private data.
- For SRT, configure the sender as Listener and Card Print as Caller. Match
  the port, latency and encryption settings. Use `srt://host:port` without a path or query. A passphrase protects the stream
  but does not establish the peer's identity through a TLS certificate.
- Use only synthetic data on plaintext connections. Replace older WebRTC
  profiles with a supported camera stream URL.

Install the separately managed [FFmpeg component](ffmpeg-runtime-licensing.md)
for network video. The application uses libavformat and libavcodec in process.
The Windows ZIP includes KpcVideoBridge.dll. FFmpeg is installed separately
and may require an application restart before replacement. Local capture uses
the Windows camera backend.

## Optimization and diagnostics

Test with the intended codec, resolution and frame rate. Review the measured
hardware and software choices and save a working profile. Network MJPEG uses
software decoding. A hardware interface listed by FFmpeg alone does not
establish that a given adapter can decode this stream. Check the actual
decoder after starting the stream. Repeat optimization after changing the
format or device if the saved report no longer matches.

Compare reception, preview and recognition rates separately. If reception
is steady but the preview falls behind, examine decode time and queue age.
If the picture is sharp but recognition is sporadic, check module size,
contrast and glare. Review the event log before sharing diagnostic output.
Do not attach live frames, credentials or vault data.

## Recognition quality and diagnostics

Preview and recognition run independently. Compare the analyzed resolution
with the source resolution before changing camera settings.
Fast uses the original image, Adaptive adds bounded recovery attempts, and
Maximum uses additional attempts and higher-resolution PDF rendering.
The static-source Scan again action repeats recognition without changing source.

The recognition status in the sidebar distinguishes finder candidates, geometric QR
location, successful decoding, invalid payloads and ineligible formats. The
second line shows actual analyzed resolution, elapsed time, number of attempts,
last strategy, first successful strategy, estimated maximum module width in
source pixels, percentile luminance range and a relative image-detail metric.
Finder candidates are not proof of a real QR. Detail is not an autofocus score;
module estimates are approximate. No payload, source path or frame is logged.

Recovery uses the original resolution first, then alternate global/local
thresholding, percentile contrast normalization, mild sharpening, inversion,
overlapping crops and resampling. Time and pass limits are soft (checked between
attempts), and strategies rotate across live frames. Digital enlargement cannot
restore lost optical detail. Hold a printed card steady with its quiet zone
visible and aim for at least 3–4 actual camera pixels per QR module.

References: [Performance of QR Code Detectors near Nyquist Limits](https://doi.org/10.3390/s22197230),
[ZXing HybridBinarizer](https://zxing.github.io/zxing/apidocs/com/google/zxing/common/HybridBinarizer.html),
[DENSO WAVE module size guidance](https://www.qrcode.com/en/howto/cell.html).

## Camera quality

The scanner reports live relative detail (Laplacian RMS), average luminance,
percentile contrast, and brightness-compensated inter-frame thumbnail change
in the diagnostic sidebar. These are uncalibrated full-frame
heuristics, not measurements of optical focus or motion blur; a sharp background
can hide a blurred QR. The QR module estimate still comes from the decoder.
Compare readings on the same camera, resolution and scene.

A single sampling worker selects the best candidate from up to three recent
frames (350 ms target), using detail, contrast, darkness and inter-frame change.
An independent decoder processes only one selected frame at a time; it does not
queue previous bursts. Preview zoom does not change decoded image resolution.
Freeze and deep scan retains a recent candidate and performs the maximum static
decoding sequence. Resume discards samples and restarts live recognition. The
capture device remains open while frozen but new frames are ignored. All sample
buffers are bounded and cleared on source changes; no files or logs are produced.

The expandable camera control panel probes the selected Media Foundation device
through optional Windows KS filter properties for focus and exposure. Controls
are editable only when the driver reports the corresponding capability; manual
values require an explicit supported stepped range. Apply is explicit, and values
are read back. A driver may refuse a separate control handle or expose only node
or extended camera controls: unavailable does not prove fixed focus. Settings
are not changed automatically or persisted by the application; driver settings
may persist independently. Test auto/manual focus and exposure on supported
hardware, freeze/resume repeatedly, switch sources during decoding, and verify
that unsupported cameras retain full scanning functionality.

References: [Windows camera control properties](https://learn.microsoft.com/en-us/windows-hardware/drivers/stream/camera-control-properties),
[KS properties](https://learn.microsoft.com/en-us/windows-hardware/drivers/stream/ks-properties).

## Verify with synthetic data

Test image, clipboard, PDF and live input. Check repeated detections, page
changes, cancellation, reconnect and camera switching. Scan a calibration QR
and an ordinary TOTP alongside an incomplete DATA revision. Only the matching
DATA fragments should complete it. Test both a rejected password and successful
authentication, edit a working field and reopen the exported test database.
