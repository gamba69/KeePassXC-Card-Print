# Changelog

## [13.1.10] - 2026-12-20

- Update the README, site, workflow and technical guides for archive printing and recovery, print tracking, scanner operation, mapping and privacy. Check documentation versions against the project before building.

## [13.1.9] - 2026-12-20

- Keep the current-entry mapping list and URL preview in sync with card navigation and duplex sides. Retain the selected field when available.

## [13.1.8] - 2026-12-19

- Render the card and safe in the preview selector and its menu using FluentIcon Payment and Vault. Remove the temporary geometry bindings and retain the existing build checks.

## [13.1.7] - 2026-12-19

- Use the existing Fluent card and vault artwork for ordinary and archive preview modes. Show matching icons beside localized menu labels and keep the radio selection indicator visible.

## [13.1.6] - 2026-12-19

- Distinguish ordinary card selection, single-card view and side flipping with separate Fluent icons in both preview toolbar orientations. Keep the selected state for the reverse side.

## [13.1.5] - 2026-12-19

- Keep existing hyphens at the end of wrapped BitLocker recovery key and UUID lines. Prefer complete groups for two-line fitting and narrow columns. Add regression checks for exact reconstruction and measured widths.

## [13.1.4] - 2026-12-19

- Generate a deterministic synthetic password for the grouping regression test at runtime, preserving automatic grouping, zero marking and the partial final group. Keep repository privacy guard rules unchanged.

## [13.1.3] - 2026-12-19

- Replace quantized Unicode separators in passwords and grouped ordinary fields with exact fractional-space geometry. Measure and draw all grouped values (including OTP, recovery codes and phone numbers) at the same canonical font size using actual shaped glyph advances. Preserve fit modes and explicit field overrides, make the technical preset inherit global spacing, and cover actual paint positions, wrapping and continuous increments in regression tests.

## [13.1.2] - 2026-12-19

- Fix overlapping OTP text and QR codes when a field-level left/right placement differs from the template setting. Use the same resolved position for the QR and its text column in preview and print. Add rendering and hit-geometry regression tests for grouped and ungrouped OTP values.

## [13.1.1] - 2026-12-18

- Complete the DATA recovery editing workflow with isolated working field projections, explicit group/icon conflict choices, revision-safe export and bounded conflict tracking. Preserve authenticated originals and all archived binary data; extend new-file round-trip and adversarial recovery regression coverage.

## [13.1.0] - 2026-12-18

- Introduce RAM-only KPC-1 DATA recovery sessions, exact binary routing, bounded fragment assembly, explicit authentication, revision selection and verified new-file KDBX export. Preserve ordinary scanner results and isolate calibration and unsupported archive packet types. Add recovery regression tests; full recovery acceptance remains pending.

## [13.0.8] - 2026-12-18

- Preserve the DATA card-type badge on decorative archive reverses. Use the same header measurement, drawing and hit regions; honor the template badge and header visibility settings without creating another QR fragment.

## [13.0.7] - 2026-12-18

- Render archive backs without DATA using the shared empty-reverse design, including safe physical card identity and optional header/footer, while honoring explicit blank backs and anonymization. Expose shared reverse design settings in the archive template editor. Persist explicitly changed archive print preferences across vaults and restarts, without storing credentials, derived keys or archive payloads. Add rendering and settings round-trip regression coverage.

## [13.0.6] - 2026-12-18

- Decouple printed custom icons from optional binary archive contents. Preserve the active archive entry and face when repartitioning or changing duplex layout, report the actual duplex mode, and cover icon exclusion and both DATA faces with regression checks.

## [13.0.5] - 2026-12-18

- Bind archive preview scenes and counters to the current physical layout, isolate cache generations across queued rebuilds, and render the heading, physical card identity and record-local fragment numbering from the actual DATA face. Omit the database root from visible archive group paths without changing recovery metadata. Add multi-record and duplex regression checks.

## [13.0.4] - 2026-12-18

- Integrate CloudTransport 2.1 operation updates into cloud activity and add cancellable read-only connection diagnostics with retained step results and per-operation statistics. Keep write verification and destination approval separate. Restore idle status after cancelled verification/authentication; preserve uncertain-write handling. Extend regression coverage.

## [13.0.3] - 2026-12-18

- Remove the obsolete preview toolbar docking setting entirely, preserving automatic docking and the existing first-release configuration guard. Verify that unknown settings are ignored on load and omitted on save.

## [13.0.2] - 2026-12-18

- Restore automatic preview toolbar docking based on available width, ignore legacy forced-side settings, and align every command in the vertical toolbar to a consistent width. Preserve the single toolbar, print geometry and preview state. Extend adaptive layout regression checks.

## [13.0.1] - 2026-12-18

- Require explicit demo loading for synthetic template previews, clear samples on source changes, theme history tables and Fluent toolbar states, and refresh package references and build checks.

## [13.0.0] - 2026-12-17

- Upgrade KeePassXC.Kdbx to 0.5.3 and KeePassXC.CloudTransport to 2.0.5. Route configuration sync, connection diagnostics, login and reset through the managed cloud connection API. Use the library's Proton process runner and verified CLI installer; retain existing configuration and archive formats. Do not replay ambiguous remote mutations.

## [12.7.24] - 2026-12-16

- Stabilize output tracking: stop new output on a known unresolved commit conflict or orphan inflight backup, validate the exact pending slot when pinning the prior fingerprint, ignore blank physical sides, and preserve the last measured part set when excluding a record from tracking. Index archive identity checks by entry UUID. Add adversarial regression scenarios and record the remaining acceptance risks before the transport upgrade.

## [12.7.23] - 2026-12-16

- Audit print tracking: revalidate persisted archive identity before output, release a newly pinned pending operation only after a proven deferred write, and keep repeated manual status changes idempotent. Extend regression coverage for blocked writes, stale archive identity, and isolated print jobs. Document acceptance limits.

## [12.7.22] - 2026-12-16

- Add explicit legacy migration, current-state history and print tracking controls, verified metadata removal, and explicit pending resolution. Exclude legacy tracking from new configuration archives and ignore its restoration.

## [12.7.21] - 2026-12-16

- Add machine-local DPAPI-protected verification keys, domain-separated HMAC freshness tags for ordinary source projections and exact archive CBOR, and current/stale/unverified record filters. Preserve print evidence and prevent verification from authorizing nonce reuse.

## [12.7.20] - 2026-12-16

- Restore the three-column application footer contract. Group print tracking and cloud activity in the existing activity cell, retaining the contiguous database details and right-aligned version.

## [12.7.19] - 2026-12-16

- Guard Windows-only output tracking operations inside background delegates to satisfy CA1416 in Managed and Native AOT builds. Keep platform analysis and pending protection enabled.

## [12.7.18] - 2026-12-15

- Connect actual print and export results to compact KDBX tracking, with durable output reservation, bounded pending, identity admission and status feedback. Keep legacy history read-only; unknown verification remains unknown until the verification-key audit.

## [12.7.17] - 2026-12-15

- Adopt optimistic local KDBX metadata writes with a single fresh retry on a pre-replacement source change. Persist the expected prior encrypted fingerprint in the protected pending slot; preserve the actual replaced file and refuse automatic replay after a detected late race. Use the default policy in the authenticated identity session; no TxF or external process polling.

## [12.7.16] - 2026-12-15

- Mark the intentionally incorrect access-test credential as a synthetic fixture, consistent with the existing repository privacy policy. Keep the negative authentication test and privacy guard unchanged.

## [12.7.15] - 2026-12-15

- Bind metadata operations to the authenticated open source, reacquire factors on demand, and provision stable archive IDs through durable identity-only pending and verified commit.
- Add source membership, external lock, clone, stale source and retry regression cases. Production write access remains unqualified and disabled.

## [12.7.14] - 2026-12-15

- Use source-generated JSON metadata mode for pending deltas to preserve null byte arrays; keep strict 32-byte verification and replay validation. Add independent JSON token, CBOR and nested delta regression checks.

## [12.7.13] - 2026-12-15

- Compare pending object values structurally, independently of JSON representation; retain strict replay and conflict checks.
- Identify rejected metadata invariants and individual commit regression stages; add CBOR/JSON roundtrip and mismatched replay tests.

## [12.7.12] - 2026-12-15

- Pin the verified recovery backup during replay and recheck encrypted source/backup bytes before rotation; retry only transient Windows sharing violations.
- Distinguish the exact commit/replay stage and safe error code in regression failures. Verify the interrupted replacement, wrong-backup rejection, exact backup bytes and idempotence independently.

## [12.7.11] - 2026-12-15

- Read fresh filesystem attributes after creating the ACL-protected pending directory; retain rejection of real reparse points.
- Cover first read, first save and reopening of a previously absent pending directory in the Windows regression host.

## [12.7.10] - 2026-12-15

- Load compact KDBX print metadata read-only and distinguish unavailable metadata from an absent state.
- Add bounded current-user protected pending deltas, conditional reconciliation and an offline-only verified replacement primitive with an encrypted previous backup; no production write-access qualifier is enabled yet.
- Add synthetic replacement, replay, conflict, protection and failure-injection regression coverage. Live print outcome integration remains deferred.

## [12.7.9] - 2026-12-15

- Accept explicit informational metrics in headless regression reports without counting them as test results. Keep strict failure, exit-code, malformed-row and duplicate-name validation.

## [12.7.8] - 2026-12-15

- Compact the shared preview toolbar to 11/10 commands, with a current-representation menu, single side and zoom toggles, and persistent docking preference in preview settings.
- Mark every preview flyout with a consistent Fluent chevron; retain print/export/help, separators, adaptive docking and keyboard zoom shortcuts.
- Use icon-only start/stop/cancel/retry camera controls and a combined scanner zoom preset without removing manual zoom.

## [12.7.7] - 2026-12-15 (development candidate)

- Automatically calculate live archive and mixed output from selected records, template defaults and session print overrides; remove the mandatory prepare step.
- Reuse a bounded in-memory sealed-revision cache and a temporary recovery-key context. Invalidate output on source, selection, protection and layout changes; publish only current results.
- Preserve actual preview on template edits and Ctrl navigation. Keep print settings separate from preview settings and retain the existing template/scanner layout.
- Keep immutable leased print plans and existing KPC-1 encoding; add source guards and regression tests for the new lifecycle.

## [12.7.6] - 2026-12-15 (development candidate)

- Separate preview-only controls from print settings in the shared toolbar. Retain existing preparation, paper, archive and print bindings pending the automatic-plan refactor.
- Add shared theme-aware group dividers in card/template preview and scanner preview. Rotate dividers with the card toolbar and keep scanner rules attached to visible groups when wrapping. Adjust adaptive docking for the new print-settings button.

## [12.7.5] - 2026-12-15 (development candidate)

- Audit ordinary and archive template preview state transitions. Provide the same actual/sample selector, independent archive sample card/side/sheet navigation, and representation-aware Ctrl hit routing for shared and mixed-sheet elements. Keep actual jobs immutable on template and density edits; clicking the current print mode exits a sample without discarding the prepared archive.
- Keep synthetic preview and real print state isolated. Lease both actual and sample plans during worker rendering and prefetch; retain previous frames and the existing transition preferences. Correct caption font size handling and invalid-sheet fallback.
- Extend navigation, sheet, hit-kind, sample isolation and ownership checks. This remains a development candidate, not completion of the 12.7 persistence specification.

## [12.7.4] - 2026-12-15 (development candidate)

- Separate open archive captions below the common header from the QR technical strip. Use the existing footer date cell for the optional record modification date. Share URL source selection, formatting and domain-prefix rules with ordinary cards, after filtering protected and excluded fields. Apply the same mapping to isolated samples and prepared jobs; preserve binary archive data. Update the preview guard and geometry tests.

## [12.7.3] - 2026-12-15 (development candidate)

- Update the build-time template preview guard for conditional retention of isolated synthetic archive frames. Preserve selected-record, cancellation, scene-clearing and print/export restrictions. Add explicit checks for the independent synthetic sample path. No production preview behavior changed.

## [12.7.2] - 2026-12-15 (development candidate)

- Keep the preview toolbar command groups visible in the archive template editor; disable real-job controls without collapsing the layout. Use the actual visible duplex group for adaptive docking.
- Retain the last completed synthetic archive sample during debounced rebuilds and failures. Crossfade completed samples using the existing delayed-rebuild animation policy and duration, with independent scene ownership and cancellation.
- Test scene replacement, rapid updates during a fade, disabling animation, and releasing both frames.

## [12.7.1] - 2026-12-15 (development candidate)

- Render an independent synthetic archive-card sample in the template editor, even without a vault or a prepared print job. Update optional captions and QR layout from the current template immediately.
- Keep the real prepared archive immutable; prevent printing, sheet navigation and actual job controls from operating on the sample. Clarify the distinction between the sample and the printable archive in Russian, Ukrainian and English.
- Add coverage of every combination of the four archive caption toggles, using the actual archive plan and renderer.

## [12.7.0] - 2026-12-15 (incomplete development candidate; not a release)

- Introduce a bounded compact KPC-META/1 state codec and pure current-state mutations. Use binary IDs, snapshot-local indexes, shared profiles, field-name tables and adaptive part sets.
- Upgrade KeePassXC.Kdbx to 0.5.1 for verified conditional Add/Replace/Remove candidate preparation; provide explicit conversion of the experimental metadata schema.
- Add synthetic serialization, conflict, deletion, migration and size probes. No live source replacement, pending integration or new print-tracking UI is activated by this candidate. Complete the remaining 12.7 acceptance requirements before release.

## [12.6.21] - 2026-12-14

- Provision verified bundled fonts and licenses beside isolated managed and Native AOT test executables. Reuse unchanged resources and check destination hashes. Report missing font resources before archive rendering tests; preserve all existing round-trip checks.

## [12.6.20] - 2026-12-14

- Mark the archive template regression credential as a synthetic fixture using the existing repository privacy convention. Preserve all privacy checks and archive regression assertions.

## [12.6.19] - 2026-12-14

- Unify ordinary and archival card dimensions, header/footer, palette, frame and duplex defaults. Preserve archive scope and mandatory physical identifiers. Measure shared header and footer before fragmentation.
- Replace the artificial archival sample with the existing demo corpus backed by a real synthetic archive source. Existing archive jobs remain immutable until explicitly prepared again.
- Ignore retired archive-only appearance keys in existing templates; keep common values authoritative and retain strict editor/JSON/test contracts.

## [12.6.18] - 2026-12-14

- Include the archive template help provider in appearance tooltip coverage and Russian descriptions. Preserve strict coverage and detailed-tooltip checks; report offending keys and verify archive help in all three languages.

## [12.6.17] - 2026-12-14

- Correct archive title ownership in layout self-tests and assert exact field membership and order for every archive editor section, including shared print layout settings. No production layout or validation changes.

## [12.6.16] - 2026-12-14

- Synchronize the appearance descriptor capacity and runtime registry guard with the 220 persisted and editable properties. Preserve all preflight and Native AOT checks.

## [12.6.15] - 2026-12-14

- Complete DATA archive template controls for archive contents defaults, visible captions, typography, colors, margins and side pairing. Keep shared sheet geometry and mandatory identifiers.
- Use template defaults in archive preparation; keep passwords and job-specific overrides transient. Anonymization suppresses optional visible data, and protected or excluded fields are not added as optional captions.
- Add a synthetic archive template preview and reserve caption space before selecting a safe QR profile. Calibration rendering and KPC-1 wire format are unchanged.

## [12.6.14] - 2026-12-14

- Serialize configuration snapshots and atomic local writes; skip unchanged files, use delete-sharing reads and retry transient Windows access and sharing failures.
- Pause cloud file notifications while exiting and distinguish local save failures from cloud validation and synchronization failures. Preserve strict local save failure handling, retry and cancel actions, and confirmed cloud exit semantics.
- Add configuration file regression coverage for unchanged writes, create-only behavior, retries, size limits, concurrent readers, blocked replacement, cleanup and strict cloud UI validation.

## [12.6.13] - 2026-12-14

- Fix Windows PowerShell 5.1 build timing history array enumeration and recover from invalid history without losing the current summary.
- Add a timing history regression contract for empty, single-row, multi-row and invalid JSON records.

## [12.6.12] - 2026-12-14

- Default to Native AOT FAST builds with the standard ZIP and SHA-256 for local updates; keep managed DEV explicitly selectable for UI-only work.
- Retain source, SDK, dependency, privacy, archive and production updater acceptance checks while skipping the full functional suite in FAST.
- Stage and verify the complete package before replacing dist/, retaining the prior distribution on build or validation failure.

## [12.6.11] - 2026-12-14

- Make incremental managed DEV the default local build; retain an isolated Native AOT FAST mode and keep release/clean fully tested and packaged.
- Preserve source/privacy/security checks, verify and reuse compatibility CLI extraction and unchanged resources, and report per-mode build timings.
- Launch only a completed fixed output, without overwriting the release distribution during local development.

