using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;

namespace KeePassXCCardPrint.Services;

// KPC-META/1: append-only objects in encrypted database-wide CustomData.
// No source replacement, credential retention, persistent plaintext or live ledger changes.
internal sealed record VaultMetaIdentity(int Schema, Guid DatabaseId, Guid RootUuid);
internal sealed record VaultMetaEntry(int Schema, Guid DatabaseId, Guid EntryUuid, Guid RecordId);
internal sealed record VaultMetaStatus(int Schema, Guid DatabaseId, Guid OperationId, Guid EntryUuid,
    Guid PreviousOperation, Guid JobId, bool Tracked, int TotalParts, int[] PrintedParts);
internal sealed record VaultMetaJob(int Schema, Guid DatabaseId, Guid JobId, DateTime Utc,
    string Printer, string Mode, string Result, int Sheets, int CardCount, Guid[] EntryIds);
internal sealed record VaultMetaRevision(int Schema, Guid DatabaseId, Guid RevisionId, Guid EntryUuid, Guid RecordId, bool Encrypted, bool Anonymized);
internal sealed record VaultMetaPassport(int Schema, Guid DatabaseId, Guid RevisionId, int Mode, int Flags, string[] Fields,
    int CborSchema, int CompressionProfile, int BrotliQuality, int BrotliWindow, int RawLength, int CompressedLength,
    int MemoryKib, int Iterations, int Parallelism, string Salt, string Nonce, int Density, int Capacity, double QrSideMm);
internal sealed record VaultMetaSide(Guid RevisionId, int Index, int Count, int Offset, int Length, int QrVersion);
internal sealed record VaultMetaCard(int Schema, Guid DatabaseId, Guid CardId, VaultMetaSide A, VaultMetaSide? B);
internal sealed record VaultMetaMigration(int Schema, Guid DatabaseId, Guid MigrationId, Guid[] StatusIds, Guid[] JobIds);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(VaultMetaIdentity))]
[JsonSerializable(typeof(VaultMetaEntry))]
[JsonSerializable(typeof(VaultMetaStatus))]
[JsonSerializable(typeof(VaultMetaJob))]
[JsonSerializable(typeof(VaultMetaMigration))]
[JsonSerializable(typeof(VaultMetaRevision))]
[JsonSerializable(typeof(VaultMetaPassport))]
[JsonSerializable(typeof(VaultMetaCard))]
internal partial class VaultMetaJson : JsonSerializerContext { }

internal sealed class VaultMetadataStore
{
    internal const string Family = "KeePassXCCardPrint/";
    internal const string Prefix = Family + "v1/";
    internal const int MaxObjects = 200_000;
    internal const int MaxValueBytes = 1024 * 1024;
    internal const long MaxBytes = 64L * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Dictionary<string, string> _objects;
    internal VaultMetaIdentity? Identity { get; }
    internal IReadOnlyDictionary<Guid, Guid> RecordIds { get; }
    internal IReadOnlyDictionary<Guid, VaultMetaStatus> Statuses { get; }
    internal IReadOnlyList<VaultMetaJob> Jobs { get; }
    internal IReadOnlyDictionary<Guid,VaultMetaRevision> Revisions { get; }
    internal IReadOnlyDictionary<Guid,VaultMetaPassport> Passports { get; }
    internal IReadOnlyDictionary<Guid,VaultMetaCard> Cards { get; }
    internal bool Initialized => Identity is not null;
    internal bool HasMigration { get; }
    internal IReadOnlyDictionary<string,string> Objects => new System.Collections.ObjectModel.ReadOnlyDictionary<string,string>(_objects);

    private static InvalidDataException Invalid() => new("Invalid or conflicting KPC-META/1 metadata.");
    private static void Require(bool condition) { if (!condition) throw Invalid(); }
    internal static string Key(string type, Guid id) => Prefix + type + "/" + id.ToString("N");
    private static bool ValidId(Guid id) => id != Guid.Empty;

