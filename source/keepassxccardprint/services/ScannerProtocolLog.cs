namespace KeePassXCCardPrint.Services;

internal enum ProtocolLevel { Info, Warn, Error }

// Only technical events are supplied by callers: no payload, source name, URL,
// exception message or other user-provided string may enter the journal.
internal sealed record ProtocolEntry(DateTime Time,long Tick,ProtocolLevel Level,string Ru,string Uk,string En,int Count=1)
{
    internal string Text(string language)=>language switch { "uk"=>Uk,"en"=>En,_=>Ru };
    internal string LevelText=>Level switch { ProtocolLevel.Warn=>"WARN",ProtocolLevel.Error=>"ERROR",_=>"INFO" };
    internal string Line(string language)=>$"{Time:HH:mm:ss} {LevelText,-5} {Text(language)}"+(Count>1?$" ×{Count}":"");
}

internal sealed class ScannerProtocolLog
{
    internal const int Capacity=500;
    private readonly List<ProtocolEntry>[] _entries=[new(),new(),new()];
    internal IReadOnlyList<ProtocolEntry> Entries(int workspace)=>_entries[workspace];
    // Coalesce identical adjacent events within a short burst, without moving
    // unrelated entries or generating periodic messages.
    internal bool Add(int workspace,ProtocolEntry entry)
    {
        var list=_entries[workspace];
        if(list.Count>0&&list[0] is { } previous&&entry.Tick>=previous.Tick&&entry.Tick-previous.Tick<=5000&&
           previous.Level==entry.Level&&previous.Ru==entry.Ru&&previous.Uk==entry.Uk&&previous.En==entry.En)
        {
            list[0]=entry with {Count=previous.Count==int.MaxValue?int.MaxValue:previous.Count+1};
            return false;
        }
        list.Insert(0,entry);if(list.Count>Capacity)list.RemoveAt(list.Count-1);
        return true;
    }
    internal void Clear(int workspace)=>_entries[workspace].Clear();
}

// Monotonic, sample-driven hysteresis. Null means unknown or inside the deadband;
// missing samples never imply recovery. An isolated sample cannot confirm change.
internal sealed class ScannerProtocolGate
{
    internal const long HoldMs=4000;
    private bool _bad;
    private bool? _pending;
    private long _since,_last;
    internal bool IsBad=>_bad;
    internal bool? Observe(long now,bool? adverse)
    {
        if(_pending.HasValue&&(now<_last||now-_last>2500))_pending=null;
        _last=now;
        if(!adverse.HasValue||adverse.Value==_bad){_pending=null;return null;}
        if(_pending!=adverse){_pending=adverse;_since=now;return null;}
        if(now-_since<HoldMs)return null;
        _bad=adverse.Value;_pending=null;return _bad;
    }
    internal void Reset(){_bad=false;_pending=null;_since=_last=0;}
}

internal static class ScannerProtocolLayout
{
    internal static double NormalizeHeight(double value)=>double.IsFinite(value)?Math.Clamp(value,80,400):120;
}