## [12.6.10] - 2026-12-14

- Separate editable numeric drafts from applied template values in the shared ordinary/archive appearance editor; preserve empty, partial, signed and decimal input without caret-disrupting normalization.
- Apply valid drafts to the live preview after a 500 ms pause; commit on Enter or focus loss, discard unapplied input on Esc, and keep compact mouse and keyboard steppers responsive.
- Highlight invalid drafts, preserve read-only presets and automatic modes, flush valid drafts before saving or creating a template, and reject invalid saves.
- Add offline numeric draft regression cases; add Enter/Esc handling to the existing mapping steppers; retain print layout contracts.

## [12.6.9] - 2026-12-14

- Show a single mode-independent database and selection placeholder before the ordinary, archive or mixed print preview; retain the saved representation and explicit template sample preview.
- Open the database using the existing credential workflow and show archive preparation only after the common prerequisites are satisfied.
- Add regression coverage for all three representation modes and the template sample exception.

## [12.6.8] - 2026-12-14

- Show contextual archive preview instructions for database opening, record selection, preparation, cancellation, errors and export; hide unavailable prepare actions in the empty preview.
- Reuse the normal database opening and credential workflow, retain the persisted print representation, and move the storage notice into the archive setup dialog.
- Add regression checks for archive preparation state precedence and the default/persisted representation contract.

## [12.6.7] - 2026-12-14

- Restore the mapping restriction help visibility binding required by the existing UI preflight; render archive notices through their own visibility predicate in the shared settings-card template.
- Verify that mapping help and archive help are mutually exclusive and that empty archive notices stay hidden. Keep all existing build checks enabled.

## [12.6.6] - 2026-12-14

- Use the ordinary template editor's shared settings cards, Fluent headings, wrapping layout, numeric spinners and localized field help for all archive template sections.
- Keep the four existing archive appearance keys and bounds; present the same shared fields in General, Data cards and Print and layout without duplicate ownership.
- Present deferred archive sections as consistent informational cards without introducing unfinished controls. Add shared grouping, notice and localization regression checks.

## [12.6.5] - 2026-12-13

- Label the metadata regression fixture credential with the approved SYNTHETIC prefix; keep the round-trip and metadata leakage assertions intact.
- Preserve repository privacy validation without exceptions or rule changes.

## [12.6.4] - 2026-12-13

- Upgrade KeePassXC.Kdbx to 0.5.0 and add the KPC-META/1 preparation layer for the upcoming 12.7 milestone.
- Add strict append-only metadata parsing, stable identity, causal print status projection, legacy import planning and immutable archive card/recipe objects.
- Prepare verified encrypted candidates on synthetic databases; never replace the source. Live print tracking remains on the existing 12.6 storage path until commit coordination is qualified.
- Add regression scenarios including 10,000 deterministic merge/replay cases and an encrypted archive candidate round trip.

## [12.6.3] - 2026-12-12

- Build archive QR vector contours with SKPathBuilder instead of obsolete SKPath.AddRect, preserving exact geometry and winding fill.

## [12.6.2] - 2026-12-12

- Draw archive QR modules as one winding-filled vector path to avoid independently composited module edges in PDF/XPS. Keep exact geometry and quiet zones.
- Use up to 600 DPI and disable PDFium vector-path smoothing in Maximum scan sensitivity, within the existing 5500-pixel page limit; keep normal PDF rendering unchanged.
- Add all 30 calibration combinations to PDF module-fidelity checks at both render resolutions; extend end-to-end PDF decoding to text profiles and report failing profile, result count and scanner diagnostics without payloads.

## [12.6.1] - 2026-12-12

- Register all four archive appearance settings in the descriptor, group ownership and RU/UK/EN help registries; synchronize the 197-property build and runtime contracts.
- Add archive appearance default, bounds, read-only and JSON round-trip regression checks. Report missing keys and duplicates in the appearance preflight.

## [12.6.0] - 2026-12-12

- Add explicit in-memory archive print jobs, balanced DATA fragmentation, binary QR physical layout and common vector/PDF/raster rendering.
- Enable archive and combined previews, with selection, encryption, anonymized captions and independent archive geometry in templates.
- Keep card identities fixed within a prepared job, prevent invalid duplex submission and keep archive sides out of ordinary print tracking.
- Add five physical QR density profiles, independent application/archive settings, and synthetic text/binary M/Q/H calibration printing and scanner results.
- Add automated layout, QR round-trip, sheet/PDF, security and cancellation tests. Physical print and camera acceptance remain pending.

## [12.5.1] - 2026-12-12

- Correct the KPC-1 recovery fixture: entry/group/history custom-data timestamps are not writable in KDBX 4.1. Keep strict compatibility and semantic verification enabled.
- Add separate archive preservation and export-refusal tests for unsupported custom-data timestamps and subsecond dates; report structural KDBX writer codes and issues on test failures.

## [12.5.0] - 2026-12-12

- Add the independent KPC-1 archive core: explicit source/record identities, per-record selection, typed deterministic CBOR, bounded Brotli envelopes, Argon2id/HKDF/AES-GCM, and binary packet framing/validation.
- Add single-record recovery through the existing verified KDBX writer, without changing source databases or enabling unfinished archive UI controls.
- Register extensive managed/Native AOT Regression and Workbench tests, independent Python-generated wire vectors, malformed/tampered input, randomized cases and KeePassXC CLI recovery checks.
- Document the exact core schema, security boundaries and deferred paper-layout, scanning, redundancy and history work. Expose existing cryptography and CBOR dependencies in About.

## [12.4.9] - 2026-12-12

- Add matching preview help buttons and localized gesture reference dialogs for cards/templates and video scanning, including Ctrl interactions, navigation and zoom.

## [12.4.8] - 2026-12-12

- Group video preview zoom controls around the current scale and add template-style Fit and 1:1 presets.
- Explain the search-region reset button and show its tooltip even when disabled.

## [12.4.7] - 2026-12-11

- Preserve decoder optimization reports across measurement revisions and expose saved measurements independently of the active camera fingerprint or stream format.
- Warn about previous measurement revisions and unreadable report stores; provide explicit, guarded linking of historical reports without silently assigning them to another camera.
- Preserve prior measured values after unsuccessful compatibility checks and retain a local backup when replacing the report store.
- Log report lookup and stream matching diagnostics without camera credentials or addresses.

## [12.4.6] - 2026-12-11

- Add independent in-memory, newest-first scanner event journals, with a shared collapsible and resizable technical panel, persistent local layout and no scanned secrets.
- Record source, transport, decoder and recognition events; use sustained quality transitions with hysteresis rather than per-frame logging.
- Reduce the default measurement tables to 12 network-camera, 9 local-camera and 7 static-source metrics; preserve full measurements, graphs and percentile windows, and remember the details switch.

## [12.4.5] - 2026-12-11

- Fix a local variable name collision in the scanner result ownership regression test (CS0136); no production behavior changes.

## [12.4.4] - 2026-12-11

- Split scanning into Camera, QR codes and Archive workspaces using shared switches; keep the existing video host and camera lifecycle independent of inner navigation.
- Keep recognized application QR results in a bounded, deduplicated memory-only list with inline details and explicit copy, save and browser actions; preserve QR quality and TOTP updates.
- Distinguish continuous visibility from a new scan, including confirmed misses and explicit rescans. Prepare the archive workspace without implementing archive decoding or recovery.

## [12.4.3] - 2026-12-11

- Use shared compact workspace switch buttons for template and history navigation.
- Match history list and empty states to the existing themed mapping table surface, including light and dark themes.

## [12.4.2] - 2026-12-10

- Add independent Standard / Archive template editor navigation with seven archive sections and inactive feature placeholders; retain ordinary template editing and persistence.
- Move print history to a dedicated main workspace with Jobs, Cards and Groups, and selected-job details. Keep the current KDBX ledger format and scope.
- Persist workspace selections locally, preserve main-tab navigation and adjust the preview toolbar docking after removing its history button.

## [12.4.1] - 2026-12-10

- Fix the Avalonia 12 archive settings placeholder by using TextBox.PlaceholderText instead of the obsolete Watermark property.

## [12.4.0] - 2026-12-10

- Add persistent Standard / Archive / All print representation modes to the existing preview toolbar, with the same button dimensions and adaptive docking.
- Prepare the archive print settings and preview placeholders without enabling unfinished archive generation. All mode retains standard preview but cannot print or export an incomplete job.
- Show physical-sheet totals independently of duplex sides; retain the existing print history until its dedicated workspace is introduced.

## [12.3.6] - 2026-12-10

- Fix independent CLI fixture cleanup on Windows: KeePassXC generates read-only key files. Remove the read-only attribute only from the generated test key after all checks, test cleanup explicitly, and retain the original assertion failure if cleanup also fails.

## [12.3.5] - 2026-12-10

- Add mandatory independent KeePassXC CLI interoperability regression for source reading and recovered KDBX, with a pinned test-only portable executable, verified provisioning and isolated synthetic fixtures.
- Check both managed and Native AOT modes through the existing full build and CI; no dependency or UI change in the production application.

## [12.3.4] - 2026-12-10

- Add a detached-source KDBX recovery writer with explicit new credentials, KDBX 4.1, AES-256 and Argon2id. Reopen encrypted staging output and compare the complete represented model before a non-overwriting commit. Refuse incompatible or ambiguous data without silent conversion.
- Add managed and Native AOT recovery regression scenarios for full round-trip fidelity, format conversion, credentials, cancellation, tampering, destination conflicts and cleanup.

## [12.3.3] - 2026-12-10

- Capture a detached, in-memory KDBX source model with exact field names and protection, hierarchy, stored metadata, attachments, history, custom icons and explicit opaque-content flags. Keep the existing print projection and source read-only.
- Release the archive snapshot when the vault closes or is replaced; zero its owned binary buffers. Add automated typed-source and read-only regression checks in managed and Native AOT hosts.

## [12.3.2] - 2026-12-10

- Update System.Formats.Cbor to 10.0.16 to address CVE-2026-128145 (GHSA-jhxf-6qff-p2jg). Retain .NET 10 and the existing NuGet vulnerability audit policy.

## [12.3.1] - 2026-12-10

- Mark the synthetic KDBX migration entry password with the repository-approved prefix in both fixture creation and assertions; retain the privacy guard unchanged.

## [12.3.0] - 2026-12-10

- Replace the KDBX dependency with the published KeePassXC.Kdbx 0.4.5 NuGet package and preserve the existing read-only Card Print projection.
- Use the library's key-file parser, disposable composite keys, challenge-response provider, authenticated security settings and structured error codes. Remove private-field access and duplicate production header parsing.
- Apply KeePassXC USB challenge padding in normal mode and retain the explicit LT64 preference. The library handles KDBX 3 and 4 challenge composition.
- Migrate synthetic round-trip tests to the new library, verify standard headers and HMACs without rewriting files, and add automatic Card Print credential/projection regressions using a simulated hardware key. Physical device and independent KeePassXC checks remain separate.
- Update About, localization and dependency notices. Production recovery writing and the full archive model are outside this migration.

## [12.2.76] - 2026-12-10

- Start the saved camera decoder on the first random-access picture using known stream parameters and a provisional compatible saved report when metadata is incomplete. Confirm actual format and cadence without reopening an unchanged decoder, preserve CPU fallback, and fall back on a configured GPU picture timeout with continuing packet ingress.
- Distinguish restart, reset, recommendation, optimization, remaining tests, diagnostics and stop/close with separate Fluent action icons.

## [12.2.75] - 2026-12-10

- Use consistent Fluent icons for stability settings, component management, diagnostics and reset actions. Replace stock stability-policy numeric spinners with compact template-editor-style fields, with range validation, keyboard stepping and hold-to-repeat. Fit the criteria dialog to its content.

## [12.2.74] - 2026-12-10

- Place network camera settings actions together below the FFmpeg version, compact recognized QR quality into two aligned columns, and unify result dialog action icon sizes and spacing. Hide empty operation feedback until needed.

## [12.2.73] - 2026-12-10

- Differentiate QR search strategies: one lightweight multi-code pass for Fast, lightweight first with thorough fallback for Adaptive, and full recovery passes for Maximum. Reset recognition-only telemetry and invalidate in-flight scans on mode changes. Bump decoder measurement revision for the changed Fast workload.

## [12.2.72] - 2026-12-10

- Unify camera selector action buttons using the shared square preview-tool style and equal Fluent icon sizes; collapse unavailable tools without leaving extra gaps.

## [12.2.71] - 2026-12-09

- Remove the redundant transport-library label from the scanner source overview; keep decoder details, reconnect counts and technical journal information.

## [12.2.70] - 2026-12-09

- Use short-window measured frame cadence for dashboard FPS and a narrower FPS graph scale; keep five-second journal rates unchanged. Smooth the video-delay card and its history with a trailing one-second median while preserving the selected component and raw detailed statistics.

## [12.2.69] - 2026-12-09

- Show one video-delay card using the maximum of measured demux-to-preview processing time and relative presentation lag; retain all three individual timings in the measurement table. Match native decoder output to ingress PTS, reset timeline on discontinuities, and preserve the dominant component during historical graph inspection. Missing measurements stay unknown; this is not absolute capture-to-screen latency.

## [12.2.68] - 2026-12-09

- Inspect individual scanner trend graphs by hovering: freeze the graph snapshot, show the nearest original measurement and its time, mark the selection, and resume live display on exit without interrupting statistics. Missing data stays unknown.

## [12.2.67] - 2026-12-09

- Fit decoder setup to visible content with a screen-bounded scrolling body and no empty progress area.
- Use bold underlined sortable header text on hover and keyboard focus without background highlighting; always place the Fluent sort indicator after the label.

## [12.2.66] - 2026-12-09

- Remove button-colored header backgrounds and hover/pressed highlighting from shared sortable tables; isolate header controls from Fluent button chrome, retain keyboard focus and align numeric column labels with their values.

## [12.2.65] - 2026-12-09

- Measure local preview latency with a high-resolution monotonic clock and retain fractional milliseconds throughout the dashboard and video journal.
- Preserve the full 30-second diagnostic history at normal video frame rates, render dense trends without opaque bands, show measured extrema, and distinguish missing intervals and stale readings from actual measurements.

## [12.2.64] - 2026-12-09

- Unify sortable decoder and hyphenation table headers: flat, non-highlighted surfaces, fixed-size Fluent sort indicators and subtle text-only hover feedback.

## [12.2.63] - 2026-12-09

- Reorder camera tools, use consistent Fluent Pulse optimization icons, and add numeric sorting to hardware, software and diagnostic decoder tables with details below.
- Show estimated remaining trial and total time; expose provisional winners and permit manual assignments during an active benchmark without switching its decoder.
- Add local configurable stability criteria and optional short screening, extending close results and retaining full finalist confirmation.
- Improve live graph visibility with a labelled local scale, a visible recent trend, neutral accent colour and a last-sample marker.

## [12.2.62] - 2026-12-09

- Restore right-aligned, single-row transport and decoder indicators with compact localized labels. Classify SRT with a valid configured passphrase as secure in the UI, without claiming independent key-state verification or changing transport enforcement.

## [12.2.61] - 2026-12-09

- Stabilize scanner measurement rows and live diagnostic cards; display QR quality only in the matching decoded result.
- Separate the transport security status, update Fluent log/optimization icons and distinguish configured SRT encryption from verified protection.
- Separate connection and stream-loss deadlines, with initial-picture allowance and SRT latency-aware limits.

## [12.2.60] - 2026-12-09

- Overlap the application Native AOT publish with the independent Managed / Native AOT regression hosts after managed application smoke validation, when CPU and available physical memory permit.
- Retain sequential CI and low-memory builds, a local opt-out, isolated intermediate outputs, all security checks and both regression executions. Join the application compiler before packaging or releasing the build lock; keep compiler and test output in separate console blocks.

## [12.2.59] - 2026-12-08

- Reuse detached CPU scaling graphs and frame headers with exclusive bounded leases; close idle workspaces on decoder teardown and release checked-out workspaces without waiting.
- Move native packet references into pooled empty AVPacket headers without cloning side data; release retired packets outside the queue monitor, avoid redundant pressure statistics and recheck epoch and age after decoder initialization.
- Avoid double wiping owned grayscale planes, reject out-of-order pending previews and mark new calibration measurements without dropping saved choices.
- Add regression checks for packet release outside the monitor, CPU scaler reuse, exclusive ownership and close-on-return.

## [12.2.58] - 2026-12-08

- Consolidate Managed and Native AOT regression output into one per-test comparison, show explicit build/run stages and preserve complete reports and fail-fast diagnostics.
- Clarify pre-publish test and application publish stage labels; retain both test executions and all validation checks.
- Isolate Managed smoke build intermediates and restore graph from the product Native AOT build to preserve incremental compilation across repeated builds; report compilation and test execution times separately.

