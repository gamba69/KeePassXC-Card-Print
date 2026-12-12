namespace KeePassXCCardPrint.Services;

internal static class ScannerProtocolSelfTests
{
    private static void Check(bool condition,string reason)
    {if(!condition)throw new InvalidDataException("Scanner protocol: "+reason);}
    internal static void Run()
    {
        Check(ScannerProtocolLayout.NormalizeHeight(double.NaN)==120&&ScannerProtocolLayout.NormalizeHeight(-1)==80&&ScannerProtocolLayout.NormalizeHeight(1000)==400,"layout height bounds");
        var log=new ScannerProtocolLog();
        ProtocolEntry Event(long tick,string text,ProtocolLevel level=ProtocolLevel.Info)=>new(DateTime.UnixEpoch.AddMilliseconds(tick),tick,level,text,text,text);
        Check(log.Add(0,Event(0,"a")),"first insertion");
        Check(!log.Add(0,Event(1000,"a"))&&log.Entries(0).Count==1&&log.Entries(0)[0].Count==2,"adjacent burst coalescing");
        Check(log.Add(0,Event(2000,"b"))&&log.Entries(0)[0].Ru=="b","newest first");
        Check(log.Add(0,Event(3000,"a"))&&log.Entries(0).Count==3,"distinct events retain order");
        log.Add(1,Event(3000,"qr"));log.Add(2,Event(3000,"archive"));log.Clear(1);
        Check(log.Entries(0).Count==3&&log.Entries(1).Count==0&&log.Entries(2).Count==1,"workspace isolation and clear");
        for(int i=0;i<ScannerProtocolLog.Capacity+2;i++)log.Add(0,Event(10000+i,"event "+i));
        Check(log.Entries(0).Count==ScannerProtocolLog.Capacity&&log.Entries(0)[0].Ru=="event "+(ScannerProtocolLog.Capacity+1),"bounded newest-first storage");
        var gate=new ScannerProtocolGate();
        Check(gate.Observe(0,true) is null&&gate.Observe(1000,true) is null&&gate.Observe(2000,false) is null&&!gate.IsBad,"transient adverse sample ignored");
        for(int i=3;i<7;i++)Check(gate.Observe(i*1000,true) is null,"hold period");
        Check(gate.Observe(7000,true)==true&&gate.IsBad&&gate.Observe(8000,true) is null,"one warning after hold");
        Check(gate.Observe(9000,null) is null&&gate.IsBad,"unknown does not recover");
        for(int i=10;i<14;i++)Check(gate.Observe(i*1000,false) is null,"recovery hold period");
        Check(gate.Observe(14000,false)==false&&!gate.IsBad&&gate.Observe(15000,false) is null,"one recovery after hold");
        gate.Observe(16000,true);Check(gate.Observe(21000,true) is null&&!gate.IsBad,"sparse samples cannot confirm a change");
        gate.Reset();Check(!gate.IsBad,"reset on source change");
    }
}
