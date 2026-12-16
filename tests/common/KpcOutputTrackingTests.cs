using System.Runtime.Versioning;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Rendering;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

[SupportedOSPlatform("windows")]
internal static class KpcOutputTrackingTests
{
    private static void Check(bool condition, string label) => TechnologyTests.Require(condition, "KPC output: " + label);
    internal static void Run(string folder, CancellationToken token)
    {
        string dir = Path.Combine(folder, "output-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        string source = Path.Combine(dir, "synthetic.kdbx");
        Guid root, entry;
        using (var db = KdbxDatabase.Create(TechnologyTests.FixturePassword))
        {
            var e = new Entry { Title = "Synthetic output", Password = "SYNTHETIC-output" };
            db.RootGroup.AddEntry(e); root = db.RootGroup.Uuid; entry = e.Uuid; db.SaveAs(source, token);
        }
        using var key = new CompositeKey().AddPassword(TechnologyTests.FixturePassword);
        var fresh = KpcMetadataCommit.ReadFresh(source, key, root, token);
        var binding = new KpcMetadataBinding(source, root, KpcMetadataRead.Absent, fresh.FileHash);
        var store = new KpcPendingStore(Path.Combine(dir, "pending"));
        var record = new VaultRecord { Uuid = entry, Title = "Synthetic output", Password = "SYNTHETIC-output" };
        using var verification = KpcVerificationKey.TryOpen(Path.Combine(dir, "verification"), create: true)
            ?? throw new InvalidDataException("KPC output: local verification key unavailable");
        var freshness = KpcFreshnessIndex.Capture(null, root, [record], null, verification, token);
        using var tracking = new KpcOutputTracking(binding, key, store, freshness: freshness);
        KpcFreshnessTests.Run(dir, root, record, verification);
        var card = new PhysicalCard(new CardPart(record, [], 1, 2), new CardPart(record, [], 2, 2));
        var paper = PaperGeometry.Resolve("A4");
        var slot = new CardSheetSlot(0, card, 0, 0);
        CardPrintSheet front = new(paper, 1, false, [slot]);
        CardPrintSheet back = new(paper, 1, true, [slot]);
        KpcOutputTracking.Reservation Begin() => tracking.Begin([front, back], null) ?? throw new InvalidDataException("KPC output: reserve " + tracking.Status.Diagnostic);
        KpcOrdinaryState Current() => tracking.Effective!.Records.Single(r => r.EntryUuid == entry).Ordinary!;
        // A physical reverse sheet with no DATA or ordinary continuation is
        // not output evidence and must not create an uncommittable checkpoint.
        var blankCard = new PhysicalCard(new CardPart(record, [], 1, 1), null);
        CardPrintSheet blankBack = new(paper, 2, true, [new CardSheetSlot(0, blankCard, 0, 0)]);
        var blank = new KpcPrintOutcome();
        blank.Record([blankBack], KpcPrintEvidence.Submitted);
        Check(!blank.HasOutput, "blank reverse is not output evidence");
        // Opening and cancellation do not write the source or leave a slot.
        Check(store.Read(source) is null, "open does not reserve");
        var cancel = Begin();
        Check(store.Read(source)?.Phase == KpcPendingPhase.Reserved, "reservation durable");
        Check(tracking.Complete(cancel) && store.Read(source) is null, "cancel restores empty slot");
        Check(binding.MatchesFile(KpcMetadataCommit.ReadFresh(source, key, root, token).FileHash), "source unchanged");
        var pdf = Begin(); pdf.Outcome.Record([front, back], KpcPrintEvidence.Pdf);
        Check(tracking.Complete(pdf), "PDF staged");
        Check(Current().Count == 0 && Current().PrintedParts.Length == 0 && Current().Evidence == KpcPrintEvidence.Pdf, "PDF not physical proof");
        var before = store.Read(source)!;
        cancel = Begin();
        Check(store.Read(source)?.ReservedPrior?.Commit == before.Commit, "prior result durable through reservation");
        Check(tracking.Complete(cancel), "cancel accumulated job");
        Check(store.Read(source)?.Commit == before.Commit, "prior pending restored");
        var partial = Begin(); partial.Outcome.Record([front, back], KpcPrintEvidence.Submitted);
        partial.Outcome.Record([front], KpcPrintEvidence.Confirmed);
        partial.Outcome.Record([back], KpcPrintEvidence.Confirmed, new HashSet<int> { 0 });
        Check(tracking.Checkpoint(partial) && store.Read(source)?.Phase == KpcPendingPhase.Reserved, "partial checkpoint durable but not replayable");
        Check(tracking.Complete(partial), "partial staged over PDF");
        Check(Current().Count == 1 && Current().PrintedParts.SequenceEqual(new[] { 1 }) && Current().Evidence == KpcPrintEvidence.Partial, "partial evidence and single increment");
        var complete = Begin(); complete.Outcome.Record([front], KpcPrintEvidence.Confirmed); complete.Outcome.Record([back], KpcPrintEvidence.Confirmed);
        Check(tracking.Complete(complete), "second print staged");
        Check(Current().Count == 2 && Current().PrintedParts.SequenceEqual(new[] { 1, 2 }), "two logical jobs not four sides");
        var result = tracking.Retry(); Check(result.Status == KpcCommitStatus.Verified, "verified commit " + result.Diagnostic);
        Check(store.Read(source) is null && tracking.Retry().Status == KpcCommitStatus.Verified, "retry does not duplicate");
        var persistedOrdinary = KpcMetadataCommit.ReadFresh(source, key, root, token).State!.Records.Single().Ordinary!;
        Check(persistedOrdinary.Count == 2, "persisted count");
        Check(freshness.Ordinary(entry, persistedOrdinary) == KpcFreshness.Current, "ordinary verification persisted");
        Check(KpcFreshnessIndex.Capture(null, root, [new VaultRecord { Uuid = entry, Title = "changed" }], null, verification, token)
            .Ordinary(entry, persistedOrdinary) == KpcFreshness.Stale, "changed ordinary source");
        var unknown = Begin(); unknown.Outcome.Record([front], KpcPrintEvidence.Unknown);
        Check(tracking.Complete(unknown), "uncertain submission staged");
        Check(Current().Count == 2 && Current().Evidence == KpcPrintEvidence.Unknown, "uncertain not confirmed");
        // A Reserved slot is not blindly replayed, even after re-open.
        var unresolved = Begin();
        Check(store.Read(source)?.Phase == KpcPendingPhase.Reserved, "crash leaves reservation");
        using var secondKey = new CompositeKey().AddPassword(TechnologyTests.FixturePassword);
        using var reopened = new KpcOutputTracking(binding, secondKey, store);
        Check(reopened.Retry().Status == KpcCommitStatus.Uncertain, "reserved never replayed");
        Check(tracking.Complete(unresolved), "restore prior after test");
        Check(tracking.Retry().Status == KpcCommitStatus.Verified, "commit uncertain evidence without claiming print");
        // The exact same collector covers archive-only and combined jobs. The
        // first archive admission must durably establish the provisional IDs.
        using var vault = KdbxDatabase.OpenWithKey(source, key, token);
        using var archive = KdbxArchiveCapture.Capture(vault);
        using var identity = KpcSourceIdentity.BindConfirmed(archive, tracking.Effective!.DatabaseId, root, new Dictionary<Guid, Guid>());
        var options = new KpcPrintOptions(false, true, false, false, 50, KpcSelectionMode.Full, KpcSelectionFlags.Attachments, []);
        var request = new KpcPrintRequest(entry, new(KpcSelectionMode.Full, KpcSelectionFlags.Attachments));
        using var plan = KpcPrintPlan.Build(archive, identity, [request], options, KpcQrProfile.Resolve(54, 85.6), null, token, verification: verification);
        var archivePages = plan.Cards.Select((c, i) => new CardPrintSheet(paper, i + 2, false, [new CardSheetSlot(i + 1, c, 0, 0)])).ToArray();
        var combined = new[] { front }.Concat(archivePages).ToArray();
        var issued = tracking.Begin(combined, plan) ?? throw new InvalidDataException("KPC output: archive admission " + tracking.Status.Diagnostic);
        Check(KpcMetadataCommit.ReadFresh(source, key, root, token).State!.Records.Single().RecordId == plan.Recipes[0].Revision.RecordId, "identity persisted before DATA output");
        issued.Outcome.Record(combined, KpcPrintEvidence.Confirmed);
        Check(tracking.Checkpoint(issued) && tracking.Complete(issued), "combined outcome staged");
        Check(Current().Count == 3 && tracking.Effective!.Revisions.Length == 1 && tracking.Effective.Cards.Length == plan.Cards.Count, "one combined snapshot");
        Check(tracking.Effective.Cards.All(c => c.A?.Evidence == KpcPrintEvidence.Confirmed), "archive face confirmation");
        Check(tracking.Retry().Status == KpcCommitStatus.Verified, "combined verified commit");
        var persisted = KpcMetadataCommit.ReadFresh(source, key, root, token).State!;
        var revision = persisted.Revisions.Single();
        Check(revision.Verification?.Length == 32, "archive verification persisted");
        // External clear retains the root UUID but invalidates all DATA IDs.
        // An already open session must not authorize the obsolete plan.
        string savedSource = Path.Combine(dir, "before-external-clear.kdbx");
        string externalClear = Path.Combine(dir, "external-clear.kdbx");
        var beforeClear = KpcMetadataCommit.ReadFresh(source, key, root, token);
        File.Copy(source, savedSource);
        KpcMetadataStateCandidate.Prepare(source, externalClear, key, root, beforeClear.Encoded, null, token);
        try
        {
            File.Copy(externalClear, source, true);
            Check(tracking.Begin(archivePages, plan) is null && store.Read(source) is null,
                "cached archive identity cannot authorize output after external clear");
        }
        finally { File.Copy(savedSource, source, true); }
        using var reopenedVault = KdbxDatabase.OpenWithKey(source, key, token);
        using var reopenedArchive = KdbxArchiveCapture.Capture(reopenedVault);
        var opened = KpcFreshnessIndex.Capture(reopenedArchive, root, [record], persisted, verification, token);
        Check(opened.Archive(persisted.DatabaseId, revision) == KpcFreshness.Current, "original archive selection current after KDBX reopen");
        reopenedVault.FindEntry(e => e.Uuid == entry)!.Password = "SYNTHETIC-changed";
        using var changedArchive = KdbxArchiveCapture.Capture(reopenedVault);
        Check(KpcFreshnessIndex.Capture(changedArchive, root, [record], persisted, verification, token).Archive(persisted.DatabaseId, revision)
            == KpcFreshness.Stale, "changed selected archive data stale");
        Check(KpcFreshnessIndex.Capture(archive, root, [record], persisted, null, token).Archive(persisted.DatabaseId, revision)
            == KpcFreshness.Unknown, "missing verification key unknown");
        Check(KpcFreshnessIndex.Capture(archive, root, [], persisted, verification, token).Archive(persisted.DatabaseId, revision)
            == KpcFreshness.Deleted, "missing identified source entry deleted");
        // Legacy import does not overwrite new facts or infer historical totals.
        var legacy = new PrintTrackingData { Entries = [new PrintEntryState { EntryId = entry, Tracked = true, TotalParts = 2, PrintedParts = [2] }] };
        Check(tracking.ImportLegacy(legacy, false).Status != KpcCommitStatus.Verified, "legacy needs ownership confirmation");
        Check(tracking.ImportLegacy(legacy, true).Status == KpcCommitStatus.Verified, "explicit legacy import");
        Check(tracking.Effective!.Migrated && Current().Count == 3, "legacy preserves current ordinary facts");
        Check(tracking.ImportLegacy(legacy, true).Status == KpcCommitStatus.Conflict, "legacy import is one-time");
        // Uncertain output cannot turn into a second print. Accept only an
        // actual durable checkpoint; an empty reservation is not an observation.
        var actual = KpcMetadataCommit.ReadFresh(source, key, root, token);
        var resumedBinding = new KpcMetadataBinding(source, root, new(actual.Encoded, actual.State, false), actual.FileHash);
        using var resumedKey = new CompositeKey().AddPassword(TechnologyTests.FixturePassword);
        using var resumed = new KpcOutputTracking(resumedBinding, resumedKey, store);
        var staged = resumed.Begin([front], null)!;
        staged.Outcome.Record([front], KpcPrintEvidence.Submitted);
        Check(resumed.Checkpoint(staged), "durable observed checkpoint");
        using var decisionKey = new CompositeKey().AddPassword(TechnologyTests.FixturePassword);
        using var decision = new KpcOutputTracking(resumedBinding, decisionKey, store);
        Check(decision.Retry().Status == KpcCommitStatus.Uncertain && decision.CanAcceptCheckpoint, "recovered checkpoint needs decision");
        Check(decision.ResolvePending(true).Status == KpcCommitStatus.Verified && store.Read(source) is null, "observed checkpoint accepted without printing");
        Check(decision.Effective!.Records.Single().Ordinary!.Count == 3, "checkpoint submission not confirmation");
        var oldId = decision.Effective.DatabaseId;
        Check(decision.ClearPrintData().Status == KpcCommitStatus.Verified, "verified removal");
        Check(decision.Effective is null && decision.SavedEncodedBytes == 0 && store.LegacyBlocked(root), "clear resets state and blocks legacy");
        var afterClear = KpcMetadataCommit.ReadFresh(source, decisionKey, root, token);
        Check(afterClear.State is null && afterClear.Encoded is null && afterClear.EntryIds.Contains(entry), "clear removes own state only");
        Check(KpcMetadataCommit.ReadFresh(source + ".kpc-meta.bak", decisionKey, root, token).State?.DatabaseId == oldId, "encrypted backup preserved");
        Check(decision.ImportLegacy(legacy, true).Status == KpcCommitStatus.Conflict, "legacy cannot resurrect after clear");
        var newJob = decision.Begin([front], null)!;
        newJob.Outcome.Record([front], KpcPrintEvidence.Confirmed);
        Check(decision.Complete(newJob) && decision.Retry().Status == KpcCommitStatus.Verified &&
            decision.Effective!.DatabaseId != oldId, "new identity after clear");
        // Deny replacement while permitting reads. Ordinary print accounting
        // must continue accumulating when the writer proves no replacement.
        var pendingFront = decision.Begin([front], null)!;
        pendingFront.Outcome.Record([front], KpcPrintEvidence.Confirmed);
        Check(decision.Complete(pendingFront), "first blocked job durable");
        using (var reader = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(decision.Retry().Status == KpcCommitStatus.Deferred, "reader blocks replacement");
            Check(store.Read(source) is { Phase: KpcPendingPhase.Ready, PreparedFileHash: null },
                "proven blocked replacement releases only its new pin");
            var pendingBack = decision.Begin([back], null)
                ?? throw new InvalidDataException("KPC output: next ordinary job rejected while replacement blocked");
            pendingBack.Outcome.Record([back], KpcPrintEvidence.Confirmed);
            Check(decision.Complete(pendingBack), "second blocked job durable");
            var latest = decision.Effective!.Records.Single().Ordinary!;
            Check(latest.Count == 3 && latest.PrintedParts.SequenceEqual(new[] { 2 }) &&
                latest.Evidence == KpcPrintEvidence.Partial, "separate jobs do not union physical parts");
        }
        Check(decision.Retry().Status == KpcCommitStatus.Verified && store.Read(source) is null,
            "accumulated jobs committed after unlock");
        Check(decision.Mark(entry, "unprinted", null) && decision.Retry().Status == KpcCommitStatus.Verified,
            "manual status persisted");
        Check(decision.Mark(entry, "unprinted", null) && store.Read(source) is null,
            "repeating manual status is a no-op");
        Check(!decision.Mark(entry, "invalid", null) && store.Read(source) is null,
            "unknown manual action rejected");

        // Exclusion must not reinterpret the previous two-part output as a
        // new one-part layout, or discard its evidence.
        Check(decision.Mark(entry, "printed", 2) && decision.Retry().Status == KpcCommitStatus.Verified,
            "manual complete two-part status");
        Check(decision.Mark(entry, "exclude", 1) && decision.Retry().Status == KpcCommitStatus.Verified,
            "exclude ignores new part geometry");
        var excluded = decision.Effective!.Records.Single().Ordinary!;
        Check(!excluded.Tracked && excluded.TotalParts == 2 && excluded.PrintedParts.SequenceEqual(new[] { 1, 2 }) &&
            excluded.Evidence == KpcPrintEvidence.Confirmed, "exclude preserves previous evidence");
        Check(decision.Mark(entry, "exclude", 1) && store.Read(source) is null, "exclude is idempotent");

        // A pinned writer may not overwrite a changed slot even with the
        // same commit ID and phase. Reject a stale expected fingerprint.
        Check(decision.Mark(entry, "printed", 2), "stage exact-pin fixture");
        var ready = store.Read(source)!;
        var incorrect = ready with { PreparedFileHash = new string('A', 64) };
        bool rejected = false;
        try { store.PinForCommit(incorrect, incorrect with { PreparedFileHash = new string('B', 64) }); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && store.Read(source) is { PreparedFileHash: null } actualSlot && actualSlot.Commit == ready.Commit,
            "stale pin cannot change pending");

        // Replace the source with an authenticated copy whose KPC state has
        // been cleared. Preserve the pending result; never accumulate more
        // print observations in a known incompatible operation.
        var original = KpcMetadataCommit.ReadFresh(source, decisionKey, root, token);
        string beforeConflict = Path.Combine(dir, "before-conflict.kdbx");
        string clearedCopy = Path.Combine(dir, "cleared-conflict.kdbx");
        File.Copy(source, beforeConflict);
        KpcMetadataStateCandidate.Prepare(source, clearedCopy, decisionKey, root, original.Encoded, null, token);
        try
        {
            File.Copy(clearedCopy, source, true);
            Check(decision.Retry().Status == KpcCommitStatus.Conflict, "external clear conflicts with ready delta");
            string unavailable = source + ".temporarily-unavailable";
            File.Move(source, unavailable);
            try { Check(decision.Retry().Status == KpcCommitStatus.Conflict, "unavailability cannot downgrade a known conflict"); }
            finally { File.Move(unavailable, source); }
            Check(decision.Begin([front], null) is null && !decision.Mark(entry, "unprinted", null),
                "known conflict blocks additional output and manual status mutation");
            Check(store.Read(source)?.Commit == ready.Commit, "conflicting slot retained exactly");
        }
        finally { File.Copy(beforeConflict, source, true); }
        Check(decision.Retry().Status == KpcCommitStatus.Verified && store.Read(source) is null,
            "restored compatible source resolves conflict");
        var admitted = decision.Begin([front], null) ?? throw new InvalidDataException("KPC output: admission after conflict resolution");
        Check(decision.Complete(admitted) && store.Read(source) is null, "admission restored without new output");

        // Clear can fail after replacement with no output delta. A retained
        // encrypted inflight file must prevent a new reservation or mark.
        string inflight = source + ".kpc-meta.bak.inflight";
        File.Copy(source, inflight);
        try
        {
            Check(decision.Retry().Status == KpcCommitStatus.Uncertain, "orphan inflight is visible");
            Check(decision.Begin([front], null) is null && !decision.Mark(entry, "unprinted", null) &&
                store.Read(source) is null, "orphan inflight blocks new tracking");
            Check(File.Exists(inflight), "ambiguous encrypted prior preserved");
        }
        finally { File.Delete(inflight); }

        // A move/copy retains persisted database identity but must not silently
        // move or apply a local path-bound pending delta to another file.
        Check(decision.Mark(entry, "unprinted", null), "stage path binding fixture");
        var pathSlot = store.Read(source)!;
        string otherPath = Path.Combine(dir, "other-path.kdbx");
        File.Copy(source, otherPath);
        var copied = KpcMetadataCommit.ReadFresh(otherPath, decisionKey, root, token);
        Check(copied.State?.DatabaseId == decision.Effective!.DatabaseId && store.Read(otherPath) is null,
            "copy retains database ID without inheriting pending slot");
        Check(KpcMetadataCommit.Commit(otherPath, otherPath + ".bak", decisionKey, pathSlot,
            KpcMetadataCommit.LocalAccess, token).Status == KpcCommitStatus.Conflict &&
            store.Read(source)?.Commit == pathSlot.Commit, "path-bound pending cannot write copy");
        Check(decision.Retry().Status == KpcCommitStatus.Verified && store.Read(source) is null,
            "original path remains retryable");
    }
}