    // Strict structure checks precede typed parsing. In particular STJ must not
    // silently select the last duplicate property, or default a missing field.
    private static T Parse<T>(string value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, string[] fields)
    {
        using var json = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 32 });
        Require(json.RootElement.ValueKind == JsonValueKind.Object);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in json.RootElement.EnumerateObject()) Require(names.Add(property.Name));
        Require(names.SetEquals(fields));
        // Only card faces use nested objects in this schema.
        if (typeof(T)==typeof(VaultMetaCard))
            foreach(var property in json.RootElement.EnumerateObject())
            {
                if(property.Name is not ("a" or "b"))continue;
                if(property.Name=="b" && property.Value.ValueKind==JsonValueKind.Null)continue;
                Require(property.Value.ValueKind==JsonValueKind.Object);
                var sideNames=new HashSet<string>(StringComparer.Ordinal);
                foreach(var field in property.Value.EnumerateObject())Require(sideNames.Add(field.Name));
                Require(sideNames.SetEquals(["revisionId","index","count","offset","length","qrVersion"]));
            }
        var parsed = JsonSerializer.Deserialize(value, type);
        if (parsed is null) throw Invalid();
        return parsed;
    }

    internal static VaultMetadataStore Read(Guid root, IEnumerable<CustomDataItem> metadata)
    {
        Require(ValidId(root));
        var items = new Dictionary<string,string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var item in metadata)
        {
            if (!item.Key.StartsWith(Family, StringComparison.OrdinalIgnoreCase)) continue;
            Require(item.Key.StartsWith(Prefix, StringComparison.Ordinal) && item.Key.Length <= 256 && item.Value is not null);
            int valueBytes = Utf8.GetByteCount(item.Value!);
            bytes += Utf8.GetByteCount(item.Key) + (long)valueBytes;
            Require(valueBytes <= MaxValueBytes && bytes <= MaxBytes && items.Count < MaxObjects && items.TryAdd(item.Key,item.Value!));
        }
        return new VaultMetadataStore(root,items);
    }

    private VaultMetadataStore(Guid root, Dictionary<string,string> objects)
    {
        _objects = objects;
        var records = new Dictionary<Guid,Guid>();
        var recordIds = new HashSet<Guid>();
        var events = new Dictionary<Guid,VaultMetaStatus>();
        var jobs = new Dictionary<Guid,VaultMetaJob>();
        var migration = new List<VaultMetaMigration>();
        var heads = new Dictionary<Guid,VaultMetaStatus>();
        var revisions=new Dictionary<Guid,VaultMetaRevision>();
        var passports=new Dictionary<Guid,VaultMetaPassport>();
        var cards=new Dictionary<Guid,VaultMetaCard>();
        Revisions=new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,VaultMetaRevision>(revisions);
        Passports=new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,VaultMetaPassport>(passports);
        Cards=new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,VaultMetaCard>(cards);
        RecordIds = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,Guid>(records);
        Statuses = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid,VaultMetaStatus>(heads);
        if (objects.Count == 0) { Jobs = []; return; }
        if (!objects.TryGetValue(Prefix+"identity",out var identityJson)) throw Invalid();
        var identity = Parse(identityJson,VaultMetaJson.Default.VaultMetaIdentity,["schema","databaseId","rootUuid"]);
        Require(identity.Schema==1 && ValidId(identity.DatabaseId) && identity.RootUuid==root);
        Identity = identity;
        void Bound(int schema,Guid database) => Require(schema==1 && database==identity.DatabaseId);
        foreach (var (key,value) in objects)
        {
            if (key==Prefix+"identity") continue;
            if (key.StartsWith(Prefix+"entry/",StringComparison.Ordinal))
            {
                var e=Parse(value,VaultMetaJson.Default.VaultMetaEntry,["schema","databaseId","entryUuid","recordId"]);
                Bound(e.Schema,e.DatabaseId);
                Require(ValidId(e.EntryUuid) && ValidId(e.RecordId) && key==Key("entry",e.EntryUuid) && records.TryAdd(e.EntryUuid,e.RecordId) && recordIds.Add(e.RecordId));
            }
            else if (key.StartsWith(Prefix+"op/",StringComparison.Ordinal))
            {
                var e=Parse(value,VaultMetaJson.Default.VaultMetaStatus,["schema","databaseId","operationId","entryUuid","previousOperation","jobId","tracked","totalParts","printedParts"]);
                Bound(e.Schema,e.DatabaseId);
                Require(ValidId(e.OperationId) && ValidId(e.EntryUuid) && key==Key("op",e.OperationId) && e.OperationId!=e.PreviousOperation);
                ValidateParts(e.TotalParts,e.PrintedParts);
                Require(events.TryAdd(e.OperationId,e));
            }
            else if (key.StartsWith(Prefix+"job/",StringComparison.Ordinal))
            {
                var j=Parse(value,VaultMetaJson.Default.VaultMetaJob,["schema","databaseId","jobId","utc","printer","mode","result","sheets","cardCount","entryIds"]);
                Bound(j.Schema,j.DatabaseId); ValidateJob(j);
                Require(key==Key("job",j.JobId) && jobs.TryAdd(j.JobId,j));
            }
            else if(key.StartsWith(Prefix+"revision/",StringComparison.Ordinal))
            {
                var r=Parse(value,VaultMetaJson.Default.VaultMetaRevision,["schema","databaseId","revisionId","entryUuid","recordId","encrypted","anonymized"]);
                Bound(r.Schema,r.DatabaseId);
                Require(ValidId(r.RevisionId) && ValidId(r.EntryUuid) && ValidId(r.RecordId) && (!r.Anonymized||r.Encrypted) && key==Key("revision",r.RevisionId) && revisions.TryAdd(r.RevisionId,r));
            }
            else if(key.StartsWith(Prefix+"passport/",StringComparison.Ordinal))
            {
                var p=Parse(value,VaultMetaJson.Default.VaultMetaPassport,["schema","databaseId","revisionId","mode","flags","fields","cborSchema","compressionProfile","brotliQuality","brotliWindow","rawLength","compressedLength","memoryKib","iterations","parallelism","salt","nonce","density","capacity","qrSideMm"]);
                Bound(p.Schema,p.DatabaseId);
                Require(ValidId(p.RevisionId) && key==Key("passport",p.RevisionId) && passports.TryAdd(p.RevisionId,p));
            }
            else if(key.StartsWith(Prefix+"card/",StringComparison.Ordinal))
            {
                var c=Parse(value,VaultMetaJson.Default.VaultMetaCard,["schema","databaseId","cardId","a","b"]);
                Bound(c.Schema,c.DatabaseId);
                Require(ValidId(c.CardId)&&key==Key("card",c.CardId)&&c.A is not null&&cards.TryAdd(c.CardId,c));
            }
            else if (key.StartsWith(Prefix+"migration/",StringComparison.Ordinal))
            {
                var m=Parse(value,VaultMetaJson.Default.VaultMetaMigration,["schema","databaseId","migrationId","statusIds","jobIds"]);
                Bound(m.Schema,m.DatabaseId);
                Require(ValidId(m.MigrationId) && key==Key("migration",m.MigrationId) && m.StatusIds is not null && m.JobIds is not null);
                migration.Add(m);
            }
            else throw Invalid(); // Unknown object kinds or schema are not writable by this implementation.
        }
        // Validate references independent of input ordering; one causal chain per entry.
        // Two divergent heads (even equal timestamps) are a conflict, not last-writer-wins.
        var successors = new Dictionary<Guid,Guid>();
        var roots = new Dictionary<Guid,VaultMetaStatus>();
        foreach (var e in events.Values)
        {
            Require(records.ContainsKey(e.EntryUuid));
            if (e.JobId!=Guid.Empty) Require(jobs.TryGetValue(e.JobId,out var job) && job.EntryIds.Contains(e.EntryUuid));
            if (e.PreviousOperation==Guid.Empty) Require(roots.TryAdd(e.EntryUuid,e));
            else Require(events.TryGetValue(e.PreviousOperation,out var previous) && previous.EntryUuid==e.EntryUuid && successors.TryAdd(e.PreviousOperation,e.OperationId));
        }
        int visited=0;
        foreach (var start in roots.Values)
        {
            var head=start;
            while (true)
            {
                Require(++visited<=events.Count);
                if (!successors.TryGetValue(head.OperationId,out var next)) break;
                head=events[next];
            }
            heads.Add(head.EntryUuid,head);
        }
        Require(visited==events.Count);
        foreach (var job in jobs.Values) Require(job.EntryIds.All(records.ContainsKey));
        Require(revisions.Count==passports.Count);
        foreach(var r in revisions.Values)
        {
            Require(records.TryGetValue(r.EntryUuid,out var id)&&id==r.RecordId);
            if(!passports.TryGetValue(r.RevisionId,out var p))throw Invalid();
            ValidatePassport(r,p);
        }
        var ranges=new HashSet<(Guid,int)>();
        foreach(var c in cards.Values)
        {
            ValidateSide(c.A);
            if(c.B is not null)ValidateSide(c.B);
        }
        // The registry records a prepared immutable plan, not evidence that all
        // these cards physically exist. Output outcome collection is a later layer.
        long expectedRanges=0;
        foreach(var p in passports.Values)
        {
            int length=checked(p.CompressedLength+(revisions[p.RevisionId].Encrypted?118:64));
            int n=KpcFragments.Count(length,p.Capacity);
            expectedRanges+=n;Require(expectedRanges<=ranges.Count);
            for(int i=0;i<n;i++)Require(ranges.Contains((p.RevisionId,i)));
        }
        Require(expectedRanges==ranges.Count);
        void ValidateSide(VaultMetaSide side)
        {
            if(!passports.TryGetValue(side.RevisionId,out var p))throw Invalid();
            int length=checked(p.CompressedLength+(revisions[p.RevisionId].Encrypted?118:64));
            int count=KpcFragments.Count(length,p.Capacity);
            Require(side.Index>=0&&side.Index<count&&side.Count==count);
            var expected=KpcFragments.At(length,p.Capacity,side.Index);
            Require(side.Offset==expected.Offset&&side.Length==expected.Length&&side.QrVersion==KpcQrProfile.VersionForBytes(108+side.Length));
            Require(p.QrSideMm/KpcQrProfile.Modules(side.QrVersion)+1e-10>=QrDensityProfiles.Get(p.Density).ModuleMm);
            Require(ranges.Add((side.RevisionId,side.Index)));
        }
        Require(migration.Count<=1);
        if (migration.Count==1)
        {
            var m=migration[0];
            Require(m.StatusIds.Distinct().Count()==m.StatusIds.Length && m.JobIds.Distinct().Count()==m.JobIds.Length);
            Require(m.StatusIds.All(id=>events.TryGetValue(id,out var e)&&e.PreviousOperation==Guid.Empty&&e.JobId==Guid.Empty));
            Require(m.JobIds.All(jobs.ContainsKey));
            HasMigration=true;
        }
        Jobs=jobs.Values.OrderByDescending(j=>j.Utc).ThenBy(j=>j.JobId).ToArray();
    }

    private static void ValidatePassport(VaultMetaRevision r,VaultMetaPassport p)
    {
        Require(p.Mode is >=0 and <=2 && p.Flags is >=0 and <=7 && p.Fields is not null && p.Fields.Length<=100000);
        Require(p.Fields!.All(f=>f is not null && f.Length<=4096)&&p.Fields!.Distinct(StringComparer.Ordinal).Count()==p.Fields!.Length);
        Require(p.Mode==0?p.Fields!.Length==0:p.Fields!.Length>0);
        Require(p.CborSchema==1&&p.CompressionProfile==1&&p.BrotliQuality==6&&p.BrotliWindow==22&&p.RawLength is >0 and <=KpcLimits.MaxRaw);
        Require(p.CompressedLength>0 && p.CompressedLength<=KpcLimits.MaxEnvelope-(r.Encrypted?118:64));
        Require(p.Density is >=1 and <=5 && p.Capacity is >0 and <=596 && double.IsFinite(p.QrSideMm) && p.QrSideMm>0&&p.QrSideMm<=50);
        var profile=QrDensityProfiles.Get(p.Density);
        Require(p.Capacity<=profile.PacketBytes-108);
        Require(p.Salt is not null&&p.Nonce is not null);
        if(r.Encrypted)
        {
            Require(p.Salt!.Length==32&&p.Nonce!.Length==24&&p.Salt!.All(Uri.IsHexDigit)&&p.Nonce!.All(Uri.IsHexDigit));
            Require(p.MemoryKib>=8L*p.Parallelism&&p.MemoryKib<=256*1024&&p.Iterations is >=1 and <=10&&p.Parallelism is >=1 and <=16);
        }
        else Require(p.Salt!.Length==0&&p.Nonce!.Length==0&&p.MemoryKib==0&&p.Iterations==0&&p.Parallelism==0);
    }
    private static void ValidateParts(int total,int[]? parts)
    {
        Require(total is >=1 and <=65535 && parts is not null && parts.Length<=total);
        Require(parts!.All(p=>p>=1 && p<=total) && parts!.SequenceEqual(parts!.Distinct().Order()));
    }
    private static void ValidateJob(VaultMetaJob j)
    {
        Require(ValidId(j.JobId) && j.Utc.Kind==DateTimeKind.Utc && j.Sheets>=0 && j.CardCount>=0 &&
            j.Printer is not null && j.Printer.Length<=512 && j.Mode is not null && j.Mode.Length<=128 &&
            j.Result is not null && j.Result.Length<=256 && j.EntryIds is not null && j.EntryIds.Length<=65535);
        Require(j.EntryIds!.All(ValidId) && j.EntryIds!.Distinct().Count()==j.EntryIds!.Length);
    }

    internal static string Encode(VaultMetaIdentity value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaIdentity);
    internal static string Encode(VaultMetaEntry value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaEntry);
    internal static string Encode(VaultMetaStatus value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaStatus);
    internal static string Encode(VaultMetaJob value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaJob);
    internal static string Encode(VaultMetaMigration value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaMigration);

    internal static string Encode(VaultMetaRevision value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaRevision);
    internal static string Encode(VaultMetaPassport value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaPassport);
    internal static string Encode(VaultMetaCard value)=>JsonSerializer.Serialize(value,VaultMetaJson.Default.VaultMetaCard);

    // Only a plan whose IDs were bound to an initialized source may enter the
    // candidate. Unconfirmed temporary IDs from 12.6 must not be reassigned.
    internal Dictionary<string,string> ArchivePlan(KpcPrintPlan plan)
    {
        if(Identity is not { } identity)throw Invalid();
        using var lease=plan.Borrow();
        Require(plan.Recipes.Count>0);
        var additions=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var (revision,passport) in plan.Recipes)
        {
            Require(revision.DatabaseId==identity.DatabaseId && RecordIds.TryGetValue(revision.EntryUuid,out var id) && id==revision.RecordId);
            additions.Add(Key("revision",revision.RevisionId),Encode(revision));
            additions.Add(Key("passport",passport.RevisionId),Encode(passport));
        }
        foreach(var card in plan.Cards)
        {
            if(card.ArchiveFront is not { } a || a.Calibration is not null || a.Side!=KpcSide.A)throw Invalid();
            var b=card.ArchiveBack;
            Require(b is null || b.Calibration is null&&b.CardId==a.CardId&&b.Side==KpcSide.B);
            additions.Add(Key("card",a.CardId),Encode(new VaultMetaCard(1,identity.DatabaseId,a.CardId,Face(a),b is null?null:Face(b))));
        }
        _=Merge(identity.RootUuid,additions);
        return additions;
        VaultMetaSide Face(KpcPrintedSide side)
        {
            var h=side.Header; var range=KpcFragments.At(h.TotalLength,plan.Profile.FragmentCapacity,h.Index);
            return new(h.RevisionId,h.Index,h.Count,h.Offset,range.Length,side.Version);
        }
    }

    // Build a single logical result. The caller retains this immutable mutation
    // across retries; rebuilding from a newer head is a different operation.
    internal Dictionary<string,string> PrintOutcome(VaultMetaJob job,IEnumerable<(Guid EntryUuid,int Part,int Total)> confirmed)
    {
        if(Identity is not { } identity || job.DatabaseId!=identity.DatabaseId || job.Schema!=1)throw Invalid();
        ValidateJob(job);
        Require(!Jobs.Any(j=>j.JobId==job.JobId));
        var additions=new Dictionary<string,string>(StringComparer.Ordinal)
        { [Key("job",job.JobId)]=Encode(job) };
        foreach(var group in confirmed.GroupBy(p=>p.EntryUuid))
        {
            Require(job.EntryIds.Contains(group.Key)&&RecordIds.ContainsKey(group.Key));
            Statuses.TryGetValue(group.Key,out var previous);
            int total=previous?.TotalParts??1;
            var parts=new SortedSet<int>(previous?.PrintedParts??[]);
            foreach(var part in group)
            {
                Require(part.Total is >=1 and <=65535 && part.Part>=1&&part.Part<=part.Total);
                total=Math.Max(total,part.Total);parts.Add(part.Part);
            }
            Guid op=DerivedId(job.JobId,"print-status/"+group.Key.ToString("N"));
            additions.Add(Key("op",op),Encode(new VaultMetaStatus(1,identity.DatabaseId,op,group.Key,
                previous?.OperationId??Guid.Empty,job.JobId,true,total,parts.ToArray())));
        }
        _=Merge(identity.RootUuid,additions);
        return additions;
    }

    internal VaultMetadataStore Merge(Guid root,IReadOnlyDictionary<string,string> additions)
    {
        var combined=new Dictionary<string,string>(_objects,StringComparer.Ordinal);
        foreach(var (key,value) in additions)
        {
            Require(key.StartsWith(Prefix,StringComparison.Ordinal));
            if(combined.TryGetValue(key,out var existing)) Require(existing==value);
            else combined.Add(key,value);
        }
        return Read(root,combined.Select(p=>new CustomDataItem{Key=p.Key,Value=p.Value}));
    }

    internal static Dictionary<string,string> Initialize(Guid root,Guid database,IEnumerable<Guid> entryIds)
    {
        Require(ValidId(root)&&ValidId(database));
        var additions=new Dictionary<string,string>(StringComparer.Ordinal)
        { [Prefix+"identity"]=Encode(new VaultMetaIdentity(1,database,root)) };
        foreach(var id in entryIds.Distinct())
        {
            Require(ValidId(id)&&additions.Count<MaxObjects);
            additions.Add(Key("entry",id),Encode(new VaultMetaEntry(1,database,id,Guid.NewGuid())));
        }
        _=Read(root,additions.Select(p=>new CustomDataItem{Key=p.Key,Value=p.Value}));
        return additions;
    }

    // The legacy ledger is keyed by root UUID alone. The caller MUST explicitly
    // establish ownership before invoking this function. No automatic import on open.
    // The caller supplies a stable migration ID retained with the pending operation.
    internal Dictionary<string,string> ImportLegacy(Guid migrationId,PrintTrackingData legacy,bool ownershipConfirmed)
    {
        if (!ownershipConfirmed || Identity is not { } identity || !ValidId(migrationId) || legacy.Version!=1 ||
            legacy.Entries is null || legacy.History is null || legacy.Entries.Count+ (long)legacy.History.Count>MaxObjects) throw Invalid();
        Guid db=identity.DatabaseId;
        var additions=new Dictionary<string,string>(StringComparer.Ordinal);
        var seen=new HashSet<Guid>();
        var statusIds=new List<Guid>(); var jobIds=new List<Guid>();
        foreach(var state in legacy.Entries)
        {
            if(state is null || state.PrintedParts is null || !ValidId(state.EntryId) || !seen.Add(state.EntryId)) throw Invalid();
            ValidateParts(state.TotalParts,state.PrintedParts.Distinct().Order().ToArray());
            EnsureEntry(state.EntryId);
            var op=DerivedId(migrationId,"status/"+state.EntryId.ToString("N"));
            statusIds.Add(op);
            additions.Add(Key("op",op),Encode(new VaultMetaStatus(1,db,op,state.EntryId,Guid.Empty,Guid.Empty,state.Tracked,state.TotalParts,state.PrintedParts.Distinct().Order().ToArray())));
        }
        for(int i=0;i<legacy.History.Count;i++)
        {
            var old=legacy.History[i]; if(old is null || old.EntryIds is null)throw Invalid();
            foreach(var id in old.EntryIds) EnsureEntry(id);
            Guid job=DerivedId(migrationId,"job/"+i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            jobIds.Add(job);
            var j=new VaultMetaJob(1,db,job,old.Utc,old.Printer,old.Mode,old.Result,old.Sheets,old.CardCount,old.EntryIds.Distinct().ToArray());
            ValidateJob(j);additions.Add(Key("job",job),Encode(j));
        }
        additions.Add(Key("migration",migrationId),Encode(new VaultMetaMigration(1,db,migrationId,statusIds.Order().ToArray(),jobIds.ToArray())));
        _=Merge(identity.RootUuid,additions);
        return additions;
        void EnsureEntry(Guid id)
        {
            Require(ValidId(id));
            if(RecordIds.ContainsKey(id)||additions.ContainsKey(Key("entry",id)))return;
            additions.Add(Key("entry",id),Encode(new VaultMetaEntry(1,db,id,DerivedId(migrationId,"entry/"+id.ToString("N")))));
        }
    }
    private static Guid DerivedId(Guid migration,string label)
    {
        // Only operation IDs and public UUIDs enter this derivation, never entry values.
        byte[] digest=SHA256.HashData(Utf8.GetBytes("KPC-META/1/migration/"+migration.ToString("N")+"/"+label));
        return new Guid(digest.AsSpan(0,16),bigEndian:true);
    }
}

