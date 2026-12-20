# Security policy

## Scope

KeePassXC Card Print handles locally decrypted credential material for the
purpose of creating physical cards and exports. Its security depends on the
host machine, operating system, KDBX protection, printer, document handling
and the user's operational practices.

## KDBX access

Card Print uses the published KeePassXC.Kdbx package for authenticated database
access. The host handles hardware challenge-response. An interactive tracking
session retains the composite key until the session closes and active operations
release it. Managed strings and external buffers cannot be guaranteed erased.

Opening and previewing do not record output. Print tracking, archive identity
allocation, migration and clearing print data can **write to the source KDBX**.
Back up the database and avoid concurrent writers. Inspect uncertain writes
before retrying. See [output tracking](docs/kpc-output-tracking.md) and
[print data management](docs/kpc-print-management.md).

KPC-1 DATA recovery exports a separate new database. Protect unencrypted
archive codes as plaintext. Keep the recovery password apart from the cards.
See the [library security policy](https://github.com/gamba69/KeePassXC-Kdbx/blob/0.5.3/SECURITY.md).

## Protecting sensitive data

- Keep KDBX databases, key files and master passwords private.
- Treat printed cards, PDFs, raster exports, printer spool data and backup
  sheets as confidential.
- Use trusted printers. Printer firmware, printer queues and Windows spooler
  behaviour are outside the app's process and may retain job data.
- Use the app's copyable technical diagnostics rather than collecting memory
  dumps or account screenshots. Do not share unredacted personal paths or
  printer names if they identify your environment.
- Do not reuse exposed secrets; rotate credentials if a print job was lost or
  sent to the wrong device.

## Reporting vulnerabilities

Contact the project's maintainers privately through an appropriate security
reporting channel when one is available. Do not post a proof of concept with
real secrets in public issues. Explain the affected functionality, expected
security boundary, and steps to reproduce with synthetic data. There is no
public response-time or support guarantee stated in this source package.

## Storage summary

The application intentionally persists no decrypted passwords or OTP tokens
as app settings. Optional state can contain database/key-file **paths**,
entry UUIDs, hashed selection markers, print history and printer names. OS
spoolers and files created by explicit export actions are independent data
handling surfaces and must be secured by the user.

## Publishing repository content

See [Repository privacy](docs/repository-privacy.md) for the automated scanner,
Git exclusions, release-package checks and the limits of this review.
