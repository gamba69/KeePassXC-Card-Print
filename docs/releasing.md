# Manually preparing a GitHub release

This repository deliberately uses a **manual release gate**. A tag does not
trigger a build, a draft does not trigger a build, and successful GitHub Actions
does **not** publish the release. The only supported binary target for now is
**Windows x64 Native AOT**. No installer, Linux build or macOS build is created.

## 1. Verify the source version

The sole application version is the `<Version>` in
`source/keepassxccardprint/KeePassXCCardPrint.csproj`.
For every patch, increment the final component and synchronize the version
lines in `README.md` and `docs/index.md` and the first release in `CHANGELOG.md`.
Review the guides, security policy, dependency notices and package contents.
Keep historical audit baselines intact. Run the Windows release checks.

## 2. Create and push the tag manually

Use three or four numeric components with an optional leading `v`. From the
reviewed source root in PowerShell, read the version directly from the project.

```powershell
$project = [xml](Get-Content 'source/keepassxccardprint/KeePassXCCardPrint.csproj' -Raw)
$version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim()
$tag = "v$version"
git tag -a $tag -m "KeePassXC Card Print $version"
if ($LASTEXITCODE -ne 0) { throw 'Tag creation failed' }
git push origin $tag
```

Alternatively, create the tag in the GitHub web UI. The prefix is optional,
but the version after removing the optional `v` **must exactly match** the
version of the `.csproj` at the tagged commit. Do not move or overwrite a
published version's tag.

## 3. Create a draft Release manually

On GitHub, open **Releases** → **Draft a new release**. Choose the **already
existing exact tag** (`vX.Y.Z` and `X.Y.Z` are different tag names), fill in
the release title and notes, and choose **Save draft**. Do not publish it yet.

## 4. Run the release workflow manually

Open **Actions** → **Build Windows package for existing draft release** →
**Run workflow**. Choose the default branch for the workflow and enter the
existing tag exactly. The workflow must exist on the default branch for its
manual Run button to be available.

The workflow:

1. Verifies that the exact tag exists and that its release is still a draft.
2. Checks out the tagged commit (not the current development branch).
3. Confirms that the tag version matches the project's version.
4. Downloads the required .NET SDK and NuGet dependencies, verifies bundled
   fonts, compiles the Windows XPS and video bridges and publishes Native AOT.
5. Runs all mandatory pre-AOT and native self-tests. Any failure stops the job.
6. Produces the portable ZIP and SHA-256 checksum, verifies their contents,
   then attaches **both** files to the existing draft.
7. Leaves the release as a **draft**; no auto-publication happens.

The job is deliberately configured not to overwrite existing release assets.
If an upload partially failed, inspect the draft, remove incomplete assets
manually and rerun the workflow. Never modify the tag to work around a failed
build. Draft releases are visible only to identities with repository push access.
The preflight job therefore requires `contents: write` to read the existing
unpublished draft; the final attachment job also requires `contents: write`.
The compilation job remains read-only. Neither preflight nor attachment
creates, moves, publishes, or deletes a tag or a release.

## 5. Inspect and publish manually

Check the build logs and every `[PASS]`/`[FAIL]` test entry. Download the ZIP
and verify the checksum locally. In PowerShell:

```powershell
# Use the project version from step 2 in the directory with both downloads.
$zip = "KeePassXCCardPrint-$version-win-x64.zip"
$expected = (Get-Content "$zip.sha256" -Raw).Trim().Split(' ')[0]
$actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
if ($expected -ne $actual) { throw 'SHA-256 mismatch' }
```

Extract to a clean folder and verify startup, the About version, opening a
**synthetic/test** KDBX, layout, preview, manual duplex, print calibration,
and the target printer(s) before publishing. Do not use genuine secrets in
screenshots or test reports.

Only after the manual acceptance checks, open the draft on GitHub and click
**Publish release**. The workflow does not perform this action.

## Package contents

The release contains two attached files:

```text
KeePassXCCardPrint-<version>-win-x64.zip
KeePassXCCardPrint-<version>-win-x64.zip.sha256
```

The ZIP contains the portable executable, any runtime native DLLs copied by
`.NET publish`, `KpcXpsBridge.dll`, `KpcVideoBridge.dll`, eight verified variable TTFs, their font
licenses, `LICENSE`, `THIRD_PARTY_NOTICES.md`, and `README.md`. The package
excludes user settings, KDBX data, debug symbols, test logs, source files and
build caches. The `.sha256` file uses the standard SHA-256 checksum format with
two spaces before the ZIP basename.

## Building locally

`build.bat` defaults to FAST: Native AOT with a verified ZIP/checksum in `dist/`
for local updates, without the full functional tests. Explicit `build.bat dev`
builds the managed application for UI work without packaging.
Use `build.bat release` for the full release test suite and verified ZIP/checksum;
`build.bat clean` forces a clean release rebuild. `clean.bat` only removes generated
output and caches. Double-clicking `build.bat` pauses after success **or failure**.
Automation can invoke `build.bat release --no-pause` (also accepts `/no-pause`
and `-nopause`), which exits immediately and preserves the exit code.
Only RELEASE/CLEAN write the tested application to `publish/`. FAST and
RELEASE/CLEAN replace `dist/` with the verified ZIP plus `.sha256` after
package acceptance. Do not distribute FAST as a tested release; explicitly
run RELEASE/CLEAN before distribution. DEV leaves both directories unchanged.
Local build outputs and completion markers stay in ignored `bin/` and `.build-cache/`.

Running `build.bat` locally never uploads files or creates a GitHub release.

## Bundled font requirement

The exact release tag must contain all eight variable TTFs in `fonts/`, the
matching eight OFL licenses in `fonts/licenses/`, and both manifests and
`FONT_SHA256.txt`. The Windows build verifies them locally and includes them
in the release ZIP. No font network download is part of the release procedure.
