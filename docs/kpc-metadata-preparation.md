# KPC-META/1 preparation layer (12.6.4)

> **Historical engineering record.** Versions, limitations and test results below refer to this milestone. For current operation see [archive printing](kpc-1-printing.md), [recovery](scanner.md#recover-an-archive) and [print tracking](kpc-print-management.md).

This is an intermediate development patch on 12.6.3, not completion of the 12.7 gate.
The metadata repository is exercised through the regression hosts. Existing print tracking and cloud configuration behaviour remain unchanged; no production source database is updated by this patch.

## Metadata candidate schema

Full keys begin with `KeePassXCCardPrint/v1/`. Values use source-generated JSON; unknown versions, object kinds, properties, duplicate keys and inconsistent references are refused. Identity binds the root UUID and independent database ID. Entry mappings bind entry UUID to opaque record ID. Operation objects hold ordinary print state and a previous-operation ID. A fork is a conflict, not last-writer-wins. Job objects retain the legacy print history fields. Migration markers reference imported events and jobs; a caller must explicitly confirm legacy ownership and retain the migration ID. No migration runs automatically.

Archive revisions, passports and physical cards are distinct immutable objects. Passports retain composition, compression/KDF parameters, salt/nonce and QR parameters; cards retain A/B fragment ranges. They are a basic recipe, not proof of physical output or safe exact re-encryption. No archive payload, password, derived key, ciphertext, GCM tag or plaintext verification digest is persisted. Actual output outcome, full presentation geometry, pending intent, exact reprinting and commit integration remain to be implemented. The registry validator requires complete prepared plans and does not implement later re-layout/RS structures.

## Candidate preparation

An explicitly supplied source fingerprint and validated namespace snapshot are checked against a fresh read, then additions are validated as a whole. KeePassXC.Kdbx 0.5.0 prepares and verifies a new encrypted sibling candidate; existing destinations are refused. Source file replacement is deliberately absent. The Windows read-sharing guard prevents ordinary writes/deletes during preparation, but releasing it is not a cross-process compare-and-swap. The source directory must be trusted. No automatic source replacement, migration cleanup, or history store cutover may occur until the actual commit protocol is qualified with KeePassXC and external sync clients.

## Regression

`KPC-META candidate preparation` is registered in the existing Regression/Workbench suite. The suite uses synthetic data only and includes strict schema checks, causal state conflicts, 10,000 deterministic shuffled independent mutation cases, legacy migration replay and an encrypted archive candidate round trip. Build and execute both Managed and Native AOT regression hosts on Windows. These tests do not establish cross-process commit safety, real KeePassXC merge semantics, or physical printing reliability. The 12.7 acceptance gate remains open.