## [12.2.57] - 2026-12-08

- Restore independent native packet reception and bounded reference-counted AVPacket buffering; recover at random access under pressure without crossing codec or GPU ownership.
- Move detached CPU preview conversion off the decoder owner, pool securely wiped color buffers and reuse a software GPU-transfer destination with a compatibility fallback.
- Preserve calibration assignments, distinguish new performance measurements, suppress stale trial output and add packet ownership, pressure recovery and color-pool regression checks.

## [12.2.56] - 2026-12-08

- Split live presentation and full-resolution recognition: scale on the decoder owner, retain independently owned CPU color planes and reconstruct full color only on demand; never retain AVFrames or GPU surfaces across owners.
- Bound detached color storage, securely clear released buffers, keep the compatibility path for unsupported pixel formats and verify independent 8-bit and Main10 reconstruction.
- Use media timestamps for nominal source cadence and relative stream backlog when available; measure native packet receive time, preserve correct frame ownership and apply phase-based FPS limiting.
- Reuse the CPU JPEG decoder across snapshot polls and remove an unnecessary network-frame dispatch hop; preserve bounded latest-frame mailboxes and full-resolution QR search.
- Reduce work in live diagnostic sampling and luminance normalization; preserve old successful decoder assignments while separating current and previous performance evidence.
- Add regressions for frame pacing, media timestamp discontinuity, prepared preview ownership and independent color reconstruction.

## [12.2.55] - 2026-12-08

- Keep completed decoder measurements selectable after an interrupted optimization or confirmation, including while the camera reconnects; allow remaining tests to be resumed explicitly.
- Offer only the direct pipeline's supported GPU transfer mode and preserve existing direct-packet calibration keys.
- Materialize only the last decoded picture per submitted packet, reuse one empty download frame header and separate decode timing from transfer and color conversion.
- Scale live preview copies on the presentation worker to the physical viewport while retaining full-resolution recognition and freeze frames.

## [12.2.54] - 2026-12-08

- Replace the network packet queue, NAL rebuilding and asynchronous decoder/readback pipeline with a single native owner using AVCodecParameters and direct AVPacket submission.
- Use standard synchronous FFmpeg GPU transfer and independent CPU images; restrict live calibration to standard transfer and invalidate old performance measurements.
- Keep installed FFmpeg modules loaded for the process lifetime; require restarting before replacing the component.

## [12.2.53] - 2026-12-08

- Cache Windows adapter inventory for the process lifetime; run the initial native probe on a dedicated owner with a bounded wait and stable CPU-only fallback.
- Start camera initialization on a dedicated worker and check cancellation before and between hardware and calibration preparation stages.
- Trace the complete camera startup and shutdown, including pre-AVFormat stages, and keep teardown off the dispatcher.

## [12.2.52] - 2026-12-08

- Make the camera shutdown regression distinguish an immediate UI poll after timeout from actual native ownership completion; assert eventual cleanup and exactly-once release across all 100 cycles.

## [12.2.51] - 2026-12-08

- Serialize native decode, GPU readback and color conversion on a dedicated video owner; do not publish deferred native frame references from network streams.
- Interrupt network reception immediately, disable SRT close linger, release the decoder independently of a slow transport close and retain the input owner until it actually exits.
- Record the precise native input and decoder stages on stop and after a stalled shutdown, and test independent teardown and cancellation order.
- Avoid repeating the full shutdown wait for an already timed-out session; keep the session quarantined until native completion.

## [12.2.50] - 2026-12-08

- Update all video stream journal queue self-tests to the renamed VideoAccessUnitQueue type.

## [12.2.49] - 2026-12-08

- Retire the unused native SRT bridge and its source build, vcpkg/CMake dependencies and dedicated build caches.
- Run ordinary sequential builds and tests with direct console output; full tests are the default.
- Cancel capture before releasing decoder resources, bound the UI stop wait and quarantine unfinished sessions instead of freeing live native memory.
- Avoid deferred native color work and final frame releases on the UI thread; add stop/restart regression coverage.

## [12.2.48] - 2026-12-08

- Remove remaining references to retired MJPEG worker configuration and SharpRTSP helpers; keep network MJPEG on the shared FFmpeg CPU decoder.
- Align native FFmpeg GPU probes with the CPU-only MJPEG policy and preserve the CPU MJPEG validation fixture.
- Correct nullable URI access in the network camera editor and remove the obsolete SkiaSharp network decoder label.

## [12.2.47] - 2026-12-08

- Retire WebRTC signaling, media transport and its managed dependencies. Legacy profiles require explicit conversion to a supported stream URL.
- Use the shared native FFmpeg decoder for JPEG/MJPEG network input; remove dedicated JPEG decoder workers and their calibration plans.
- Remove unused SharpRTSP and managed HTTP media readers. Keep the existing SRT security gate and local image/camera support.

## [12.2.46] - 2026-12-08

- Unify live network video input through in-process libavformat for HTTP(S), RTSP(S) and SRT. Keep WebRTC signaling and RTP reception in SIPSorcery.
- Remove the live transport selector and migrate existing engine identifiers without silent security downgrade; use local PEM trust for HTTPS/RTSPS and require explicit enrollment of legacy certificate fingerprints.
- Require TLS verification and hostname validation, restrict protocols, disable HTTP redirects, and interrupt/reject changed RTSP URLs. Keep SRT encryption mandatory when a passphrase is present; do not label SRT as independently KM-verified until acceptance.
- Use the existing adaptive CPU/GPU decoder, independent frame processing, bounded queues and compressed buffer ownership transfer. Report native input format and raw bit depth.
- Validate native input ABI, demuxer and protocol registration before admitting the runtime. Windows Native AOT and physical camera acceptance remain required.

## [12.2.44] - 2026-12-07

- Preserve empty final FFmpeg report fields and recover legacy trimmed rows; retain exact saved report whitespace.
- Identify failing synthetic scanner verifications without exposing arbitrary external exception messages.

## [12.2.43] - 2026-12-07

- Align scanner regression tests with the millisecond-quantized FPS policy; preserve exact integer frame intervals and test every supported manual cap.

## [12.2.42] - 2026-12-07

- Preserve 90 kHz RTP/MPEG-TS timestamps across wraparound and long-running sessions.
- Support explicitly high-aligned P010 luma for hardware Main10 recognition and deferred preview; preserve full and limited range.
- Reduce compressed MJPEG framing copies and parse JPEG entropy and MPEG-TS NAL runs in bulk.
- Attribute JPEG native timings to the input measurement window and avoid frame-evidence allocations outside measurements.
- Require complete successful core validation evidence from the FFmpeg child process; tighten executable version checking.
- Add regression coverage and document residual acceptance risks.

## [12.2.41] - 2026-12-07

- Audit live video accounting: record only admitted transport output and attribute preview/QR work to the actual decoder measurement window.
- Correct JPEG in-flight queue accounting, freshness and picture timeout; retain bounded independent workers and preserve explicit FPS policy.
- Exercise actual D3D11 staging in isolated FFmpeg probes, preserve completed GPU checks across worker failures and isolate interface inventory.
- Revalidate installed runtime after an application version change, verify baseline integrity before comparison.
- Report readback worker failures promptly, improve native cleanup, and use the actual output packet size for reordered video.
- Add regression guards and a source-review / Windows acceptance record; hardware and Native AOT acceptance remain to be run.

## [12.2.40] - 2026-12-07

- Use the shared themed button and camera ComboBox styling for manual FFmpeg build selection; remove the unthemed Expander surface.

## [12.2.39] - 2026-12-07

- Use the shared compact confirmation for FFmpeg notices and organize component actions by purpose.
- Compare the installed and candidate runtimes with isolated tests; present added, lost, unchanged and unverified capabilities before manual activation.

## [12.2.38] - 2026-12-07

- Fix the FFmpeg diagnostic report font-family constructor to restore the Native AOT build.

## [12.2.37] - 2026-12-06

- Start predictive video with a bounded CPU slice-decoding baseline and JPEG with one SkiaSharp decoder; increase software capacity only during unassigned bootstrap if needed.
- Move the recommended external component to the 2026-11-30 LGPL Shared upstream release. Check monthly availability without automatically replacing installed runtimes; allow explicit daily selection, repair, and rollback.
- Validate candidate binaries in isolated workers (mandatory CPU/ABI/color tests, optional GPU/readback warnings), preserve exact archive provenance and local payload hashes, and recover interrupted directory activation.
- Preserve live assignments across FFmpeg changes and fall back to the assigned CPU or baseline if the previous implementation is unavailable.
- Add D3D12 video-device, profile, format, decoder and heap-stage HRESULT diagnostics; document hardware and soak acceptance checks.

## [12.2.36] - 2026-12-06

- Add registered QSV (D3D11/DXVA2) and CUVID MJPEG candidates, checked against the installed FFmpeg codec hardware configuration, with PTS-correct delayed output and bounded pending metadata.
- Compare one to four independent SkiaSharp/FFmpeg picture decoders with bounded worker ownership, ordered output, memory-aware plan limits, per-worker color settings and revision-scoped live measurements.
- Drain completed JPEG pictures independently of ingress on HTTP and RTSP; discard stale/obsolete frames, preserve output caps, and join workers on reconfiguration or stop.

## [12.2.35] - 2026-12-06

- Integrate HTTP/HTTPS multipart MJPEG and RTSP/RTSPS JPEG video with the live decoder selector, compatibility probes, per-format profiles and Fast QR / P95 measurements.
- Compare SkiaSharp and FFmpeg software MJPEG decoding and eligible CUDA/NVDEC readbacks using complete independent JPEG pictures. Keep single HTTP JPEG snapshots on SkiaSharp without a benchmark.
- Keep one decode operation in flight per stream in this revision; parallel independent-frame scheduling and additional hardware MJPEG implementations require separate validation.

## [12.2.34] - 2026-12-06

- Add a separately benchmarked FFmpeg CPU-buffer-pool readback candidate for D3D12VA, DXVA2, QSV (both routes), NVDEC, CUVID, AMF and Vulkan Video. Keep the original transfer and D3D11 staging modes.
- Bound the pool, reject unsupported surface geometry and pitches, preserve frame ownership and native serialization, and use fresh buffers when outstanding CPU leases occupy all slots.
- Expose the new mode in decoder selection and the source summary; rank comparable queue/output P95 as tie breakers and refresh compatibility evidence. Existing assigned configurations remain valid.
- Keep vendor synchronization inside the pinned FFmpeg implementation. Custom asynchronous vendor readbacks require hardware measurements before adoption.

## [12.2.33] - 2026-12-06

- Reduce the diagnostic card layout threshold to 803 logical pixels for eight cards; keep all eight visible in balanced rows at narrower widths. Update responsive layout regression checks for the new thresholds.

## [12.2.32] - 2026-12-06

- Measure actual P95 queue age observations, delivered-frame intervals, native decoder call duration and GPU readback duration; include sampled peak process working set. Legacy measurements show missing values rather than synthetic percentiles.
- Present decoder, codec and CPU worker/GPU readback settings in the compact source summary, with transport and reconnect information wrapping horizontally.
- Fit eight scanner diagnostic cards into a single row when space permits, preserving all cards at smaller widths.

## [12.2.31] - 2026-12-06

- Fix the live compatibility probe local-variable collision (CS0136) and remove self-referencing hardware registry initializers (CS8604) without suppressing nullable diagnostics.

## [12.2.30] - 2026-12-06

- Register AMD AMF (H.264/HEVC, D3D11-derived context) and Vulkan Video (H.264/HEVC) with strict physical adapter mapping, standard FFmpeg readback and live compatibility trials.
- Map Vulkan physical devices by Windows LUID, independently verify the FFmpeg-created device, and reject missing or ambiguous mappings instead of using the default GPU.
- Benchmark QR search in Fast mode independently of saved scanner preferences. Count completed searches started within the measured decoder revision, not detected payloads. Mark legacy QR rates as incomparable and offer remeasurement.

## [12.2.29] - 2026-12-06

- Check the pinned FFmpeg codec/device registration and shared CUDA driver exports before scheduling live benchmarks. Keep excluded configurations in diagnostics without fabricated performance numbers.
- Gate full measurements on decoded and delivered live pictures and the requested readback; keep temporary failures retryable. Cache compatibility evidence separately from measured results and manual assignments.
- Invalidate compatibility evidence by hardware/driver/runtime and implementation identity; allow individual forced preflight and clear profile evidence on reset.

## [12.2.28] - 2026-12-06

- Display the active hardware/software decoder category instead of primary/reserve roles, including the fixed SkiaSharp JPEG/MJPEG path.
- Use themed striped decoder selection rows with QR throughput, peak queue age and peak output gap. Keep selection and keyboard radio navigation; preserve technical details in tooltips.
- Place video diagnostics and decoder setup immediately after camera management, eliminating the extra action row.

## [12.2.26] - 2026-12-06

- Recommend one stable hardware and one stable software decoder independently; permit manual assignment of completed degraded configurations with verified picture delivery. Persist the preferred category and retain CPU-only fallback for hardware failures.
- Replace the all-path live table with compact hardware/software selection, readable CPU thread settings, stream format and separate diagnostics with individual retry and copy. Preserve live capture and remaining-tests controls.
- Expose the common decoder setup for HTTP/HTTPS and JPEG/MJPEG sources; display the existing SkiaSharp path without claiming alternative optimization. No new codecs or hardware readback modes are introduced in this release.

## [12.2.25] - 2026-12-06

- Add per-adapter D3D12VA and DXVA2 H.264/HEVC decoding, FFmpeg CPU readback and live setup participation. Keep the established D3D11VA path and physical adapter identity.
- Inspect NVIDIA driver DLL availability, CUDA Driver API version and the required asynchronous allocation exports before device creation. Distinguish missing exports from permission errors; report NVDEC library availability independently of camera capture.
- Retry CUDA with its primary context only after a reported context-creation failure, never after a loader or missing-symbol failure. Retain both failure details if the retry fails.
- Extend deterministic inventory, surface, configuration and diagnostic checks. Real driver and Native AOT validation remain required.

## [12.2.24] - 2026-12-06

- Add NVIDIA CUDA/NVDEC and named CUVID H.264/HEVC decoder paths, plus a separate Intel QSV/DXVA2 path. Resolve physical DXGI adapters to native device ordinals; retain the existing QSV/D3D11 IDs and saved selections.
- Report hardware device creation failures with FFmpeg error descriptions and bounded device-initialization logs. Show the actual error stage in live setup and preserve readback failures.
- Substitute the Linux-only mDNS socket helper with its Windows no-op behavior during Windows Native AOT compilation; retain compiler warnings.
- Extend deterministic configuration, vendor and reserve-selection checks. Real driver/codec validation remains required.

## [12.2.23] - 2026-12-06

- Add Intel Quick Sync Video (QSV) live H.264 and HEVC decoding on explicitly selected Intel DXGI adapters, using a QSV device derived from D3D11VA and strict QSV hardware surface negotiation.
- Include QSV in the existing live decoder measurement, primary/reserve assignment and device inventory. Keep its FFmpeg transfer path separate from D3D11 staging, serialize native QSV calls, and reopen QSV after verified stream discontinuities.
- Add regression checks for Intel-only mapping, named decoders, hardware surface layout, configuration and reserve selection; document the required Windows hardware validation. Retain CPU and D3D11VA IDs and stored assignments.

## [12.2.22] - 2026-12-06

- Keep read-only text surfaces on the application input palette when hovered or focused, including FFmpeg inventory, live diagnostics and other read-only value dialogs. Preserve text selection and focus cues.
- Reserve both scrollbars in the FFmpeg interface inventory to avoid viewport jumps.

## [12.2.21] - 2026-12-06

- Introduce the hardware-interface registry and a shared hardware context contract. Retain the existing CPU and per-adapter D3D11VA IDs, readback modes and live setup storage.
- Inspect all advertised FFmpeg hardware device types and codec configurations, including named decoder registrations. Separate advertisement, implemented Card Print interfaces, device creation and live picture verification; keep unimplemented paths out of live selection.
- Add an explicit FFmpeg interface inventory dialog and deterministic regression checks for candidate identity, registered readback modes and rejection of unimplemented interfaces.

## [12.2.20] - 2026-12-06

- Align decoder comparison and technical tables even with long device names; keep numerical columns fixed under horizontal scrolling.
- Remember network camera preview rotation and zoom in the device-local profile, including across capture restarts and profile edits.
- Place compact stream diagnostics and decoder setup tools together on the right of the source panel.
- Keep live diagnostic scrollbars and viewport stable while refreshing; preserve text selection during copying.

## [12.2.19] - 2026-12-06

- Remove remaining retired decoder references from HEVC and configuration reset regression tests. Exercise the current FFmpeg CPU and adaptive decoder paths instead.
- Preserve the current device-local live decoder setup across startup cleanup; discard retired decoder caches and cover both startup and full reset in regression checks.

