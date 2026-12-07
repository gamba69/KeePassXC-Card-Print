namespace KeePassXCCardPrint.Services;

// Pure CPU configuration inventory. LiveVideoSetup owns measurement and persistence.
internal static class AvCodecThreadTuning
{
    internal readonly record struct Plan(int Workers,int Mode,int ColorWorkers)
    {
        internal bool Valid=>Workers is >=1 and <=8&&Mode is >=1 and <=3&&ColorWorkers is >=1 and <=3;
        public override string ToString()=>$"{(Mode==1?"Frame":Mode==2?"Slice":"Frame + Slice")} · {Workers} / {ColorWorkers}";
    }
    internal static Plan Baseline(int logical)=>new(Math.Clamp(logical,1,2),2,1);
    internal static Plan[] BootstrapPlans(int logical)
    {
        var b=Baseline(logical);int max=Math.Clamp(logical,1,8);
        return new[]{b,b with {Workers=Math.Min(4,max)},b with {Workers=max},
            new Plan(max,3,Math.Clamp(logical/4,1,3))}.Distinct().ToArray();
    }
    internal static Plan[] CalibrationPlans(int logical)
    {
        var b=new Plan(Math.Clamp(logical-2,1,8),3,Math.Clamp(logical/4,1,3));int fewer=Math.Max(1,b.Workers*2/3);
        return BootstrapPlans(logical).Concat(new[]{b,b with {Mode=2},b with {Workers=fewer},b with {Workers=fewer,Mode=1},b with {Workers=fewer,Mode=2},
            b with {Workers=fewer,Mode=2,ColorWorkers=Math.Max(1,b.ColorWorkers-1)}}).Distinct().ToArray();
    }
    internal static void Verify()
    {
        foreach(int logical in new[]{1,2,4,8,16,64})
        {
            var plans=CalibrationPlans(logical);
            if(plans.Length==0||plans[0]!=Baseline(logical)||plans.Any(p=>!p.Valid)||plans.Distinct().Count()!=plans.Length||
                Baseline(logical)!=new Plan(Math.Min(logical,2),2,1)||BootstrapPlans(logical).Any(p=>!plans.Contains(p)))
                throw new InvalidDataException("CPU plan inventory");
        }
    }
}
