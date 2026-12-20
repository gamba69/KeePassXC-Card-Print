# KDBX dependency migration (12.3.0)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

Card Print uses `KeePassXC.Kdbx` 0.4.5 from NuGet.org, not a source copy or a
local package feed. The existing print projection, database selection, mapping,
preview and scanner are unchanged. Source databases are opened read-only.
Production archive-model expansion and creation of recovered KDBX files are
separate stages.

The existing `tests/regression/run.bat` / `run.ps1` regression harness and
Workbench now run the synthetic Card Print credential/projection checks in
`KdbxMigrationTests`. These exercise password-only and key-file-only unlock,
XML v1/v2, raw and hexadecimal key files, combined credentials, a software
challenge-response device, KDBX 3.1/4.0/4.1, projection, error classification
and source file hashes. The existing synthetic round-trip checks use the new
package and independently verify the standard KDBX 4.1 Argon2id identifier,
header end marker, SHA-256, header HMAC and encrypted block HMACs without
rewriting fixtures. The tests use only generated credentials.

The Windows hardware transport sends KeePassXC's standard 64-byte padded
challenge by default. The existing explicit LT64 preference still sends the
raw challenge. The library decides the appropriate KDBX 3/4 challenge seed
and key composition. No fallback guessing or temporary key file is used.
Actual hardware interoperability is not established by a software emulator.

For a release, run the ordinary managed and Native AOT regression suites,
the application build and the existing CI checks. Independent KeePassXC CLI
interoperability and real hardware acceptance remain part of the later
integration gate. The library's own tests are not a substitute for Card Print
integration coverage.
