# Testing and build contracts

## Independent test hosts

See [`tests/`](../tests/README.md). Full release and clean builds run the
headless [`Regression`](../tests/regression/README.md) in managed and Native AOT
modes; DEV and FAST skip functional tests. The standalone interactive
[`Workbench`](../tests/workbench/README.md) is built and launched only on
request. It retains all 12 probes and physical camera/printer trials. Neither
host is part of the product project or release package. Existing self-tests of
the actual packaged executable continue unchanged.

## Mandatory tests in a release build

All modes perform source-level and applicable security checks. `build.bat release`
and `build.bat clean` also run managed pre-AOT smoke, independent regression hosts,
and the actual published Native AOT executable tests. CI requires these checks.
The build exits non-zero on a failure. RELEASE/CLEAN package only after the
self-tests pass. FAST also packages for local updates, without functional tests.
Every native package is checked for expected files, exclusions, decompression
integrity, SHA-256 and production updater acceptance before replacing dist/.
The tested executable and its runtime files live in `publish/`; successful
release archives and checksums are emitted to `dist/`. The build script also
checks the runner and GitHub Actions output paths to prevent layout regressions.

Each assertion is reported individually using the same format:

```text
[PASS] layout/0001: Windows host registered before card code
[PASS] layout/0002: bundled-font resources available
[PASS] mapping/001: default field loads
[PASS] vault/001: incorrect-key classification
[FAIL] layout/0003: <failing synthetic assertion label>
```

The example lines illustrate formatting; they are not a claim that the current
source has been built or that those are observed test results. A summary line
is in the same `[PASS]` format. An unexpected exception is a `[FAIL]` line.
Source-level architecture/branding/print checks also use `[PASS]` or `[FAIL]`
in the Windows build log.

## Self-test entry points

The published `KeePassXCCardPrint.exe` accepts the following command-line
switches. Each optionally takes a path for its text report:

```text
--self-test-layout
--self-test-mapping
--self-test-vault-errors
--self-test-xps
```

Layout assertions exercise synthetic cards, sheets, vector geometry, fonts,
cache behaviour, QR and duplex layouts, and the Windows XPS page builder.
Mapping tests exercise editor validation. Vault-error tests classify only
artificial KDBX errors; they do not open user files. The XPS test verifies a
synthetic page through the native Windows parser without submitting a job.

## Scope and limitations

A successful static audit does **not** prove that Avalonia/XAML compiles, that
Native AOT linking succeeds, or that a physical printer produces the correct
image. Those checks require the Windows toolchain and hardware. The only
valid end-to-end claim follows a Windows build, self-test log and manual
printer/GUI evaluation.

Do not weaken assertions to obtain a green build. Fix the tested contract or
update an assertion when the intended behaviour intentionally changes. Tests
must not log genuine passwords, user paths, KDBX contents or TOTP values.

## Documentation and preview regression checks

- Run the build preflight on the source tree. In a disposable copy, change only
  the README version and confirm that the build stops at the documentation check.
  Repeat separately for the Pages overview and the first changelog release.
- Use two synthetic records with different extra fields. Verify next, previous,
  duplex partners, decorative backs, the URL example and the all-fields scope.
- Check grouped text, a wrapped BitLocker key and TOTP text beside a QR on both
  sides. Compare preview and PDF. Scan a synthetic DATA set and reopen the new
  KDBX. See [scanner verification](scanner.md#verify-with-synthetic-data).
