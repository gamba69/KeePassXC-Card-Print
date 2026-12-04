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

Every mode produces the same Native AOT EXE, native DLLs, portable ZIP and
SHA-256 except the cleanup-only command. Choose the depth of validation:

| Command | Native cache | Functional tests | Result |
| --- | --- | --- | --- |
| `build.bat` | Reuse | Skip | Fast local Native AOT build + ZIP |
| `build.bat release` | Reuse | Run all | Fully tested Native AOT build + ZIP |
| `build.bat clean` | Rebuild | Run all | Clean rebuild + tested ZIP |
| `clean.bat` | Delete | None | Cleanup only; no compilation |

All commands pause at the end by default. Add `--no-pause` for automation
(aliases `/no-pause` and `-nopause` also work). CI always runs
`build.bat release --no-pause`. The fast path skips the source-contract regression
suite, managed prebuild and runtime self-tests, but still checks privacy, SDK and
NuGet safety, fonts, packaging, SHA-256 and the production updater's ZIP acceptance.
Do not distribute a fast build as a tested release.

The fixed delivery and cache directories are ignored by Git:

```text
publish/                    # Complete runnable Windows application
dist/                       # Versioned ZIP and its .zip.sha256
.build-cache/native/        # Independent, SHA-256-verified native output sets
.build-cache/vcpkg/         # Pinned port checkout, downloads and local ABI cache
.build-cache/downloads/     # Verified libde265 source archive
.build-cache/vendor-sources/ # Pinned local vendor SDK checkouts
.build-cache/hyphenation/   # Verified bundled language files
.build-cache/w/             # Disposable build work (locked trees retained)
source/keepassxccardprint/bin/ and obj/  # Incremental .NET intermediates
```

The native cache is keyed by the individual component's source and build recipe,
MSVC compiler/linker identities, Windows SDK, CMake, and compiler settings.
Missing or corrupt artifacts are rebuilt rather than reused. Completed cache
entries are promoted atomically; a failed build cannot commit a partial entry.
The XPS, video, libde265, vendor video/oneVPL and SRT/OpenSSL groups are independent.
The SRT target uses a repository-owned Release-only static triplet; host tools
retain the normal host triplet. The new target ABI requires a one-time rebuild.
A change to the SRT bridge can reuse vcpkg's ABI-keyed libsrt/OpenSSL packages.
All new caches stay inside this checkout and are removed by the existing clean
commands. Normal NuGet restore still runs once for the product (including its
security checks); publish continues to use --no-restore. Independent regression
projects retain their own restore. Native AOT relinks when application inputs
change; cached libraries do not remove that cost.

The resource scheduler budgets logical CPU threads against available physical
memory. Set `KPC_BUILD_THREADS` to a positive integer to lower that budget if
needed. On suitable hosts, isolated native workers overlap managed checks and
AOT compilation; low-memory hosts use sequential managed/native phases. MSVC
MultiToolTask and vcpkg receive bounded allocations. Native worker descendants
are terminated using a Windows kill-on-close job before temporary work is
removed. The budget is a scheduling heuristic, not a hard RAM or CPU limit.
The local fast mode uses faster ZIP compression, with the same payload and
updater validation; release/clean retain optimal compression.
The build prints CPU/RAM, the limiting CPU/RAM/user caps, the reason for
sequential or overlapping execution, per-lane allocations and the native queue.
If AOT and native builds cannot safely overlap, free RAM is measured again
before the native-only phase. Independent components use available lanes; each
completed lane immediately starts the next queued component.
The interactive console shows a live status table with elapsed time and the
last real output line for each component; it does not invent percentages.
GitHub Actions, redirected consoles and `KPC_BUILD_PLAIN=1` use prefixed
streaming output instead. The console and failure log tails explicitly use UTF-8,
including localized compiler errors. PowerShell progress-only serialization is
omitted from the console; errors and unrecognized records are preserved.
Full stdout and stderr logs for NuGet restore, managed compilation,
regression, Native AOT and each native cache miss are retained in
`.build-cache/logs/<build-id>/` even on failure; `clean.bat` removes them.
The final report retains per-stage durations and total wall-clock time
(overlapping stage times are not additive).

Each build clears only `publish/` and `dist/` before producing new delivery files.
`clean.bat` also removes the project's bin, obj and `.build-cache` trees; it never
runs compilation, `git clean`, clears the global NuGet cache, deletes tracked
files or removes repository `data/` or root patch files. Cleanup refuses reparse
points and personal data found in portable outputs. Close running executables
and resolve locked files if cleanup reports an error. The freed-size summary is
logical file size, not a measurement of physical disk allocation.

`run.bat` starts `publish/KeePassXCCardPrint.exe` directly.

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
NuGet and independent native-component, vcpkg binary, download and hyphenation
cache entries may be restored from the default branch. The NuGet cache key ignores
only the product version; package and restore inputs remain part of the key.
Only successful pushes to the default branch save reusable caches; pull requests
and draft-release jobs do not publish cache entries. The local per-component
fingerprints and hash checks still apply to restored native artifacts. Vendor SDK
Git checkouts are reused locally, not uploaded to Actions Cache.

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
