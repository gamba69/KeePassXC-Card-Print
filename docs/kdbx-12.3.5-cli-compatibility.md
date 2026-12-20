# Independent KeePassXC compatibility gate (12.3.5)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

This is a test-only dependency. The product and its ordinary UI continue to use
KeePassXC.Kdbx via NuGet. No CLI binary, XML exporter or external process is
added to the product. The full build and GitHub Actions already run Regression
in managed and Native AOT modes. Both modes now require this compatibility
suite. Workbench exposes the same suite as an individual technology probe.
Fast builds do not run it.

## Test tool provisioning

`Publish-KpcTestHost` downloads the official KeePassXC 2.8.0 Windows x64 portable
ZIP using the existing verified-download helper. The expected SHA-256 is pinned
in source from the upstream GitHub release asset digest. The download is cached
under `.build-cache/compat-cli/`; cached archives are checked before each use.
Each isolated host receives a fresh extraction under `compat-cli/` in its own
publish directory. Nothing is installed system-wide. The product ZIP is not
changed. A missing archive, network error, hash mismatch, missing executable,
wrong version, CLI timeout or failed assertion fails the test, rather than
silently falling back to a system installation or reporting SKIP.

Upstream binary and license notices remain together in the extracted portable
archive. Upstream release: https://github.com/keepassxreboot/keepassxc/releases/tag/2.8.0

## Independent checks

- CLI creates a password-protected database, nested group, protected entry,
  attachment and a historical revision. Card Print reads it through its normal
  reader and detached archive, recovers it with a new master credential, and
  the CLI opens and exports the recovered database. The source hash is checked.
- CLI opens library-created KDBX 3.1, 4.0 and 4.1 fixtures, and opens their
  recovered KDBX 4.1 versions. Compare the independent XML export with the
  represented archive graph, including UUIDs, hierarchy, exact field names,
  values, protected values, history entries, attachment names and live bytes.
- ChaCha20/Argon2d and Twofish/Argon2id source fixtures, including generated
  passkey attributes, are checked in both directions. The output profile is
  still the fixed 12.3.4 AES-256/Argon2id profile.
- CLI creates a password-plus-key-file database, the library opens it with the
  combined key, and the recovered database is independently opened with the
  new password. Both source and key-file hashes are checked.
- CLI rejects a wrong master password and a truncated database; the original
  valid output still opens and its hash remains unchanged.

All inputs are generated synthetic fixtures. Passwords are delivered by stdin,
not command arguments or environment variables. Child processes have redirected
streams, no interactive window and a per-command deadline. XML output is parsed
in memory and never written to disk or included in test reports. Test attachment
exports and key files contain only synthetic data, reside in the isolated
results work directory and are removed with it on normal completion/failure.
KeePassXC creates read-only key files; cleanup removes that attribute only from
the generated combined key after the interoperability checks. A separate
read-only fixture cleanup regression checks this behavior. Cleanup errors fail
the suite and retain any preceding assertion failure.
The existing test hosts report structural PASS/FAIL labels, not raw CLI output.

## Scope and residual limits

KeePassXC's own XML export normalizes some optional empty standard fields and
orders siblings independently; the tests compare represented values and UUID
membership rather than XML byte equality. The KDBX 4 XML export does not include
an attachment pool, so live bytes are independently verified with
`attachment-export`; the CLI has no equivalent history-attachment export.
Historical attachment names are checked externally and their bytes remain
covered by the internal round-trip tests. Protected fields are verified via
`ProtectInMemory` on export; the external gate does not certify every protection
bit, optional XML marker, timestamp or unsupported extension. The earlier typed
model regression remains mandatory and unchanged. The physical YubiKey and real
WebAuthn login remain separate acceptance checks, not certified by the CLI.
