using System.Security.Cryptography;
using KeePassXCCardPrint.Models;

namespace KeePassXCCardPrint.Archive;

internal enum RecoveryAdmission { Added, Duplicate, Conflict, Invalid, Unsupported, Limit }

// Session ownership is serialized by the workspace. No file or configuration
// writes; packet buffers and decoded documents are owned and cleared here.
internal sealed class KpcRecoverySession : IDisposable
{
    internal const int MaxRevisions=1024, MaxSides=32768;
    internal const long MaxBytes=64L*1024*1024, MaxDecodedBytes=128L*1024*1024;
    private readonly Dictionary<Guid,Revision> _revisions=[];
    private readonly Dictionary<(Guid,KpcSide),KpcDataHeader> _cards=[];
    private readonly HashSet<Guid> _blocked=[];
    private bool _admissionStopped;
    private long _reserved,_decoded,_edited;
    internal long ConflictGeneration {get;private set;}
    private void Block(Guid id)
    {
        if(_revisions.TryGetValue(id,out var r))
        {
            if(r.Conflict)return;
            ConflictGeneration++;_decoded-=r.RawLength;_edited-=r.EditBytes;
            r.MarkConflict();
        }
        else if(_blocked.Contains(id))return;
        else if(_blocked.Count<MaxRevisions){_blocked.Add(id);ConflictGeneration++;}
        else if(!_admissionStopped){_admissionStopped=true;ConflictGeneration++;}
    }
    internal IEnumerable<Revision> Revisions=>_revisions.Values;
    internal IEnumerable<KeyValuePair<(Guid,KpcSide),KpcDataHeader>> Cards=>_cards;
    internal int CardCount=>_cards.Keys.Select(k=>k.Item1).Distinct().Count();
    internal sealed class Revision(KpcDataHeader header) : IDisposable
    {
        internal KpcDataHeader Header { get; }=header;
        internal Dictionary<int,(int Offset,byte[] Bytes)> Fragments { get; }=[];
        internal bool Conflict {get;private set;}
        internal bool Complete=>!Conflict&&Fragments.Count==Header.Count;
        internal KpcRecordDocument? Document {get;set;}
        internal int RawLength {get;set;}
        internal IReadOnlyList<ArchiveField>? EditedFields {get;set;}
        internal long EditBytes {get;set;}
        internal IReadOnlyList<ArchiveField> WorkingFields=>EditedFields??Document!.Entry.Fields;
        internal void MarkConflict(){Conflict=true;Document?.Dispose();Document=null;RawLength=0;EditedFields=null;EditBytes=0;}
        internal byte[] Assemble(CancellationToken token)
        {
            KpcLimits.Require(Complete,KpcError.Selection);
            var envelope=new byte[Header.TotalLength];
            try
            {
                int offset=0;
                for(int i=0;i<Header.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    var fragment=Fragments[i];
                    KpcLimits.Require(fragment.Offset==offset&&fragment.Bytes.Length<=envelope.Length-offset,KpcError.Integrity);
                    fragment.Bytes.CopyTo(envelope,offset);offset+=fragment.Bytes.Length;
                }
                KpcLimits.Require(offset==envelope.Length,KpcError.Integrity);
                return envelope;
            }
            catch{CryptographicOperations.ZeroMemory(envelope);throw;}
        }
        public void Dispose(){MarkConflict();foreach(var f in Fragments.Values)CryptographicOperations.ZeroMemory(f.Bytes);Fragments.Clear();}
    }
    internal RecoveryAdmission Add(ReadOnlySpan<byte> bytes)
    {
        try
        {
            using var packet=KpcPacketCodec.Decode(bytes);
            if(packet.Type!=KpcPacketType.Data)return RecoveryAdmission.Unsupported;
            var h=KpcPacketCodec.ReadData(packet.Payload.Span);
            var data=packet.Payload.Span[KpcPacketCodec.DataHeaderSize..];
            if(h.Count>KpcPrintPlan.MaxSides||data.Length>596)return RecoveryAdmission.Limit;
            var key=(packet.CardId,packet.Side);
            if(_cards.TryGetValue(key,out var physical)&&physical!=h)
            {
                Block(physical.RevisionId);Block(h.RevisionId);
                return RecoveryAdmission.Conflict;
            }
            if(_blocked.Contains(h.RevisionId))return RecoveryAdmission.Conflict;
            if(_admissionStopped)return RecoveryAdmission.Limit;
            if(!_revisions.TryGetValue(h.RevisionId,out var revision))
            {
                if(_revisions.Count>=MaxRevisions||h.TotalLength>MaxBytes-_reserved||_cards.Count>=MaxSides)return RecoveryAdmission.Limit;
                revision=new(h);_revisions.Add(h.RevisionId,revision);_reserved+=h.TotalLength;
            }
            if(revision.Conflict)return RecoveryAdmission.Conflict;
            var original=revision.Header;
            if(original.RecordId!=h.RecordId||original.TotalLength!=h.TotalLength||original.Count!=h.Count)
            {Block(h.RevisionId);return RecoveryAdmission.Conflict;}
            if(revision.Fragments.TryGetValue(h.Index,out var existing))
            {
                if(existing.Offset!=h.Offset||!data.SequenceEqual(existing.Bytes)){Block(h.RevisionId);return RecoveryAdmission.Conflict;}
                if(!_cards.ContainsKey(key))
                {if(_cards.Count>=MaxSides)return RecoveryAdmission.Limit;_cards.Add(key,h);return RecoveryAdmission.Added;}
                return RecoveryAdmission.Duplicate;
            }
            if(_cards.Count>=MaxSides)return RecoveryAdmission.Limit;
            // Adjacent offsets must meet, regardless of scan order. A second
            // full assembly check detects any other inconsistent ranges.
            if((revision.Fragments.TryGetValue(h.Index-1,out var previous)&&previous.Offset+previous.Bytes.Length!=h.Offset)||
               (revision.Fragments.TryGetValue(h.Index+1,out var next)&&h.Offset+data.Length!=next.Offset))
            {Block(h.RevisionId);return RecoveryAdmission.Conflict;}
            // Non-overlapping ranges also bound actual storage by declared size.
            int end=h.Offset+data.Length;
            if(revision.Fragments.Values.Any(f=>f.Offset<end&&h.Offset<f.Offset+f.Bytes.Length))
            {Block(h.RevisionId);return RecoveryAdmission.Conflict;}
            revision.Fragments.Add(h.Index,(h.Offset,data.ToArray()));_cards.Add(key,h);
            return RecoveryAdmission.Added;
        }
        catch(KpcException ex){return ex.Code==KpcError.Unsupported?RecoveryAdmission.Unsupported:RecoveryAdmission.Invalid;}
    }
    internal void Recover(Revision revision,string password,CancellationToken token)
    {
        KpcLimits.Require(_revisions.TryGetValue(revision.Header.RevisionId,out var owned)&&ReferenceEquals(owned,revision)&&revision.Complete,KpcError.Selection);
        if(revision.Document is not null)return;
        var envelope=revision.Assemble(token);
        try
        {
            var header=KpcEnvelope.Inspect(envelope);
            KpcLimits.Require(header.RevisionId==revision.Header.RevisionId,KpcError.Identity);
            KpcLimits.Require(header.RawLength<=MaxDecodedBytes-_decoded,KpcError.Limit);
            if(header.Encrypted&&string.IsNullOrEmpty(password))throw new KpcException(KpcError.Authentication);
            using var key=header.Encrypted?KpcEncryptionContext.ForEnvelope(envelope,password,token):null;
            revision.Document=KpcArchiveCore.Open(envelope,revision.Header.RecordId,revision.Header.RevisionId,key,token);
            revision.RawLength=header.RawLength;_decoded+=header.RawLength;
        }
        finally{CryptographicOperations.ZeroMemory(envelope);}
    }
    private bool IsRecovered(Revision r)=>r.Document is not null&&!r.Conflict&&
        _revisions.TryGetValue(r.Header.RevisionId,out var owned)&&ReferenceEquals(r,owned);
    internal void Edit(Revision revision,IReadOnlyList<ArchiveField>? fields)
    {
        KpcLimits.Require(IsRecovered(revision),KpcError.Selection);
        var original=revision.Document!.Entry.Fields;
        // Existing field names and protection flags are preserved; adding fields
        // is supported, but cannot silently discard original or history data.
        if(fields is not null&&KpcRecoveryEdits.Same(original,fields))fields=null;
        if(fields is not null)
        {
            var size=KpcRecoveryEdits.Size(fields);
            var byName=fields.ToDictionary(f=>f.Name,StringComparer.Ordinal);
            KpcLimits.Require(original.All(f=>byName.TryGetValue(f.Name,out var current)&&(!f.IsProtected||current.IsProtected)),KpcError.Selection);
            KpcLimits.Require(size<=KpcRecoveryEdits.MaxBytes-(_edited-revision.EditBytes),KpcError.Limit);
        }
        _edited-=revision.EditBytes;
        revision.EditedFields=fields?.ToArray();revision.EditBytes=fields is null?0:KpcRecoveryEdits.Size(fields);
        _edited+=revision.EditBytes;
    }
    internal IReadOnlyList<KpcRecoveryConflict> Conflicts(IReadOnlyList<Revision> revisions,CancellationToken token)
    {
        KpcLimits.Require(revisions.Count>0&&revisions.All(IsRecovered),KpcError.Selection);
        return KpcRecoveryProjection.Conflicts(revisions.Select(r=>r.Document!).ToArray(),token);
    }
    internal void Write(IReadOnlyList<Revision> revisions,string path,string password,CancellationToken token,
        IReadOnlyDictionary<(bool Icon,Guid Id),Guid>? choices=null)
    {
        KpcLimits.Require(revisions.Count>0&&revisions.All(IsRecovered),KpcError.Selection);
        var edits=revisions.Where(r=>r.EditedFields is not null).ToDictionary(r=>r.Document!.RecordId,r=>r.EditedFields!);
        KpcRecoveryProjection.WriteMany(revisions.Select(r=>r.Document!).ToArray(),path,password,token,choices,edits);
    }
    public void Dispose(){foreach(var r in _revisions.Values)r.Dispose();_revisions.Clear();_cards.Clear();_blocked.Clear();_admissionStopped=false;_reserved=_decoded=_edited=0;}
}
