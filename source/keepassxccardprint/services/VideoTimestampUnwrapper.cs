namespace KeePassXCCardPrint.Services;

// RTP (32-bit) and MPEG-TS PTS (33-bit) share a 90 kHz clock. Unwrap
// relative to the preceding sample, not the first packet: the latter reverses
// time after half a wrap (about 6.6 h RTP / 13.3 h MPEG-TS).
internal sealed class VideoTimestampUnwrapper(int bits)
{
    private readonly long _wrap=bits is 32 or 33?1L<<bits:throw new ArgumentOutOfRangeException(nameof(bits));
    private long? _last;
    private long _elapsed;
    internal long ToTicks(long raw)
    {
        raw&=_wrap-1;
        if(_last is long previous)
        {
            long delta=((raw-previous+_wrap/2)&(_wrap-1))-_wrap/2;
            _elapsed=checked(_elapsed+delta);
        }
        _last=raw;
        // Split quotient/remainder to avoid overflowing a multiplication in
        // long-running sessions. Small backwards PTS from B-frames are valid.
        return checked(_elapsed/90_000*10_000_000+_elapsed%90_000*10_000_000/90_000);
    }
    internal void Reset(){_last=null;_elapsed=0;}
    internal static void Verify()
    {
        foreach(int bits in new[]{32,33})
        {
            var clock=new VideoTimestampUnwrapper(bits);long wrap=1L<<bits;
            if(clock.ToTicks(wrap-90_000)!=0||clock.ToTicks(0)!=10_000_000||clock.ToTicks(wrap-45_000)!=5_000_000||clock.ToTicks(90_000)!=20_000_000)
                throw new InvalidDataException("Video timestamp wrap/reordering");
            clock.Reset();
            const long step=90_000L*3600;
            for(int hour=0;hour<=48;hour++)if(clock.ToTicks((hour*step)&(wrap-1))!=hour*36_000_000_000L)
                throw new InvalidDataException("Video timestamp long session");
            clock.Reset();if(clock.ToTicks(123)!=0)throw new InvalidDataException("Video timestamp reset");
        }
    }
}
