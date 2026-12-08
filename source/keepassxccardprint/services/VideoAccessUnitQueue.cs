using System.Security.Cryptography;

namespace KeePassXCCardPrint.Services;

// Complete predictive access units only. Dropping an arbitrary TS batch used to
// discard PSI/PES state and repeatedly restart the decoder. Here the demuxer
// stays current; an overloaded decoder resumes at the next complete keyframe.
internal sealed class VideoAccessUnitQueue : IDisposable
{
    internal const int MaxUnits=64,MaxBytes=32*1024*1024,KeyRefreshAgeMs=500;
    internal sealed record Unit(string Codec,byte[] Bytes,long? Time,long At,long Epoch,bool Key,bool Disposable=false,(int Width,int Height,int Bits) Shape=default):IDisposable
    {public void Dispose()=>CryptographicOperations.ZeroMemory(Bytes);}
    private readonly object _gate=new();
    private readonly Queue<Unit> _queue=new();
    private int _bytes;private long _epoch,_ingress,_skipped,_disposable;
    private bool _waiting=true,_complete;
    private long _keys,_safePictures,_lastKey=-1,_keyInterval;private int _temporalMask;
    private void Drain()
    {
        while(_queue.TryDequeue(out var old)){_skipped++;old.Dispose();}_bytes=0;
    }
    // All state changes and copies are atomic with respect to the consumer.
    // Returned reason is a fixed internal token, never remote data.
    internal string? Offer(string codec,byte[] bytes,long? pts,long at,bool key,bool takeOwnership=false,(int Width,int Height,int Bits) shape=default)
    {
        bool retained=false;
        try{return OfferCore(codec,bytes,pts,at,key,takeOwnership,ref retained,shape);}
        finally{if(takeOwnership&&!retained)CryptographicOperations.ZeroMemory(bytes);}
    }
    private string? OfferCore(string codec,byte[] bytes,long? pts,long at,bool key,bool takeOwnership,ref bool retained,(int Width,int Height,int Bits) shape)
    {
        bool disposable=!key&&LiveVideoTiming.CanDiscard(codec,bytes);
        int temporalMask=VideoAccessUnitInfo.TemporalMask(codec,bytes);
        lock(_gate)
        {
            _ingress++;if(_complete)return null;
            if(disposable)_safePictures++;
            _temporalMask|=temporalMask;
            if(key){_keys++;if(_lastKey>=0)_keyInterval=Math.Max(0,at-_lastKey);_lastKey=at;}
            string? reason=null;
            if(key&&(codec.Equals("JPEG",StringComparison.OrdinalIgnoreCase)||codec.Equals("MJPEG",StringComparison.OrdinalIgnoreCase)))
            {
                // JPEG pictures are independent: never decode a queue of obsolete images.
                Drain();
            }
            else if(key&&_queue.TryPeek(out var queued)&&at-queued.At>=KeyRefreshAgeMs)
            {
                // Rebase at this actual random-access picture before the hard age
                // limit forces a blind drop. The consumer resets only on epoch change.
                Drain();_epoch++;_waiting=true;reason="fresh keyframe catch-up";
            }
            if(!_waiting&&disposable&&_queue.Count>=4)
            {_skipped++;_disposable++;return null;}
            if(_queue.Count>=MaxUnits||_bytes+bytes.Length>MaxBytes||
                _queue.TryPeek(out var oldest)&&at-oldest.At>LiveVideoTiming.CompressedMaxAgeMs)
            {
                // Remove disposable pictures first, retaining all reference/configuration NALs.
                int count=_queue.Count;
                for(int i=0;i<count;i++)
                {
                    var item=_queue.Dequeue();
                    if(item.Disposable)
                    {_bytes-=item.Bytes.Length;_skipped++;_disposable++;item.Dispose();}
                    else _queue.Enqueue(item);
                }
                if(_queue.Count>=MaxUnits||_bytes+bytes.Length>MaxBytes||
                    _queue.TryPeek(out oldest)&&at-oldest.At>LiveVideoTiming.CompressedMaxAgeMs)
                {
                    // If a newer keyframe is already buffered, retain its complete suffix.
                    var items=_queue.ToArray();int start=-1;
                    if(!key)for(int i=items.Length-1;i>=0;i--)
                        if(items[i].Key&&at-items[i].At<=LiveVideoTiming.CompressedMaxAgeMs){start=i;break;}
                    _queue.Clear();_bytes=0;_epoch++;_waiting=true;
                    int remainingBytes=0;
                    if(start>=0)for(int i=start;i<items.Length;i++)remainingBytes+=items[i].Bytes.Length;
                    if(start>=0&&(items.Length-start>=MaxUnits||remainingBytes+bytes.Length>MaxBytes))start=-1;
                    for(int i=0;i<items.Length;i++)
                    {
                        var item=items[i];
                        if(start>=0&&i>=start){_queue.Enqueue(item with {Epoch=_epoch});_bytes+=item.Bytes.Length;_waiting=false;}
                        else{_skipped++;item.Dispose();}
                    }
                    reason="access unit queue overload";
                }
            }
            if(bytes.Length>MaxBytes||_waiting&&!key){_skipped++;return reason;}
            _waiting=false;
            var unit=new Unit(codec,takeOwnership?bytes:(byte[])bytes.Clone(),pts,at,_epoch,key,disposable,shape);
            _queue.Enqueue(unit);retained=true;_bytes+=bytes.Length;Monitor.PulseAll(_gate);return reason;
        }
    }
    internal void Gap()
    {lock(_gate){Drain();_epoch++;_waiting=true;Monitor.PulseAll(_gate);}}
    private bool _consumerWake;
    // A notification is not a compressed unit, gap, or discontinuity.
    internal void WakeConsumer()
    {lock(_gate){if(!_complete){_consumerWake=true;Monitor.PulseAll(_gate);}}}
    internal Unit? Take(int milliseconds,CancellationToken ct)
    {
        lock(_gate)
        {
            ct.ThrowIfCancellationRequested();
            if(!_consumerWake&&_queue.Count==0&&!_complete)Monitor.Wait(_gate,milliseconds);
            ct.ThrowIfCancellationRequested();
            if(_consumerWake){_consumerWake=false;return null;}
            if(!_queue.TryDequeue(out var unit))return null;
            _bytes-=unit.Bytes.Length;return unit;
        }
    }
    internal bool IsCurrent(long epoch){lock(_gate)return epoch==_epoch;}
    internal void MarkConsumerDiscard(){lock(_gate){_skipped++;_disposable++;}}
    internal string Structure()
    {lock(_gate)return FormattableString.Invariant($" · GOP keys {_keys} / interval {_keyInterval} ms / safe {_safePictures} / TID mask {_temporalMask}");}
    internal (int Count,long Age,long Ingress,long Skipped,bool Complete,long Disposable) Stats(long now)
    {lock(_gate)return (_queue.Count,_queue.TryPeek(out var first)?Math.Max(0,now-first.At):0,_ingress,_skipped,_complete,_disposable);}
    internal void Complete(){lock(_gate){_complete=true;Monitor.PulseAll(_gate);}}
    public void Dispose(){lock(_gate){_complete=true;Drain();Monitor.PulseAll(_gate);}}
}
