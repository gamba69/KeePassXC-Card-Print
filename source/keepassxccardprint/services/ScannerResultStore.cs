using System.Collections.ObjectModel;

namespace KeePassXCCardPrint.Services;

internal sealed record ScannerResultEntry(string Id,DateTime Captured,ScannerPayload Payload,
    ScannerQrQuality? Quality,long? Milliseconds);

// Bounded, memory-only ownership independent of the live scanner's frame lifetime.
internal sealed class ScannerResultStore : IDisposable
{
    internal const int MaxResults=128;
    internal const long MaxBytes=8L*1024*1024;
    private long _bytes;
    internal ObservableCollection<ScannerResultEntry> Items {get;}=new();
    internal ScannerResultEntry? Remember(ScannerPayload payload,ScannerQrQuality? quality,long? milliseconds)
    {
        string id=payload.Fingerprint;
        var existing=Items.FirstOrDefault(x=>x.Id==id);
        if(existing is not null)return existing;
        long size=(long)payload.Bytes.Length+payload.Secret.Length;
        if(Items.Count>=MaxResults||size>MaxBytes-_bytes)return null;
        var entry=new ScannerResultEntry(id,DateTime.Now,payload.Copy(),quality,milliseconds);
        _bytes+=size;Items.Insert(0,entry);return entry;
    }
    internal void Remove(ScannerResultEntry entry)
    {
        if(!Items.Remove(entry))return;
        _bytes-=entry.Payload.Bytes.Length+entry.Payload.Secret.Length;entry.Payload.Dispose();
    }
    internal void Clear()
    {
        foreach(var entry in Items)entry.Payload.Dispose();
        Items.Clear();_bytes=0;
    }
    public void Dispose()=>Clear();
}
