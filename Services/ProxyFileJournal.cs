using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace XrayUI.Services;

internal static class ProxyLeaseCodec
{
    internal const int MaxFile = 2 * 1024 * 1024;
    private const uint Magic = 0x314C5056; // "VPL1"
    internal static byte[] Encode(ProxyLease lease)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream, Encoding.UTF8, true);
        try
        {
            w.Write(Magic); w.Write((byte)lease.Phase); w.Write(lease.Owner.Pid);
            w.Write(lease.Owner.StartUtcTicks); w.Write(lease.Owner.Session); w.Write(lease.Owner.Nonce.ToByteArray());
            w.Write(lease.RootRevision); w.Write(lease.ConnectionRevision);
            foreach (var t in new[]{lease.Before,lease.From,lease.Expected})
                foreach (var v in new[]{t.Enable,t.Server,t.Bypass,t.Pac,t.AutoDetect,t.Lan,t.LegacyLan})
                {
                    var raw = Convert.FromBase64String(v.B64);
                    try
                    {
                        if (v.Kind < -1 || v.Kind > 11 || raw.Length > ProxyValue.MaxBytes || (v.Kind == -1 && raw.Length != 0))
                            throw new InvalidDataException();
                        w.Write(v.Kind); w.Write(raw.Length); w.Write(raw);
                    }
                    finally { CryptographicOperations.ZeroMemory(raw); }
                }
            w.Flush(); return stream.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(stream.GetBuffer().AsSpan(0, (int)stream.Length)); }
    }

    internal static ProxyLease Decode(byte[] plain)
    {
        if (plain.Length > MaxFile) throw new InvalidDataException();
        using var s = new MemoryStream(plain,false);
        using var r = new BinaryReader(s,Encoding.UTF8,true);
        if (r.ReadUInt32() != Magic) throw new InvalidDataException();
        var phase=(LeasePhase)r.ReadByte();
        var owner = new ProxyOwner(r.ReadInt32(),r.ReadInt64(),r.ReadInt32(),new Guid(r.ReadBytes(16)));
        if (!Enum.IsDefined(phase) || owner.Pid <= 0 || owner.StartUtcTicks <= 0 || owner.Session < 0 ||
            owner.Nonce == Guid.Empty) throw new InvalidDataException();
        ProxyValue Value()
        {
            int kind=r.ReadInt32(), n=r.ReadInt32();
            if (kind < -1 || kind > 11 || n < 0 || n > ProxyValue.MaxBytes || n > s.Length-s.Position ||
                (kind == -1 && n != 0)) throw new InvalidDataException();
            if (kind == -1) return ProxyValue.Missing;
            ReadOnlySpan<byte> data=plain.AsSpan((int)s.Position,n); s.Position+=n;
            return ProxyValue.Raw(kind,data);
        }
        ProxyTuple Tuple() => new(Value(),Value(),Value(),Value(),Value(),Value(),Value());
        var rr=r.ReadInt64(); var cr=r.ReadInt64(); if(rr<=0||cr<=0)throw new InvalidDataException();
        var lease=new ProxyLease(owner,phase,Tuple(),Tuple(),Tuple(),rr,cr);
        if (s.Position!=s.Length || !lease.Before.SameGuards(lease.From) || !lease.Before.SameGuards(lease.Expected)) throw new InvalidDataException();
        return lease;
    }
}

internal sealed class ProxyFileJournal(string directory) : IProxyLeaseJournal
{
    private readonly string path = Path.Combine(directory, "wininet-proxy-lease.v1");
    private readonly string lockPath = Path.Combine(directory, "wininet-proxy-lease.lock");
    public IDisposable Lock()
    {
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0) throw new IOException();
        return new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    public ProxyLease? Read()
    {
        FileStream input;
        try { input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read); }
        catch (FileNotFoundException) {return null;}
        using (input)
        {
            if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 || input.Length<=0 || input.Length>ProxyLeaseCodec.MaxFile) throw new InvalidDataException();
            var encrypted=new byte[(int)input.Length]; input.ReadExactly(encrypted);
            var plain=SecureLocalConfig.TransformProxyLease(encrypted,false);
            try {return ProxyLeaseCodec.Decode(plain);}
            finally {CryptographicOperations.ZeroMemory(plain);}
        }
    }
    public void Save(ProxyLease lease)
    {
        var encrypted=SecureLocalConfig.TransformProxyLease(ProxyLeaseCodec.Encode(lease),true);
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            {output.Write(encrypted);output.Flush(true);}
            if (!MoveFileEx(tmp,path,0x1|0x8)) throw new IOException("Could not commit proxy ownership journal.");
        }
        finally {CryptographicOperations.ZeroMemory(encrypted);try{File.Delete(tmp);}catch(IOException){}}
    }
    public void Remove() => File.Delete(path);
    [DllImport("kernel32.dll",EntryPoint="MoveFileExW",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string from,string to,uint flags);
}
