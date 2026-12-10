# Headless regression

`run.bat` builds and runs the separate console host in managed and Native AOT
modes. Use `run.bat managed` or `run.bat aot` to select one mode. A nonzero exit
code is a failed build, process or test. The runner prints the actual process
exit code, report path and pass/fail/skip counts, and repeats failed assertions
next to the summary. Missing reports and unavailable exit codes fail closed.
The full product build (`build.bat release` or
`build.bat clean`) and CI invoke both modes; fast builds skip these checks.

Functional probes from `../common/` run automatically, including the fixed
Argon2id vectors, synthetic KDBX round-trip, CBOR, Brotli, AES-GCM/HKDF/SHA-256,
binary QR and existing scanner regressions, RS, compression and fragmentation.
The independent KeePassXC CLI compatibility gate is mandatory in both modes;
see [its test policy](../../docs/kdbx-12.3.5-cli-compatibility.md).
The repeated high-memory Argon2 benchmark (probe 10), camera and printer
checks remain in Workbench. No Avalonia desktop lifetime is
started; no real vault or camera profile is opened. The real release's existing
native-video, SRT and packaged-executable self-tests remain separate and intact.
The scanner regression in this test host does not exercise optional native
video DLLs, which the product's packaged self-test covers.

The runner uses the actual product project and its dependency graph with test-only
friend access, in isolated `obj/managed/` or `obj/aot/` build trees. The
production project has no test reference or special configuration. Reports and
synthetic fixture databases are in `obj/<mode>/results/`. Neither host nor
its results belong to the product ZIP. These tests are not a completed archive
protocol or an independent interoperability or physical reliability certificate.