## [12.2.18] - 2026-12-05

- Remove synthetic video benchmarks, generation, retired decoder dialogs and the old CPU calibration store. Keep the production SPS parser, runtime smoke validation and live setup.
- Use one decoder configuration path for live capture and connection checks. Remove obsolete decoder policies, migration and probe caches; do not import retired settings.
- Keep the current live setup report format and hardware/source identity.

## [12.2.17] - 2026-12-05

- Add start, stop and restart controls to the live decoder setup using the existing scanner capture. Keep the capture status visible above the scrolling results.
- Cancel active trials before stopping, retain completed measurements and reconnect the dialog to the replacement live setup session without restarting optimization automatically.

## [12.2.16] - 2026-12-05

- Recommend and allow applying successfully completed live measurements even if another decoder trial is interrupted. Keep unapplied measurements in a bounded session-independent in-memory cache for the same source.
- Add per-configuration retest actions and a remaining-tests action without discarding unrelated measurements. Summarize the preferred configuration for each device.
- Observe fresh AU queue counters at picture deadlines and bound pending decoder switches; do not confuse delayed decoder telemetry with a disconnected camera.

## [12.2.15] - 2026-12-05

- Restore HEVC/AVC startup and recovery on transport-provided random-access pictures; require a complete parameter-set AU only when replacing an active decoder. Retain a recoverable GPU context across queue epochs.
- Do not dispose a decoder just because a live test is still waiting for a keyframe or warming up. Reset only when the trial advances.

## [12.2.14] - 2026-12-05

- Keep live decoder measurements across queue recovery; record measured slow or overloaded paths instead of discarding their statistics. Bound keyframe waits and retry a transport reconnect once per trial while retaining completed results.
- Show every implemented CPU/GPU configuration and its outcome in expandable device groups and a resizable metrics table. Replace opaque primary/reserve dropdowns with comparison dialogs.
- Allow native maximization of the decoder setup and selection windows without changing ordinary dialog size constraints.

## [12.2.13] - 2026-12-05

- Replace the scanner's decoder modes, fallback checkbox and separate calibration/benchmark entry points with a single live decoder setup for each camera profile and measured source format.
- Evaluate FFmpeg CPU configurations and implemented hardware readback paths on the live preview/QR pipeline; confirm the recommended primary and optional reserve independently, then let the user assign either verified configuration.
- Switch at complete random-access pictures only. Use the assigned reserve once on decoder failure or sustained measured overload; do not change paths for ordinary transport reconnects. Saved assignments can be reviewed, changed or reset offline.
- Retire synthetic benchmark ranking from production decoder selection; retain the small FFmpeg installer/decoder regression checks.

## [12.2.12] - 2026-12-05

- Reserve a fixed scrollbar gutter inside video decoder diagnostics so the vertical scrollbar never overlaps the table or section controls.

## [12.2.11] - 2026-12-05

- Use the matching saved/live CPU calibration automatically; show it read-only. Open and manage saved calibrations when a camera is stopped.
- Fix FPS input, theme decoder selectors, highlight selected cells and rows, and show phase plus current/total measured progress during generation and decoder tests.

## [12.2.10] - 2026-12-05

- Unify decoder diagnostics and paced benchmarks; group implemented interfaces by physical adapter, expose target FPS and CPU calibration, and fold technical details.
- Benchmark with an independent producer and the production AU queue, richer synthetic content and exact rate/configuration cache keys. Prefer matching live observations.
- Collect stream diagnostic reports only during explicit capture; retain lightweight FPS counters. Mark the default CPU calibration plan.

## [12.2.9] - 2026-12-05

- Move the Windows-specific FFmpeg CPU calibration implementation into the Windows scanning platform boundary without changing its namespace or behavior.

## [12.2.8] - 2026-12-05

- Consolidate camera decoder selection on libavcodec CPU and D3D11VA. Migrate retired decoder identifiers while retaining the selected adapter or CPU policy.
- Benchmark the production asynchronous pipeline at 30 FPS for ten seconds; remove decode-only fencing from benchmark selection. Report output cadence and preserve individual readback failures. Invalidate old measurements without regenerating valid test streams.

## [12.2.7] - 2026-12-05

- Fix integrated FFmpeg installation and benchmark generation on Windows checkouts: normalize CRLF in the embedded QR marker, retain strict geometry and binary pixel checks, and test both line-ending variants.

## [12.2.6] - 2026-12-05

- Replace the optional LGPL FFmpeg component with the pinned GPL Shared build from the identical upstream commit. Validate real H.264, HEVC Main and HEVC Main10 encoding before committing the component update; preserve the existing decoder ABI and transport validation.
- Generate deterministic benchmark streams directly with libavcodec and managed YUV scene generation. Remove the external FFmpeg selector; retain independent stream and result removal, detailed generation errors and cancellation.
- Invalidate previous fixture and performance cache revisions; retain the existing benchmark and live decoder selection architecture.

## [12.2.5] - 2026-12-05

- Generate deterministic synthetic AVC/HEVC test streams locally at 720p, 1080p, 1440p and 2160p; optionally select a trusted standalone FFmpeg encoder without replacing the LGPL decoder runtime. Keep stream files and hardware benchmark results independently removable.
- Measure completed decoder and scanner-pipeline throughput, including fenced D3D11VA decode-only and separate staging/FFmpeg readback trials, CPU utilization and call P95. Persist exact-resolution measurements and expose them separately from compatibility and live observations.
- Use matching offline measurements for automatic decoder/readback ranking at the initial nominal 30 fps target; retain manual decoder policy and live overload recovery.

## [12.2.4] - 2026-12-04

- Keep GPU readback bounded but allow late completed surfaces to reach the scanner; do not apply the CPU 250 ms freshness limit to a slow hardware pipeline. Keep random-access epoch isolation and retain the established CPU path.
- Separate synthetic codec compatibility from observed live resolution/profile, actual input/decoded/delivered FPS, queue age and skipped AU counters. Display live measurements in decoder diagnostics and copied reports.
- In automatic mode with fallback enabled, allow a D3D11VA decoder with sustained measured overload to advance to the next candidate only on a complete random-access AU. Manual selection remains intact.

## [12.2.3] - 2026-12-04

- Use a bounded D3D11VA staging-texture ring and nonblocking read maps for live NV12/P010 readback. Serialize immediate-context calls with FFmpeg's device lock, but copy mapped planes outside that lock directly into reusable CPU AVFrame buffers.
- Retain full-resolution scanner pixels and synchronous FFmpeg verification probes. Fall back to FFmpeg for unsupported staging formats/APIs; report actual driver failures normally.
- Add separate staging submission, readiness, map and CPU-copy counters, and optional process-local readback diagnostic overrides. Preserve software decoding and transport implementations.

## [12.2.2] - 2026-12-04

- Move live FFmpeg D3D11VA readback into the bounded latest-picture worker; release hardware surfaces before scanner/preview processing, including at fixed output FPS. Synchronous diagnostic probes remain synchronous.
- Reuse a bounded pool of writable CPU readback buffers and retain a healthy GPU context across verified random-access recovery. Never retain GPU surfaces in scanner leases; preserve full-resolution NV12 luma and the established full-resolution fallback for unsupported luma packing.
- Report per-adapter device/open, decode-call, readback, prepare, queue, pool and flush metrics. CPU decoder tuning and the existing transport protocol implementations remain unchanged.

## [12.2.1] - 2026-12-04

- Add independent per-adapter libavcodec D3D11VA candidates for H.264 and HEVC, with strict hardware pixel-format negotiation and original-resolution GPU readback into the existing scanner pipeline.
- Verify decoded GPU pictures in existing diagnostics; retain software and legacy hardware alternatives, CPU calibration, transport security and session-local fallback. Other FFmpeg hardware interfaces remain scheduled for later versions.

## [12.2.0] - 2026-12-04

- Introduce an in-process FFmpeg shared-library runtime with explicit ABI/export validation, scoped DLL loading and lifetime coordination with the existing optional runtime installer and transport.
- Add libavcodec registration and hardware configuration inventory, DXGI adapter inventory and per-adapter D3D11VA context creation to decoder diagnostics and copied reports. Distinguish advertised capabilities from verified picture decoding.
- Preserve existing transports, software/hardware decoders, calibration and scanner behavior. Existing CPU libavcodec uses the shared loader; new hardware modes are diagnostic only.

## [12.1.22] - 2026-12-04

- Separate measured calibration ratings from execution failures; leave the rating blank when an attempt produces no measurement or a confirmation is interrupted. Retain prior measurements with an explicit note and show localized failure reasons in their own column.
- Allocate non-overlapping progress and percentage cells in the calibration table.

## [12.1.21] - 2026-12-04

- Replace the decoder calibration report with a persistent, ranked configuration table, radio selection, individual re-analysis and per-row progress. Preserve all existing metrics and use the mapping table palette and compact row actions.
- Save measured rows independently of the selected working configuration; keep partial reports, restore the previous working configuration after analysis, and allow an explicit manual choice with a distinct status.

## [12.1.20] - 2026-12-04

- Keep calibration results and failure reasons visible after failed, interrupted or cancelled trials. Continue testing alternatives after a slow baseline, retry an interrupted stage once, and preserve completed results across ordinary decoder recreation until explicit save or cancellation.
- Keep the calibration dialog open during transient stream recovery and show actionable failure reasons; prohibit saving invalid or failed results.

## [12.1.19] - 2026-12-04

- Separate nominal PTS cadence from measured throughput. Retain saved plans across ordinary transport recovery, confirm source changes across three windows, and require sustained decoder pressure before reserve mode.
- Retry a saved plan once after a healthy reserve period; keep persisted calibration intact after fallback. Expose pending/reserve status and fixed-vocabulary diagnostic reasons.
- Consume optimization prompts only after UI admission; release displaced color frames before signalling their consumer. Extend deterministic regression checks and add a cross-transport validation checklist.

## [12.1.18] - 2026-12-04

- Pace early libavcodec preview frames by decoded PTS with a bounded 8 ms requested hold; bypass under pressure or when timestamps are unsuitable. QR processing remains independent of preview pacing.
- Prioritize a recent QR region and adapt the live Adaptive-mode search budget in stable scenes. Preserve periodic original-frame searches, mandatory fallback on region misses, manual selections, and the Fast/Maximum policies.
- Prefer recently used buffer sizes in the wiped native and luminance caches; retain existing count and byte limits. Add regression checks for pacing and search adaptation.

## [12.1.17] - 2026-12-04

- Replace automatic startup experiments with explicit live libavcodec calibration at random-access pictures, without intentionally reconnecting the transport. Check throughput, matched PTS latency, process CPU and QR scan rate; confirm the recommended plan.
- Save selected plans and trial results in device-local storage, scoped to camera, stream geometry, pixel format, media FPS, CPU and FFmpeg version. Restore or reset saved settings explicitly.
- Add localized calibration and missing-configuration dialogs, a manual optimization action, and compact color-coded protection and optimization indicators.

## [12.1.16] - 2026-12-04

- Calibrate libavcodec decoder and swscale worker budgets per camera/codec at normal live camera starts. Compare slice, frame and combined threading; preserve the existing baseline unless decoder, delivery and preview throughput remain healthy.
- Measure packet submission to decoded picture latency using matching PTS and a monotonic clock, with separate rolling input, decoded, delivered and preview rates. Keep the calibration in RAM and fall back to the baseline at natural recovery boundaries.
- Preserve manual FPS policy, decoder probes, YUV ownership, transport security and compressed recovery rules; add deterministic thread selection and timing checks.

## [12.1.15] - 2026-12-04

- Preserve original luma and bounded AVFrame references for viewport-sized YUV-to-BGRA conversion. Choose preview dimensions from physical viewport, rotation, zoom and DPI; retain exact original geometry for QR and annotations.
- Decouple QR/quality from preview color using a separate latest-frame presentation worker. Materialize full color only when requested for freeze or successful recognition. Keep normal BGRA for unsupported formats, full-size viewports and probes.
- Retain native conversion resources until the final original-frame lease is released; share read-only FFmpeg runtime leases while keeping installation exclusive. Add viewport, luma-carrier and deferred-frame ownership checks.
- Preserve native compressed recovery and frame-delivery policy; timing scheduler and adaptive decoder-thread calibration remain follow-up work.

## [12.1.14] - 2026-12-04

- Sample frame quality directly from original luma instead of BGRA; preserve planar Main10 luma with correct full/limited range and signed stride. Unknown formats/ranges retain BGRA fallback.
- Lazily normalize and reuse immutable exact-size QR luminance, with a bounded wiped buffer cache. Keep original resolution and current color delivery and compressed recovery policy.
- Measure preview intervals with a high-resolution monotonic clock. Add luma ownership, range, stride and quality checks.
- Viewport-sized YUV conversion and a truly independent QR consumer are not yet enabled.

## [12.1.13] - 2026-12-04

- Wake the native SRT, RTSP and WebRTC transport owner when libavcodec color conversion finishes. Deliver ready pictures independently of incoming AUs, with a two-picture bounded FIFO, original PTS, and separate drop counters.
- Remove the redundant 33 ms network preview admission gate. Reuse the existing preview visual at unchanged resolution and let bounded mailboxes govern overload; preserve explicit camera FPS, original resolution and freeze/zoom behavior.
- Reuse up to two wiped, aligned BGRA allocations within a 64 MiB cache; avoid a duplicate wipe on last pixel release. Keep the compressed queue and recovery policy unchanged.
- Add regression checks for wake notification and wiped buffers. Viewport-sized YUV conversion and a separate QR-only YUV consumer remain follow-up work.

## [12.1.12] - 2026-12-04

- Separate live automatic libavcodec color conversion from compressed AU submission with bounded latest-picture handoffs; preserve explicit FPS and synchronous verification probes.
- Configure swscale slice workers and convert directly into independently owned padded BGRA bitmap memory. Preserve full-resolution 8-bit luminance for QR when range is known; other formats retain BGRA fallback.
- Report actual output AVFrame PTS and color worker queue counters. Keep existing transports, security policies and decoder choices.

## [12.1.11] - 2026-12-04

- Add experimental native libavcodec H.264/HEVC CPU decoding to the existing decoder inventory, reusing the explicitly installed, pinned LGPL FFmpeg shared runtime. Preserve all existing backends and transports.
- Compare synthetic decode-only throughput of libde265 and libavcodec separately from the existing BGRA verification probe; expose native and color timings during SRT. No full-resolution performance is inferred from small synthetic fixtures.
- Remove the ineffective automatic output suppression from the native governor; retain explicit FPS limits, pressure observation and conservative predictive-queue recovery.

## [12.1.10] - 2026-12-04

- Apply a shared hysteretic output-work budget to SRT, RTSP and WebRTC before their predictive queues require recovery. Preserve reference decoding and explicit output limits.
- Record input GOP/key cadence, safely disposable AUs, HEVC temporal-layer observations, suppressed pixel conversions, source AU timestamp jumps and actual display intervals. Use the generated application version in diagnostics.
- Use libde265 temporal-layer selection only when enhancement-layer pictures are observed during sustained pressure; keep parameter data and never restore a higher layer mid-decoder lifetime.
- Select FFmpeg output on media timestamps with a bounded wall-clock feedback controller rather than wall-clock-only sampling. Preserve source resolution and standard probing.
- Add deterministic tests for cadence, conservative NAL inspection and overload hysteresis.

## [12.1.9.2] - 2026-12-04

- Use the bounded predictive queue for native SRT, RTSP(S) and WebRTC; retain codec parameter sets, prefer a fresh random-access picture when falling behind and never discard reference pictures independently. Recover without an intentional network reconnect.
- Optimize BGR24/BGRA transfer and full-resolution QR luminance with SIMD and scalar fallbacks.
- Use standard FFmpeg probing first, bound RGB output adaptively, and track relative media-time lag; recover only after sustained backlog when reconnect is enabled.
- Avoid redundant grayscale copies in QR preprocessing; tune native HEVC only on decoded pictures and bound FFmpeg codec workers. Native planar ownership and display scaling remain follow-up work.

## [12.1.9.1] - 2026-12-04

- Split live preview from image-quality analysis for all camera sources. Each branch has its own bounded latest-frame mailbox and shared pixel ownership.
- Run QR recognition independently of UI processing for unsuccessful scans; coalesce empty results and immediately resume from a fresh best candidate. Preserve successful results and their exact pixels until presentation.
- Separate multipart MJPEG reception and FFmpeg BMP pipe reads from pixel conversion with a bounded independent-frame pipeline; wipe replaced and abandoned buffers.
- Keep stream timeouts, explicit output FPS, security checks, full-resolution recognition and stale-frame rejection. Add independent pipeline counters and regression checks.
- Support four-component versions in release tags, build validation, updater ordering and archive/staging names. Upgrade from three-component versions using a manual package installation when the installed updater does not recognize the new tag format.
- Accept four-component ZIP filenames in the independent release verifier; highlight final packaging and build failures in red.
- The next stage will address decoder-native pixel ownership, luminance input and deeper CPU/QR optimization.

