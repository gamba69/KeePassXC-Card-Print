using System.Runtime.Versioning;
using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

internal static class KpcMetadataCommitTests
{
    private static void Check(bool valid, string label) => TechnologyTests.Require(valid, "KPC metadata commit: " + label);
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or CryptographicException or System.Text.Json.JsonException) { return; }
        throw new InvalidDataException("KPC metadata commit: invalid operation accepted.");
    }
    // Synthetic policy with explicit denial/withdrawal injection. The default
    // production optimistic policy is tested separately.
    private sealed class FixtureAccess(string directory) : IKpcQualifiedOfflineAccess
    {
        internal bool Enabled = true;
        public bool Allows(string source, string backup) => Enabled &&
            KpcPendingChanges.SamePath(Path.GetDirectoryName(source)!, directory) &&
            KpcPendingChanges.SamePath(Path.GetDirectoryName(backup)!, directory);
    }
    internal static string Run(string folder, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows regression host required.");
        return RunWindows(folder, token);
    }
    [SupportedOSPlatform("windows")]
    private static string RunWindows(string folder, CancellationToken token)
    {
        string dir = Path.Combine(folder, "meta-commit-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var log = new List<string>();
        void Case(string name, Action run)
        {
            token.ThrowIfCancellationRequested();
            try { run(); }
            catch (InvalidDataException ex)
            {
                // Only synthetic fixtures enter this host. Preserve the exact
                // validation check and the test name even if the group fails.
                throw new InvalidDataException("kpc-meta-commit/" + name + ": " + ex.Message, ex);
            }
            log.Add("[PASS] kpc-meta-commit/" + name);
        }
        T Step<T>(string name, Func<T> run)
        {
            try { return run(); }
            catch (InvalidDataException ex) { throw new InvalidDataException(name + ": " + ex.Message, ex); }
        }
        try
        {
            string source = Path.Combine(dir, "synthetic.kdbx"), backup = Path.Combine(dir, "previous.kdbx");
            Guid root, entry, other;
            using (var db = KdbxDatabase.Create(TechnologyTests.FixturePassword))
            {
                var e = new Entry { Title = "Synthetic", Password = "SYNTHETIC-not-pending" };
                var f = new Entry { Title = "Synthetic other", Password = "SYNTHETIC-other" };
                db.RootGroup.AddEntry(e); db.RootGroup.AddEntry(f); root = db.RootGroup.Uuid; entry = e.Uuid; other = f.Uuid;
                db.Metadata.CustomData.Add(new CustomDataItem { Key = "foreign/key", Value = "foreign fixture" });
                db.SaveAs(source, token);
            }
            using var key = new CompositeKey().AddPassword(TechnologyTests.FixturePassword);
            var access = new FixtureAccess(dir);
            var before = KpcMetadataCommit.ReadFresh(source, key, root, token);
            var next = KpcMetadataMutations.EnsureRecords(KpcMetadataState.Create(root), [entry], Guid.NewGuid());
            var initial = KpcPendingChanges.Create(source, before.State, next, before.FileHash, KpcPendingPhase.Ready);
            KpcMetadataState current = next;
            var pending = new KpcPendingStore(Path.Combine(dir, "pending"));
            KpcCommitResult Run(KpcPendingDelta d, IKpcQualifiedOfflineAccess? policy, Action<KpcCommitStep>? fault = null) =>
                KpcMetadataCommit.Commit(source, backup, key, d, policy, token, fault);
            void Unchanged(byte[] hash) => Check(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(hash), "source bytes unchanged");
            KpcPendingDelta Ordinary(KpcMetadataState state, Guid id) => KpcPendingChanges.Create(source, state,
                KpcMetadataMutations.Ordinary(state, Guid.NewGuid(), [new(id, true, 1, [1], 1, true, null, KpcPrintEvidence.Confirmed)]),
                KpcMetadataCommit.ReadFresh(source, key, root, token).FileHash, KpcPendingPhase.Ready);
            Case("output result projection", () => KpcOutputTrackingTests.Run(dir, token));
            Case("read-only absent invalid and unknown", () =>
            {
                Check(KpcMetadataRead.Capture(root, []).State is null && !KpcMetadataRead.Capture(root, []).Unavailable, "absent distinct");
                Check(KpcMetadataRead.Capture(root, [new CustomDataItem { Key = KpcMetadataCodec.Key, Value = "bad" }]).Unavailable, "malformed distinct");
                Check(KpcMetadataRead.Capture(root, [new CustomDataItem { Key = "KeePassXCCardPrint/v99/state", Value = "x" }]).Unavailable, "unknown distinct");
                Unchanged(before.FileHash);
            });
            Case("no qualified access and initial source binding", () =>
            {
                Check(Run(initial, null).Status == KpcCommitStatus.Deferred, "no access");
                access.Enabled = false; Check(Run(initial, access).Status == KpcCommitStatus.Deferred, "denied"); access.Enabled = true;
                Reject(() => KpcPendingChanges.Reconcile(initial, source, root, null, new byte[32], out _));
                Reject(() => KpcPendingChanges.Reconcile(initial, backup, root, null, before.FileHash, out _));
                Unchanged(before.FileHash); Check(!File.Exists(backup), "no backup on denial");
            });
            Case("pending JSON distinguishes missing, empty and 32-byte verification", () =>
            {
                var fingerprint = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
                foreach (byte[]? verification in new byte[]?[] { null, [], fingerprint })
                {
                    var ordinary = new KpcOrdinaryState(true, 1, [1], 1, 1, verification, KpcPrintEvidence.Confirmed);
                    var record = next.Records.Single() with { Ordinary = ordinary };
                    var revision = new KpcStateRevision(Guid.NewGuid(), entry, false, 0, 0, [], 140, 100,
                        new KpcStateProfile(3, 374, 50, 0, 0, 0, ""), "", 1, verification);
                    var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(record, KpcPendingJson.Default.KpcStateRecord);
                    var archiveBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(revision, KpcPendingJson.Default.KpcStateRevision);
                    using var ordinaryJson = System.Text.Json.JsonDocument.Parse(bytes);
                    using var archiveJson = System.Text.Json.JsonDocument.Parse(archiveBytes);
                    var ordinaryValue = ordinaryJson.RootElement.GetProperty("Ordinary").GetProperty("Verification");
                    var archiveValue = archiveJson.RootElement.GetProperty("Verification");
                    bool Matches(System.Text.Json.JsonElement value) => verification is null
                        ? value.ValueKind == System.Text.Json.JsonValueKind.Null
                        : value.ValueKind == System.Text.Json.JsonValueKind.String && value.GetBytesFromBase64().AsSpan().SequenceEqual(verification);
                    Check(Matches(ordinaryValue) && Matches(archiveValue), "JSON preserves verification token and bytes");
                    var roundtrip = System.Text.Json.JsonSerializer.Deserialize(bytes, KpcPendingJson.Default.KpcStateRecord)!;
                    var archiveRoundtrip = System.Text.Json.JsonSerializer.Deserialize(archiveBytes, KpcPendingJson.Default.KpcStateRevision)!;
                    bool Same(byte[]? value) => verification is null ? value is null : value is not null && value.AsSpan().SequenceEqual(verification);
                    Check(Same(roundtrip.Ordinary!.Verification) && Same(archiveRoundtrip.Verification), "verification survives deserialization");
                    var ordinaryState = next with { Records = [roundtrip] };
                    var archiveState = next with { Revisions = [archiveRoundtrip],
                        Cards = [new(Guid.NewGuid(), new(revision.Id, 0, KpcPrintEvidence.Pdf), null)] };
                    if (verification is { Length: 0 })
                    {
                        Reject(() => KpcMetadataCodec.Encode(ordinaryState, token));
                        Reject(() => KpcMetadataCodec.Encode(archiveState, token));
                    }
                    else
                    {
                        Check(Same(KpcMetadataCodec.Decode(KpcMetadataCodec.Encode(ordinaryState, token), root, token).Records.Single().Ordinary!.Verification), "ordinary CBOR verification");
                        Check(Same(KpcMetadataCodec.Decode(KpcMetadataCodec.Encode(archiveState, token), root, token).Revisions.Single().Verification), "archive CBOR verification");
                    }
                }
                Unchanged(before.FileHash);
            });
            Case("pending logical equality after independent CBOR and JSON roundtrips", () =>
            {
                var ordinary = KpcMetadataMutations.Ordinary(next, Guid.NewGuid(),
                    [new(entry, true, 2, [1, 2], 1, true, null, KpcPrintEvidence.Confirmed)]);
                var revision = new KpcStateRevision(Guid.NewGuid(), entry, false, 0, 0, [], 140, 100,
                    new KpcStateProfile(3, 374, 50, 0, 0, 0, ""), "", 1, null);
                var desired = ordinary with { Revisions = [revision],
                    Cards = [new(Guid.NewGuid(), new(revision.Id, 0, KpcPrintEvidence.Pdf), null)] };
                var delta = KpcPendingChanges.Create(source, next, desired, before.FileHash, KpcPendingPhase.Ready);
                var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(delta, KpcPendingJson.Default.KpcPendingDelta);
                var decoded = System.Text.Json.JsonSerializer.Deserialize(bytes, KpcPendingJson.Default.KpcPendingDelta)!;
                Check(decoded.Records.Single().After!.Ordinary!.Verification is null &&
                    decoded.Revisions.Single().After!.Verification is null, "nested pending keeps absent verification null");
                var prior = KpcMetadataCodec.Decode(KpcMetadataCodec.Encode(next, token), root, token);
                var after = KpcMetadataCodec.Decode(KpcMetadataCodec.Encode(desired, token), root, token);
                var first = KpcPendingChanges.Reconcile(decoded, source, root, prior, before.FileHash, out bool firstReplay);
                var again = KpcPendingChanges.Reconcile(decoded, source, root, after, before.FileHash, out bool againReplay);
                Check(!firstReplay && againReplay && KpcMetadataCodec.EncodeRaw(first, token).SequenceEqual(KpcMetadataCodec.EncodeRaw(again, token)), "logical roundtrip and replay");
                Check(again.Records.Single().Ordinary!.Count == 1UL, "logical replay does not increment");
                var r = after.Records.Single();
                Reject(() => KpcPendingChanges.Reconcile(decoded, source, root,
                    after with { Records = [r with { Ordinary = r.Ordinary! with { Count = 2UL } }] }, before.FileHash, out _));
                Reject(() => KpcPendingChanges.Reconcile(decoded, source, root,
                    after with { Cards = [after.Cards.Single() with { A = after.Cards.Single().A! with { Evidence = KpcPrintEvidence.Rejected } }] }, before.FileHash, out _));
                Reject(() => KpcPendingChanges.Reconcile(decoded, source, root,
                    after with { Revisions = [revision with { UtcSeconds = 2 }] }, before.FileHash, out _));
                Unchanged(before.FileHash);
            });
            Case("pending first read creates a real directory and reopens it", () =>
            {
                string freshDirectory = Path.Combine(dir, "pending-first-read");
                Check(!Directory.Exists(freshDirectory), "fresh directory absent");
                var firstRead = new KpcPendingStore(freshDirectory);
                Check(firstRead.Read(source) is null, "first read on absent directory");
                var attributes = File.GetAttributes(freshDirectory);
                Check((attributes & FileAttributes.Directory) != 0 &&
                    (attributes & FileAttributes.ReparsePoint) == 0, "actual plain directory");
                Check(new KpcPendingStore(freshDirectory).Read(source) is null, "reopen existing directory");
                firstRead.Save(initial);
                Check(new KpcPendingStore(freshDirectory).Read(source)?.Commit == initial.Commit, "save after first read");
                Unchanged(before.FileHash);
            });
            Case("DPAPI reservation ready uncertain and tamper", () =>
            {
                var reserved = initial with { Phase = KpcPendingPhase.Reserved };
                Check(!Directory.Exists(Path.Combine(dir, "pending")), "first save starts with absent directory");
                pending.Save(reserved); Check(pending.Read(source)?.Phase == KpcPendingPhase.Reserved, "durable reservation");
                Reject(() => pending.Save(initial));
                Check(Run(reserved, access).Status == KpcCommitStatus.Deferred, "reserved never committed");
                var uncertain = reserved with { Phase = KpcPendingPhase.Uncertain };
                pending.Save(uncertain, KpcPendingPhase.Reserved);
                Check(Run(uncertain, access).Status == KpcCommitStatus.Deferred, "uncertain never committed");
                pending.Save(initial, KpcPendingPhase.Uncertain);
                Reject(() => pending.Save(initial, KpcPendingPhase.Ready));
                Reject(() => pending.Save(initial with { PreparedFileHash = "invalid" }, KpcPendingPhase.Ready));
                var pinned = initial with { PreparedFileHash = Convert.ToHexString(before.FileHash) };
                Reject(() => pending.Save(pinned with { Records = [pinned.Records[0] with { After = pinned.Records[0].After! with { RecordId = Guid.NewGuid() } }] }, KpcPendingPhase.Ready));
                pending.Save(pinned, KpcPendingPhase.Ready);
                Check(pending.Read(source)?.PreparedFileHash == pinned.PreparedFileHash, "only prior fingerprint may be pinned");
                string file = Directory.GetFiles(Path.Combine(dir, "pending"), "*.pending").Single();
                byte[] bytes = File.ReadAllBytes(file); var corrupted = bytes.ToArray(); corrupted[^1] ^= 1;
                File.WriteAllBytes(file, corrupted); Reject(() => pending.Read(source)); File.WriteAllBytes(file, bytes);
                Check(pending.Read(source)?.Commit == initial.Commit, "protected roundtrip"); Unchanged(before.FileHash);
            });
            Case("pre-replace injected failure preserves source and pending", () =>
            {
                Check(Run(initial, access, step => { if (step == KpcCommitStep.BeforeReplace) throw new IOException("synthetic failure"); }).Status == KpcCommitStatus.Deferred, "pre-replace failure");
                Unchanged(before.FileHash); Check(pending.Read(source)?.Commit == initial.Commit && !File.Exists(backup), "pending retained");
            });
            Case("verified initialization and encrypted backup", () =>
            {
                var result = KpcMetadataCommit.CommitStored(source, backup, key, pending, access, token); Check(result.Status == KpcCommitStatus.Verified && result.State is not null, "verified initialization: " + result.Status + "/" + result.Diagnostic);
                current = result.State!;
                Check(current.DatabaseId == next.DatabaseId && current.Records.Single().RecordId == next.Records.Single().RecordId, "stable IDs");
                Check(SHA256.HashData(File.ReadAllBytes(backup)).SequenceEqual(before.FileHash), "exact encrypted previous bytes");
                Check(pending.Read(source) is null, "pending removed only after verification");
                using var db = KdbxDatabase.OpenWithKey(source, key, token);
                Check(db.RootGroup.Entries.Single(e => e.Uuid == entry).Password == "SYNTHETIC-not-pending" && db.Metadata.CustomData.Any(x => x.Key == "foreign/key" && x.Value == "foreign fixture"), "secrets and foreign data preserved");
            });
            Case("disjoint merge and touched record conflict", () =>
            {
                var a = Ordinary(current, entry); var b = Ordinary(current, other);
                var mergedBase = KpcPendingChanges.Reconcile(b, source, root, current, new byte[32], out _);
                var merged = KpcPendingChanges.Reconcile(a, source, root, mergedBase, new byte[32], out _);
                Check(merged.Records.Count(r => r.Ordinary?.Count == 1) == 2, "disjoint preserved");
                var conflict = KpcPendingChanges.Reconcile(Ordinary(current, entry), source, root, current, new byte[32], out _);
                Reject(() => KpcPendingChanges.Reconcile(a, source, root, conflict, new byte[32], out _));
                Reject(() => KpcPendingChanges.Reconcile(a, source, root, null, new byte[32], out _));
                Reject(() => KpcPendingChanges.Reconcile(a, source, root, current with { DatabaseId = Guid.NewGuid() }, new byte[32], out _));
            });
            Case("cancellation and access withdrawal preserve source", () =>
            {
                var d = Ordinary(current, entry);
                var hash = KpcMetadataCommit.ReadFresh(source, key, root, token).FileHash;
                using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
                var result = KpcMetadataCommit.Commit(source, backup, key, d, access, cancelled.Token,
                    step => { if (step == KpcCommitStep.BeforeReplace) cancelled.Cancel(); });
                Check(result.Status == KpcCommitStatus.Deferred, "cancel before replacement"); Unchanged(hash);
                try
                {
                    result = Run(d, access, step => { if (step == KpcCommitStep.BeforeReplace) access.Enabled = false; });
                    Check(result.Status == KpcCommitStatus.Deferred, "withdrawn access"); Unchanged(hash);
                }
                finally { access.Enabled = true; }
            });
            Case("post-replace crash replay and single increment", () =>
            {
                var d = Ordinary(current, entry); pending.Save(d);
                var beforeCrash = KpcMetadataCommit.ReadFresh(source, key, root, token);
                bool interrupted = false;
                var failed = KpcMetadataCommit.CommitStored(source, backup, key, pending, access, token,
                    step => { if (step == KpcCommitStep.AfterReplace) { interrupted = true; throw new IOException("synthetic interruption"); } });
                Check(interrupted && failed.Status == KpcCommitStatus.Uncertain, "fault reached after replacement: " + failed.Status + "/" + failed.Diagnostic);
                string inflight = backup + ".inflight";
                Check(pending.Read(source)?.Commit == d.Commit && File.Exists(inflight), "recovery material retained");
                var afterCrash = Step("replacement.read", () => KpcMetadataCommit.ReadFresh(source, key, root, token));
                var prior = Step("inflight.read", () => KpcMetadataCommit.ReadFresh(inflight, key, root, token));
                Check(afterCrash.State?.LastCommit == d.Commit, "replacement contains operation marker");
                Check(prior.FileHash.SequenceEqual(beforeCrash.FileHash), "inflight contains exact previous encrypted bytes");
                var durable = Step("pending.read", () => pending.Read(source))!;
                bool replay = false, priorReplay = false;
                var actual = Step("replacement.reconcile", () => KpcPendingChanges.Reconcile(durable, source, root, afterCrash.State, afterCrash.FileHash, out replay));
                var expected = Step("inflight.reconcile", () => KpcPendingChanges.Reconcile(durable, source, root, prior.State, prior.FileHash, out priorReplay));
                Check(replay && !priorReplay && KpcMetadataCodec.EncodeRaw(actual).SequenceEqual(KpcMetadataCodec.EncodeRaw(expected)), "replay and prior reconstruction agree");
                // The previous successful backup is not the interrupted operation's
                // prior state. Prove that a wrong backup cannot authorize cleanup.
                string held = inflight + ".held";
                File.Move(inflight, held);
                try
                {
                    var rejected = KpcMetadataCommit.CommitStored(source, backup, key, pending, access, token);
                    Check(rejected.Status == KpcCommitStatus.Uncertain && pending.Read(source)?.Commit == d.Commit, "wrong backup must retain pending: " + rejected.Status + "/" + rejected.Diagnostic);
                    Unchanged(afterCrash.FileHash);
                }
                finally { File.Move(held, inflight); }
                var result = KpcMetadataCommit.CommitStored(source, backup, key, pending, access, token);
                Check(result.Status == KpcCommitStatus.Verified && result.State is not null, "replay verified: " + result.Status + "/" + result.Diagnostic);
                current = result.State!; Check(current.Records.Single(r => r.EntryUuid == entry).Ordinary?.Count == 1, "not incremented twice");
                Check(!File.Exists(inflight), "bounded backup rotation");
                Check(SHA256.HashData(File.ReadAllBytes(backup)).SequenceEqual(beforeCrash.FileHash), "replay rotates exact previous bytes");
                Unchanged(afterCrash.FileHash);
                var second = Run(d, access);
                Check(second.Status == KpcCommitStatus.Verified, "second replay: " + second.Status + "/" + second.Diagnostic); Unchanged(afterCrash.FileHash);
                Check(pending.Read(source) is null, "verified replay removes pending");
            });
            Case("one fresh retry merges compatible external change", () =>
            {
                var d = Ordinary(current, entry); string external = Path.Combine(dir, "external.kdbx");
                var otherDelta = Ordinary(current, other); var fresh = KpcMetadataCommit.ReadFresh(source, key, root, token);
                var otherState = KpcPendingChanges.Reconcile(otherDelta, source, root, current, fresh.FileHash, out _);
                KpcMetadataStateCandidate.Prepare(source, external, key, root, fresh.Encoded, otherState, token);
                var hash = SHA256.HashData(File.ReadAllBytes(external));
                int attempts = 0; pending.Save(d);
                var result = KpcMetadataCommit.CommitStored(source, backup, key, pending, KpcMetadataCommit.LocalAccess, token,
                    step => { if (step == KpcCommitStep.BeforeReplace && ++attempts == 1) File.Copy(external, source, true); });
                Check(attempts == 2 && result.Status == KpcCommitStatus.Verified && result.State is not null, "fresh compatible retry: " + result.Diagnostic);
                Check(pending.Read(source) is null && SHA256.HashData(File.ReadAllBytes(backup)).SequenceEqual(hash), "newest external bytes backed up");
                current = result.State!; Check(current.Records.Single(r => r.EntryUuid == entry).Ordinary?.Count == 2 && current.Records.Single(r => r.EntryUuid == other).Ordinary?.Count == 1, "compatible changes preserved");
            });
            Case("two source changes defer without a third attempt", () =>
            {
                var d = Ordinary(current, entry);
                var original = KpcMetadataCommit.ReadFresh(source, key, root, token);
                string a = Path.Combine(dir, "external-a.kdbx"), b = Path.Combine(dir, "external-b.kdbx");
                var nextA = KpcMetadataMutations.Ordinary(current, Guid.NewGuid(), [new(other, true, 1, [1], 2, true, null, KpcPrintEvidence.Confirmed)]);
                var nextB = KpcMetadataMutations.Ordinary(current, Guid.NewGuid(), [new(other, true, 1, [1], 3, true, null, KpcPrintEvidence.Confirmed)]);
                KpcMetadataStateCandidate.Prepare(source, a, key, root, original.Encoded, nextA, token);
                KpcMetadataStateCandidate.Prepare(source, b, key, root, original.Encoded, nextB, token);
                pending.Save(d); int attempts = 0;
                var result = KpcMetadataCommit.CommitStored(source, backup, key, pending, KpcMetadataCommit.LocalAccess, token,
                    step => { if (step == KpcCommitStep.BeforeReplace) File.Copy(++attempts == 1 ? a : b, source, true); });
                Check(attempts == 2 && result.Status == KpcCommitStatus.Deferred, "bounded retry: " + result.Diagnostic);
                Unchanged(SHA256.HashData(File.ReadAllBytes(b)));
                Check(pending.Read(source)?.Commit == d.Commit && !File.Exists(backup + ".inflight"), "durable pending retained");
                result = KpcMetadataCommit.CommitStored(source, backup, key, pending, KpcMetadataCommit.LocalAccess, token);
                Check(result.Status == KpcCommitStatus.Verified && result.State is not null, "later retry: " + result.Diagnostic);
                current = result.State!;
                Check(current.Records.Single(r => r.EntryUuid == entry).Ordinary?.Count == 3 && pending.Read(source) is null, "exactly once");
            });
            Case("late race keeps exact external backup and blocks automatic replay", () =>
            {
                var d = Ordinary(current, entry);
                var original = KpcMetadataCommit.ReadFresh(source, key, root, token);
                string external = Path.Combine(dir, "late-external.kdbx");
                var lateState = KpcMetadataMutations.Ordinary(current, Guid.NewGuid(), [new(other, true, 1, [1], 4, true, null, KpcPrintEvidence.Confirmed)]);
                KpcMetadataStateCandidate.Prepare(source, external, key, root, original.Encoded, lateState, token);
                var hash = SHA256.HashData(File.ReadAllBytes(external));
                var oldBackup = SHA256.HashData(File.ReadAllBytes(backup));
                pending.Save(d);
                var result = KpcMetadataCommit.CommitStored(source, backup, key, pending, KpcMetadataCommit.LocalAccess, token,
                    step => { if (step == KpcCommitStep.Replacing) File.Copy(external, source, true); });
                Check(result.Status == KpcCommitStatus.Uncertain && result.Diagnostic == "replace.prior-fingerprint-mismatch", "late race detected: " + result.Diagnostic);
                Check(pending.Read(source)?.PreparedFileHash == Convert.ToHexString(original.FileHash), "durable expected prior");
                Check(SHA256.HashData(File.ReadAllBytes(backup + ".inflight")).SequenceEqual(hash), "external bytes preserved exactly");
                Check(SHA256.HashData(File.ReadAllBytes(backup)).SequenceEqual(oldBackup), "previous backup retained");
                var after = KpcMetadataCommit.ReadFresh(source, key, root, token);
                result = KpcMetadataCommit.CommitStored(source, backup, key, pending, KpcMetadataCommit.LocalAccess, token);
                Check(result.Status == KpcCommitStatus.Uncertain && result.Diagnostic == "replay.prior-fingerprint-mismatch" && pending.Read(source)?.Commit == d.Commit, "no blind replay");
                Unchanged(after.FileHash);
            });
            AccessSessionCases(dir, log, token);
            return string.Join("\n", log);
        }
        finally { Directory.Delete(dir, true); }
    }

    [SupportedOSPlatform("windows")]
    private static void AccessSessionCases(string folder, List<string> log, CancellationToken token)
    {
        string dir = Path.Combine(folder, "access-session"); Directory.CreateDirectory(dir);
        string source = Path.Combine(dir, "source.kdbx"), backup = Path.Combine(dir, "backup.kdbx");
        string keyFile = Path.Combine(dir, "synthetic.key");
        File.WriteAllBytes(keyFile, Enumerable.Range(1, 32).Select(n => (byte)n).ToArray());
        var credentials = new VaultCredentials(source, TechnologyTests.FixturePassword, keyFile, false, 2, false, null);
        var reader = new KdbxVaultReader();
        Guid root, entry, other;
        using (var db = KdbxDatabase.Create(TechnologyTests.FixturePassword, keyFile))
        {
            var a = new Entry { Title = "Synthetic access", Password = "SYNTHETIC-access" };
            var b = new Entry { Title = "Synthetic access other" };
            db.RootGroup.AddEntry(a); db.RootGroup.AddEntry(b); root = db.RootGroup.Uuid; entry = a.Uuid; other = b.Uuid;
            db.Metadata.CustomData.Add(new CustomDataItem { Key = "foreign/key", Value = "fixture" });
            db.SaveAs(source, token);
        }
        var pending = new KpcPendingStore(Path.Combine(dir, "pending"));
        KpcFreshMetadata Fresh(string path)
        {
            using var key = reader.CreateCompositeKey(credentials with { Path = path }, null, out _);
            return KpcMetadataCommit.ReadFresh(path, key, root, token);
        }
        KpcMetadataBinding Bind(string path)
        {
            var f = Fresh(path);
            return new(path, root, new KpcMetadataRead(f.Encoded, f.State, false), f.FileHash);
        }
        void Case(string name, Action run)
        {
            token.ThrowIfCancellationRequested();
            try { run(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or CryptographicException or KdbxException)
            { throw new InvalidDataException("kpc-meta-access/" + name + ": " + ex.GetType().Name + ": " + ex.Message, ex); }
            log.Add("[PASS] kpc-meta-access/" + name);
        }
        byte[] initialHash = SHA256.HashData(File.ReadAllBytes(source));
        var binding = Bind(source);
        var unqualified = new KpcMetadataAccessSession(binding, pending, backup, null);
        var qualified = new KpcMetadataAccessSession(binding, pending, backup);
        void Unchanged(byte[] hash) => Check(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(hash), "access session preserves source bytes");
        Case("read binding is not a write or reservation", () =>
        {
            Check(binding.Metadata.State is null && binding.MatchesFile(initialHash), "authenticated initial binding");
            Check(!Directory.Exists(Path.Combine(dir, "pending")), "opening alone does not create pending directory");
            Unchanged(initialHash);
        });
        Case("changed factors path and missing entry do not reserve", () =>
        {
            Check(qualified.EnsureIdentity(credentials with { Password = "SYNTHETIC-invalid-access" }, [entry], reader, token).Status != KpcCommitStatus.Verified, "wrong password refused");
            Check(qualified.EnsureIdentity(credentials with { KeyFile = null }, [entry], reader, token).Status != KpcCommitStatus.Verified, "missing second factor refused");
            Check(qualified.EnsureIdentity(credentials with { Path = backup }, [entry], reader, token).Status == KpcCommitStatus.Conflict, "path binding");
            Check(qualified.EnsureIdentity(credentials, [Guid.NewGuid()], reader, token).Status == KpcCommitStatus.Conflict, "missing entry refused");
            Check(pending.Read(source) is null, "no reservation on failed admission"); Unchanged(initialHash);
        });
        Case("external exclusive writer blocks fresh read", () =>
        {
            using (var writer = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(qualified.EnsureIdentity(credentials, [entry], reader, token).Status == KpcCommitStatus.Deferred, "exclusive writer blocks access");
            Check(pending.Read(source) is null, "locked source not reserved"); Unchanged(initialHash);
        });
        Case("same root without state is not sufficient to bind a changed file", () =>
        {
            string clone = Path.Combine(dir, "clone.kdbx");
            // Independent save under the same factors and root changes encrypted
            // bytes. The original absent-state binding must not authorize it.
            using (var key = reader.CreateCompositeKey(credentials, null, out _))
            using (var db = KdbxDatabase.OpenWithKey(source, key, token))
            { db.RootGroup.Entries.Single(e => e.Uuid == entry).Title = "Changed synthetic"; db.SaveAs(clone, token); }
            string original = Path.Combine(dir, "original.kdbx"); File.Copy(source, original);
            try
            {
                File.Copy(clone, source, true); var changed = Fresh(source);
                Check(changed.State is null && !binding.MatchesFile(changed.FileHash), "different authenticated file same root");
                Check(qualified.EnsureIdentity(credentials, [entry], reader, token).Status == KpcCommitStatus.Conflict, "stale initial source refused");
                Check(pending.Read(source) is null, "no stale reservation"); Unchanged(changed.FileHash);
            }
            finally { File.Copy(original, source, true); }
            Unchanged(initialHash);
        });
        Guid durableId = Guid.Empty, databaseId = Guid.Empty;
        Case("unqualified access stages identity but cannot confirm or write", () =>
        {
            var result = unqualified.EnsureIdentity(credentials, [entry, entry], reader, token);
            Check(result.Status == KpcCommitStatus.Deferred && result.State is null, "no provisional ID treated as verified");
            var d = pending.Read(source)!; durableId = d.Records.Single().After!.RecordId!.Value; databaseId = d.Database;
            Check(durableId != Guid.Empty && d.Phase == KpcPendingPhase.Ready && d.Revisions.Length == 0 && d.Cards.Length == 0, "identity only durable pending");
            Check(unqualified.EnsureIdentity(credentials, [other], reader, token).Status == KpcCommitStatus.Deferred && pending.Read(source)!.Commit == d.Commit, "unresolved slot not replaced");
            Check(unqualified.RetryIdentity(credentials, reader, token).Status == KpcCommitStatus.Deferred && !File.Exists(backup), "retry cannot bypass access policy");
            Unchanged(initialHash);
        });
        Case("external reader denying deletion blocks source replacement", () =>
        {
            // Isolate this fault fixture: an uncertain Windows replace must not
            // make the successful retry test depend on filesystem error details.
            string lockedDir = Path.Combine(dir, "locked"); Directory.CreateDirectory(lockedDir);
            string lockedSource = Path.Combine(lockedDir, "source.kdbx"), lockedBackup = Path.Combine(lockedDir, "backup.kdbx");
            File.Copy(source, lockedSource);
            var lockedBinding = Bind(lockedSource);
            var lockedStore = new KpcPendingStore(Path.Combine(lockedDir, "pending"));
            var lockedCredentials = credentials with { Path = lockedSource };
            var staged = new KpcMetadataAccessSession(lockedBinding, lockedStore, lockedBackup, null);
            Check(staged.EnsureIdentity(lockedCredentials, [entry], reader, token).Status == KpcCommitStatus.Deferred && lockedStore.Read(lockedSource) is not null, "isolated pending");
            var lockedSession = new KpcMetadataAccessSession(lockedBinding, lockedStore, lockedBackup);
            using (var held = new FileStream(lockedSource, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = lockedSession.RetryIdentity(lockedCredentials, reader, token);
                Check(result.Status != KpcCommitStatus.Verified && result.State is null, "no commit under delete denial");
            }
            Check(lockedStore.Read(lockedSource) is not null && SHA256.HashData(File.ReadAllBytes(lockedSource)).SequenceEqual(initialHash), "locked retry retains pending and source");
            var unlocked = lockedSession.RetryIdentity(lockedCredentials, reader, token);
            Check(unlocked.Status == KpcCommitStatus.Verified && lockedStore.Read(lockedSource) is null, "retry after reader closes: " + unlocked.Diagnostic);
            Unchanged(initialHash);
        });
        Case("default local policy persists exact staged IDs and reopens them", () =>
        {
            var result = qualified.RetryIdentity(credentials, reader, token);
            Check(result.Status == KpcCommitStatus.Verified && result.State is not null, "identity retry: " + result.Status + "/" + result.Diagnostic);
            Check(result.State!.DatabaseId == databaseId && result.State.Records.Single().RecordId == durableId, "same staged IDs");
            Check(pending.Read(source) is null && SHA256.HashData(File.ReadAllBytes(backup)).SequenceEqual(initialHash), "verified backup and slot cleanup");
            var reopened = Bind(source); var restored = new KpcMetadataAccessSession(reopened, pending, backup, null);
            var hash = Fresh(source).FileHash;
            result = restored.EnsureIdentity(credentials, [entry], reader, token);
            Check(result.Status == KpcCommitStatus.Verified && result.State?.DatabaseId == databaseId && result.State.Records.Single().RecordId == durableId, "existing identity read without write qualification");
            Unchanged(hash); Check(pending.Read(source) is null, "existing identity has no new reservation");
        });
        Case("second identity preserves first and reopens with two factors", () =>
        {
            var result = qualified.EnsureIdentity(credentials, [entry, other], reader, token);
            Check(result.Status == KpcCommitStatus.Verified && result.State is not null, "second allocation: " + result.Diagnostic);
            var f = Fresh(source); Check(f.State?.Records.Count(r => r.RecordId.HasValue) == 2 && f.State.DatabaseId == databaseId &&
                f.State.Records.Single(r => r.EntryUuid == entry).RecordId == durableId, "persistent mapping survives second allocation");
            using var key = reader.CreateCompositeKey(credentials, null, out _);
            using var db = KdbxDatabase.OpenWithKey(source, key, token);
            Check(db.RootGroup.Entries.Single(r => r.Uuid == entry).Password == "SYNTHETIC-access" &&
                db.Metadata.CustomData.Any(x => x.Key == "foreign/key" && x.Value == "fixture"), "password and foreign metadata unchanged");
        });
    }
}
