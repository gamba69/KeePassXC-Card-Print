# Test infrastructure

- `common/`: shared synthetic probe sources, test-side build infrastructure.
- `regression/`: independent headless console project. Run `run.bat`.
- `workbench/`: independent interactive Native AOT project. Run `build.bat`, then `run.bat`.

Dependency direction: the two test hosts reference the product project and share
common test code. The product project does not import, compile or reference
any test file. The test command line alone injects `TestAccess.targets` into an
isolated build of the product reference assembly to access its internal scanner
and platform APIs without making them public. `--artifacts-path` keeps those
assemblies apart from ordinary product outputs. No reflection bypass or relaxed
AOT/trim diagnostics are used. The test scripts use the checkout build mutex;
full build orchestration calls the regression runner while holding that mutex.
The product's existing hyphenation cache may be reused; test binaries and reports
are never placed in product `publish/` or `dist/`.

Existing product CLI self-tests verify the actual packaged Native AOT executable;
those are retained. New functional probes run in Regression and can be invoked
from the GUI in Workbench. Physical trials and large benchmarks are manual.
