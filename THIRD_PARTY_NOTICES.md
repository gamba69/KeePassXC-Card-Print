# Third-party notices

KeePassXC Card Print's original source and documentation use MIT. Third-party
assets, libraries and fonts remain subject to their respective licenses;
redistributors must review all applicable upstream licenses and notices.

## Software dependencies

The project currently declares Avalonia, Avalonia Desktop/Win32/Skia/HarfBuzz,
Avalonia Fluent theme, SkiaSharp, HarfBuzzSharp, FluentIcons.Avalonia,
KeePassXC.Kdbx (MIT), KeePassXC.CloudTransport, Yubico.YubiKey SDK, QRCoder, ZXing.Net (Apache-2.0), FlashCap
and bblanchon.PDFium.Win32 (PDFium and bundled third-party components).
The exact NuGet package versions are generated into the About tab from the project references.
Find upstream package license information and redistribution requirements in
the corresponding official NuGet packages and repositories. This file does
not purport to relicense any dependency.

KeePassXC.Kdbx is the independently maintained KDBX library distributed via
NuGet. Its package includes the original and modification copyright notices,
MIT license and upstream attribution. BouncyCastle.Cryptography 2.7.0 is both
its existing cryptographic dependency and the explicitly pinned KPC Argon2id
provider. Consult the [Bouncy Castle C# license](https://www.bouncycastle.org/licence.html)
and the package's notices. System.Formats.Cbor implements the CBOR encoding;
its existing dependency and upstream license are unchanged.
See [KeePassXC-Kdbx 0.5.3](https://github.com/gamba69/KeePassXC-Kdbx/tree/0.5.3)
and [license](https://github.com/gamba69/KeePassXC-Kdbx/blob/0.5.3/LICENSE).

<details>
<summary>KeePassXC.Kdbx MIT license</summary>

```text
MIT License

Copyright (c) 2026 pidamg
Copyright (c) 2026 gamba69 (modifications)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

</details>

Network video uses the separately installed, unmodified LGPL shared FFmpeg
component through its native libraries, including libavformat and libavcodec.
FFmpeg is not bundled in the portable Card Print ZIP. Installation downloads
and verifies the selected archive and retains its upstream licenses and source
references in the local component directory. The FFmpeg distribution's own
notices govern its included dependencies (including SRT and TLS libraries).
The Card Print Windows XPS and video device/capability bridges are original
project code linked against the Windows SDK. GPU drivers are supplied by the
system, not redistributed by Card Print.
System.Security.Cryptography.ProtectedData is used for Windows DPAPI profile
storage (MIT, .NET runtime).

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