## [12.1.8] - 2026-12-03

- Remove the post-decode automatic frame-rate throttle in native video and HTTP MJPEG. Pace manual output from the previous decode start, not its completion.
- Reduce compressed video pressure conservatively: discard only independently disposable AVC/HEVC access units; retain the latest usable random-access suffix during SRT recovery. Preserve full-resolution images and reference pictures.
- Adapt FFmpeg automatic RGB output between 5 and 30 FPS according to measured media/wall-clock progress; keep explicit FPS settings.
- Compare CPU HEVC worker budgets at natural decoder restarts; do not force a restart merely to benchmark. Report decoded and delivered pictures separately.
- Resume QR processing immediately with the best fresh candidate after a previous scan, without an extra burst wait. Retain the full recognition pipeline.

## [12.1.7] - 2026-12-03

- Improve CPU HEVC decoding with a bounded logical-CPU worker budget, exact SIMD color conversion and parallel rows. Separate native decoding from color conversion telemetry.
- Keep the native SRT demultiplexer independent of decoding; recover at access-unit/keyframe boundaries instead of repeatedly resetting MPEG-TS on slow CPUs. Correct the frame wait metric after recovery.
- Retain FFmpeg probing packets in low-latency mode and pace automatic RGB output by wall time instead of trying to catch up on overdue frames.
- Show rolling five-second receive / recognition FPS for every camera and separate preview FPS in diagnostics.

## [12.1.6] - 2026-12-03

- Use explicit UTF-8 for build failure log tails and workers, suppress progress-only PowerShell serialization in console output, retain full raw logs and verify display filtering.

## [12.1.5] - 2026-12-03

- Fix video diagnostics window compilation: disambiguate Fluent icon identifiers from Avalonia Window.Icon and import the clipboard extension API.

## [12.1.4] - 2026-12-03

- Fix the video journal redaction self-test to construct its synthetic credential-bearing URL at runtime without weakening repository privacy validation. Preserve the redaction assertions.

## [12.1.3] - 2026-12-03

- Add a modeless, session-spanning video diagnostics window with bounded timestamped history, stable last failure, cumulative counts, live measurements, pause, copy, explicit text export and clear. Never log endpoints, credentials, images or QR payloads.
- Recover native SRT MPEG-TS and predictive decoding at a new keyframe without closing a healthy transport. Replace stale/overflowed transport batches as a discontinuity; preserve security checks and reconnect only after real transport failure or persistent inability to get pictures.
- Use full-resolution BGR24 BMP transport and batched reads for FFmpeg, with numeric progress diagnostics. Add automatic output FPS (0) and 1–30 explicit limits; preserve saved explicit limits. Increase maximum preview cadence to 30 FPS.

## [12.1.2] - 2026-12-03

- Keep a single replaceable pending camera frame across USB and network sources, bound local frame age, and avoid replacing live video with an older unsuccessful QR scan. Choose the best fresh frame in short rolling recognition bursts; preserve original pixels and annotated successful results.
- Separate native SRT transport reads from MPEG-TS demux/decode, bound compressed data and queue age, and restart the predictive stream on overload rather than silently dropping reference data. Add numeric SRT receive statistics and failure codes.
- Limit compressed-frame age for RTSP and WebRTC, tune both SRT receive buffers, and try low-buffer FFmpeg input with a normal startup fallback. Preserve transport security, profile settings and cancellation.

## [12.1.1] - 2026-12-03

- Stream native and managed build progress while compilation is running, with a live console dashboard, plain prefixed CI/redirected output, and persistent per-stage stdout/stderr logs (including NuGet restore) under the checkout's build cache.
- Re-evaluate the native-only resource budget after AOT when overlap is unsafe, explain memory/CPU constraints, and schedule independent native components in available lanes rather than forcing all five into one worker. Preserve complete release tests, output validation and cache keys.

## [12.1.0] - 2026-12-03

- Modernize the Windows build pipeline: adaptive CPU/memory budgets, isolated native build workers overlapping managed checks and Native AOT, and Release-only vcpkg target libraries.
- Retain verified dependency downloads inside the checkout; split trusted GitHub Actions caches by native component and downloads, preserve normal NuGet restore security checks, and use faster ZIP compression for the local fast mode.
- Report worker allocations, cache rebuild reasons, per-component durations and wall-clock time. Preserve Native AOT, distribution contents, release tests and all existing build/clean commands.

## [12.0.10] - 2026-12-01

- Fix headless regression process exit-code handling on Windows: retain the original process handle, preserve the timeout and fail closed on missing results. Report actual exit codes, report paths, assertion counts and repeated failure details.

## [12.0.9] - 2026-12-01

- Fix release and clean build validation: use a dedicated mapping visibility variable instead of overwriting the validated build mode parameter. Preserve all mapping assertions.

## [12.0.8] - 2026-12-01

- Consolidate Stage 0 probes from 12.0.0–12.0.6 on the 11.5.30 source base, preserving scanner, SRT, updater and native build changes.
- Separate the standalone Native AOT Workbench GUI and headless Regression console into independent projects under `tests/`, sharing synthetic probes. No product test configuration, test startup branch or test source reference is introduced.
- Build test-side product references with isolated artifacts and test-only internal access. Full builds and CI run managed and Native AOT headless regressions; physical trials and large benchmarks remain manual in Workbench. Preserve existing packaged-product self-tests and native caches.
- Preserve synthetic KDBX interoperability checks and all 12 probes. The archive protocol and production KDBX writer are not finalized.

## [11.5.30] - 2026-12-01

- Retry pinned vcpkg tool downloads using fresh HTTPS asset URLs and alternate download methods, validate the official release asset digest before execution, and preserve valid port checkouts and native caches on download failure. Support verified manual recovery.

## [11.5.29] - 2026-12-01

- Compile XPS and Media Foundation bridges outside the native cache payload directory; stage only the validated DLL, excluding MSVC import libraries and export files. Preserve strict cache validation and all build modes.

## [11.5.28] - 2026-12-01

- Add fast incremental Native AOT builds, release and clean modes, verified per-component native caches, persistent local vcpkg caches, safe cleanup-only command, build timings, and trusted CI cache reuse. Preserve all security and release-package checks in every build mode.

## [11.5.27] - 2026-12-01

- Clarify SRT endpoint and passphrase validation with immediate feedback, support the actual libsrt 10–80 UTF-8 byte passphrase range across managed and native layers, and hide FFmpeg controls for the native transport.

## [11.5.26] - 2026-12-01

- Add native SRT network cameras: bundled encrypted Haivision libsrt transport, bounded MPEG-TS demux and existing adaptive H.264/HEVC decoder selection. FFmpeg is optional. Add per-profile passphrase and latency, receive key-state verification, loopback and demux regression tests, and consolidated licensing. No plaintext fallback.

## [11.5.25] - 2026-12-01

- Retry transient native build directory cleanup failures on Windows. If the previous tree remains locked, build in a fresh isolated directory without reusing stale native binaries, then clean the temporary tree after successful release verification.

## [11.5.24] - 2026-12-01

- Restore compatibility with the existing strict updater file policy: ship video runtime DLLs and consolidated full license notices, not source archives, SDK headers or build scripts. Provide exact LGPL source and matching build recipe links. Verify the final release ZIP and checksum with the production Native AOT updater before publication.

## [11.5.23] - 2026-11-29

- Standardize localized camera terminology: Transport, Decoder and Codec. Separate the preview status from recognition-pass diagnostics, retain successful live results for at least three seconds, and limit network telemetry refresh to once per second.

## [11.5.22] - 2026-11-29

- Select WebRTC signaling explicitly: WHEP or the Guardian Eye JSON ICE extension. Preserve legacy profiles and show the chosen signaling alongside the video engine. Run blocking WebRTC operations on a dedicated worker and refresh decoder inventory asynchronously to avoid UI stalls.

## [11.5.21] - 2026-11-29

- Fix Native AOT IL1013 by removing the unsupported reference-returning Common.Logging method stub; retain the targeted removal of dynamic adapter construction and full warning diagnostics.

## [11.5.20] - 2026-11-29

- Exclude unused reflection-based Common.Logging configuration from Native AOT compilation, retain the default silent adapter, and expand any remaining warnings from that dependency without suppressing them.

## [11.5.19] - 2026-11-29

- Use Ctrl+drag to replace the scanner search region and Ctrl+click or the clear action to restore full-frame recognition. Keep ordinary drag and QR clicks independent. Show the configured video engine before connection and keep observed stream details separate.

## [11.5.18] - 2026-11-29

- Simplify scanner camera status, separate camera names and protocols, display configured versus verified transport security, and allow multiple named profiles with distinct IDs.

## [11.5.17] - 2026-11-29

- Zoom the scan preview around the mouse pointer and drag it with the left button; preserve QR click and region selection behaviour. Remove the unused libde265 CMake policy argument and add opt-in detailed trim diagnostics.

## [11.5.16] - 2026-11-29

- Align the camera selector with its management button, group network camera settings into themed sections with Fluent icons, and remove redundant plaintext consent controls for explicit HTTP and RTSP profiles. Keep the security warning and explicit consent for unverified RTSPS via FFmpeg.

## [11.5.15] - 2026-11-29

- Share the main preview column and splitter between card preview and scanning; place source selection, recognition settings and diagnostics in the left pane and scan controls above the right-hand image. Keep the chosen pane width. Show the saved network protocol even when the camera is stopped, expose HTTP, HTTPS, RTSP, RTSPS and WebRTC individually, and animate the source indicator only during camera connection or retry.

## [11.5.14] - 2026-11-29

- Remove ONVIF discovery, device controls, profile fields and runtime code while preserving saved direct stream profiles. Use distinct Fluent camera management, edit and decoder diagnostics icons. Apply the owner theme, shared footer and compact certificate section to the network camera editor.

## [11.5.13] - 2026-11-29

- Implement the observed direct viewer ICE signaling contract: JSON PATCH to the session /ice resource for each local UDP host RTP candidate and cursor-based GET polling for remote candidates. Stop polling after ICE connects; preserve encrypted transport, existing decoder selection and direct WHEP support. Add JSON framing, cursor and session-path regression checks.

## [11.5.12] - 2026-11-29

- When a viewer session rejects candidate PATCH with HTTP 405 or 501, close the first session and retry once using a fresh peer and a normalized complete ICE offer with real local candidates. Keep TLS and DTLS verification unchanged; report whether the server supplies remote candidates if ICE/DTLS fails. Add complete-offer framing regression checks.

## [11.5.11] - 2026-11-29

- Normalize the actual viewer SDP after the accepted browser-shaped control: preserve native ICE/DTLS identity and codec payload mappings, remove duplicate ICE options and unsupported feedback, use conventional receive-only SDP framing, and correct ICE fragment attribute scope. If rejected, compare H.264-only and H.264/RTX diagnostic offers without negotiating those sessions. Preserve certificate verification and add signaling self-test coverage.

## [11.5.10] - 2026-11-29

- On a viewer H.264 HTTP 415, perform one diagnostic comparison using the observed Firefox-shaped SDP with the current peer identity and the same authenticated HTTP client. Never negotiate the test session; attempt same-origin DELETE when accepted. Report its HTTP status and the native SDP structure with identifiers redacted. Keep real codec negotiation and all certificate checks unchanged.

## [11.5.9] - 2026-11-29

- Preserve the original WebRTC SDP offer and buffer local ICE candidates. For the observed viewer endpoint, send a candidate-free offer and exchange gathered candidates via a bounded, same-origin RFC 8840 PATCH; keep full offers for direct WHEP endpoints. Preserve TLS and DTLS verification, add protocol-stage diagnostics and synthetic signaling regression coverage.

## [11.5.8] - 2026-11-28

- Diagnose WebRTC HTTP 415 using the actual outgoing HTTP/1.1 framing, safe server error text and a non-sensitive SDP shape summary. Keep certificate checks and codec policies unchanged; never record credentials, SDP secrets or media.

## [11.5.7] - 2026-11-28

- Use explicit HTTP/1.1 SDP byte framing and a browser-compatible H.264 offer. On HTTP 415, retry automatic codec negotiation once using H.264 only and a fresh peer; preserve strict manual codec selection and all certificate checks. Report sanitized offer diagnostics and bounded server error hints.

## [11.5.6] - 2026-11-28

- Improve WebRTC viewer CSRF token discovery in headers, named HTML values and endpoint-scoped cookies; distinguish viewer authentication from session authorization and report missing tokens before sending a session request. Preserve all TLS checks and do not expose secrets in diagnostics.

## [11.5.5] - 2026-11-28

- Simplify certificate setup: move manual tools into a collapsed section, offer explicit trust of the actual HTTPS leaf during WebRTC connection testing, and retry once using the confirmed pin. Keep CA import optional and reject later certificate changes.

## [11.5.4] - 2026-11-28

- Offer one-time import of a fingerprint-verified local CA after WebRTC HTTPS certificate mismatch. Store the CA in the device-local DPAPI profile and verify the TLS chain and hostname without changing Windows trust.

## [11.5.3] - 2026-11-28

- Support WebRTC HTTPS trust by exact leaf pin or verified pinned CA chain. Add explicit confirmation of the observed leaf fingerprint without global certificate installation; never silently accept a changed certificate.

## [11.5.2] - 2026-11-28

- Probe the HTTPS peer certificate through the same HTTP TLS stack without sending credentials or accepting the certificate. Show expected and observed SHA-256 fingerprints beside the certificate controls and directly in connection failures; never replace a saved pin automatically.

## [11.5.1] - 2026-11-28

- Show WebRTC certificate controls before entering a URL, place codec selection under video, and report distinct certificate probe and HTTPS validation diagnostics without weakening certificate trust.

## [11.5.0] - 2026-11-28

- Add an experimental receive-only native WebRTC camera transport with HTTPS signaling, existing certificate policy and shared H.264/H.265 decoder pipeline. Browser and FFmpeg are not required.
- WHEP-style session creation and full local ICE offer; vendor-specific trickle signaling and Native AOT compatibility require validation before release.

## [11.4.3] - 2026-11-28

- Keep diagnostic card rows complete at responsive widths, add a scan-time card, and align measurement groups on a shared compact grid. Retain hidden secondary metrics and provide an all-metrics view.

## [11.4.2] - 2026-11-28

- Broaden ONVIF discovery with typed and untyped WS-Discovery probes in both dialects, explicit reply addressing and actionable no-response feedback.

## [11.4.1] - 2026-11-28

- Construct the synthetic ONVIF credential-bearing URL at runtime in the rejection self-test so repository privacy validation remains enabled.

## [11.4.0] - 2026-11-28

- Add ONVIF discovery, device authentication and media profile selection, independent of the existing RTSP/HTTP frame readers.
- Add capability-driven ONVIF imaging, encoder settings, focus and PTZ controls; keep ONVIF credentials in the device-local DPAPI camera profile.
- Rename the scanner tab to Scan / Сканирование / Сканування.

## [11.3.9] - 2026-11-27

- Keep the scanner connection indicator and layout stable during automatic network camera retries; avoid transient error states and repeated diagnostic resets while preserving terminal errors and retry counts.

## [11.3.8] - 2026-11-27

- Align the decoder selector and diagnostics icon, expose recognition and local camera controls in compact wrapping rows, remove duplicate resolution from measurement statistics, center the fixed-initial-size decoder diagnostics window on the screen, and use consistent single-word search mode names.

## [11.3.7] - 2026-11-27

- Replace the scanner transport warning line with a compact amber Fluent warning icon beside the stream format; keep protection details in localized tooltips.

## [11.3.6] - 2026-11-27

- Compact the scanner connection summary and move decoder diagnostics beside the selector. Show only applicable measurements (including zero values), retain history, and use independent responsive table groups. Show camera video options directly in a screen-bounded scrolling form with a fixed footer.

## [11.3.5] - 2026-11-27

- Use the shared table palette for camera management and compact video decoder diagnostics, placing results before the summary in a scrolling body. Save decoder choices immediately and restart active connections only after a successful change. Display useful connection details inline instead of a redundant collapsible section. Use compact icon-only image and camera-management toolbars with localized tooltips and accessible labels.

## [11.3.4] - 2026-11-27

- Preserve device-local scanner profiles, selected camera, decoder probe cache and optional components during startup housekeeping. Keep explicit full reset destructive and add isolated persistence regressions, including DPAPI save/load on Windows.

## [11.3.3] - 2026-11-27

- Filter video decoder choices by probe results and stream codec; keep the saved choice unchanged until explicitly applied. Reflow the connection card and measurements into responsive columns and report whole-frame detail without a misleading focus grade. Preserve consent for unchanged network endpoints, theme the camera editor sections, and constrain secondary windows to the monitor working area with scrolling for simple forms.

