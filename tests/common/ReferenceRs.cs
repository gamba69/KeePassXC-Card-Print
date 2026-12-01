namespace KeePassXCCardPrint.Testing;

// Small test-only oracle for the proposed systematic Vandermonde profile.
// Not a selected production RS implementation.
internal static class ReferenceRs
{
    private static byte Mul(byte a, byte b)
    {
        int x = a, y = b, p = 0;
        while (y != 0) { if ((y & 1) != 0) p ^= x; y >>= 1; x <<= 1; if ((x & 256) != 0) x ^= 0x11d; }
        return (byte)p;
    }
    private static byte Pow(byte a, int e) { byte p = 1; while (e-- > 0) p = Mul(p, a); return p; }
    private static byte[] Row(int k, int i) => Enumerable.Range(0, k).Select(j => Pow(2, i * j % 255)).ToArray();
    private static byte[][] Invert(byte[][] matrix)
    {
        int k = matrix.Length;
        var a = matrix.Select((r,i) => r.Concat(Enumerable.Range(0,k).Select(j => (byte)(i == j ? 1 : 0))).ToArray()).ToArray();
        for (int col = 0; col < k; col++)
        {
            int pivot = col; while (pivot < k && a[pivot][col] == 0) pivot++;
            TechnologyTests.Require(pivot < k, "Singular RS matrix"); (a[pivot],a[col]) = (a[col],a[pivot]);
            byte factor = Pow(a[col][col],254);
            for (int j = 0; j < 2*k; j++) a[col][j] = Mul(a[col][j],factor);
            for (int i = 0; i < k; i++) if (i != col)
            {
                factor = a[i][col]; for (int j = 0; j < 2*k; j++) a[i][j] ^= Mul(factor,a[col][j]);
            }
        }
        return a.Select(r => r[k..]).ToArray();
    }
    private static byte[] Multiply(byte[] row, byte[][] data)
    {
        var result = new byte[data[0].Length];
        for (int i=0;i<row.Length;i++) for (int j=0;j<result.Length;j++) result[j] ^= Mul(row[i],data[i][j]);
        return result;
    }
    private static byte[][] Generator(int k,int r)
    {
        var inverse=Invert(Enumerable.Range(0,k).Select(i=>Row(k,i)).ToArray());
        return Enumerable.Range(0,k+r).Select(i=>Multiply(Row(k,i),inverse)).ToArray();
    }
    internal static string Test(CancellationToken token)
    {
        int cases=0;
        for (int k=1;k<=5;k++)
        {
            var g=Generator(k,3); var old=Generator(k,1);
            TechnologyTests.Require(old.Select((r,i)=>r.AsSpan().SequenceEqual(g[i])).All(x=>x),"RS extension changed previous rows");
            for(int i=0;i<k;i++) TechnologyTests.Require(g[i].Select((v,j)=>v==(i==j?1:0)).All(x=>x),"Not systematic");
            // Both physical sides lose the same indices; different line widths and known zero row.
            var lines=new[]{Enumerable.Range(0,k).Select(i=>TechnologyTests.Payload(32+i).Concat(new byte[40-32-i]).ToArray()).ToArray(),Enumerable.Range(0,k).Select(i=>i==0?new byte[17]:TechnologyTests.Payload(17)).ToArray()};
            foreach(var data in lines)
            {
                var encoded=g.Select(row=>Multiply(row,data)).ToArray();
                for(int mask=0;mask<(1<<(k+3));mask++)
                {
                    token.ThrowIfCancellationRequested();
                    var available=Enumerable.Range(0,k+3).Where(i=>(mask&(1<<i))==0).Take(k).ToArray(); if(available.Length<k)continue;
                    var inverse=Invert(available.Select(i=>g[i]).ToArray()); var selected=available.Select(i=>encoded[i]).ToArray();
                    for(int i=0;i<k;i++) TechnologyTests.Require(Multiply(inverse[i],selected).AsSpan().SequenceEqual(data[i]),"RS reconstruction"); cases++;
                }
            }
        }
        var edge=Generator(2,253); TechnologyTests.Require(edge.Length==255,"GF boundary");
        var tail=Invert([edge[253],edge[254]]); TechnologyTests.Require(tail.Length==2,"GF tail rows independent");
        return $"{cases} line/loss combinations, stable extension, 255-row boundary. Reference math only; production library and descriptor guarantee pending.";
    }
    // Independent multiplication via logarithm/antilogarithm tables; compare all field pairs
    // and parity rows to the bitwise reference. Still a candidate, not a library approval.
    internal static string Extended(CancellationToken token)
    {
        var exp=new byte[510]; var log=new int[256]; int v=1;
        for(int i=0;i<255;i++){exp[i]=(byte)v;log[v]=i;v<<=1;if((v&256)!=0)v^=0x11d;}
        for(int i=255;i<510;i++)exp[i]=exp[i-255];
        byte M(byte a,byte b)=>a==0||b==0?(byte)0:exp[log[a]+log[b]];
        for(int a=0;a<256;a++)for(int b=0;b<256;b++)TechnologyTests.Require(M((byte)a,(byte)b)==Mul((byte)a,(byte)b),"GF multiplication mismatch");
        var sw=System.Diagnostics.Stopwatch.StartNew(); int rows=0;
        foreach(int k in new[]{2,5,16,32})
        {
            token.ThrowIfCancellationRequested(); var matrix=Generator(k,8); var data=Enumerable.Range(0,k).Select(i=>{var x=TechnologyTests.Payload(560);x[9]=(byte)i;return x;}).ToArray();
            foreach(var row in matrix.Skip(k))
            { var expected=Multiply(row,data); var actual=new byte[560];for(int i=0;i<k;i++)for(int j=0;j<actual.Length;j++)actual[j]^=M(row[i],data[i][j]);TechnologyTests.Require(actual.AsSpan().SequenceEqual(expected),"Candidate parity mismatch");rows++; }
        }
        sw.Stop(); int layouts=0;
        // 3 DATA cards, R parity cards (A/B together), 2 original descriptor cards,
        // R-1 descriptor parity cards, all independent. Every loss subset up to R.
        for(int r=1;r<=4;r++)
        {
            int k=3, total=k+r+2+r-1; var dataG=Generator(k,r); var descG=Generator(2,r-1);
            for(int mask=0;mask<(1<<total);mask++)
            {
                token.ThrowIfCancellationRequested(); if(System.Numerics.BitOperations.PopCount((uint)mask)>r)continue;
                var data=Enumerable.Range(0,k+r).Where(i=>(mask&(1<<i))==0).Take(k).ToArray();
                TechnologyTests.Require(data.Length==k,"Insufficient DATA rows"); _=Invert(data.Select(i=>dataG[i]).ToArray());
                if((mask&7)!=0){var desc=Enumerable.Range(0,2+r-1).Where(i=>(mask&(1<<(k+r+i)))==0).Take(2).ToArray();TechnologyTests.Require(desc.Length==2,"Missing descriptor rows");_=Invert(desc.Select(i=>descG[i]).ToArray());}
                layouts++;
            }
        }
        return $"65536 GF products, {rows} candidate parity rows compared ({sw.ElapsedMilliseconds} ms), {layouts} physical loss subsets with independent descriptor placement. Not a production-library selection or proof for arbitrary/split layouts.";
    }
}
