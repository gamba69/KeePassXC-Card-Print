# Building KeePassXC Card Print on Windows

## Toolchain

The current release targets **Windows x64** and uses **.NET 10 Native AOT**,
Avalonia, SkiaSharp 4, HarfBuzzSharp and an MSVC-built Windows XPS Object Model
bridge. The project uses a pinned NuGet graph for reproducible dependency
selection. The build performs security/version checks on the .NET SDK and
Native AOT compiler; follow any build error requesting an updated patched SDK.

Install:

1. A supported, patched .NET 10 SDK.
2. Visual Studio 2022/2025 Build Tools with **Desktop development with C++**,
   the x64 MSVC toolset, and a Windows SDK.
3. Windows PowerShell 5.1 (included with supported Windows releases).
4. Internet connectivity for NuGet package restore, unless already cached.
   All specialist fonts and their licenses are included in the repository.

No Python runtime, system-wide font installation or installer authoring tools
are needed.

## Build modes

Extract the repository into a writable directory. After applying a patch, run:

```bat
build.bat
```

Choose the build mode. DEV is the default for iterative UI development.

| Command | Compilation | Functional tests | Result |
| --- | --- | --- | --- |
| `build.bat` / `build.bat fast` | Native AOT | Skip | Local native application + verified ZIP |
| `build.bat dev` | Incremental managed | Skip | Local UI development only, no ZIP |
| `build.bat release` | Managed + Native AOT | Run all | Fully tested Native AOT build + ZIP |
| `build.bat clean` | Rebuild release graphs | Run all | Clean rebuild + tested ZIP |
| `clean.bat` | None | None | Cleanup only; no compilation |

All commands pause at the end by default. Add `--no-pause` for automation
(aliases `/no-pause` and `-nopause` also work). CI always runs
`build.bat release --no-pause`; DEV and FAST are rejected in CI. All build modes
perform source-contract checks, repository privacy checks, font verification,
SDK and NuGet checks; Native AOT compiler verification applies to native modes.
Only RELEASE and CLEAN run the complete functional suite. FAST, RELEASE and CLEAN
produce ZIP/SHA-256 in `dist/` and validate the package with the production updater.
FAST uses faster ZIP compression and is suitable for local updates, not a tested release.
DEV does not package; FAST leaves `publish/` unchanged.
All checkout modes keep local application state in the same repository `data/`.

The fixed delivery and cache directories are ignored by Git:

```text
publish/                    # Tested release application
dist/                       # Latest verified native ZIP and its .zip.sha256
source/keepassxccardprint/bin/local-dev/  # Local managed application
source/keepassxccardprint/bin/local-fast/ # Local Native AOT application
.build-cache/managed-dev/   # Independent incremental managed build graph
.build-cache/native/        # SHA-256-verified Windows video and XPS bridges
.build-cache/hyphenation/   # Verified bundled language files
.build-cache/compat-cli/    # Pinned, verified compatibility CLI extraction
.build-cache/launch/        # Completion markers (never executable paths)
.build-cache/timings/       # Previous successful phase durations by mode
.build-cache/w/             # Disposable build work (locked trees retained)
source/keepassxccardprint/bin/ and obj/  # Incremental .NET intermediates
```

The native cache is keyed by the individual component's source and build recipe,
MSVC compiler/linker identities, Windows SDK and compiler settings.
Missing or corrupt artifacts are rebuilt rather than reused. Completed cache
entries are promoted atomically; a failed build cannot commit a partial entry.
Only two small Windows SDK bridges are built. FFmpeg is installed separately;
there is no SRT/OpenSSL, CMake or vcpkg source build.
All caches stay inside this checkout and are removed by the existing clean
commands. The selected product graph is restored once with its safety checks;
DEV builds and Native AOT publish use --no-restore against their own graph.
Release managed smoke and regression projects retain their separate restores.
The pinned CLI ZIP is hash-verified and its extraction and host copies are
reused only when the complete file manifest derived from that ZIP matches. Unchanged fonts and bridges
are not rewritten into incremental outputs. Native AOT relinks when application inputs
change; cached libraries do not remove that cost.

