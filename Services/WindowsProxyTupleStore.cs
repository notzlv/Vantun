using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace XrayUI.Services;

// HKCU WinINet LAN settings only. No WinHTTP, HKLM policy, RAS, proxy PAC editing, routes,
// firewall, DNS or TUN. An opt-in test build can target only a newly created volatile fixture key.
internal sealed class WindowsProxyTupleStore : IProxyTupleStore
{
    private readonly string Path;
    internal WindowsProxyTupleStore()
    {
#if VANTUN_PROXY_LEASE_TESTS
        throw new InvalidOperationException("Live Windows proxy settings are disabled in the test assembly.");
#else
        Path = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
#endif
    }

#if VANTUN_PROXY_LEASE_TESTS
    private WindowsProxyTupleStore(Guid fixture)
    {
        if(fixture==Guid.Empty) throw new ArgumentOutOfRangeException(nameof(fixture));
        Path=@"Software\Vantun-Synthetic-Test-"+fixture.ToString("N");
    }
    internal static WindowsProxyTupleStore ForSyntheticFixture(Guid fixture) => new(fixture);
    internal string SyntheticPath => Path;
    internal bool RollbackInsteadOfCommitForTest {get;set;}
    internal int SyntheticRollbacks {get;private set;}
#endif
    private static readonly IntPtr CurrentUser = new(unchecked((int)0x80000001));
    private const int Query=1, Set=2, Missing=2, MoreData=234;

    private static SafeFileHandle Begin()
    {
        var tx=CreateTransaction(IntPtr.Zero,IntPtr.Zero,0,0,0,2500,null);
        if (!tx.IsInvalid) return tx;
        int code=Marshal.GetLastWin32Error();tx.Dispose();throw new Win32Exception(code);
    }
    private static SafeRegistryHandle Open(string path,int access,SafeFileHandle tx)
    {
        int status=RegOpenKeyTransacted(CurrentUser,path,0,access,out var key,tx,IntPtr.Zero);
        if(status==0&&!key.IsInvalid)return key;
        key?.Dispose();throw new Win32Exception(status);
    }
    private static ProxyValue ReadValue(SafeRegistryHandle key,string name)
    {
        int size=0;
        int status=RegQueryValueEx(key,name,IntPtr.Zero,out int kind,null,ref size);
        if(status==Missing)return ProxyValue.Missing;
        if(status!=0 && status!=MoreData) throw new Win32Exception(status);
        if(size<0 || size>ProxyValue.MaxBytes || kind<0 || kind>11)throw new InvalidDataException();
        var bytes=new byte[size];
        try
        {
            int second=size;
            status=RegQueryValueEx(key,name,IntPtr.Zero,out int again,bytes,ref second);
            if(status!=0 || second!=size || again!=kind)throw new InvalidDataException();
            return ProxyValue.Raw(kind,bytes);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private static long Revision(SafeRegistryHandle key)
    {
        int status=RegQueryInfoKey(key,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,
            IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,out long t);
        if(status!=0 || t<=0)throw new InvalidDataException();
        return t;
    }
    private static ProxyObservation Observe(SafeRegistryHandle root,SafeRegistryHandle connections)
    {
        long a=Revision(root), b=Revision(connections);
        var tuple=new ProxyTuple(ReadValue(root,"ProxyEnable"),ReadValue(root,"ProxyServer"),ReadValue(root,"ProxyOverride"),
            ReadValue(root,"AutoConfigURL"),ReadValue(root,"AutoDetect"),ReadValue(connections,"DefaultConnectionSettings"),
            ReadValue(connections,"SavedLegacySettings"));
        if(Revision(root)!=a || Revision(connections)!=b)throw new IOException("Proxy settings changed during observation.");
        return new(tuple,a,b);
    }
    private static void UpdateField(SafeRegistryHandle root,string name,ProxyValue old,ProxyValue value)
    {
        if(old==value)return;
        if(value.Kind<0)
        {
            int deleted=RegDeleteValue(root,name);if(deleted!=0)throw new Win32Exception(deleted);
            return;
        }
        var bytes=Convert.FromBase64String(value.B64);
        try
        {
            int status=RegSetValueEx(root,name,0,value.Kind,bytes,bytes.Length);
            if(status!=0)throw new Win32Exception(status);
        }
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }

    public ProxyObservation Read()
    {
        using var tx=Begin();
        using var root=Open(Path,Query,tx);
        using var connections=Open(Path+@"\Connections",Query,tx);
        return Observe(root,connections);
    }

    public bool CompareReplace(ProxyObservation from,ProxyTuple to)
    {
        if(!from.Tuple.SameGuards(to))throw new InvalidDataException();
        using var tx=Begin();
        using var root=Open(Path,Query|Set,tx);
        using var connections=Open(Path+@"\Connections",Query,tx);
        if(Observe(root,connections)!=from)return false;
        UpdateField(root,"ProxyServer",from.Tuple.Server,to.Server);
        UpdateField(root,"ProxyOverride",from.Tuple.Bypass,to.Bypass);
        UpdateField(root,"ProxyEnable",from.Tuple.Enable,to.Enable);
        if(Observe(root,connections).Tuple!=to)return false;
        // Disposing the transaction handle without successful commit rolls back staged writes.
        // There is intentionally no best-effort sequence of non-transactional registry writes.
#if VANTUN_PROXY_LEASE_TESTS
        if(RollbackInsteadOfCommitForTest)
        {
            if(!RollbackTransaction(tx))throw new Win32Exception(Marshal.GetLastWin32Error());
            SyntheticRollbacks++;
            return false;
        }
#endif
        if(!CommitTransaction(tx))throw new Win32Exception(Marshal.GetLastWin32Error());
        return true;
    }
    [DllImport("ktmw32.dll",EntryPoint="CreateTransaction",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateTransaction(IntPtr attributes,IntPtr uow,uint options,uint isolation,
        uint flags,uint timeout,string? description);
    [DllImport("ktmw32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CommitTransaction(SafeFileHandle tx);
#if VANTUN_PROXY_LEASE_TESTS
    [DllImport("ktmw32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool RollbackTransaction(SafeFileHandle tx);
#endif
    [DllImport("advapi32.dll",EntryPoint="RegOpenKeyTransactedW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int RegOpenKeyTransacted(IntPtr root,string path,int opt,int access,
        out SafeRegistryHandle key,SafeFileHandle tx,IntPtr extended);
    [DllImport("advapi32.dll",EntryPoint="RegQueryInfoKeyW")]
    private static extern int RegQueryInfoKey(SafeRegistryHandle key,IntPtr klass,IntPtr klassSize,IntPtr reserved,
        IntPtr subKeys,IntPtr maxSubKey,IntPtr maxClass,IntPtr values,IntPtr maxValue,IntPtr maxData,IntPtr security,out long updated);
    [DllImport("advapi32.dll",EntryPoint="RegQueryValueExW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int RegQueryValueEx(SafeRegistryHandle key,string name,IntPtr reserved,out int kind,
        [Out] byte[]? data,ref int size);
    [DllImport("advapi32.dll",EntryPoint="RegSetValueExW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int RegSetValueEx(SafeRegistryHandle key,string name,int reserved,int kind,byte[] bytes,int size);
    [DllImport("advapi32.dll",EntryPoint="RegDeleteValueW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int RegDeleteValue(SafeRegistryHandle key,string name);
}
