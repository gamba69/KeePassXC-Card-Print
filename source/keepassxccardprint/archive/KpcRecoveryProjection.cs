using KeePassXC.Kdbx;
using KeePassXCCardPrint.Models;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Archive;

internal sealed record KpcRecoveryCandidate(Guid RecordId,string Caption);
internal sealed record KpcRecoveryConflict(bool Icon,Guid Id,IReadOnlyList<KpcRecoveryCandidate> Candidates);

// The new-file writer receives a single source identity and explicit revision
// choices. Never merge unrelated databases or select a conflicting revision.
internal static class KpcRecoveryProjection
{
    internal static void WriteSingle(KpcRecordDocument doc, string destination, string newPassword,
        CancellationToken token = default)=>WriteMany([doc],destination,newPassword,token);

    private static void ValidateSelection(IReadOnlyList<KpcRecordDocument> documents,CancellationToken token)
    {
        KpcLimits.Require(documents.Count>0,KpcError.Selection);
        foreach(var doc in documents){token.ThrowIfCancellationRequested();KpcRecordCodec.Validate(doc);}
        var first=documents[0];
        KpcLimits.Require(documents.All(d=>d.DatabaseId==first.DatabaseId&&d.Groups[0].Uuid==first.Groups[0].Uuid),KpcError.Identity);
        KpcLimits.Require(documents.Select(d=>d.RecordId).Distinct().Count()==documents.Count&&
            documents.Select(d=>d.Entry.Uuid).Distinct().Count()==documents.Count,KpcError.Identity);
    }
    private static string RecordCaption(KpcRecordDocument doc)
    {
        var title=doc.Entry.Fields.FirstOrDefault(f=>f.Name=="Title"&&!f.IsProtected)?.Value??"";
        return KpcPrintPlan.CleanLabel(title)+" · "+doc.RecordId.ToString("N");
    }
    private static bool SameIcon(ArchiveIcon a,ArchiveIcon b)=>a.Name==b.Name&&
        a.LastModificationTime==b.LastModificationTime&&a.Data.Span.SequenceEqual(b.Data.Span);
    internal static IReadOnlyList<KpcRecoveryConflict> Conflicts(IReadOnlyList<KpcRecordDocument> documents,CancellationToken token)
    {
        ValidateSelection(documents,token);
        var result=new List<KpcRecoveryConflict>();
        foreach(var group in documents.SelectMany(d=>d.Groups.Select(g=>(Doc:d,Group:g))).GroupBy(x=>x.Group.Uuid))
        {
            token.ThrowIfCancellationRequested();var variants=group.ToArray();
            if(variants.Skip(1).Any(v=>!SameGroup(variants[0].Group,v.Group)))
                result.Add(new(false,group.Key,variants.Select(v=>new KpcRecoveryCandidate(v.Doc.RecordId,
                    KpcPrintPlan.CleanLabel(v.Group.Name)+" · "+v.Group.Times.LastModificationTime.ToString("u",System.Globalization.CultureInfo.InvariantCulture)+
                    " · parent "+(v.Group.ParentGroupUuid?.ToString("N")??"—")+" · "+RecordCaption(v.Doc))).ToArray()));
        }
        foreach(var icon in documents.SelectMany(d=>d.Icons.Select(i=>(Doc:d,Icon:i))).GroupBy(x=>x.Icon.Uuid))
        {
            token.ThrowIfCancellationRequested();var variants=icon.ToArray();
            if(variants.Skip(1).Any(v=>!SameIcon(variants[0].Icon,v.Icon)))
                result.Add(new(true,icon.Key,variants.Select(v=>new KpcRecoveryCandidate(v.Doc.RecordId,
                    KpcPrintPlan.CleanLabel(v.Icon.Name)+" · "+v.Icon.Data.Length+" B · "+RecordCaption(v.Doc))).ToArray()));
        }
        return result;
    }
    internal static void WriteMany(IReadOnlyList<KpcRecordDocument> documents,string destination,string newPassword,
        CancellationToken token=default,IReadOnlyDictionary<(bool Icon,Guid Id),Guid>? choices=null,
        IReadOnlyDictionary<Guid,IReadOnlyList<ArchiveField>>? edits=null)
    {
        if (string.IsNullOrEmpty(newPassword)) throw new KdbxArchiveWriteException("PasswordRequired");
        var conflicts=Conflicts(documents,token);
        KpcLimits.Require((choices?.Count??0)==conflicts.Count,KpcError.Identity);
        foreach(var conflict in conflicts)
            KpcLimits.Require(choices is not null&&choices.TryGetValue((conflict.Icon,conflict.Id),out var chosen)&&
                conflict.Candidates.Any(c=>c.RecordId==chosen),KpcError.Identity);
        Guid rootId=documents[0].Groups[0].Uuid;
        var groups=new Dictionary<Guid,ArchiveGroup>();
        var children=new Dictionary<Guid,List<Guid>>();
        var records=new Dictionary<Guid,List<ArchiveRecord>>();
        var icons=new Dictionary<Guid,ArchiveIcon>();
        bool Use(bool icon,Guid id,Guid record)=>choices is not null&&choices.TryGetValue((icon,id),out var selected)&&selected==record;
        foreach(var doc in documents)
        {
            token.ThrowIfCancellationRequested();
            foreach(var g in doc.Groups)
            {
                if(!groups.ContainsKey(g.Uuid)||Use(false,g.Uuid,doc.RecordId))groups[g.Uuid]=g;
            }
            foreach(var icon in doc.Icons)
            {
                if(!icons.ContainsKey(icon.Uuid)||Use(true,icon.Uuid,doc.RecordId))icons[icon.Uuid]=icon;
            }
        }
        foreach(var id in groups.Keys){children.Add(id,[]);records.Add(id,[]);}
        foreach(var g in groups.Values)
        {
            if(g.Uuid==rootId)KpcLimits.Require(g.ParentGroupUuid is null,KpcError.Identity);
            else
            {
                KpcLimits.Require(g.ParentGroupUuid is Guid parent&&groups.ContainsKey(parent),KpcError.Identity);
                children[g.ParentGroupUuid!.Value].Add(g.Uuid);
            }
        }
        foreach(var doc in documents)
        {
            IReadOnlyList<ArchiveField>? fields=null;
            if(edits is not null&&edits.TryGetValue(doc.RecordId,out var working))fields=working;
            records[doc.Groups[^1].Uuid].Add(KpcRecoveryEdits.Project(doc.Entry,fields));
        }
        KpcLimits.Require(!documents.Any(d=>groups.ContainsKey(d.Entry.Uuid)),KpcError.Identity);
        var visited=new HashSet<Guid>();
        void ValidateTree(Guid id,int depth)
        {
            token.ThrowIfCancellationRequested();KpcLimits.Require(depth<=KpcLimits.MaxGroups&&visited.Add(id),KpcError.Identity);
            foreach(var child in children[id])ValidateTree(child,depth+1);
        }
        ValidateTree(rootId,1);KpcLimits.Require(visited.Count==groups.Count,KpcError.Identity);
        ArchiveGroup Build(Guid id)
        {
            token.ThrowIfCancellationRequested();var g=groups[id];
            return new ArchiveGroup
            {
                Uuid=g.Uuid,ParentGroupUuid=g.ParentGroupUuid,IconId=g.IconId,CustomIconUuid=g.CustomIconUuid,
                Times=g.Times,CustomData=g.CustomData,Name=g.Name,Notes=g.Notes,IsExpanded=g.IsExpanded,
                EnableAutoType=g.EnableAutoType,EnableSearching=g.EnableSearching,DefaultAutoTypeSequence=g.DefaultAutoTypeSequence,
                LastTopVisibleEntry=g.LastTopVisibleEntry,PreviousParentGroup=g.PreviousParentGroup,Tags=g.Tags,
                Children=children[id].Select(child=>(ArchiveNode)Build(child)).Concat(records[id]).ToArray()
            };
        }
        var root=Build(rootId);
        using var fresh = KdbxDatabase.Create(newPassword);
        fresh.RootGroup.Uuid = root.Uuid;
        using var defaults = KdbxArchiveCapture.Capture(fresh);
        var d = defaults.Metadata;
        var metadata = new ArchiveMetadata
        {
            Generator = d.Generator, SettingsChanged = d.SettingsChanged, NameChanged = d.NameChanged,
            DescriptionChanged = d.DescriptionChanged, DefaultUserNameChanged = d.DefaultUserNameChanged,
            MaintenanceHistoryDays32 = d.MaintenanceHistoryDays32, Color = d.Color, MasterKeyChanged = d.MasterKeyChanged,
            MasterKeyChangeRec = d.MasterKeyChangeRec, MasterKeyChangeForce = d.MasterKeyChangeForce,
            MasterKeyChangeForceOnce = d.MasterKeyChangeForceOnce, RecycleBinChanged = d.RecycleBinChanged,
            EntryTemplatesGroup = null, EntryTemplatesGroupChanged = d.EntryTemplatesGroupChanged,
            LastSelectedGroup = root.Uuid, LastTopVisibleGroup = root.Uuid, ProtectTitle = d.ProtectTitle,
            ProtectUserName = d.ProtectUserName, ProtectUrl = d.ProtectUrl, ProtectNotes = d.ProtectNotes,
            Name = d.Name, Description = d.Description, DefaultUserName = d.DefaultUserName,
            RecycleBinEnabled = false, RecycleBinUuid = Guid.Empty, HistoryMaxItems = d.HistoryMaxItems,
            HistoryMaxSize = d.HistoryMaxSize, ProtectPassword = d.ProtectPassword, CustomData = d.CustomData, CustomIcons = icons.Values.ToArray()
        };
        // The document owns all binary data. These temporary snapshots borrow it
        // synchronously; their empty owned-buffer lists prevent double clearing.
        ArchiveDatabase Graph(IReadOnlyList<string> issues) => new(root, metadata, [], [],
            "4.1", "AES", "Argon2id", true, "ChaCha20", null, null, false, false, issues);
        using var initial = Graph([]);
        var diagnostics = KdbxArchiveWriter.InspectProjectedReferences(initial, newPassword, token);
        using var projected = Graph(diagnostics);
        KdbxArchiveWriter.Write(projected, destination, newPassword, token);
    }

