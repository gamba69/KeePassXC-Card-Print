using System.Runtime.CompilerServices;
using SkiaSharp;

namespace KeePassXCCardPrint.Services;

// Metadata follows the immutable carrier, not a transport or a decoder lease.
// Only the presentation worker reads the clock; recognition is never delayed.
internal sealed class VideoPresentationClock
{
    internal sealed record Stamp(object Source,long Pts);
    private static readonly ConditionalWeakTable<SKBitmap,Stamp> Stamps=new();
    internal static void Tag(SKBitmap bitmap,object source,long pts)
    {if(pts!=long.MinValue)Stamps.Add(bitmap,new Stamp(source,pts));}
    internal static Stamp? Read(SKBitmap bitmap)=>Stamps.TryGetValue(bitmap,out var stamp)?stamp:null;
    private object? _source;
    private int _generation,_epoch;
    private long _pts;
    private double _due;
    internal const int MaxHoldMs=8;
    // PTS is in 100 ns units. No accumulated playout buffer: rebase on late
    // frames, pressure, discontinuities, and decoder/generation changes.
    internal int Delay(Stamp? stamp,int generation,int epoch,double now,bool pressure)
    {
        if(stamp is null){_source=null;return 0;}
        double delta=((double)stamp.Pts-_pts)/10_000;
        bool reset=!ReferenceEquals(_source,stamp.Source)||_generation!=generation||_epoch!=epoch||
            delta<5||delta>250||now-_due>250||pressure;
        _source=stamp.Source;_generation=generation;_epoch=epoch;_pts=stamp.Pts;
        if(reset){_due=now;return 0;}
        double early=_due+delta-now;
        if(early<1){_due=now;return 0;}
        int hold=Math.Min(MaxHoldMs,(int)Math.Ceiling(early));
        _due=now+hold;return hold;
    }
    internal static void Verify()
    {
        var clock=new VideoPresentationClock();var source=new object();
        if(clock.Delay(new(source,0),1,1,0,false)!=0||
            clock.Delay(new(source,330_000),1,1,30,false)!=3||
            clock.Delay(new(source,660_000),1,1,40,false)!=MaxHoldMs||
            clock.Delay(new(source,990_000),1,1,65,true)!=0||
            clock.Delay(new(source,1_320_000),1,2,90,false)!=0||
            clock.Delay(new(source,1_320_000),1,2,91,false)!=0||
            clock.Delay(new(source,1_650_000),1,2,140,false)!=0||
            clock.Delay(new(new object(),1_980_000),1,2,150,false)!=0||
            clock.Delay(null,1,2,160,false)!=0)
            throw new InvalidDataException("Bounded video PTS presentation");
    }
}

// Per-view, numeric-only search history. Never retains QR contents or pixels.
// Manual selection, Fast and Maximum keep their original semantics.
internal sealed class ScannerLiveSearch
{
    internal sealed record Hint(ScannerSearchRegion? Region,int Attempts,long Milliseconds);
    private readonly object _gate=new();
    private int _generation=-1,_epoch=-1,_width,_height,_sequence,_count;
    private ScannerSearchRegion? _region;
    private long _lastMs;
    private double _light;
    private int _contrast;
    internal Hint? Begin(int generation,int epoch,int sequence,ScannerSensitivity mode,ScannerImageQuality quality,ScannerSearchRegion? selection)
    {
        lock(_gate)
        {
            if(_generation!=generation||_epoch!=epoch||_width!=quality.Width||_height!=quality.Height||
                mode!=ScannerSensitivity.Adaptive||selection is not null)
            {
                _generation=generation;_epoch=epoch;_width=quality.Width;_height=quality.Height;
                _region=null;_lastMs=0;_count=0;
            }
            _sequence=sequence;
            if(mode!=ScannerSensitivity.Adaptive||selection is not null)return null;
            bool stable=quality.Motion is double motion&&motion<=8&&Math.Abs(quality.Light-_light)<=15&&
                Math.Abs(quality.Contrast-_contrast)<=20;
            _light=quality.Light;_contrast=quality.Contrast;
            // Every third scan retains the unrestricted original search and
            // full budget. Moving/changed scenes also use that baseline.
            bool broad=_count++%3==0||!stable;
            if(!stable){_region=null;_lastMs=0;}
            if(broad)return new(null,7,650);
            return new(_region,_lastMs>=250?4:7,_lastMs>=250?350:650);
        }
    }
    internal void Observe(int generation,int epoch,int sequence,ScanDiagnostics diagnostics)
    {
        lock(_gate)
        {
            if(_generation!=generation||_epoch!=epoch||_sequence!=sequence||
                diagnostics.Width!=_width||diagnostics.Height!=_height)return;
            _lastMs=diagnostics.Milliseconds;
            _region=diagnostics.Qr is { } qr?Expand(qr.Region):null;
        }
    }
    private static ScannerSearchRegion? Expand(ScannerSearchRegion r)
    {
        if(!float.IsFinite(r.X)||!float.IsFinite(r.Y)||!float.IsFinite(r.Width)||!float.IsFinite(r.Height)||r.Width<=0||r.Height<=0)return null;
        float left=Math.Clamp(r.X-r.Width*.2f,0,1),top=Math.Clamp(r.Y-r.Height*.2f,0,1);
        float right=Math.Clamp(r.X+r.Width*1.2f,0,1),bottom=Math.Clamp(r.Y+r.Height*1.2f,0,1);
        float w=right-left,h=bottom-top;
        return w>0&&h>0&&w*h<=.55f?new(left,top,w,h):null;
    }
    internal static void Verify()
    {
        var search=new ScannerLiveSearch();var q=new ScannerImageQuality(3840,2160,100,70,1,1,0,0,0);
        var qr=new ScannerQrQuality(new(.2f,.2f,.1f,.1f),100,21,false,5,1,100,70,1,true);
        var d=new ScanDiagnostics(3840,2160,1,ScanPass.Original,3,true,ScanPass.Original,5,70,1,1,300,true,qr);
        if(search.Begin(1,1,1,ScannerSensitivity.Adaptive,q,null) is not {Region:null,Attempts:7})throw new InvalidDataException("QR initial broad search");
        search.Observe(1,1,1,d);
        if(search.Begin(1,1,2,ScannerSensitivity.Adaptive,q,null) is not {Region:not null,Attempts:4})throw new InvalidDataException("QR adaptive region");
        if(search.Begin(1,1,3,ScannerSensitivity.Adaptive,q,null) is not {Region:not null})throw new InvalidDataException("QR stable region");
        if(search.Begin(1,1,4,ScannerSensitivity.Adaptive,q,null) is not {Region:null,Attempts:7})throw new InvalidDataException("QR periodic broad search");
        if(search.Begin(1,1,5,ScannerSensitivity.Adaptive,q with {Motion=20},null) is not {Region:null,Attempts:7})throw new InvalidDataException("QR scene change");
        if(search.Begin(1,2,6,ScannerSensitivity.Maximum,q,null) is not null||search.Begin(1,2,7,ScannerSensitivity.Adaptive,q,qr.Region) is not null)throw new InvalidDataException("QR manual policy");
    }
}
