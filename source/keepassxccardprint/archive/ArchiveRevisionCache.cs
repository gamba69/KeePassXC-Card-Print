using System.Text;

namespace KeePassXCCardPrint.Archive;

// Session-local, bounded cache of sealed envelopes. Never serialized. The
// snapshot and encryption context are part of the owner's lifetime, so an
// entry key cannot accidentally address data from another database or key.
internal sealed class ArchiveRevisionCache : IDisposable
{
    private const long MaxBytes=32L*1024*1024;
    private readonly object _gate=new();
    private readonly Dictionary<string,KpcRevision> _items=new(StringComparer.Ordinal);
    private long _bytes;
    private bool _closed;
    private HashSet<string>? _selected;

    internal static string Fields(IEnumerable<string>? fields)
    {
        var result=new StringBuilder();
        foreach(var field in (fields??[]).Distinct(StringComparer.Ordinal).OrderBy(f=>f,StringComparer.Ordinal))
            result.Append(field.Length).Append(':').Append(field);
        return result.ToString();
    }
    internal static string Key(KpcPrintRequest request,int capacity,Guid recordId)=>
        $"{request.EntryId:N}/{recordId:N}/{(int)request.Selection.Mode}/{(int)request.Selection.Flags}/{capacity}/"+Fields(request.Selection.FieldNames);
    internal static string Parts(params string[] values)=>string.Concat(values.Select(v=>$"{v.Length}:{v}"));
    internal void SetSelection(IEnumerable<Guid> entries)
    {
        lock(_gate)
        {
            _selected=entries.Select(e=>e.ToString("N")).ToHashSet(StringComparer.Ordinal);
            foreach(var key in _items.Keys.Where(k=>!_selected.Contains(k[..32])).ToArray())Remove(key);
        }
    }
    private void Remove(string key)
    { if(_items.Remove(key,out var item)){_bytes-=item.Bytes.Length;item.Dispose();} }

    // Each caller owns its result. Invalidation may zero the retained copy at
    // any time without invalidating a worker's copy or a plan's QR matrices.
    internal KpcRevision Get(string key,Func<KpcRevision> create)
    {
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_closed,this);
            if(_items.TryGetValue(key,out var cached))return Copy(cached);
        }
        var revision=create();
        try
        {
            lock(_gate)
            {
                if(!_closed && (_selected is null || _selected.Contains(key[..32])) && revision.Bytes.Length<=MaxBytes)
                {
                    if(_bytes+revision.Bytes.Length>MaxBytes || _items.Count>=KpcPrintPlan.MaxSides)Clear();
                    var copy=Copy(revision);
                    Remove(key);
                    _items.Add(key,copy);_bytes+=copy.Bytes.Length;
                }
            }
            return revision;
        }
        catch{revision.Dispose();throw;}
    }
    internal void RetainOnly(IEnumerable<string> keys)
    {
        var keep=keys.ToHashSet(StringComparer.Ordinal);
        lock(_gate)
            foreach(var key in _items.Keys.Where(k=>!keep.Contains(k)).ToArray())
            Remove(key);
    }
    private static KpcRevision Copy(KpcRevision revision)=>new(revision.RecordId,revision.RevisionId,revision.Bytes.ToArray(),revision.Verification?.ToArray());
    private void Clear(){foreach(var revision in _items.Values)revision.Dispose();_items.Clear();_bytes=0;}
    public void Dispose(){lock(_gate){if(_closed)return;_closed=true;Clear();}}
}