## [11.3.2] - 2026-11-27

- Compact the scanner sidebar, use theme-consistent full-width collapsible sections, label connection abort explicitly, show seven live quality cards and measurements without opening an expander, and reflow the statistics into two tables only when the sidebar is wide enough.

## [11.3.1] - 2026-11-27

- Separate Camera, File and Clipboard input modes. Show only the actions for the selected mode, move camera management beside the device selector, and keep Clear with the static image tools. Successful drop/paste selects the corresponding input; cancelled or failed imports preserve the current source.

## [11.3.0] - 2026-11-27

- Rebuild the scanner workspace around one camera selector and explicit Start/Stop/Cancel/Retry actions. Separate camera management, profile editing and tests; provide source-specific settings, live decoder selection, compact status and optional diagnostics. Preserve the current source when imports are cancelled or unreadable, and test the unified workspace state model.

## [11.2.5] - 2026-11-27

- Remove intermediate PNG encoding and decoding from network video, live preview, burst analysis and freeze. Share owned BGRA pixels across scanner workers; use uncompressed framed BGRA for FFmpeg and reuse the preview framebuffer. Rank automatic decoder selection by measured output speed and stability, without GPU preference. Make named decoder selection strict by default with explicit fallback, refresh probe results, and expose separate decoding timing.

## [11.2.4] - 2026-11-27

- Show incremental decoder-test progress, current GPU and codec, elapsed time, completed cells and cooperative cancellation. Distinguish missing runtime libraries from an unavailable GPU session. Add localized next-step guidance and official driver/HEVC links, plus a summary of verified working formats.

## [11.2.3] - 2026-11-27

- Restore diagnostic report clipboard copying by importing the Avalonia clipboard extensions. Replace deprecated network camera text-box Watermark properties with PlaceholderText.

## [11.2.2] - 2026-11-27

- Add independent NVIDIA NVDEC, Intel oneVPL / legacy Media SDK and AMD AMF hardware decoding adapters, dynamically loaded and tested per compatible DXGI GPU. Keep transport, TLS and software fallback independent.
- Package the pinned native bridge and oneVPL dispatcher with upstream notices; show direct SDK status separately from Media Foundation and retain raw driver diagnostics in report.

## [11.2.1] - 2026-11-27

- Query D3D11 driver decode profiles and 1080p configurations independently of MFT registration, and try D3D11-aware system transforms when adapter-specific hardware MFTs are absent. Require decoder-bound GPU surfaces for hardware selection.
- Distinguish unsupported profiles, missing codec components, initialization failures, unverified GPU output and decoding failures; compact diagnostic table with tooltips, selected-cell detail and report copying. Direct vendor SDKs remain out of scope.

## [11.2.0] - 2026-11-27

- Normalize SharpRTSP Annex B NALs exactly once, retain in-band parameter sets and restart on random-access pictures after damaged HEVC input. Feed complete NALs to libde265 with native error descriptions.
- Add per-DXGI-adapter Media Foundation hardware selection, separate software mode, verified decoder probes, local capability cache and profile-level manual/fallback policy. Direct vendor SDK adapters are not included.
- Add decoder diagnostics to network cameras and settings; keep the optional FFmpeg engine and all TLS restrictions unchanged.

## [11.1.5] - 2026-11-27

- Bundle a replaceable libde265 1.1.3 software HEVC decoder with pinned source, LGPL notices and deterministic build recipe. Fall back on a random-access frame without changing RTSP/TLS.
- Negotiate Main/Main10 and NV12/P010, try event-driven system transforms and D3D11 surface readback, report decoder inventory and stage-specific HRESULT.
- Add synthetic HEVC Main/Main10 decoder tests; FFmpeg remains optional.

## [11.1.4] - 2026-11-27

- Request low-latency Media Foundation decoding, mark initial discontinuity and random-access pictures, honor output alignment, and check streaming setup.
- Replace recycled synthetic H.264 pictures with a complete predictive test stream; verify live output dimensions, changing image content and report native HRESULT and frame counts on failure.

## [11.1.3] - 2026-11-27

- Align ProtectedData with the minimum required by SharpRTSP dependencies to resolve NuGet downgrade error NU1605 without suppressing dependency validation.

## [11.1.2] - 2026-11-27

- Isolate Media Foundation native decoder imports in the Windows scanning host layer; retain the platform boundary guard.

## [11.1.1] - 2026-11-27

- Construct the synthetic credential-bearing camera URL at runtime to preserve the repository privacy check.

## [11.1.0] - 2026-11-27

- Add network camera profiles and HTTP(S) JPEG/MJPEG and RTSP(S) TCP frame sources.
- Use Windows DPAPI for device-local profiles; require explicit plaintext permission and validate TLS.
- Add connection testing, reconnection, certificate controls and rolling network telemetry.
- Default to SharpRTSPClient and native Windows Media Foundation for RTSP video; choose a decoder per profile.
- Download, update, reinstall or remove the pinned optional FFmpeg component on demand; no bundled FFmpeg.

## [11.0.5] - 2026-11-27

- Reorganize scanner into a clean source viewport and resizable settings/diagnostics sidebar.
- Add live quality cards, fixed-scale trends, a striped current/P05/P95 measurement table and bounded numeric telemetry.
- Estimate QR geometry and region quality in original pixels; add interactive search regions and finer overlapping crops.
- Extend synthetic scanner tests with percentile expiry, manual ROI, geometry and clean/blurred density sweep.

## [11.0.4] - 2026-11-26

- Add live relative sharpness, exposure/lighting, contrast and inter-frame change diagnostics with actionable hints.
- Select the best recent camera frame from bounded bursts, freeze and run maximum-sensitivity recognition, and resume without stale results.
- Add optional Windows KS focus/exposure capability probing and explicit auto/manual controls when supported; retain digital preview zoom.
- Extend scanner self-tests with synthetic quality measurements.

## [11.0.3] - 2026-11-26

- Add bounded, adaptive multi-pass QR recognition with contrast, sharpening, local/global thresholds, inversion, overlapping regions and resampling.
- Prefer 1080p camera capture, separate preview and recognition workers, and report real recognition stages and measured image diagnostics below the viewport.
- Add three sensitivity levels, static-source retry, higher-resolution PDF retry and synthetic recognition regression tests.

## [11.0.2] - 2026-11-26

- Resolve the conflict between System.FormatException and ZXing.FormatException in scanner validation.
- Use the current Avalonia PNG encoder and SkiaSharp bitmap sampling APIs.

## [11.0.1] - 2026-11-26

- Add a full-width QR Scanner workspace with camera, image, PDF, clipboard and file drop sources.
- Detect eligible TOTP and Passkey payloads and optionally other QR types; show dedicated result dialogs.
- Retain clickable QR annotations on static images and PDF pages, including during zoom and rotation.
- Pause live recognition during result dialogs and suppress duplicate automatic openings.
- Keep scanned data in memory only; provide confirmed file export and timed clipboard clearing.
- Add scanner dependency version reporting and a Native AOT scanner/PDF self-test.

## [10.6.1] - 2026-11-26

- Use an identifier symbol for UUID and a single-document icon for the front background, paired with the existing double-document back icon.

## [10.6.0] - 2026-11-26

- Add semantic Fluent Regular icons to all main-tab card headings and all template parameter groups.
- Use shared compact heading layout, consistent 16-DIP glyphs and theme text color. Preserve existing navigation, actions, and card geometry.
- Extend preflight and group coverage tests for heading icon consistency.

## [10.5.9] - 2026-11-26

- Remove the redundant Output group column from both field mapping tables; retain Section and align the remaining columns.
- Reduce mapping table minimum widths and verify header/row column contracts during preflight.

## [10.5.8] - 2026-11-26

- Unify Settings and About page backgrounds with the other main tabs, using the shared card surface only for individual sections.
- Place About identity, wrapped metadata, repository link and description inside a standard card; normalize outer spacing.

## [10.5.7] - 2026-11-26

- Update the template preflight to require the dictionary-aware restriction help control introduced in 10.5.6.

## [10.5.6] - 2026-11-26

- Unify compact content margins across all main tabs, retaining only necessary scrollbar clearance.
- Wrap About metadata as complete segments, suppressing separators at line breaks.
- Reuse bundled language patterns and the existing prose line breaker for About and template help text.

## [10.5.5] - 2026-11-26

- Restore semantic section-heading typography for both collapsible headers without changing their shared interaction style.

## [10.5.4] - 2026-11-26

- Unify the source connection header with the mapping restrictions toggle; preserve the Fluent heading icons.

## [10.5.3] - 2026-11-25

- Restore the source card heading without a full-width selected-state background; use a compact chevron on the right.
- Add matching Fluent icons to the source and print-records headings.

## [10.5.2] - 2026-11-25

- Match the source connection header and content to the application palette; remove the nested Fluent expander frame.
- Reserve right-side content clearance and allow the YubiKey options to wrap in narrow panes.

## [10.5.1] - 2026-11-25

- Slim down existing scrollbars in both themes, including the preview.
- Draw existing panel splitters as 2-DIP lines while retaining their full drag hit area.

## [10.5.0] - 2026-11-25

- Rework source and mapping layout for small viewports: independent bounded scroll areas, collapsible connection and print restrictions, and a persistent mapping splitter.
- Keep the preview toolbar accessible with automatic narrow-pane docking without overwriting the saved preference.
- Bound print and confirmation dialogs to the monitor work area; retain fixed action footers.
- Update layout preflight and add adaptive viewport regression checks.

## [10.4.6] - 2026-11-25

### Fixed
- Group preview commands with compact 2-DIP spacing and 8-DIP spacing between groups in both toolbar docking positions. Hide the entire face selection group when duplex is unavailable.

## [10.4.5] - 2026-11-25

### Fixed
- Fit legacy OTP QR preferences against the complete measured composition on an empty card side, retaining the safe module pitch and configured minimum. Explicit mapped QR sizes remain strict.
- Preserve full OTP captions, grouped secret text and metadata when the preferred inline layout cannot fit. Add regression coverage for the large-QR fallback and constrained geometry; report safe worker failure categories in layout self-tests.

## [10.4.4] - 2026-11-25

### Fixed
- Add contextual help for every new header information setting in Russian, Ukrainian and English; keep the existing localization contract checks intact.

## [10.4.3] - 2026-11-25

### Fixed
- Synchronize the appearance registry and Native AOT contract tests with all 193 appearance properties after adding the header authentication settings.

## [10.4.2] - 2026-11-25

### Added
- Independent header page-number and authentication indicators (TOTP/HOTP/PASSKEY), with single-line deduplicated authentication labels.
- Shared information-column geometry, vertical and horizontal alignment, spacing, separate typography and optional backgrounds; preview hit regions follow actual visible rows.
- Header geometry regression checks for hidden indicators, repeated credential types, alignment and narrow layouts.

## [10.4.1] - 2026-11-25

### Fixed
- Rename the database closing action from Clear to Close database in Russian, Ukrainian and English.

## [10.4.0] - 2026-11-25

### Added
- Content-aware pagination with indivisible QR/OTP compositions and recovery-code rows, and optional whole-field placement.
- Per-field directional links to the next printed field or a named mapping field; overlapping links are considered together without reordering content.
- Per-field forced side breaks and localized mapping controls. Existing custom mappings default to automatic pagination and no links.
- Built-in mappings link login to password and explicitly enabled passkey attributes to the passkey export QR.
- Synthetic pagination and mapping regression tests.

### Changed
- The paginator prefers intact linked blocks, relaxes oversized links at legal boundaries, and accounts for repeated captions before selecting a break.
- QR blocks are no longer shrunk to fill leftover space; impossible indivisible blocks report the affected field without printing its value.

## [10.3.3] - 2026-11-25

### Fixed
- Recognize the expected oversized-OTP-QR rejection when parallel card layout wraps the error in AggregateException; the self-test continues to reject unrelated errors. QR layout and output are unchanged.

## [10.3.2] - 2026-11-25

### Changed
- TOTP/HOTP QR encoding now accepts per-field mapping settings: correction L/M/Q/H, module pitch, physical size and position. Left/right OTP text layout, grouping and labels remain intact.
- Legacy template QR behavior is unchanged until that OTP field QR setting is edited; mapping inherits its visible values.
- Legacy QR geometry controls remain stored for compatibility but are hidden from the Appearance editor.

### Tested
- Synthetic OTP regression cases cover legacy layout, per-field size and error correction, QR-only and text-only modes, and minimum-size rejection.

## [10.3.1] - 2026-11-25

### Fixed
- Avoid a false positive in the repository privacy guard from PKCS#8 PEM delimiter literals used by the passkey validator. Runtime validation remains unchanged.

## [10.3.0] - 2026-11-25

### Added
- QR output per mapped field: text, QR, or both; ECC L/M/Q/H, left/center/right alignment, 0.35/0.40/0.50 mm minimum module, and optional manual size.
- In-memory KeePassXC passkey JSON export field for paper recovery using native KPEX_PASSKEY_* attributes.
- Strict QR physical-size validation: no silent shrinking; block layouts that cannot fit the required module pitch.

### Compatibility
- Existing OTP QR/text positioning, grouping, typography, ECC M, and pagination are unchanged for old templates.
- Existing templates default to text for ordinary fields. Raw passkey secrets are hidden unless explicitly enabled in mapping.

## [10.2.7] - 2026-11-25

### Added
- Independent per-field word hyphenation and language overrides for notes and multiline prose. Inherit, enable or disable hyphenation; inherit, automatically detect or explicitly select an installed language. Preserve overrides in drafts, template JSON, snapshots and cloud sync; refresh language choices after package changes without discarding edits. Technical fields retain their original rendering.
- Regression checks for override precedence, old and new template JSON, mapping drafts, future language codes and localized choices.

## [10.2.6] - 2026-11-25

### Fixed
- Start both mapping views and the installed hyphenation package table with the normal row background; apply zebra striping to the second and every subsequent even data row, independently of the header. Preserve hover and selection styling.

## [10.2.5] - 2026-11-25

### Changed
- Match the installed hyphenation package table to the mapping table: one continuous header, compact rows, and alternating theme-aware row colors matching Cloud Sync. Apply the same striping to both mapping views.
- Show only relevant per-package actions: restore or update, and remove or reset to bundled when applicable. Hide unavailable bulk actions and retain sorting and tooltips. Display author-provided rule versions verbatim and identify upstream revision separately.

## [10.2.4] - 2026-11-25

### Fixed
- Use Avalonia 12 TextBox.PlaceholderText for the hyphenation language search, eliminating compiler warning CS0618.

## [10.2.3] - 2026-11-25

### Added
- Sortable installed hyphenation package table with source, version, update state, size, metadata and per-language actions; searchable installation picker and optional daily update checks. Compare actual upstream blobs, not unrelated repository revisions.
- Per-field alignment override for notes and multiline text, with inherited defaults, draft persistence, localized editor and regression checks.

## [10.2.2] - 2026-11-25

### Fixed
- Assign explicit unique manifest resource names to all eight bundled hyphenation files, preventing CS1508 and excluding unexpected files from the build. Verify the complete resource-name contract in the published executable self-tests.

## [10.2.1] - 2026-11-25

### Fixed
- Discover language packages from the upstream TeX file tree instead of restricting installation to a fixed list. Cache the catalog for offline use and refresh it on demand. Accept valid future and retired language codes in portable configuration; use per-language typesetting minima from the verified source.

## [10.2.0] - 2026-11-25

### Added
- Left, centered, right and justified alignment for notes and multiline prose, with paragraph-aware word hyphenation and shared preview/print geometry. Technical values keep their existing rendering.
- Meziantou Unicode hyphenation engine; Russian, Ukrainian and American English rules embedded from an immutable TeX Hyphenation revision. All discovered upstream language packages are available on demand; the offline catalog snapshot is refreshed dynamically.
- Local package install, update, restore and reset; portable configuration pins exact revisions and SHA-256 file hashes. Cloud configuration restores missing packages from the fixed upstream repository.
- Offline layout and bundled-package regression checks.

## [10.1.3] - 2026-11-24

### Added
- Independent entry icon processing and coloring: shared scheme policy and per-template override with original, grayscale, palette role or individual RGB. Monochrome schemes now recolor raster entry icons; warm and technical schemes use the accent. Preserve alpha and tonal detail, existing templates, explicit overrides and QR contrast.
- Regression tests for icon coloring, inheritance, persistence, localization and actual bitmap pixels.

## [10.1.2] - 2026-11-24

### Changed
- Enable Ctrl-hover and Ctrl-click preview navigation from every main tab.
- Clear fixed preview highlights with Escape, a plain preview click, a repeated Ctrl-click, an empty-area Ctrl-click on the page, a preview mode change or a main tab change. Clearing does not modify template data or reset the chosen section.

## [10.1.1] - 2026-11-24

