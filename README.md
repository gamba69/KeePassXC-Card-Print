# KeePassXC Card Print

**Portable Windows card designer for KeePassXC credentials.**

![KeePassXC Card Print — editor and printed-card collage](docs/images/hero-collage.png)

**Version 13.1.10 · Windows x64 · .NET 10 Native AOT**

KeePassXC Card Print is a portable desktop application for preparing and printing
compact account-information cards from a KeePassXC-compatible KDBX database.
It provides a highly configurable layout, direct printing, vector PDF export,
and a live Skia-based preview. It is an independent application and is **not
an official KeePassXC project**.

> [!WARNING]
> The cards and exported documents may contain passwords, TOTP secrets,
> recovery codes, and other sensitive account data. Use a trusted local
> computer and printer. Keep printed cards, exported PDFs, and backups secure.

**Before printing** — Print tracking can update the source KDBX. Keep a backup
and avoid concurrent edits. Archive QR codes can contain more data than the
visible card. Use archive encryption and keep the recovery password separately.

## Features

- Open local KDBX databases with a master password, optional key file and
  supported YubiKey HMAC-SHA1 challenge-response flow.
- Choose ordinary cards, KPC-1 archive cards or both. Inspect each DATA face
  and its fragment number before printing.
- Scan QR codes from images, PDF pages or cameras. Assemble DATA fragments in
  memory, review recovered entries and export a new KDBX file.
- Synchronize settings through a configured cloud provider and use connection
  diagnostics to investigate failures. Configuration sync does not back up the vault.
- Select individual entries for printing, use quick filters and track printed
  card status. Actual output requires a selection. Template samples are for design only.
- Follow the current preview entry in the field list or show all known fields.
- Map data fields and configure labels, spacing, grouping, typography,
  checkboxes, URL handling, phone-number formatting, icons, QR codes and notes.
- Use the unified **Template** tab to configure mapping, appearance and both card sides.
  Choose a section on the left; the single template toolbar saves the complete template.
  Built-in templates remain read-only; create a personal copy to edit them.
- Apply a seven-color template palette or a ready-made scheme; individual elements can
  use any palette role or their own RGB/HEX color. Entry icons have independent
  processing and coloring: follow the scheme, keep original colors, use grayscale,
  or choose a palette role or individual RGB color.
- From any main tab, hold Ctrl over the preview to outline an element and Ctrl-click to open its settings.
  Press Esc or click the preview without Ctrl to clear the fixed outline. In Template, choose
  Front, Data back or Empty back to inspect a side. A labelled synthetic sample is used
  when selected entries cannot supply that side; it is never added to the print job.
- Preview the same document model used for printing, with zoom, pan, caching
  and optional rendering diagnostics.
- Prepare A3/A4/A5/A6/Letter/Legal sheets; print only selected pockets and
  control front/back order, calibration offsets and manual duplex handling.
- Print directly through the Windows XPS vector backend or GDI raster fallback;
  export vector PDF or raster images where available in the UI.
- Switch between system and portable settings, and use Russian, Ukrainian or
  English UI translations with light/dark/system appearance.
- View compiled dependency versions, selected rendering details, and safe
  preview performance statistics on the **About** tab.
- Check, download and install verified GitHub updates through **About**;
  configure on-exit, prompted or manual installation and repair the current
  immutable release with **Repair** or the `--reinstall` command-line switch.

## Screenshot gallery

The gallery below shows the pre-10.0 editor layout; the current editor uses a unified Template tab.
These are real captures of the desktop interface running in **Demo** mode with
randomly generated sample credentials. No real accounts or personal vault data
are shown. The promotional image above combines application views and card
previews; the screenshots below show the actual editor windows.

### Database and entries

![Database and entries with synthetic demo data](docs/images/database-and-entries.png)

### Field mapping

![Field mapping and per-field options](docs/images/field-mapping.png)

### Appearance — header, footer and typography

![Appearance header and footer settings](docs/images/appearance-header-footer.png)

![Appearance typography settings](docs/images/appearance-fonts.png)

### Recovery codes and reverse sides

![Recovery code layout settings](docs/images/appearance-recovery.png)

![Reverse-side artwork and icon options](docs/images/duplex-background-icon.png)

<details>
<summary><strong>More screenshots — geometry, fields, colors, backgrounds and reverse design</strong></summary>

#### Geometry

![Card dimensions and geometry settings](docs/images/appearance-geometry.png)

#### Fields and content

![Field content and label settings](docs/images/appearance-fields.png)

#### Icons and colors

![Icon and color settings](docs/images/appearance-colors.png)

#### Background and artwork

![Background pattern settings](docs/images/appearance-background.png)

#### Empty reverse

![Empty reverse settings](docs/images/duplex-empty-reverse.png)

</details>

The complete gallery and an illustrated walkthrough are also available in
[GitHub Pages documentation](docs/index.md).

## Requirements

**Run:** Windows x64, a supported printer/driver if printing, and access to
local KDBX/key files. The published Native AOT application does not require an
installed .NET runtime or Python. Supported YubiKey use depends on the device
and its Windows access permissions.