After managed application smoke tests, local release/clean builds can overlap
application Native AOT publish with the independent Managed / Native AOT regression
hosts. The policy requires at least 16 logical CPUs, 24 GiB usable physical RAM
and 14 GiB currently available RAM. Unknown resources, smaller machines and CI
use sequential builds. The memory threshold is an admission heuristic, not a
hard memory cap. To compare sequential and overlapping builds, set
`KPC_BUILD_PARALLEL=off` before running `build.bat`; unset it to restore auto mode.
Compiler-internal parallelism remains at SDK defaults. The two build graphs
have separate intermediate and output directories. The application compiler's
output is buffered while regression progress stays in the foreground; both exit
codes must succeed before final tests and packaging. All validation is retained.
Each successful build records its phase timings and compares them with the
previous successful build in the same mode, when available. CLEAN clears the
local timing history. Overlapping timings are not additive.

DEV reuses its isolated output; FAST replaces its local native output.
RELEASE and CLEAN replace `publish/`. All native modes stage and verify the
new ZIP/checksum before replacing `dist/`; CLEAN first clears generated files.
`clean.bat` also removes the project's bin, obj, `.build-cache` and regression
build intermediates (not regression reports); it never runs compilation,
`git clean`, clears the global NuGet cache, deletes tracked files or removes
repository `data/` or root patch files. Cleanup refuses reparse points and
personal data found in portable outputs. Close running executables and resolve
locked files if cleanup reports an error. The freed-size summary is logical
file size, not a measurement of physical disk allocation.

`run.bat` launches the newest successfully completed fixed output. A build
invalidates its own marker before modifying the output; a failed build cannot
be selected as ready. After upgrading from the old build scripts, run a build
once to create the first completion marker.

## Font resources

The eight original variable TTF fonts are **included in `fonts/`** together
with their eight SIL OFL 1.1 licenses in `fonts/licenses/`. The canonical lists
are in `PORTABLE_FONT_FILES.txt` and `PORTABLE_FONT_LICENSES.txt`.
`FONT_SHA256.txt` pins all eight original TTF files by hash.

`tools/verify_fonts.ps1` runs on every build and checks names, count, actual
variable-font tables, file hashes, and accompanying license texts. The build
**never downloads fonts**. A missing or modified file fails the build early,
rather than producing a release with incomplete typography. Only approved
fonts and their matching license files are copied to `publish/fonts/`.
GitHub Actions uses the same verification from the checked-out tag; it has no
separate font download or caching stage.

## Reproducibility and version

The **single application version** comes from `<Version>` in
`source/keepassxccardprint/KeePassXCCardPrint.csproj`. MSBuild generates
`AppBuildInfo.g.cs` so the UI, About tab and executable use the same value.
A separate compile-time dependency manifest derives package versions from
`PackageReference` declarations. Windows-specific package declarations are
kept in `platforms/windows/windows-packages.props`.

The build compares the README and Pages version lines and the first changelog
release with that project value before compilation. Follow the
[release checklist](releasing.md) for every patch, including documentation fixes.

Do not add version numbers to application
source files or XAML titles. Platform folders and all other repository folders
use lowercase names; source filenames and class names retain their natural
C# casing.

## Continuous integration and releases

`.github/workflows/ci.yml` runs automatically for every **push** and **pull
request**. The Windows runner executes `build.bat release --no-pause`, including the
repository privacy check, bundled-font verification, managed smoke tests,
Native AOT publishing and packaged-application tests. A failed command returns
a nonzero exit status and fails the GitHub status check. A successful run shows
a green check beside the commit or pull request. CI has read-only repository
permissions; it neither uploads release assets nor creates or publishes releases.
The local `publish/` and `dist/` directories are job-local and are discarded
when that CI run finishes.
NuGet, the two Windows bridges and hyphenation cache entries may be restored
from the default branch. The NuGet cache key ignores only the product version;
package and restore inputs remain part of the key. Only successful pushes to
the default branch save reusable caches; pull requests and draft-release jobs
do not publish cache entries. Per-component fingerprints and hash checks still
apply to restored native artifacts.

`.github/workflows/draft-release.yml` remains **manual-only**. It checks out an
existing tag, builds/tests the Windows package, verifies ZIP and SHA-256,
and attaches them to an existing **draft** release. It never creates or
publishes releases. See [Releasing](releasing.md) for the complete operator
procedure. No Linux/macOS binaries or installers are produced.

## Build failures

Every source assertion and runtime self-test uses `[PASS]` or `[FAIL]` prefixes.
The build returns a non-zero exit code when a required condition fails. Retain
the full text log and the first `[FAIL]` line when diagnosing a problem.
See [Testing](testing.md) and [Troubleshooting](troubleshooting.md).
