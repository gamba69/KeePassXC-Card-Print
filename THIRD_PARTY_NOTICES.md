# Third-party notices

KeePassXC Card Print's original source and documentation use MIT. Third-party
assets, libraries and fonts remain subject to their respective licenses;
redistributors must review all applicable upstream licenses and notices.

## Software dependencies

The project currently declares Avalonia, Avalonia Desktop/Win32/Skia/HarfBuzz,
Avalonia Fluent theme, SkiaSharp, HarfBuzzSharp, FluentIcons.Avalonia,
DgNet.Keepass, Yubico.YubiKey SDK, QRCoder, ZXing.Net (Apache-2.0), FlashCap
and bblanchon.PDFium.Win32 (PDFium and bundled third-party components).
The exact NuGet package versions are generated into the About tab from the project references.
Find upstream package license information and redistribution requirements in
the corresponding official NuGet packages and repositories. This file does
not purport to relicense any dependency.

Network cameras use SharpRTSPClient 0.8.1 (MIT, https://github.com/jimm98y/SharpRealTimeStreaming)
and its SharpRTSP, SharpRTCP and SharpSRTP dependencies. Consult their NuGet
packages and upstream license texts for redistribution. The Windows Media
Foundation bridge is Card Print code linked against the system SDK.
The HEVC software fallback is libde265 1.1.3 (LGPL-3.0-or-later), dynamically
linked as a replaceable libde265.dll. Users may replace the DLL with a compatible
modified build and reverse engineer the combined work to debug such modifications.
The binary ZIP includes the complete upstream LGPL/GPL license texts below;
corresponding source is available separately, without charge:

- Exact unmodified upstream source: https://github.com/strukturag/libde265/releases/download/v1.1.3/libde265-1.1.3.tar.gz
- SHA-256: `554228bd17788c99a7e63b37ab5634722190e6e2bf60c1dcb01cef328e133905`
- Exact build recipe: `tools/build-libde265.ps1` in the source archive of the
  matching Card Print release at https://github.com/gamba69/KeePassXC-Card-Print/releases
  (choose the version matching the binary ZIP; GitHub provides its source archive).

Redistributors must maintain equivalent access to the corresponding source and
build recipe while distributing these binaries, including a mirror if necessary.
Optional FFmpeg is a separately executed, unmodified LGPL shared distribution,
not bundled in the portable ZIP. Explicit installation downloads the pinned
archive in NetworkFfmpegManager.cs, verifies its SHA-256 and retains upstream
notices and source references in the local component directory.
System.Security.Cryptography.ProtectedData is used for Windows DPAPI profile
storage (MIT, .NET runtime).

Direct hardware video uses the MIT-licensed nv-codec-headers (n12.2.72.0),
Intel oneVPL dispatcher (v2023.3.1, MIT) and AMD AMF headers (v1.4.35, MIT).
The SDK Git commits are pinned in tools/build-vendor-video.ps1; full license and
third-party notices are appended to this document during the binary build.
SDK headers and source are not included in the binary ZIP. NVIDIA and AMD driver
runtimes are not redistributed; they are loaded from the installed Windows
drivers. The Intel dispatcher is bundled, but the hardware runtime is supplied
by the Intel driver.

Native SRT uses Haivision libsrt 1.5.7 (MPL-2.0 and other upstream notices)
with OpenSSL 3.6.5 (Apache-2.0), statically linked inside KpcSrtBridge.dll.
The complete port license notices are appended to this document at build time.
The source, build recipe and port patches are available without charge:

- SRT: https://github.com/Haivision/srt/tree/v1.5.7
- OpenSSL: https://github.com/openssl/openssl/tree/openssl-3.6.5
- Exact vcpkg port tree and patches: https://github.com/microsoft/vcpkg/tree/ed403b337098c6dab8fbdf4dfdba9ec89612eb27/ports/libsrt
  and https://github.com/microsoft/vcpkg/tree/ed403b337098c6dab8fbdf4dfdba9ec89612eb27/ports/openssl
- Exact Card Print build recipe: `tools/build-srt.ps1` in the matching Card Print release source archive.

Redistributors must maintain equivalent access to the covered source files and
patches while distributing the executable form. No development artifacts are
included in the binary ZIP.

## Downloaded specialist fonts

The build downloads eight variable font files with licensing documents from
the corresponding upstream projects: Atkinson Hyperlegible Mono, Atkinson
Hyperlegible Next, JetBrains Mono, Recursive, IBM Plex Mono, Source Code Pro,
Geist Mono and Cascadia Mono. The distribution bundles license texts alongside
font files. See `fonts/README.txt`, the eight individual files in `fonts/licenses/`,
and `fonts/FONT_SHA256.txt` for exact bundled font revisions. Font files
are present in the source repository; no font download is performed at build time.
Font licenses and attribution are separate from the application's MIT license.

## Artwork

- `assets/CardPrint_black.ico`, `assets/CardPrint_white.ico` and associated
  frame images are supplied application brand artwork. Confirm distribution
  rights before publication; the code's MIT license does not itself prove
  ownership of uploaded icons.
- KDBX entry icons, when displayed from a user's database, are user-provided
  content rather than application-owned distributable artwork.

## Names and affiliations

KeePassXC and other named projects are trademarks or project names of their
respective owners. KeePassXC Card Print is independent and does not imply
official KeePassXC endorsement.
