using System.Security.Cryptography;
using System.Text.Json;
using KeePassXC.Kdbx;
using KeePassXCCardPrint.Archive;
using KeePassXCCardPrint.Services;

namespace KeePassXCCardPrint.Testing;

internal static class VaultMetadataTests
{
    private static void Check(bool condition,string label)=>TechnologyTests.Require(condition,"KPC metadata: "+label);
    private static Guid Id(int value)=>new(value,0,0,new byte[8]);
    private static string Prefix=>VaultMetadataStore.Prefix;
    private static VaultMetadataStore Empty(Guid root)=>VaultMetadataStore.Read(root,[]);
    private static VaultMetadataStore Read(Guid root,IEnumerable<KeyValuePair<string,string>> values)=>
        VaultMetadataStore.Read(root,values.Select(p=>new CustomDataItem{Key=p.Key,Value=p.Value}));
    private static void Reject(Action action)
    {
        try{action();}catch(Exception ex) when(ex is InvalidDataException or JsonException or KpcException or KdbxException or IOException or OperationCanceledException){return;}
        throw new InvalidDataException("KPC metadata: invalid operation accepted");
    }
    internal static string Run(string folder,CancellationToken token)
    {
        var lines=new List<string>();
        void Case(string name,Action action){token.ThrowIfCancellationRequested();action();lines.Add("[PASS] kpc-meta/"+name);}
        Case("identity and strict namespace",Identity);
        Case("causal ordinary status and job outcomes",Outcomes);
        Case("10000 shuffled independent merges and idempotence",()=>Merges(token));
        Case("legacy import ownership, replay and conflict",Migration);
        Case("encrypted archive recipe, cards and candidate",()=>Candidate(folder,token));
        lines.Add(KpcMetadataStateTests.Run(folder,token));
        lines.Add(KpcMetadataCommitTests.Run(folder,token));
        return string.Join("\n",lines);
    }
    private static void Identity()
    {
        Guid root=Id(1),db=Id(2),entry=Id(3);
        var items=VaultMetadataStore.Initialize(root,db,[entry]);
        var store=Read(root,items);
        Check(store.Identity?.DatabaseId==db&&store.RecordIds.Count==1,"identity round trip");
        Check(store.Merge(root,items).RecordIds[entry]==store.RecordIds[entry],"same IDs on replay");
        Reject(()=>Read(Id(4),items));
        Reject(()=>Read(root,items.Concat([new(Prefix+"identity",items[Prefix+"identity"])])));
        Reject(()=>Read(root,items.Append(new("KeePassXCCardPrint/v2/identity","{}"))));
        Reject(()=>Read(root,items.Append(new(Prefix+"unknown/"+Id(4).ToString("N"),"{}"))));
        Reject(()=>Read(root,items.Select(p=>p.Key==Prefix+"identity"?new KeyValuePair<string,string>(p.Key,p.Value.Replace("\"schema\":1","\"schema\":1,\"schema\":1")):p)));
        Reject(()=>Read(root,items.Select(p=>p.Key==Prefix+"identity"?new KeyValuePair<string,string>(p.Key,p.Value.Replace("\"schema\":1,","")):p)));
        Reject(()=>Read(root,items.Append(new(Prefix+"oversize",new string('x',VaultMetadataStore.MaxValueBytes+1)))));
        var foreign=Read(root,items.Append(new("another.application","fixture")));
        Check(foreign.Objects.Count==items.Count,"foreign namespace excluded");
    }
    private static VaultMetaJob Job(Guid id,Guid db,params Guid[] entries)=>new(1,db,id,new DateTime(2026,12,13,12,0,0,DateTimeKind.Utc),"synthetic printer","PDF","submitted",1,1,entries);
    private static void Outcomes()
    {
        Guid root=Id(1),db=Id(2),entry=Id(3);var store=Read(root,VaultMetadataStore.Initialize(root,db,[entry]));
        var first=store.PrintOutcome(Job(Id(4),db,entry),[(entry,1,3)]);
        var next=store.Merge(root,first);
        Check(next.Statuses[entry].PrintedParts.SequenceEqual([1])&&next.Jobs.Count==1,"partial status");
        var second=next.PrintOutcome(Job(Id(5),db,entry),[(entry,2,3),(entry,3,3)]);
        var done=next.Merge(root,second);
        Check(done.Statuses[entry].PrintedParts.SequenceEqual([1,2,3])&&done.Jobs.Count==2,"completed status");
        Check(done.Merge(root,second).Objects.Count==done.Objects.Count,"same mutation is idempotent");
        var fork=next.PrintOutcome(Job(Id(6),db,entry),[(entry,2,3)]);
        Reject(()=>done.Merge(root,fork));
        Reject(()=>next.PrintOutcome(Job(Id(7),db,entry),[(entry,4,3)]));
        var status=done.Statuses[entry];
        var reset=status with {OperationId=Id(8),PreviousOperation=status.OperationId,JobId=Guid.Empty,PrintedParts=[]};
        Check(done.Merge(root,new Dictionary<string,string>{[VaultMetadataStore.Key("op",Id(8))]=VaultMetadataStore.Encode(reset)}).Statuses[entry].PrintedParts.Length==0,"reset retained");
    }
    private static void Merges(CancellationToken token)
    {
        Guid root=Id(1),db=Id(2),a=Id(3),b=Id(4);
        var initial=Read(root,VaultMetadataStore.Initialize(root,db,[a,b]));
        var random=new Random(317);
        for(int i=0;i<10000;i++)
        {
            token.ThrowIfCancellationRequested();
            int n=random.Next(1,64),part=random.Next(1,n+1);
            var left=initial.PrintOutcome(Job(Id(100+2*i),db,a),[(a,part,n)]);
            var right=initial.PrintOutcome(Job(Id(101+2*i),db,b),[(b,1,1)]);
            var x=initial.Merge(root,left).Merge(root,right);
            var y=initial.Merge(root,right).Merge(root,left);
            Check(x.Objects.Count==y.Objects.Count&&x.Objects.All(p=>y.Objects.TryGetValue(p.Key,out var v)&&v==p.Value),"independent mutation commutation");
            Check(x.Merge(root,left).Objects.Count==x.Objects.Count,"replay");
            var shuffled=Read(root,x.Objects.OrderBy(_=>random.Next()));
            Check(shuffled.Statuses[a].PrintedParts.SequenceEqual([part])&&shuffled.Statuses[b].PrintedParts.SequenceEqual([1]),"order independent projection");
        }
    }
    private static void Migration()
    {
        Guid root=Id(1),db=Id(2),entry=Id(3),old=Id(4),migration=Id(5);
        var store=Read(root,VaultMetadataStore.Initialize(root,db,[entry]));
        var legacy=new PrintTrackingData{Entries=[new PrintEntryState{EntryId=entry,Tracked=true,TotalParts=3,PrintedParts=[2,1]}],
            History=[new PrintJobHistory{Utc=new DateTime(2026,12,12,12,0,0,DateTimeKind.Utc),Printer="fixture",Mode="PDF",Result="submitted",Sheets=1,CardCount=2,EntryIds=[entry,old]}]};
        Reject(()=>store.ImportLegacy(migration,legacy,false));
        var additions=store.ImportLegacy(migration,legacy,true);
        var imported=store.Merge(root,additions);
        Check(imported.HasMigration&&imported.Statuses[entry].PrintedParts.SequenceEqual([1,2])&&imported.RecordIds.ContainsKey(old)&&imported.Jobs.Count==1,"historical deleted entry retained");
        Check(imported.Merge(root,imported.ImportLegacy(migration,legacy,true)).Objects.Count==imported.Objects.Count,"migration repeat");
        Reject(()=>imported.ImportLegacy(Id(6),legacy,true));
        legacy.Entries[0].PrintedParts=[3];
        Reject(()=>imported.ImportLegacy(migration,legacy,true));
    }
    private static byte[] Hash(string path){using var stream=File.OpenRead(path);return SHA256.HashData(stream);}
    private static void Candidate(string folder,CancellationToken token)
    {
        string dir=Path.Combine(folder,"metadata-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        const string password="SYNTHETIC_metadata_fixture";
        string source=Path.Combine(dir,"source.kdbx"),candidate=Path.Combine(dir,"candidate.kdbx"),next=Path.Combine(dir,"next.kdbx");
        try
        {
            using var db=KdbxDatabase.Create(password);
            var entry=new Entry{Title="Synthetic",Password="SYNTHETIC-not-metadata"};db.RootGroup.AddEntry(entry);
            db.Metadata.CustomData.Add(new CustomDataItem{Key="other.application",Value="foreign fixture"});
            db.SaveAs(source,token);Guid root=db.RootGroup.Uuid,dbId=Id(2);
            byte[] original=Hash(source);
            using var key=new CompositeKey().AddPassword(password);
            var empty=Empty(root);var init=VaultMetadataStore.Initialize(root,dbId,[entry.Uuid]);
            var initial=empty.Merge(root,init);
            VaultMetadataCandidate.Prepare(source,candidate,key,root,empty,original,init,token);
            Check(Hash(source).SequenceEqual(original),"source byte-for-byte unchanged");
            using var opened=KdbxDatabase.OpenWithKey(candidate,key,token);
            Check(opened.RootGroup.Uuid==root&&opened.RootGroup.Entries.Single().Password=="SYNTHETIC-not-metadata","password preserved");
            Check(opened.Metadata.CustomData.Any(c=>c.Key=="other.application"&&c.Value=="foreign fixture"),"third-party metadata preserved");
            var read=VaultMetadataStore.Read(root,opened.Metadata.CustomData);
            Check(read.RecordIds[entry.Uuid]==initial.RecordIds[entry.Uuid],"confirmed mapping reopened");
            using var archive=KdbxArchiveCapture.Capture(opened);
            using var identity=KpcSourceIdentity.BindConfirmed(archive,dbId,root,read.RecordIds);
            using var encryption=KpcEncryptionContext.New(password,token);
            var options=new KpcPrintOptions(true,true,true,true,50,KpcSelectionMode.Full,KpcSelectionFlags.None,[]);
            using var plan=KpcPrintPlan.Build(archive,identity,[new(entry.Uuid,new(KpcSelectionMode.Full))],options,KpcQrProfile.Resolve(54,85.6),encryption,token);
            var recipe=read.ArchivePlan(plan);var merged=read.Merge(root,recipe);
            Check(merged.Passports.Count==1&&merged.Cards.Count==plan.Cards.Count,"archive plan captured");
            Check(merged.Passports.Values.Single().Nonce.Length==24&&merged.Passports.Values.Single().Salt.Length==32,"recipe crypto parameters");
            Check(recipe.Values.All(s=>!s.Contains("SYNTHETIC-not-metadata",StringComparison.Ordinal)&&!s.Contains(password,StringComparison.Ordinal)),"no passwords in recipe");
            var sourceFingerprint=Hash(candidate);
            Reject(()=>VaultMetadataCandidate.Prepare(candidate,next,key,root,read,original,recipe,token));
            Check(!File.Exists(next),"stale candidate refused");
            VaultMetadataCandidate.Prepare(candidate,next,key,root,read,sourceFingerprint,recipe,token);
            Check(Hash(candidate).SequenceEqual(sourceFingerprint),"previous candidate unchanged");
            using var verified=KdbxDatabase.OpenWithKey(next,key,token);
            var actual=VaultMetadataStore.Read(root,verified.Metadata.CustomData);
            Check(actual.Objects.Count==merged.Objects.Count&&merged.Objects.All(p=>actual.Objects.TryGetValue(p.Key,out var v)&&v==p.Value),"verified candidate round trip");
            Reject(()=>VaultMetadataCandidate.Prepare(candidate,next,key,root,read,sourceFingerprint,recipe,token));
            Check(Hash(source).SequenceEqual(original),"original still unchanged");
        }
        finally{Directory.Delete(dir,true);}
    }
}
