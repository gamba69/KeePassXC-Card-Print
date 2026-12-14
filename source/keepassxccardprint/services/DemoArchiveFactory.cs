using System.Text;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Services;

// Synthetic counterpart of the existing DEMO printing corpus. The typed graph
// follows the same ownership and selection contracts as a captured KDBX graph.
internal static class DemoArchiveFactory
{
    internal static ArchiveField[] Fields(VaultRecord r,IReadOnlyDictionary<string,string> extras,string[] urls)
    {
        var fields=new List<ArchiveField>();
        void Add(string name,string value,bool secret)=>fields.Add(new ArchiveField{Name=name,Value=value,IsProtected=secret});
        Add("Title",r.Title,false);Add("UserName",r.UserName,false);Add("Password",r.Password,true);
        Add("URL",r.Url,false);Add("Notes",r.Notes,false);
        foreach(var (name,value) in extras)Add(name,value,true);
        for(int i=0;i<urls.Length;i++)Add(i==0?"KP2A_URL":"KP2A_URL_"+i,urls[i],false);
        return fields.ToArray();
    }

    internal static ArchiveDatabase Create(Guid rootId,IReadOnlyList<VaultRecord> records,IReadOnlyDictionary<Guid,ArchiveField[]> fields)
    {
        var now=DateTime.UtcNow;
        var owned=new List<byte[]>();
        ArchiveTimes Times(DateTime date)=>new(){CreationTime=date,LastModificationTime=date,LastAccessTime=date,
            ExpiryTime=date,LocationChanged=date,Expires=false,UsageCount64=0};
        ArchiveRecord Record(VaultRecord r,Guid parent,bool historical=false)
        {
            var attributes=fields[r.Uuid];
            if(historical)attributes=attributes.Select(f=>new ArchiveField{Name=f.Name,Value=f.Name=="Password"?"DEMO-OLD-PASSWORD":f.Value,IsProtected=f.IsProtected}).ToArray();
            ArchiveAttachment[] attachments=[];
            if(r.HasAttachments && !historical)
            {
                var bytes=Encoding.UTF8.GetBytes("DEMO ONLY: synthetic attachment for "+r.Title);
                owned.Add(bytes);attachments=[new ArchiveAttachment{Name="demo.txt",IsProtected=true,Data=bytes}];
            }
            return new ArchiveRecord{Uuid=r.Uuid,ParentGroupUuid=parent,IconId=r.IconId,CustomIconUuid=Guid.Empty,
                Times=Times(historical?now.AddDays(-1):now),CustomData=[],ForegroundColor="",BackgroundColor="",OverrideUrl="",Tags="DEMO",QualityCheck=null,PreviousParentGroup=null,
                Fields=attributes,Attachments=attachments,AutoType=new ArchiveAutoType{Enabled=false,DataTransferObfuscation=0,DefaultSequence="",Associations=[]},
                History=!historical && r.Title=="Document Archive"?[Record(r,parent,true)]:[]};
        }
        ArchiveGroup Group(Guid id,Guid? parent,string name,ArchiveNode[] children,int icon=0)=>new()
        {
            Uuid=id,ParentGroupUuid=parent,Name=name,Notes="",IconId=icon,CustomIconUuid=Guid.Empty,Times=Times(now),CustomData=[],IsExpanded=true,
            EnableAutoType=null,EnableSearching=null,DefaultAutoTypeSequence=null,LastTopVisibleEntry=null,PreviousParentGroup=null,Tags=null,Children=children
        };
        var groups=records.GroupBy(r=>r.Group,StringComparer.Ordinal).Select(g=>
        {
            var id=Guid.NewGuid();string name=g.Key.StartsWith("DEMO / ",StringComparison.Ordinal)?g.Key[7..]:g.Key;
            return (ArchiveNode)Group(id,rootId,name,g.Select(r=>(ArchiveNode)Record(r,id)).ToArray(),g.First().GroupIconId);
        }).ToArray();
        var root=Group(rootId,null,"DEMO",groups);
        var meta=new ArchiveMetadata{Generator="KeePassXC Card Print DEMO",SettingsChanged=null,NameChanged=null,DescriptionChanged=null,DefaultUserNameChanged=null,
            MaintenanceHistoryDays32=null,Color=null,MasterKeyChanged=null,MasterKeyChangeRec=null,MasterKeyChangeForce=null,MasterKeyChangeForceOnce=null,
            RecycleBinChanged=null,EntryTemplatesGroup=null,EntryTemplatesGroupChanged=null,LastSelectedGroup=null,LastTopVisibleGroup=null,
            ProtectTitle=false,ProtectUserName=false,ProtectUrl=false,ProtectNotes=false,Name="DEMO",Description="Synthetic offline corpus",DefaultUserName="",
            RecycleBinEnabled=false,RecycleBinUuid=Guid.Empty,HistoryMaxItems=10,HistoryMaxSize=1024*1024,ProtectPassword=true,CustomData=[],CustomIcons=[]};
        return new ArchiveDatabase(root,meta,[],owned,"4.1","DEMO","DEMO",false,"None",null,null,false,false,[]);
    }
}