**Build from source:** Windows x64; a patched .NET 10 SDK; Visual Studio 2022
or newer Build Tools with MSVC x64 and the Windows SDK; PowerShell 5.1; and
internet access for NuGet and pinned native dependencies on cache misses. All eight specialist variable TTF fonts
and their OFL licenses are included in this repository; no font downloads occur. Refer to [Building](docs/building.md) for precise steps.

A local `build.bat` (or `build.bat fast`) builds Native AOT and produces a
verified ZIP and SHA-256 in `dist/` for local updates, without the full functional
suite. Use explicit `build.bat dev` for managed UI development without packaging.
Local executables use isolated outputs; `run.bat` starts the newest completed one.
Use `build.bat release` for the complete tested Native AOT application in
`publish/` and verified ZIP plus SHA-256 in `dist/`, or `build.bat clean`
to rebuild that release from scratch. `clean.bat` deletes generated files
without compiling. All modes retain source, privacy and applicable security checks.
GitHub Actions automatically builds and tests pushes and pull requests on
Windows; releases are created and published only through the separate manual
[release procedure](docs/releasing.md).

Linux and macOS implementations **are not included**. The shared code is
structured around platform services for possible future hosts, but those hosts
have not been implemented or validated.

## Getting started

1. Obtain the Windows portable binary package from a trusted distribution,
   extract it to a folder you control, and run `KeePassXCCardPrint.exe`.
2. Choose the KDBX database and, if applicable, its key file and YubiKey mode.
   Enter the master password to unlock the database.
3. On **Database and entries**, select the entries you intend to print.
4. Configure **Mapping**, **Design**, and **Two sides** as needed. Use built-in
   presets as read-only starting points; save an editable personal copy.
5. Verify both sides and the physical card positions in the preview.
6. Choose the target printer and its capabilities. Review duplex, calibration,
   the selected print method, and any confirmation for file-producing printers.
7. After the actual job completes, confirm the printed entries as appropriate;
   submitting a spool job alone does not prove that paper was printed.

The **About** tab is located at the right edge of the editor's tab strip. The
preview remains separate on the right of the main window.

See [Repository privacy](docs/repository-privacy.md) for source-publication
safeguards and the automated pre-build secret check.

## Portable settings

A writable `data/` directory next to the application is the portable settings
location. When there is no explicit storage-mode selection, an existing
portable `data/` directory takes precedence. In system mode, Windows stores
settings under `%LOCALAPPDATA%\keepassxccardprint`. The storage-mode selection
itself is stored in `storage-mode.txt` inside that system location, not in the
registry.

Passwords, TOTP values and KDBX database contents are not intentionally saved
in application configuration. However, if explicitly enabled, saved settings
can include **paths** to the KDBX database and key file, hashed selection IDs,
printer names and entry UUIDs. Older backups may also contain print history. Do not treat a settings backup as
anonymous. See [Configuration](docs/configuration.md) and
[Security](SECURITY.md).

The application keeps its settings independent of other installations.
Retain a settings backup before switching storage locations; use the in-app
storage switch for a controlled transfer.

## Guides

| Topic | Documentation |
| --- | --- |
| Preparing the application | [Building and portable distribution](docs/building.md) |
| Archive cards | [Prepare and print](docs/kpc-1-printing.md) · [Scan and recover](docs/scanner.md) |
| Print data | [Output tracking](docs/kpc-output-tracking.md) · [History and cleanup](docs/kpc-print-management.md) |
| Daily use | [Card design and workflow](docs/usage.md) |
| Public documentation | [GitHub Pages home](docs/index.md), [User guide](docs/guide.md), [Gallery](docs/gallery.md), [Privacy](docs/privacy.md) |
| Front/back and printing | [Printing, duplex, calibration and exports](docs/printing.md) |
| Settings and data locations | [Configuration and state files](docs/configuration.md) |
| Architecture and portability | [Architecture and platform boundaries](docs/architecture.md) |
| Test commands and results | [Testing](docs/testing.md) |
| Tag, draft, archive and manual publication | [Release procedure](docs/releasing.md) |
| Release-to-release changes | [Changelog](CHANGELOG.md) |
| Common problems | [Troubleshooting](docs/troubleshooting.md) |
| Responsible disclosure | [Security](SECURITY.md) |
| Building on the code | [Contributing](CONTRIBUTING.md) |

## GitHub Pages

The public website uses a dark Cayman theme with its source entirely in
`docs/`. To publish it, open **Repository Settings → Pages**, choose **Deploy
from a branch**, select `main` and `/docs`, then save. The site is published at
`https://gamba69.github.io/KeePassXC-Card-Print/` after GitHub Pages completes
deployment. The documentation source is usable directly from this repository
without enabling Pages.

## Privacy and security

KDBX reading is local. Preview caches are held in process memory. Printing
through a system spooler may cause the operating system or printer to retain
job data; exported PDF/raster files are sensitive documents. Never include
secrets or database screenshots in bug reports. The About tab's copied
technical summary excludes KDBX paths and entry data by design.

## Licensing

The application's original source code and documentation are available under
the [MIT License](LICENSE). Bundled third-party artwork, fonts
and libraries retain their own licenses; MIT does not replace these terms.
See [Third-party notices](THIRD_PARTY_NOTICES.md) before redistribution.