    // Compare the complete group projection; do not resolve differences implicitly.
    private static bool SameGroup(ArchiveGroup a,ArchiveGroup b)=>
        a.ParentGroupUuid==b.ParentGroupUuid&&a.Name==b.Name&&a.IconId==b.IconId&&a.CustomIconUuid==b.CustomIconUuid&&
        a.Notes==b.Notes&&a.Tags==b.Tags&&a.IsExpanded==b.IsExpanded&&a.EnableAutoType==b.EnableAutoType&&
        a.EnableSearching==b.EnableSearching&&a.DefaultAutoTypeSequence==b.DefaultAutoTypeSequence&&
        a.LastTopVisibleEntry==b.LastTopVisibleEntry&&a.PreviousParentGroup==b.PreviousParentGroup&&
        a.Times.CreationTime==b.Times.CreationTime&&a.Times.LastModificationTime==b.Times.LastModificationTime&&
        a.Times.LastAccessTime==b.Times.LastAccessTime&&a.Times.ExpiryTime==b.Times.ExpiryTime&&
        a.Times.LocationChanged==b.Times.LocationChanged&&a.Times.Expires==b.Times.Expires&&a.Times.UsageCount64==b.Times.UsageCount64&&
        a.CustomData.Select(d=>(d.Key,d.Value,d.LastModificationTime)).SequenceEqual(b.CustomData.Select(d=>(d.Key,d.Value,d.LastModificationTime)));
}