### Fixed
- Resolve a C# local-variable name collision in the palette color-source dialog (CS0136). Preserve the color-source selector and RGB channel captions.

## [10.1.0] - 2026-11-24

### Added
- Seven shared template palette roles, four ready-to-use color schemes, and individual element colors. Choose a palette role, the original default or an individual RGB/HEX value directly in the element editor. Palette edits preserve literal overrides; old template colors and the original QR contrast are retained.
- Ctrl-hover outlines a single preview element, Ctrl-click fixes its selection and opens the corresponding editor group. Ordinary dragging still pans the preview. A compact, non-interactive viewport label identifies the hovered or fixed element without adding a toolbar row.
- Regression checks for color references, legacy JSON, source validation, ownership, palette and preview gestures.

## [10.0.15] - 2026-11-24

### Fixed
- Reduce decorative emblem picker previews from 24 to 16 DIP to fit the compact 26-DIP selection control without clipping. Keep the printed emblem size, vector artwork and template settings unchanged. Guard the picker glyph dimensions in the build checks.

## [10.0.14] - 2026-11-24

### Fixed
- Restore the template selector and all four template actions to one horizontal row, with Save anchored on the right and the status notice below. Allow horizontal scrolling only when the editor is too narrow to fit the toolbar.

## [10.0.13] - 2026-11-24

### Fixed
- Restore 6 DIP of space between the automatic-size checkbox glyph and its caption in all three automatic numeric editors, without changing row height or spacing for other fields. Guard the caption padding in the build checks.

## [10.0.12] - 2026-11-24

### Fixed
- Use natural caption heights and bottom-aligned 26-DIP editor rows in the template editor. Single-line captions no longer reserve an empty second line; mixed-height captions keep their input controls aligned. Reduce unused horizontal space for short numeric and checkbox labels.

## [10.0.11] - 2026-11-24

### Fixed
- Align all template editor captions and controls using uniform two-line label and editor bands. Place automatic size toggles alongside numeric editors and preserve compact field widths. Add a build-time layout regression check.

## [10.0.10] - 2026-11-24

### Fixed
- Give every template navigation section a distinct Fluent Regular icon. Use dedicated header, footer, field list, key and QR-code glyphs. Add navigation glyph regression tests.

## [10.0.9] - 2026-11-24

### Fixed
- Update the forced-preview build contract for combined duplex cards. Require selection of both records, snapshot isolation, and disabled print/export in forced preview modes.

## [10.0.8] - 2026-11-24

### Changed
- Compact wrapping field editors, themed Fluent navigation glyphs and automatic/manual numeric modes.
- Place global print restrictions with field mapping; preserve the original independent restriction and per-field rule semantics.
- Hide inactive dependent settings while retaining values, record precise footer and frame hit regions, and extend editor regression tests.
- Update the user guide and workflow documentation.

## [10.0.7] - 2026-11-24

### Fixed
- Restore the standard label and paragraph separator in the detailed notes-mode tooltip in all three interface languages. Extend the layout self-test to verify the tooltip format.

## [10.0.6] - 2026-11-24

### Fixed
- Localize all fixed appearance choices in Russian, Ukrainian and English, with explicit notes, cut-guide, reverse-background, icon and font-weight labels. Preserve stored codes and font family names. Add clear notes-mode help and an exhaustive choice-localization self-test.

## [10.0.5] - 2026-11-24

### Fixed
- Use the application palette for the template navigation background, hover and selected items in both themes.

## [10.0.4] - 2026-11-24

### Fixed
- Use the Avalonia 12 FocusChangedEventArgs type for template-field focus events.

## [10.0.3] - 2026-11-24

### Fixed
- Validate the twelve numeric stepper controls in the unified editor by role, direction and repeat timing.
- Align the single-preview crossfade build guard with the editor highlight bindings and render invalidation properties.

## [10.0.2] - 2026-11-24

### Fixed
- Update the build guard for the unified preview while retaining both empty-selection checks and verifying isolation of forced-side samples.

## [10.0.1] - 2026-11-24

### Fixed
- Use an approved synthetic credential prefix in the template preview sample without weakening the repository privacy guard.

## [10.0.0] - 2026-11-24

### Changed
- Consolidate mapping and both card faces into one Template tab with one shared template toolbar and a vertical, element-oriented editor.
- Assign each persisted appearance descriptor to exactly one section and group; hide inactive dependent controls without discarding values.
- Keep legacy template JSON, mapping, cloud storage, and print layout semantics unchanged.
- Add element navigation and UI-only highlights in the existing preview, including isolated front/data-back/empty-back samples and a color palette picker.

## [9.2.5] - 2026-11-24

### Fixed
- Standardize desktop action icons on Fluent System Icons Regular, including database actions, filters, print and confirmation dialogs, cloud actions, settings and updater controls.
- Use explicit glyph font sizes matching the icon bounds; enlarge About update, repair and diagnostics buttons to 18 DIP without changing the cloud footer size.
- Use original Microsoft Fluent Regular SVG paths on the offline OAuth result page; retain app branding, database record images and the existing Fluent vector card emblems.
- Replace obsolete build guards that required hand-authored icons with a project-wide Fluent icon policy check.

## [9.2.4] - 2026-11-24

### Fixed
- Use the existing FluentIcons.Avalonia Regular cloud glyphs for every footer synchronization state and for the upload/download conflict actions. Preserve the 15-DIP footer size and its text-matched theme foreground.

## [9.2.3] - 2026-11-24

### Fixed
- Match the cloud footer glyph foreground to the adjacent status text, including after live theme changes.

## [9.2.2] - 2026-11-24

### Fixed
- Keep all cloud footer status icons monochrome and theme-inherited; distinguish synchronization states by glyph and text rather than hard-coded colors.

## [9.2.1] - 2026-11-24

### Fixed
- Update the build-time footer layout guard for the dedicated cloud activity column while preserving contiguous database metadata and right-aligned version text.

## [9.2.0] - 2026-11-24

### Added
- Show pending cloud saves, configuration transfers, verification, conflicts and errors in the main-window footer without flashing on unchanged background checks.
- Wait for the latest portable configuration to be confirmed before normal exit, update or repair; offer retry, cancel exit or explicitly exit with unconfirmed local changes.
- Track the last confirmed cloud snapshot separately from pending local edits, and require an explicit choice when both copies changed.

### Fixed
- Prevent an older completed upload from clearing newer local changes and avoid re-saving portable settings after the shutdown synchronization barrier.
- Preserve the existing SHA-256 verification and cloud destination safeguards.

## [9.1.16] - 2026-11-23

### Fixed
- Synchronize the Native AOT JSON serialization tests with the 146 appearance settings introduced in 9.1.15 (previously 140).
- Restore the appearance preflight check without weakening the registry and persisted-key consistency guards.

## [9.1.15] - 2026-11-23

### Added
- Expose independent font family, point size and font weight settings for both lines of the decorative empty reverse caption.
- Include installed system and bundled monospaced fonts in the reverse-side caption selectors, with Russian, Ukrainian and English labels and help.
- Preserve legacy typography for existing templates through inherited weights/fonts and automatic language-specific sizes.

### Fixed
- Fit oversized decorative reverse captions to the printable width and adjust line spacing to avoid overlaps or printing failures.
- Add AOT-safe descriptor, JSON round-trip and raster-output regression checks for reverse caption typography.

## [9.1.14] - 2026-11-23

### Changed
- Update GitHub Actions to their Node.js 24-based major versions: checkout v7, setup-dotnet v6, upload-artifact v7 and download-artifact v8.
- Retain the .NET 10 Native AOT build, security checks, SHA-256 validation and manual draft-release publishing workflow.

## [9.1.13] - 2026-11-23

### Fixed
- Display clearly labeled Rename and Delete buttons next to Create in all three print-template toolbars.
- Increase the Rename/Delete Fluent icons to a legible 16-DIP size, consistent with other application actions.
- Localize action captions in Russian, Ukrainian and English, while retaining full descriptive tooltips and personal-template-only availability.

## [9.1.12] - 2026-11-23

### Fixed
- Update the build-time UI regression checks for the seven-column template toolbar shared by Mapping, Appearance, and Duplex.
- Verify Rename/Delete actions and their personal-template-only enabled state while retaining immediate template loading, Create next to the picker, and Save at the far right.

## [9.1.11] - 2026-11-23

### Added
- Rename and delete actions for personal print templates in Mapping, Appearance, and Duplex editors.
- Confirmation before deleting a template, with explicit warning about losing unsaved changes.
- Keep complete front/reverse appearance and mapping when renaming; update active template selection.
- Protect built-in templates, reject duplicate or invalid names, and return to the built-in Archive template after deletion.
- Add native self-test assertions for safe personal template naming.

## [9.1.10] - 2026-11-23

### Changed
- Replace the bright blue accent in the dark theme with a subdued slate-blue tint for checked controls, progress indicators and selection accents.
- Soften selected and hovered row backgrounds, preserving clear selection and accessible contrast with light text.
- Leave the light theme, neutral dark-theme surfaces and behavior unchanged.

## [9.1.9] - 2026-11-22

### Fixed
- Preserve the Test connection and Sync now Fluent icons during cloud progress refreshes by updating only their localized text labels, not the buttons' contents.
- Keep status changes (Checking / Synchronizing) and all three UI languages working without losing the action icons.

## [9.1.8] - 2026-11-22

### Changed
- Align the complete application light/dark palette with Cloud Sync's rendered shell: backgrounds, cards, borders, primary/secondary text, header and footer, plus Fluent region colors.
- Preserve Cloud Sync's reference navigation-tab shades separately from the new main-window surfaces, and retain the dedicated printing canvas colors.
- Add real Fluent vector icons to cloud and update actions without replacing localized button content at runtime.

## [9.1.7] - 2026-11-22

### Fixed
- Make update, recovery and post-restart result dialogs size to their actual content, matching Cloud Sync instead of reserving a fixed 230-DIP height.
- Collapse empty progress details and the hidden helper action button so the temporary updater stays compact.
- Use Fluent graphical icons with the localized Cancel/Close button labels and preserve the theme-aware Card Print branding.

## [9.1.6] - 2026-11-22

### Changed
- Compress the About performance panel: place all four metrics in a single row, with the diagnostics switch and Copy action on the heading row when space permits.
- Reserve 2x2 metrics and stacked actions for genuinely narrow windows, avoiding the premature 1020-DIP breakpoint and unnecessary vertical whitespace.
- Preserve the existing measurements, diagnostics behavior, update controls and technical information sections.

## [9.1.5] - 2026-11-22

### Changed
- Make the About page update panel the first full-width card, with status on the left and the check/install-or-repair actions aligned on the right.
- Place the full-width preview performance card second; arrange four metrics in a compact row and the diagnostics actions at the right.
- Keep Components & Versions, Graphics & Environment, and Printing & Export below in their original layout, with responsive behavior for narrow windows.
- Keep the safe diagnostic-copy hint as a tooltip and retain visible feedback after copying.

## [9.1.4] - 2026-11-21

### Fixed
- Pin patched .NET 10 SDK selection with a root global.json (latestFeature within .NET 10.0), preventing Windows GitHub runners with preinstalled .NET 11 from overriding the installed .NET 10 SDK.
- Verify the resolved SDK in both Windows CI and draft-release workflows immediately after setup-dotnet, before Native AOT compilation.
- Add an explicit SDK-selection regression guard while retaining the existing patched Native AOT compiler security checks.

## [9.1.3] - 2026-11-21

### Fixed
- Fix the Unicode showcase layout self-test: shape each printable line after the same hard-break/wrapping step used by card rendering, not a raw multiline string.
- Preserve missing-glyph checks for all printable Cyrillic, Latin and Greek characters, with separate title/notes/description diagnostics and actual print fonts.

## [9.1.2] - 2026-11-21

### Fixed
- Curate the showcase corpus: security extras belong only to relevant demo records, not to every third/fourth entry.
- Replace unsupported CJK/Arabic characters in the Unicode showcase with deliberate Cyrillic, Latin and Greek sample text; assert no missing glyphs in the printing font.
- Prevent two horizontal separators at a section boundary and extra dividers within wrapped values in the QR/recovery design.
- Give QR template titles the full header width rather than forcing multi-line titles next to a group badge.
- Start with ten intentionally composed example cards; keep all 40 records and specialized stress cases available for selection.
- Extend Native AOT layout self-tests for field boundaries, glyph coverage and well-scoped security samples.

## [9.1.1] - 2026-11-21

### Fixed
- Reduce overly large title, label and value fonts across the three built-in showcase templates, especially the QR/security template.
- Reduce maximum recovery-code font sizes and compact note typography without altering field data, QR geometry or the editable personal templates.
- Match the native layout smoke test to practical print-size typography bounds.

## [9.1.0] - 2026-11-21

### Changed
- Replace the five shallow built-in appearance styles with three complete, read-only showcase print templates (editorial archive, technical recovery, QR/security), each with distinct front, reverse, geometry, typography, and field mapping.
- Keep old classic/minimal style codes loadable by existing personal templates; do not introduce a configuration migration.
- Expand the offline demo vault to 40 synthetic records showing TOTP/HOTP, BitLocker, multi-column recovery codes, long multiline values, backup URLs, phone logins, Unicode, optional fields, and varied icons.
- Seed printed, unprinted, and partially printed demo records plus sample history strictly in the in-memory tracking ledger, without touching the real print-tracking folder.

### Tested
- Extend the published executable's layout smoke checks to validate the three preset maps, representative paginated card layouts, and QR rendering.

## [9.0.4] - 2026-11-21

### Fixed
- Remove the redundant mapping scope explanation from the field list above the table.
- Suppress false field-validation errors while viewing read-only built-in templates; keep numeric validation for editable personal templates.
- Add mapping self-tests for read-only and editable validation states.

## [9.0.3] - 2026-11-21

### Fixed
- Use the unified unsaved-template confirmation handler before switching configuration storage, fixing CS0103 from the incomplete 9.0.0 refactor.
- Detect stale references to the removed mapping-only confirmation handler in the pre-build confirmation policy regression check.

## [9.0.2] - 2026-11-21

### Fixed
- Update the typography regression checks for the unified template manager in Mapping, Appearance and Duplex.
- Require the shared `UiTemplate` heading to retain its semantic style in all three tabs, without weakening the 14-DIP heading contract.

## [9.0.1] - 2026-11-21

### Fixed
- Update the build-time confirmation policy check for the unified template unsaved-changes handler.
- Verify that unsaved template state and whole-template Save remain present without weakening file-output, virtual-printer or danger-action checks.

## [9.0.0] - 2026-11-21

### Changed
- One complete print template now owns both card faces and the entire field mapping; no independent mapping.json persistence.
- Mapping, Appearance and Duplex share the same template selection, Create and full-template Save toolbar.
- Built-in templates are completely read-only, including field mapping and per-field reset controls.
- Move mapping view options above the field table and the service subdomains button to the table card's top right.
- Cloud archives validate mapping embedded in templates; detached mapping.json is no longer portable.
- Explicit cloud upload can replace an older incompatible remote archive; automatic synchronization remains strict.
- A template's unsaved changes are tracked as one operation and must be saved together.

### Tests
- Exercise embedded mapping parsing, built-in mapping read-only state, cloud validation, and unified template UI contracts.

## [8.0.32] - 2026-11-20

### Fixed
- Use the common Avalonia Window type when choosing the application or updater window; correct CS0173 during managed/AOT compilation.
- Guard the Windows-only EventWaitHandle.OpenExisting call with OperatingSystem.IsWindows to satisfy CA1416 without disabling platform warnings.

## [8.0.31] - 2026-11-20

### Fixed
- Correct the single-instance startup regression check to match the actual main window assignment and activation attachment.
- Keep the mutex, activation signal and worker/self-test isolation checks unchanged.

## [8.0.30] - 2026-11-20

### Changed
- Increase spacing between the Theme/Language selectors and the following header labels without changing selector widths.
- Reduce only the right-side header padding from 24 to 12 DIP while preserving the 24-DIP left margin.

## [8.0.29] - 2026-11-20

### Added
- Enforce a single interactive window per Windows logon session using a named kernel mutex.
- A second launch signals the existing process, restores a minimized window and requests foreground activation instead of starting a second window.
- Keep update/recovery/reset workers and CLI self-tests independent of the UI instance gate.
- Add a build regression guard for singleton startup and existing-window activation.

## [8.0.28] - 2026-11-20

### Fixed
- Use the same 14-DIP text size for header labels, selected values and expanded items in Theme, Language and Storage selectors.
- Add a build regression check for header dropdown typography in all three selectors.

## [8.0.27] - 2026-11-20

### Changed
- Match the Cloud Sync header: 48-DIP DPI-aware icon, 23-DIP application title, 12-DIP subtitle, and 76-DIP header.
- Match the Cloud Sync theme/language selectors (132/142 DIP wide, 34 DIP high) and typography; keep the Card Print storage selector in the same visual family.
- Update the build-time header/icon regression checks for the new dimensions.

