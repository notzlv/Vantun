using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using XrayUI.Services;
using Xunit;

namespace XrayUI.Tests;

// Opt-in only; NEVER point the adapter at real Internet Settings. Nothing here invokes
// InternetSetOption, networking, services, TUN, firewall, PAC evaluation or DNS resolution.
public sealed class ProxyNativeTxnFixtureTests(ITestOutputHelper output)
{
    public static bool Enabled => OperatingSystem.IsWindows() &&
        Environment.GetEnvironmentVariable("VANTUN_RUN_SYNTHETIC_TXR") == "1";

    [DllImport("advapi32.dll",EntryPoint="RegCreateKeyExW",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern int CreateKey(IntPtr parent,string subkey,uint reserved,string? klass,uint options,
        int access,IntPtr security,out SafeRegistryHandle result,out int disposition);

    [Fact(Skip="Explicitly enable the disposable Windows TxR fixture.",SkipUnless=nameof(Enabled))]
    public void NativeCommitCompareRollbackAndRestoreOnlyDisposableKey()
    {
        if(!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const string prefix=@"Software\Vantun-Synthetic-Test-";
        var id=Guid.NewGuid();
        var suffix=id.ToString("N");
        var path=prefix+suffix;
        Assert.True(Guid.TryParseExact(path[prefix.Length..],"N",out var validated) && validated==id);
        Assert.Equal(prefix+validated.ToString("N"),path);
        Assert.Throws<InvalidOperationException>(()=>new WindowsProxyTupleStore()); // production HKEY path disabled in test assembly
        Assert.Throws<ArgumentOutOfRangeException>(()=>WindowsProxyTupleStore.ForSyntheticFixture(Guid.Empty));
        var store=WindowsProxyTupleStore.ForSyntheticFixture(id);
        Assert.Equal(path,store.SyntheticPath);

        // REG_OPTION_VOLATILE and disposition==REG_CREATED_NEW_KEY. An existing key is
        // never used, enumerated, written to or removed even in the case of a GUID collision.
        int status=CreateKey(new IntPtr(unchecked((int)0x80000001)),path,0,null,1,0x2001f,IntPtr.Zero,
            out var handle,out var disposition);
        if(status!=0){handle?.Dispose();throw new Win32Exception(status);}
        using(handle)
        {
            if(disposition!=1)throw new InvalidOperationException("Fixture key was not newly created.");
            using var root=RegistryKey.FromHandle(handle);
            root.SetValue("VantunSyntheticOwner",suffix,RegistryValueKind.String);
            try
            {
                using(var connection=root.CreateSubKey("Connections", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile))
                {
                    Assert.NotNull(connection);
                    connection.SetValue("DefaultConnectionSettings",new byte[]{1,5,7},RegistryValueKind.Binary);
                }
                root.SetValue("ProxyServer","%SYNTHETIC_ONLY%:1222",RegistryValueKind.ExpandString);
                root.SetValue("ProxyOverride","",RegistryValueKind.String);
                root.SetValue("AutoConfigURL","https://nonexistent.example.invalid/fixture.pac",RegistryValueKind.String);
                root.SetValue("AutoDetect",1,RegistryValueKind.DWord);
                var original=store.Read();
                Assert.Equal(ProxyValue.Missing,original.Tuple.Enable);
                Assert.Equal(ProxyValue.Raw((int)RegistryValueKind.ExpandString,Encoding.Unicode.GetBytes("%SYNTHETIC_ONLY%:1222\0")),original.Tuple.Server);
                Assert.Equal(ProxyValue.Text(""),original.Tuple.Bypass);
                Assert.Equal(ProxyValue.Missing,original.Tuple.LegacyLan);
                output.WriteLine("Fixture only: created new volatile key; exact kind, absent/empty and guard values verified.");

                var target=original.Tuple.Desired(18991);
                Assert.True(store.CompareReplace(original,target));
                var active=store.Read();
                Assert.Equal(target,active.Tuple);
                Assert.True(active.RootRevision>original.RootRevision,"Root revision must advance on commit for this adapter to be useful.");
                Assert.Equal(original.ConnectionRevision,active.ConnectionRevision);
                Assert.Equal(1,root.GetValue("ProxyEnable")); // independent normal read, still ONLY the synthetic key
                Assert.Equal("127.0.0.1:18991",root.GetValue("ProxyServer"));
                output.WriteLine($"Native COMMIT visible, root revision {original.RootRevision} -> {active.RootRevision}; Connections revision unchanged.");

                Assert.False(store.CompareReplace(original,original.Tuple.Desired(18992)));
                Assert.Equal(active,store.Read());
                store.RollbackInsteadOfCommitForTest=true;
                try
                {
                    Assert.False(store.CompareReplace(active,original.Tuple.Desired(18992)));
                    Assert.Equal(1,store.SyntheticRollbacks);
                }
                finally {store.RollbackInsteadOfCommitForTest=false;}
                var afterRollback=store.Read();
                Assert.Equal(target,afterRollback.Tuple);
                Assert.Equal("127.0.0.1:18991",root.GetValue("ProxyServer"));
                output.WriteLine($"Native explicit ROLLBACK after staged tuple verified, root revision {afterRollback.RootRevision}; stale compare refused.");

                // Foreign guard change on the owned fixture must invalidate a previously observed tuple.
                root.SetValue("AutoDetect",0,RegistryValueKind.DWord);
                Assert.False(store.CompareReplace(afterRollback,original.Tuple));
                Assert.Equal(0,root.GetValue("AutoDetect"));
                root.SetValue("AutoDetect",1,RegistryValueKind.DWord); // fixture-only setup for independent restore test
                var latest=store.Read();
                Assert.True(store.CompareReplace(latest,original.Tuple));
                var restored=store.Read();
                Assert.Equal(original.Tuple,restored.Tuple);
                Assert.DoesNotContain("ProxyEnable",root.GetValueNames());
                Assert.Equal(RegistryValueKind.ExpandString,root.GetValueKind("ProxyServer"));
                Assert.Equal("%SYNTHETIC_ONLY%:1222",root.GetValue("ProxyServer",null,RegistryValueOptions.DoNotExpandEnvironmentNames));
                Assert.Equal("",root.GetValue("ProxyOverride"));
                output.WriteLine($"Native restore: exact original tuple, including absent ProxyEnable, REG_EXPAND_SZ and empty bypass; revision {restored.RootRevision}.");
            }
            finally
            {
                if(path!=@"Software\Vantun-Synthetic-Test-"+id.ToString("N") ||
                    !Equals(root.GetValue("VantunSyntheticOwner"),suffix))
                    throw new InvalidOperationException("Fixture ownership unconfirmed; chose not to clean up.");
                if(root.GetSubKeyNames().Any(s=>!string.Equals(s,"Connections",StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Unexpected fixture subkey; chose not to clean up.");
                // Nonrecursive deletion only. If any unexpected descendant exists, this fails rather than removing it.
                root.DeleteSubKey("Connections",throwOnMissingSubKey:false);
                Registry.CurrentUser.DeleteSubKey(path,throwOnMissingSubKey:true);
            }
        }
        using var check=Registry.CurrentUser.OpenSubKey(path,writable:false);
        Assert.Null(check);
        output.WriteLine("Cleanup verified: exact disposable key absent; no production WinINet calls.");
    }
}
