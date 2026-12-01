using System.Buffers;
using System.Diagnostics;
using System.Formats.Cbor;
using System.IO.Compression;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace KeePassXCCardPrint.Testing;

// Experiments only: these are not the frozen KPC-1 schemas or production codecs.
internal static class ExtendedProbes
{
    internal static string Compression(CancellationToken token)
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string RandomText(int bytes) => Convert.ToBase64String(TechnologyTests.Payload(bytes));
        var simple = new Dictionary<string,string> { ["Title"]="Synthetic web account", ["UserName"]="demo@example.invalid", ["Password"]=RandomText(24), ["URL"]="https://example.invalid/login", ["Notes"]="" };
        Dictionary<string,string> Add(params (string Key,string Value)[] values)
        { var copy = new Dictionary<string,string>(simple); foreach(var v in values) copy.Add(v.Key,v.Value); return copy; }
        var cases = new (string Name,Dictionary<string,string> Fields)[] {
            ("Basic",simple), ("TOTP",Add(("otp","otpauth://totp/Fixture?secret="+"GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&digits=8"))),
            ("Passkey",Add(("KPEX_PASSKEY_PRIVATE_KEY_PEM",ec.ExportPkcs8PrivateKeyPem()),("KPEX_PASSKEY_CREDENTIAL_ID",RandomText(32)),("KPEX_PASSKEY_USER_HANDLE",RandomText(32)),("KPEX_PASSKEY_RELYING_PARTY","example.invalid"),("KPEX_PASSKEY_USERNAME","demo@example.invalid"))),
            ("Recovery codes",Add(("RecoveryCodes",string.Join('\n',Enumerable.Range(0,20).Select(i=>Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(i)))[..12]))))),
            ("Long notes",Add(("ExtraNotes",string.Concat(Enumerable.Range(0,40).Select(i=>$"Synthetic note {i}: device and account recovery instructions.\n"))))),
            ("High entropy",Add(("Extra",RandomText(2048)))) };
        var lines = new List<string>{"Synthetic provisional numeric-key CBOR; not final schema. Columns: CBOR / Brotli q6 / envelope plain/encrypted / encrypted DATA sides C=516/596."};
        foreach(var c in cases)
        {
            token.ThrowIfCancellationRequested(); var w=new CborWriter(CborConformanceMode.Canonical);
            w.WriteStartMap(4); w.WriteInt32(0); w.WriteInt32(1); w.WriteInt32(1); w.WriteByteString(new byte[16]); w.WriteInt32(2); w.WriteByteString(new byte[16]); w.WriteInt32(3); w.WriteStartArray(c.Fields.Count);
            foreach(var f in c.Fields.OrderBy(x=>x.Key,StringComparer.Ordinal)) { w.WriteStartArray(3); w.WriteTextString(f.Key); w.WriteTextString(f.Value); w.WriteBoolean(f.Key=="Password"||f.Key=="otp"||f.Key.Contains("PRIVATE_KEY",StringComparison.Ordinal)); w.WriteEndArray(); }
            w.WriteEndArray(); w.WriteEndMap(); var raw=w.Encode(); var b=new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
            foreach(int q in new[]{4,6,9})
            {
                var sw=Stopwatch.StartNew(); TechnologyTests.Require(BrotliEncoder.TryCompress(raw,b,out int n,q,22),"Typical record compression"); sw.Stop();
                using var d=new BrotliDecoder(); var output=new byte[raw.Length+1];
                TechnologyTests.Require(d.Decompress(b.AsSpan(0,n),output,out int used,out int written)==OperationStatus.Done&&used==n&&written==raw.Length&&raw.AsSpan().SequenceEqual(output.AsSpan(0,written)),"Typical record decompress");
                lines.Add($"{c.Name} q{q}: {raw.Length}/{n} B; envelopes {n+64}/{n+118} B; DATA sides {(n+118+515)/516}/{(n+118+595)/596}; {sw.Elapsed.TotalMilliseconds:F2} ms");
                CryptographicOperations.ZeroMemory(output);
            }
            CryptographicOperations.ZeroMemory(raw); CryptographicOperations.ZeroMemory(b);
        }
        return string.Join("\n",lines);
    }
    internal static string KdfMemory(CancellationToken token)
    {
        var lines=new List<string>{"Three repeated calls per profile; fixed public vector password; fresh generator. Working set and GC heap are not proof of zeroization."};
        using var process=Process.GetCurrentProcess();
        foreach(int mib in new[]{64,256,512,1024})
        {
            token.ThrowIfCancellationRequested();
            if(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes<(long)mib*1048576*4){lines.Add($"{mib} MiB: SKIPPED (memory budget)");continue;}
            var times=new List<long>(); byte[]? expected=null;
            try {
                for(int i=0;i<3;i++) {
                    token.ThrowIfCancellationRequested(); process.Refresh(); long before=process.WorkingSet64; var sw=Stopwatch.StartNew();
                    byte[] hash=Derive(mib); sw.Stop(); times.Add(sw.ElapsedMilliseconds);
                    try { if(expected is null)expected=hash.ToArray(); else TechnologyTests.Require(CryptographicOperations.FixedTimeEquals(expected,hash),"Repeated KDF mismatch"); }
                    finally { CryptographicOperations.ZeroMemory(hash); }
                    process.Refresh(); lines.Add($"{mib} MiB run {i+1}: {sw.ElapsedMilliseconds} ms; WS {before/1048576}->{process.WorkingSet64/1048576} MiB; managed {GC.GetTotalMemory(false)/1048576} MiB");
                }
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); process.Refresh(); times.Sort();
                lines.Add($"{mib} MiB median {times[1]} ms; after forced GC WS {process.WorkingSet64/1048576} MiB; managed {GC.GetTotalMemory(false)/1048576} MiB; lifetime peak {process.PeakWorkingSet64/1048576} MiB");
            } finally { if(expected is not null)CryptographicOperations.ZeroMemory(expected); }
        }
        return string.Join("\n",lines);
    }
    private static byte[] Derive(int mib)
    {
        var p=new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithVersion(Argon2Parameters.Version13).WithSalt("somesalt"u8.ToArray()).WithMemoryAsKB(mib*1024).WithIterations(3).WithParallelism(4).Build();
        var g=new Argon2BytesGenerator(); g.Init(p); var output=new byte[32]; g.GenerateBytes("password"u8.ToArray(),output); return output;
    }
    internal static string Fragments(CancellationToken token)
    {
        int cases=0;
        foreach(int c in new[]{516,596}) foreach(int l in new[]{1,c-1,c,c+1,2*c-1,2*c,2*c+1,1100,65535*c})
        {
            token.ThrowIfCancellationRequested(); int n=1+(l-1)/c,q=l/n,r=l%n,offset=0;
            for(int i=0;i<n;i++){int len=q+(i<r?1:0); TechnologyTests.Require(len>0&&len<=c&&offset==checked(i*q+Math.Min(i,r)),"Fragment range"); offset=checked(offset+len);}
            TechnologyTests.Require(offset==l&&(long)(n-1)*c<l&&n<=65535,"Minimal fragment count"); cases++;
        }
        // Test AAD binding separately from the old empty-AAD known vector.
        var key=new byte[32]; var nonce=new byte[12]; var header=TechnologyTests.Payload(70); var raw=TechnologyTests.Payload(512); var cipher=new byte[raw.Length]; var tag=new byte[16]; var output=new byte[raw.Length];
        using var aes=new AesGcm(key,16); aes.Encrypt(nonce,raw,cipher,tag,header); aes.Decrypt(nonce,cipher,tag,output,header);
        TechnologyTests.Require(raw.AsSpan().SequenceEqual(output),"AAD round trip");
        for(int i=0;i<3;i++) { var h=header.ToArray(); var b=cipher.ToArray(); var t=tag.ToArray(); if(i==0)h[8]^=1;else if(i==1)b[0]^=1;else t[0]^=1; bool rejected=false; try{aes.Decrypt(nonce,b,t,output,h);}catch(CryptographicException){rejected=true;}TechnologyTests.Require(rejected,"Tamper accepted"); }
        return $"{cases} boundary fragment plans; authenticated header, ciphertext and tag tampering rejected. Prototype only; protocol limits and parser remain Stage 1.";
    }
}
