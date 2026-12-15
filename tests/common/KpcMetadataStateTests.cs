using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Services;
using KeePassXCCardPrint.Archive;

namespace KeePassXCCardPrint.Testing;

internal static class KpcMetadataStateTests
{
    private static void Check(bool value, string label) => TechnologyTests.Require(value, "KPC compact metadata: " + label);
    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);
    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or KpcException or KdbxException or OperationCanceledException or OverflowException) { return; }
        throw new InvalidDataException("Invalid compact metadata accepted.");
    }
    internal static string Run(string folder, CancellationToken token)
    {
        var log = new List<string>();
        void Case(string name, Action run) { token.ThrowIfCancellationRequested(); run(); log.Add("[PASS] kpc-meta-state/" + name); }
        Case("canonical vector, parts and limits", () => Codec(token));
        Case("ordinary replay, fixed object count, legacy and clear dependencies", () => Mutations(token));
        Case("conditional encrypted add replace remove and experimental migration", () => Candidate(folder, token));
        Case("synthetic size measurements", () => Measure(folder, log, token));
        return string.Join("\n", log);
    }
    private static KpcMetadataState Empty() => new(Id(1), Id(2), Id(3), false, [], [], []);
    private static void Codec(CancellationToken token)
    {
        var empty = Empty();
        // Independent CBOR layout: array(10), version, three bstr(16), false,
        // then five empty arrays (names, profiles, records, revisions, cards).
        string vector = "8A01" + string.Concat(new[] { 1, 2, 3 }.Select(n => "50" + n.ToString("X8") + new string('0', 24))) + "F48080808080";
        Check(Convert.ToHexString(KpcMetadataCodec.EncodeRaw(empty, token)) == vector, "empty wire vector");
        var state = empty with
        {
            Records = [new(Id(4), Id(5), new(true, 512, [1, 512], 1, 1, null, KpcPrintEvidence.Partial)),
                new(Id(6), Id(7), new(true, 128, Enumerable.Range(1, 127).ToArray(), null, null, null, KpcPrintEvidence.Partial)),
                new(Id(8), Id(9), new(true, 65535, Enumerable.Range(1, 65535).ToArray(), null, 0, null, KpcPrintEvidence.Confirmed)),
                new(Id(10), Id(11), new(false, 1, [], null, null, null, KpcPrintEvidence.Unknown))]
        };
        string encoded = KpcMetadataCodec.Encode(state, token);
        var decoded = KpcMetadataCodec.Decode(encoded, state.RootUuid, token);
        Check(decoded.Records.Single(r => r.EntryUuid == Id(4)).Ordinary!.PrintedParts.SequenceEqual([1, 512]), "sparse parts");
        Check(decoded.Records.Single(r => r.EntryUuid == Id(6)).Ordinary!.PrintedParts.Length == 127, "bitmap parts");
        Check(decoded.Records.Single(r => r.EntryUuid == Id(8)).Ordinary!.PrintedParts.Length == 65535, "all parts");
        Check(decoded.Records.Single(r => r.EntryUuid == Id(10)).Ordinary!.PrintedParts.Length == 0, "no parts");
        Check(KpcMetadataCodec.EncodeRaw(state, token).SequenceEqual(KpcMetadataCodec.EncodeRaw(state with { Records = state.Records.Reverse().ToArray() }, token)), "order-independent serialization");
        Reject(() => KpcMetadataCodec.Decode(encoded, Id(999), token));
        Reject(() => KpcMetadataCodec.Decode(encoded + "AAAA", state.RootUuid, token));
        Reject(() => KpcMetadataCodec.Decode("!!!!", state.RootUuid, token));
        byte[] over = Convert.FromBase64String(encoded); BinaryPrimitives.WriteInt32BigEndian(over, KpcMetadataCodec.MaxRaw + 1);
        Reject(() => KpcMetadataCodec.Decode(Convert.ToBase64String(over), state.RootUuid, token));
        Reject(() => KpcMetadataCodec.Encode(state with { Records = [state.Records[0], state.Records[0]] }, token));
        byte[] raw = KpcMetadataCodec.EncodeRaw(empty, token); raw[1] = 2;
        Reject(() => KpcMetadataCodec.Decode(Pack(raw), state.RootUuid, token));
    }
    private static string Pack(byte[] raw)
    {
        byte[] bytes = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length) + 4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, raw.Length);
        Check(BrotliEncoder.TryCompress(raw, bytes.AsSpan(4), out int n, 6, 22), "fixture compression");
        return Convert.ToBase64String(bytes.AsSpan(0, n + 4));
    }
    private static void Mutations(CancellationToken token)
    {
        var state = KpcMetadataMutations.EnsureRecords(Empty(), [Id(4)], Id(5));
        var recordId = state.Records.Single().RecordId;
        for (int i = 0; i < 1000; i++)
        {
            token.ThrowIfCancellationRequested();
            Guid commit = Id(100 + i);
            KpcMetadataMutations.OrdinaryChange[] change = [new(Id(4), true, 1, [1], i, true, null, KpcPrintEvidence.Confirmed)];
            state = KpcMetadataMutations.Ordinary(state, commit, change);
            state = KpcMetadataMutations.Ordinary(state, commit, change);
        }
        Check(state.Records.Length == 1 && state.Records[0].RecordId == recordId && state.Records[0].Ordinary!.Count == 1000UL && state.Cards.Length == 0, "constant object count and immediate replay");
        var ordinaryOnly = KpcMetadataMutations.Ordinary(Empty(), Id(6), [new(Id(4), true, 1, [1], 1, true, null, KpcPrintEvidence.Confirmed)]);
        Check(ordinaryOnly.Records.Single().RecordId is null, "ordinary-only record omits unused archive ID");
        var promoted = KpcMetadataMutations.EnsureRecords(ordinaryOnly, [Id(4)], Id(7));
        Check(promoted.Records.Single().RecordId is not null && promoted.Records.Single().Ordinary!.Count == 1, "archive ID assigned only on demand");
        var legacy = new PrintTrackingData { Entries = [new PrintEntryState { EntryId = Id(7), Tracked = true, TotalParts = 2, PrintedParts = [1] }] };
        Reject(() => KpcMetadataMutations.ImportLegacy(state, Id(8), legacy, new HashSet<Guid> { Id(7) }, false));
        var imported = KpcMetadataMutations.ImportLegacy(state, Id(8), legacy, new HashSet<Guid> { Id(7) }, true);
        Check(imported.Migrated && imported.Records.Single(r => r.EntryUuid == Id(7)).Ordinary!.Count is null, "legacy count not fabricated");
        Reject(() => KpcMetadataMutations.ImportLegacy(imported, Id(9), legacy, new HashSet<Guid> { Id(7) }, true));
        var plan = Example(2, archive: true, ordinary: false);
        // A and B of one physical card belong to two distinct revisions.
        var left = plan.Revisions[0]; var right = plan.Revisions[1];
        plan = plan with { Cards = [new(Id(50), new(left.Id, 0, KpcPrintEvidence.Confirmed), new(right.Id, 0, KpcPrintEvidence.Pdf))] };
        var removed = KpcMetadataMutations.RemoveRevision(plan, Id(51), left.Id);
        Check(removed.Cards.Single().Id == Id(50) && removed.Cards.Single().A is null && removed.Cards.Single().B?.RevisionId == right.Id, "B retained without renumbering");
        Check(KpcMetadataCodec.EncodeRaw(removed, token).Length < KpcMetadataCodec.EncodeRaw(plan, token).Length, "removed revision releases storage");
    }
    private static byte[] Hash(string path) { using var stream = File.OpenRead(path); return SHA256.HashData(stream); }
    private static void Candidate(string folder, CancellationToken token)
    {
        string dir = Path.Combine(folder, "compact-meta-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        string src = Path.Combine(dir, "source.kdbx"), add = Path.Combine(dir, "add.kdbx"), replace = Path.Combine(dir, "replace.kdbx"), clear = Path.Combine(dir, "clear.kdbx"), legacy = Path.Combine(dir, "legacy.kdbx"), migration = Path.Combine(dir, "migration.kdbx"), rejected = Path.Combine(dir, "rejected.kdbx");
        const string password = "SYNTHETIC_metadata_fixture";
        try
        {
            Guid root, entry;
            using (var db = KdbxDatabase.Create(password))
            {
                var e = new Entry { Title = "Synthetic", Password = "SYNTHETIC-not-metadata" }; db.RootGroup.AddEntry(e);
                db.Metadata.CustomData.Add(new CustomDataItem { Key = "foreign/key", Value = "foreign fixture" });
                root = db.RootGroup.Uuid; entry = e.Uuid; db.SaveAs(src, token);
            }
            using var key = new CompositeKey().AddPassword(password);
            byte[] before = Hash(src);
            var state = KpcMetadataMutations.EnsureRecords(KpcMetadataState.Create(root), [entry], Id(10));
            Check(KpcMetadataStateCandidate.Prepare(src, add, key, root, null, state, token).SequenceEqual(before), "source fingerprint");
            string? expected;
            using (var db = KdbxDatabase.OpenWithKey(add, key, token))
            {
                expected = KpcMetadataStateCandidate.ReadValue(root, db.Metadata.CustomData, token);
                Check(expected is not null && KpcMetadataCodec.Decode(expected, root, token).DatabaseId == state.DatabaseId, "identity persisted");
            }
            var changed = KpcMetadataMutations.Ordinary(state, Id(11), [new(entry, true, 1, [1], 1, true, null, KpcPrintEvidence.Confirmed)]);
            Reject(() => KpcMetadataStateCandidate.Prepare(add, rejected, key, root, null, changed, token));
            Check(!File.Exists(rejected), "no publication on conflict");
            KpcMetadataStateCandidate.Prepare(add, replace, key, root, expected, changed, token);
            using (var db = KdbxDatabase.OpenWithKey(replace, key, token))
            {
                expected = KpcMetadataStateCandidate.ReadValue(root, db.Metadata.CustomData, token);
                Check(expected is not null && KpcMetadataCodec.Decode(expected, root, token).Records.Single().Ordinary!.Count == 1UL, "replacement persisted");
                Check(db.Metadata.CustomData.Count == 2, "one state, one foreign key");
            }
            KpcMetadataStateCandidate.Prepare(replace, clear, key, root, expected, null, token);
            using (var db = KdbxDatabase.OpenWithKey(clear, key, token))
            {
                Check(KpcMetadataStateCandidate.ReadValue(root, db.Metadata.CustomData, token) is null, "clear removes key");
                Check(db.Metadata.CustomData.Single().Key == "foreign/key" && db.RootGroup.Entries.Single().Password == "SYNTHETIC-not-metadata", "foreign data preserved");
            }
            var old = VaultMetadataStore.Initialize(root, Id(12), [entry]);
            KdbxMetadataUpdate.Prepare(src, legacy, key, VaultMetadataStore.Prefix, old, token);
            var validated = VaultMetadataStore.Read(root, old.Select(p => new CustomDataItem { Key = p.Key, Value = p.Value }));
            KpcMetadataStateCandidate.PrepareExperimentalMigration(legacy, migration, key, root, validated, token);
            using (var db = KdbxDatabase.OpenWithKey(migration, key, token))
            {
                string? value = KpcMetadataStateCandidate.ReadValue(root, db.Metadata.CustomData, token);
                Check(value is not null && KpcMetadataCodec.Decode(value, root, token).Records.Single().RecordId == validated.RecordIds[entry], "migration preserves identity");
                Check(db.Metadata.CustomData.Count == 2, "experimental objects removed in same candidate");
            }
            Check(Hash(src).SequenceEqual(before), "original unchanged");
        }
        finally { Directory.Delete(dir, true); }
    }
    private static KpcMetadataState Example(int n, bool archive, bool ordinary)
    {
        var records = new KpcStateRecord[n]; KpcStateRevision[] revisions = archive ? new KpcStateRevision[n] : []; KpcStateCard[] cards = archive ? new KpcStateCard[n] : [];
        var p = new KpcStateProfile(3, 374, 50, 0, 0, 0, "");
        for (int i = 0; i < n; i++)
        {
            var entry = Guid.NewGuid();
            records[i] = new(entry, archive ? Guid.NewGuid() : null, ordinary ? new(true, 1, [1], 1797321600, 1, null, KpcPrintEvidence.Confirmed) : null);
            if (!archive) continue;
            var revision = Guid.NewGuid();
            revisions[i] = new(revision, entry, false, 0, 0, [], 140, 100, p, "", 1797321600, null);
            cards[i] = new(Guid.NewGuid(), new(revision, 0, KpcPrintEvidence.Pdf), null);
        }
        return Empty() with { Records = records, Revisions = revisions, Cards = cards };
    }
    private static void Measure(string folder, List<string> log, CancellationToken token)
    {
        foreach (int n in new[] { 100, 1000, 10000 })
        foreach (var mode in new[] { (Archive: false, Ordinary: true), (Archive: true, Ordinary: false), (Archive: true, Ordinary: true) })
        {
            token.ThrowIfCancellationRequested(); var state = Example(n, mode.Archive, mode.Ordinary);
            byte[] raw = KpcMetadataCodec.EncodeRaw(state, token); var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
            var sizes = new List<string>(); int q6Bytes = 0;
            foreach (int q in new[] { 6, 9, 11 })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Check(BrotliEncoder.TryCompress(raw, buffer, out int count, q, 22), "measurement compression");
                if (q == 6) q6Bytes = count;
                sizes.Add($"q{q}={count} bytes/{watch.ElapsedMilliseconds} ms");
            }
            int encodedSize = 4 * ((q6Bytes + 4 + 2) / 3);
            if (encodedSize > KpcMetadataCodec.MaxEncoded)
            {
                Reject(() => KpcMetadataCodec.Encode(state, token));
                log.Add($"[INFO] compact-meta n={n}, archive={mode.Archive}, ordinary={mode.Ordinary}, raw={raw.Length}, {string.Join(", ", sizes)}, encoded={encodedSize}, over-limit (no file written)");
                continue;
            }
            string value = KpcMetadataCodec.Encode(state, token);
            Check(value.Length == encodedSize && KpcMetadataCodec.Decode(value, state.RootUuid, token).Records.Length == n, "measurement round trip");
            log.Add($"[INFO] compact-meta n={n}, archive={mode.Archive}, ordinary={mode.Ordinary}, raw={raw.Length}, {string.Join(", ", sizes)}, encoded={encodedSize}");
            // Measure real encrypted KDBX size differences using a synthetic base
            // with the same entry UUIDs. No timing/size assumption is a PASS gate.
            foreach (bool compressed in new[] { false, true })
            {
                string dir = Path.Combine(folder, "metadata-size-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
                try
                {
                    const string password = "SYNTHETIC_metadata_size";
                    string source = Path.Combine(dir, "source.kdbx"), candidate = Path.Combine(dir, "candidate.kdbx");
                    using (var db = KdbxDatabase.Create(password, new KdbxSettings { Kdf = new AesKdf(new byte[32], 100), IsCompressed = compressed }))
                    {
                        foreach (var record in state.Records)
                        {
                            token.ThrowIfCancellationRequested();
                            db.RootGroup.AddEntry(new Entry { Uuid = record.EntryUuid, Title = "Synthetic" });
                        }
                        state = state with { RootUuid = db.RootGroup.Uuid };
                        db.SaveAs(source, token);
                    }
                    using var key = new CompositeKey().AddPassword(password);
                    KpcMetadataStateCandidate.Prepare(source, candidate, key, state.RootUuid, null, state, token);
                    long delta = new FileInfo(candidate).Length - new FileInfo(source).Length;
                    log.Add($"[INFO] compact-meta n={n}, archive={mode.Archive}, ordinary={mode.Ordinary}, kdbx-gzip={compressed}, actual-file-delta={delta}");
                }
                finally { Directory.Delete(dir, true); }
            }
        }
    }
}
