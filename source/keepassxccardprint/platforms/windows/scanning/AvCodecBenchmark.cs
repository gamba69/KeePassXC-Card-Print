namespace KeePassXCCardPrint.Services;

internal sealed unsafe partial class AvCodecVideoDecoder
{
    internal void PreferReadback(string? mode)
    {
        if(_hardware is null||_context!=0||_readbackFps>0||Environment.GetEnvironmentVariable("KPC_D3D11_READBACK") is "off" or "ffmpeg")return;
        if(mode is "staging" or "ffmpeg")_readbackMode=mode;
    }
}
