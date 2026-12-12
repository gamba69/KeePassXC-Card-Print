namespace KeePassXCCardPrint.Services;

// UI-thread state. A confirmed absence must persist across three observations.
internal sealed class ScannerRecognitionPresence
{
    private readonly Dictionary<string,int> _seen=new(StringComparer.Ordinal);
    private readonly HashSet<string> _suppressed=new(StringComparer.Ordinal);
    internal void Observe(IEnumerable<string> ids,bool confirmedAbsence)
    {
        var visible=ids.ToHashSet(StringComparer.Ordinal);
        foreach(var id in _seen.Keys.ToArray())
        {
            if(visible.Contains(id))_seen[id]=0;
            else if(confirmedAbsence&&++_seen[id]>=3){_seen.Remove(id);_suppressed.Remove(id);}
        }
        foreach(var id in visible)_seen[id]=0;
    }
    internal bool IsSuppressed(string id)=>_suppressed.Contains(id);
    internal void Suppress(string id){_seen[id]=0;_suppressed.Add(id);}
    internal void Clear(){_seen.Clear();_suppressed.Clear();}
}
