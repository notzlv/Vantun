using System;
using System.Runtime.InteropServices;
using XrayUI.Helpers;

namespace XrayUI.Services;

public static class SystemProxyService
{
    private static readonly object Gate = new();
    private static readonly Lazy<ProxyLeaseMachine> Lease = new(() => new(ProxyOwner.Current(),
        new ProxyFileJournal(AppPaths.LocalAppDataDir), new WindowsProxyTupleStore()));

    public static bool SetSucceeded(ProxyChangeResult r) => r is ProxyChangeResult.Applied or ProxyChangeResult.AlreadyConfigured;
    public static bool ClearSucceeded(ProxyChangeResult r) => r is ProxyChangeResult.Restored or ProxyChangeResult.NoLease;

    public static ProxyChangeResult SetProxy(string host,int port)
    {
        if(host!="127.0.0.1" || port is <1 or >65535)return ProxyChangeResult.Refused;
        lock(Gate)
        {
            try
            {
                var r=Lease.Value.Set(port);
                if(r!=ProxyChangeResult.Applied) return r;
                if(!NotifyWindows())return ProxyChangeResult.NotificationFailed;
                return Lease.Value.ConfirmApplied();
            }
            catch(Exception){return ProxyChangeResult.ReviewRequired;}
        }
    }

    public static ProxyChangeResult ClearProxy()
    {
        lock(Gate)
        {
            if(!Lease.IsValueCreated)return ProxyChangeResult.NoLease;
            try
            {
                var r=Lease.Value.Clear();
                return r==ProxyChangeResult.Restored && !NotifyWindows() ? ProxyChangeResult.NotificationFailed : r;
            }
            catch(Exception){return ProxyChangeResult.ReviewRequired;}
        }
    }

    [DllImport("wininet.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOption(IntPtr handle,int option,IntPtr data,int length);

    private static bool NotifyWindows() =>
        InternetSetOption(IntPtr.Zero,39,IntPtr.Zero,0) & InternetSetOption(IntPtr.Zero,37,IntPtr.Zero,0);
}
