using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Archive;

// Only the working projection can be edited. The authenticated document,
// packet bytes, revision identity, history and binary attachments stay intact.
internal static class KpcRecoveryEdits
{
    internal const long MaxBytes=16L*1024*1024;
    internal static long Size(IReadOnlyList<ArchiveField> fields)
    {
        KpcLimits.Require(fields.Count<=KpcLimits.MaxCollection,KpcError.Limit);
        var names=new HashSet<string>(StringComparer.Ordinal);long size=0;
        foreach(var field in fields)
        {
            KpcLimits.Require(field.Name.Length>0&&names.Add(field.Name),KpcError.Selection);
            size+=2L*(field.Name.Length+(long)field.Value.Length)+64;
            KpcLimits.Require(size<=MaxBytes,KpcError.Limit);
        }
        return size;
    }
    internal static bool Same(IReadOnlyList<ArchiveField> a,IReadOnlyList<ArchiveField> b)=>
        a.Select(f=>(f.Name,f.Value,f.IsProtected)).SequenceEqual(b.Select(f=>(f.Name,f.Value,f.IsProtected)));
    internal static ArchiveRecord Project(ArchiveRecord original,IReadOnlyList<ArchiveField>? fields)
    {
        if(fields is null)return original;
        return new ArchiveRecord
        {
            Uuid=original.Uuid,ParentGroupUuid=original.ParentGroupUuid,IconId=original.IconId,
            CustomIconUuid=original.CustomIconUuid,Times=original.Times,CustomData=original.CustomData,
            ForegroundColor=original.ForegroundColor,BackgroundColor=original.BackgroundColor,
            OverrideUrl=original.OverrideUrl,Tags=original.Tags,QualityCheck=original.QualityCheck,
            PreviousParentGroup=original.PreviousParentGroup,Fields=fields,Attachments=original.Attachments,
            AutoType=original.AutoType,History=original.History
        };
    }
}