## [8.0.26] - 2026-11-20

### Fixed
- Give the service-subdomain list a theme-aware input background instead of the default Fluent graphite color.
- Theme the list items, hover states, and multi-selection using the Card Print light/dark palette without affecting other lists.

## [8.0.25] - 2026-11-20

### Fixed
- Remove the 152-DIP minimum width from the mapping Save button; it now sizes to its icon and short label.

## [8.0.24] - 2026-11-20

### Fixed
- Correct the mapping toolbar build preflight XPath: `Grid.Column` is a single XML attribute name, not an XML namespace-qualified `Column` attribute.
- Verify that the scope description occupies column 2 and is right-aligned next to the single Save button.

## [8.0.23] - 2026-11-20

### Changed
- Selecting a template in either design editor now loads it immediately; remove the separate Load button.
- Keep Create next to the picker and Save at the right edge; the Create button now has a short caption.
- Prompt before discarding unsaved template edits, restoring the active selection on cancellation or load failure.
- Right-align the mapping scope description beside Save; hide the redundant Saved status and shorten Save in all three languages.
- Update UI build preflight rules to validate the new template selector behavior and compact mapping toolbar.

## [8.0.22] - 2026-11-20

### Fixed
- Update the mapping toolbar UI preflight for the new four-column layout, preserving single Save action, mapping reset and no-Apply checks.

## [8.0.21] - 2026-11-20

### Changed
- Align the YubiKey panel background with the surrounding storage card.
- Compress template management in both design editors to two lines: template selection, Create…, Load and Save, followed by a single status line.
- Create personal templates in a named modal with Create and Cancel; successfully created templates become active immediately.
- Put mapping scope information on the title row and shorten Save labels in Russian, Ukrainian and English.

## [8.0.20] - 2026-11-20

### Fixed
- Prevent unhandled dispatcher exceptions during storage switching, even when callbacks, status text, or UI restoration throw.
- Isolate storage operation subscribers so one faulty listener cannot terminate the process or suppress other listeners.
- Guard the Settings tab async selection handler and its final UI refresh independently.
- Add Native AOT self-test coverage for throwing storage observers and UI recovery operations.

## [8.0.19] - 2026-11-20

### Fixed
- Permanent backups are complete verified snapshots of all application configuration roots, never per-operation fragments.
- Backups use chronological date/time names, retain only the three newest verified snapshots, and discard legacy partial or corrupt backup folders at startup.
- Storage switching, cloud application and mapping recovery now use full backups; transient rollback data is always removed after the operation.
- Full reset seals a verified multi-root backup before remote replacement or local deletion and preserves print-tracking as an indivisible directory unless explicitly cleared.

## [8.0.18] - 2026-11-20

### Changed
- Full settings reset now covers system, portable, and cloud-cache configuration, replaces the remote cloud archive with a verified clean snapshot, and restores default settings.
- Treat print-tracking as one atomic folder: keep all history and statuses unless explicitly requested to delete the entire folder everywhere.
- Clean obsolete and unknown entries from application-owned configuration roots on startup; preserve only current-format configuration, templates, and print-tracking.
- Use dated backup folders (YYYY-MM-DD_HH-mm-ss-fff), retaining at most three on startup and after successful reset.
- Remove obsolete cloud verification and destination-journal compatibility fallbacks; missing storage mode now defaults to system storage.
- Clear Card Print's Windows Credential Manager entries after successful reset, without modifying KeePassXC databases or key files.

All notable changes to KeePassXC Card Print are documented **only in this file**.
Other documentation describes the current release and must not contain a version-by-version history.

## [8.0.17] - 2026-11-20

### Fixed
- Initialize the reset-settings dialog using generated Avalonia XAML initialization so named controls are bound before the constructor accesses them, preventing NullReferenceException and allowing the confirmation dialog to open.

## [8.0.16] - 2026-11-20

### Fixed
- Replace reflection-based ComboBox item bindings with typed compiled bindings compatible with Native AOT.
- Preserve disabled cloud-storage choices in both storage selectors without using reflection.

## [8.0.15] - 2026-11-20

### Fixed
- Route storage choices from both selectors through the same transition method; the header now reflects the persisted active storage instead of a pending selection.
- Disable the cloud option until the saved connection is verified and the configuration mapping is compatible; show the reason in Settings.
- Separate active storage, connection verification, synchronization and the latest operation message.
- Clear stale operation errors after a successful attempt; retain full diagnostics in the local log.
- Show reset-button feedback beside the button, including launch failures, instead of silently recording an error in cloud status.

## [8.0.14] - 2026-11-20

### Fixed
- Guard calls to the Windows-only settings reset worker and launcher so platform compatibility analysis (CA1416) succeeds without suppressing warnings.

## [8.0.13] - 2026-11-20

### Added
- Add an explicit Settings > Maintenance reset dialog with current/all-local storage scope and a separate, unchecked-by-default option to delete print history and printed-card tracking.
- Create a checksum-verified local backup of each affected file before deletion. Keep KeePassXC databases, key files, the remote cloud archive, stored Windows credentials and unrelated application data untouched.
- Run the reset after the original application exits, then restart in the appropriate storage mode; report the result and backup directory on first startup.
- Add isolated reset tests for print-history preservation, explicit history clearing, backup verification and unrelated-file protection.

### Improved
- Fix the unhandled managed NullReferenceException reported from SettingsView.OnStorageChanged by removing async-void event continuations and containing failures in the storage-selection/modal UI path; also capture switch and remote-apply exceptions in local diagnostics.

## [8.0.12] - 2026-11-19

### Fixed
- Detect incompatible field mappings at the active configuration source, not just in the cloud cache; show the affected path and recovery action even before cloud storage is enabled.
- Before switching to cloud storage, reject invalid source mappings with an actionable Settings dialog rather than copying them into the cache and failing the upload.
- Serialize and back up recovery of both the active source and a damaged cloud cache, retaining every original mapping separately and requiring manual review before cloud synchronization resumes.
- Disable manual cloud synchronization while another storage mode is selected; present an inactive status instead of a stale cloud-sync error, and clear the obsolete status after repair.
- Add mapping source selection and dual-root recovery regression tests. No automatic mapping reset or cloud overwrite.

## [8.0.11] - 2026-11-19

### Fixed
- Add explicit, loss-preserving mapping recovery for incompatible cloud-cache mapping.json files; restore the most recent valid saved rules from local/system/backup storage when available.
- Always save the original invalid mapping outside the synchronized cloud cache before replacing it. A reset to empty rules requires explicit warning and confirmation.
- Pause automatic synchronization across restarts until the recovered mapping is reviewed and manually synchronized. Serialize recovery with active cloud operations.
- Localize the recovery UI and add native cloud self-tests for backup, restoration, reset and review marker.

## [8.0.10] - 2026-11-19

### Improved
- Replace ambiguous Yes/No storage-selection dialogue with two explicit transfer directions, showing source and destination paths, overwrite consequences and action-specific buttons.
- Show the configured cloud provider and remote `configuration.zip` path, distinguish the local cloud cache from the remote copy, and explain when nothing is copied.
- Use the same decision layout when selecting a new cloud destination; keep original data-movement semantics and RU/UK/EN localization.
- Add non-UI cloud self-tests for dialog choices across cloud, system, local and destination-change flows.

## [8.0.9] - 2026-11-19

### Fixed
- Show a single S3 provider choice for Amazon S3, Cloudflare R2 and compatible endpoints, without modifying existing R2 credentials or remote destination fingerprints.
- Preserve cloud connection verification across restarts, harmless UI refreshes and Proton CLI update-check preference changes; accept and migrate 8.0.8 verification markers.
- Stop invalidating verified access when a user merely edits a draft connection field; invalidate only after saving changed connection parameters or credentials.
- Resume cloud synchronization if an unsaved connection edit is reverted, and show a distinct warning for unverified draft changes.
- Extend Native AOT cloud self-tests for R2 compatibility and verification fingerprint stability.

## [8.0.8] - 2026-11-19

### Improved
- Upgrade KeePassXC.CloudTransport to 1.0.4 to display real byte-transfer progress for HTTP cloud providers during manual and background synchronization, including connection tests.
- Keep the thin, subdued progress bar. Show transferred/total payload bytes and percentages only when the transport supplies a known total; use non-animated stage text for Proton CLI and show actual final transferred bytes.
- Avoid stale progress from preceding uploads or downloads using per-operation transfer identities and phase/direction filtering. Retain RU/UK/EN labels and Native AOT self-test coverage.

## [8.0.7] - 2026-11-19

### Improved
- Replace the fast indeterminate cloud progress animation with a subtle,
  non-animated four-stage indicator for explicit tests and manual sync.
- Show localized stage numbers without inventing byte-transfer percentages.
- Suppress the progress bar when the operation has no measurable stage
  (background synchronization and interactive authorization).

## [8.0.6] - 2026-11-19

### Fixed
- Separate connection verification from configuration transfer: testing a cloud
  connection never opens a migration dialog or reads/writes configuration.zip.
- Serialize authentication, connection probes and archive synchronization with
  the same engine gate, guard against repeated UI commands and handle shutdown.
- Bind the sync journal to a cloud destination: rechecking the existing cloud
  resumes LWW without a migration prompt; changing the destination requires an
  explicit upload/download choice before any automatic write.
- Recognize 8.0.5 journals by their matching remote snapshot identifier, without
  silently adopting unrelated or missing cloud archives.
- Protect file-watcher, background sync and UI progress callbacks from uncaught
  exceptions. Log diagnostics locally without tokens or archive contents.

### Improved
- Show a visible, localized progress indicator with actual test phases and
  manual/background synchronization stages.
- Add Native AOT self-tests for destination binding and a mock connection probe
  that proves configuration.zip is not read or modified.

## [8.0.5] - 2026-11-18

### Fixed
- Diagnose incompatible `mapping.json` structures during cloud snapshot validation,
  including a format-tagged JSON envelope at `$.format`, instead of surfacing
  an unhelpful JSON-to-FieldRule conversion exception.
- Keep malformed mapping files untouched and refuse an unsafe upload or
  replacement while their format remains incompatible.
- Distinguish successful cloud connection verification from synchronization
  errors; localize the actionable mapping-format diagnostic in RU/UK/EN.
- Preflight portable configuration before a connection test on an active cloud
  profile can trigger further archive operations.
- Add Native AOT cloud self-test coverage for unsupported mapping envelopes.

## [8.0.4] - 2026-11-18

### Added
- Host-owned, branded Google OAuth callback pages matching Card Print theme and
  RU/UK/EN localization for successful and failed authorizations.
- Upgrade the pinned KeePassXC.CloudTransport dependency to 1.0.3 for external
  OAuth callback HTML support, without duplicating the OAuth loopback listener.

## [8.0.3] - 2026-11-18

### Added
- Preconfigured KeePassXC Card Print Google OAuth Desktop client with optional
  advanced override; OAuth tokens remain in Windows Credential Manager.
- Configurable cloud folder (default KeePassXC-Card-Print) across all providers,
  with path validation and separate read/write/delete connection preflight.
- Proton Drive CLI auto-discovery, official SHA-512 validated download/update,
  idle lease, transactional binary replacement, local rollback and daily checks.

### Fixed
- Reject unconfigured and unverified cloud storage transitions without crashing.
- Invalidate the verified connection after edits or authentication changes;
  suspend cloud sync until another successful verification.
- For an active cloud profile reconfiguration, require an explicit user choice
  before importing or replacing any pre-existing configuration.zip.

## [8.0.2] - 2026-11-18

### Fixed
- Replace obsolete Avalonia TextBox.Watermark with PlaceholderText on the
  Settings cloud endpoint field (AVLN5001).
- Make the existing About update-control refresh guard effective, removing
  the unused-field compiler warning (CS0414).
- Expose a public default XAML constructor for UpdateOperationWindow while
  retaining its explicit operation constructor (AVLN3001).

## [8.0.1] - 2026-11-18

### Fixed
- Move Windows Credential Manager P/Invoke, browser integration and Proton CLI
  process launching into platforms/windows; shared synchronization now obtains
  cloud host services through the platform abstraction.
- Restore the strict platform-boundary build check without weakening build.ps1.

## [8.0.0] - 2026-11-18

### Added
- Cloud configuration cache and one-archive Last Write Wins synchronization through
  pinned KeePassXC.CloudTransport 1.0.2 (Google Drive, Proton Drive, WebDAV, S3/R2).
- SHA-256 manifest, bounded extraction, strict allow-list, upload verification,
  transactional remote apply and rollback; local pending journal and offline retries.
- Synchronization of appearance, mappings, domains, templates, and print-tracking
  history without exporting machine-bound UI settings, local vault paths or secrets.
- Cloud-first storage selector, new right-anchored Settings tab and the application
  auto-update preferences moved out of About; RU/UK/EN captions.
- Native AOT executable self-test entry point `--self-test-cloud`.

## [7.1.1] - 2026-11-15

### Fixed
- Localized, branded title-bar captions for all update, repair and result windows instead of Avalonia's default "Window".
- Foreground activation for the relaunched application after updates, repairs and rollbacks, including handoff from a 7.1.0 helper; no permanent always-on-top state.

## [7.1.0] - 2026-11-15

### Added
- Unified Avalonia progress dialogs for manual release checks, update preparation and recovery.
- A standalone Avalonia progress window in the temporary updater, with live file-level progress and rollback status.
- Per-installation, one-time results displayed after the updated application successfully starts.
- Compatibility notice on the first successful upgrade from a 7.0.x updater.
- Visual feedback for automatic on-exit installations without interrupting background downloads.

## [7.0.3] - 2026-11-15

### Changed
- Arrange preview performance and update controls side by side as compact cards.
- Reflow both cards into stacked rows in narrow windows; present performance metrics in a two-by-two grid.
- Prevent cramped diagnostics controls and preserve vertical reachability without horizontal scrolling.

## [7.0.2] - 2026-11-15

### Fixed
- Refresh update and recovery controls immediately when the application language changes.
- Observe About view-model localization changes without requiring a tab switch; detach event handlers when the view leaves the visual tree or changes DataContext.

## [7.0.1] - 2026-11-15

### Fixed
- Wire automatic update preferences to Avalonia 12 `IsCheckedChanged` in code-behind,
  avoiding unsupported `Checked` / `Unchecked` XAML members during compilation.

## [7.0.0] - 2026-11-15

### Added
- Automatic GitHub Release checks (on startup and daily), optional downloads, and
  installation on exit, after confirmation, or manually in the About page.
- Explicit `--reinstall` recovery of the current immutable release, including
  user confirmation, verification, and a clean restart.
- GitHub Immutable Release attestation validation using pinned TUF trust roots,
  Sigstore/Fulcio identity, signed timestamps, tag identity and SHA-256.
- Recursive update of portable fonts, licenses and native runtime dependencies;
  per-installation ownership manifests and removal of unchanged obsolete files.
- Transactional installation with backups, rollback after failure, and recovery
  following interrupted installs. Private settings and databases remain untouched.
- Offline update policy, archive, nested-path, rollback and integrity self-tests.

## [6.2.5] - 2026-11-12

### Changed
- Use the selected cinematic hero collage on the README and GitHub Pages site.
- Synchronize the application and current-release documentation version with 6.2.5.

## [6.2.4] - 2026-11-12

### Changed
- Add a version-independent promotional collage and a demo-only screenshot gallery to the README.
- Add a GitHub Pages site with a dark desktop-inspired Cayman theme, overview, user guide, image gallery and privacy policy, served from `docs/`.
- Align current documentation examples and the application version with 6.2.4; application behavior is unchanged.

## [6.2.3] - 2026-11-12

### Fixed
- Localize context-menu and export-flyout commands as their popup visual roots open.
- Translate sheet-preview settings tooltips in their own flyout visual root.
- Translate each dynamic printer-driver diagnostic line, including duplex capability.
- Keep mapping-defined field captions, user content and card data unchanged.

## [6.2.2] - 2026-11-12

### Fixed
- Corrected a C# collection-initializer syntax error in the print dialog's
  localized calibration-axis labels. The pre-AOT managed build now receives a
  valid `string[]` initializer followed by LINQ translation.

## [6.2.1] - 2026-11-12

### Fixed
- Completed localization of print dialogs, print tracking,
  preview messages, workflow warnings, menus, tooltips and notifications.
- Localized appearance-editor parameters across Russian, Ukrainian and English.
- Updated language-dependent editor sections, choices and template labels without changing persisted configuration identifiers.
- Localized static XAML chrome, print-related dialogs and record status text without changing KDBX data.
- Kept the documentation version synchronized with the application version.

### Changed
- Introduced a single changelog as the authoritative place for release-to-release changes.
- Documentation examples and release procedures now describe version 6.2.1.