internal static class VaultMetadataCandidate
{
    // Hold a read-only, deny-write/deny-delete handle throughout the fresh validation
    // and the library preparation on Windows. This still does NOT authorize a later
    // replace: the handle must eventually be released and external renames can race it.
    internal static byte[] Prepare(string source,string candidate,CompositeKey key,
        Guid expectedRoot,VaultMetadataStore expected,ReadOnlySpan<byte> expectedFingerprint,IReadOnlyDictionary<string,string> additions,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        using var guard=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(guard.Length>new KdbxResourceLimits().MaxFileBytes || expectedFingerprint.Length!=32 ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(guard),expectedFingerprint))
            throw new InvalidDataException("KPC-META source fingerprint changed.");
        using var fresh=KdbxDatabase.OpenWithKey(source,key,ct);
        if(fresh.RootGroup.Uuid!=expectedRoot)throw new InvalidDataException("KPC-META source identity changed.");
        var actual=VaultMetadataStore.Read(expectedRoot,fresh.Metadata.CustomData);
        if(actual.Objects.Count!=expected.Objects.Count || expected.Objects.Any(p=>!actual.Objects.TryGetValue(p.Key,out var v)||v!=p.Value))
            throw new InvalidDataException("KPC-META source metadata changed.");
        var request=new Dictionary<string,string>(additions,StringComparer.Ordinal);
        var merged=actual.Merge(expectedRoot,request);
        if(!merged.Initialized)throw new InvalidDataException("KPC-META identity missing.");
        var prepared=KdbxMetadataUpdate.Prepare(source,candidate,key,VaultMetadataStore.Prefix,request,ct);
        if(!CryptographicOperations.FixedTimeEquals(prepared,expectedFingerprint))
        {
            File.Delete(candidate); // newly published by Prepare, in the trusted source directory
            throw new InvalidDataException("KPC-META source changed during preparation.");
        }
        return prepared;
    }
}
