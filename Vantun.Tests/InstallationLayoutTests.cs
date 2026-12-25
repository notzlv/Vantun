using System.Security.Cryptography;
using System.Text;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class InstallationLayoutTests
{
    private sealed class Fixture : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "Vantun layout " + Guid.NewGuid().ToString("N"));
        public string App => Path.Combine(Root, "app");
        public string Marker => Path.Combine(App, InstallationLayout.MarkerName);
        public string V3 => Path.Combine(App, InstallationLayout.BrandedMarkerName);
        public string BrandedCore => Path.Combine(App, InstallationLayout.CanonicalClientName);
        public string Core => Path.Combine(App, InstallationLayout.ClientName);
        public string Shim => Path.Combine(Root, InstallationLayout.ClientName);
        public Fixture() { Directory.CreateDirectory(App); }
        public void Dispose()
        {
            // Delete only our four known synthetic paths; no recursive removals.
            foreach (var p in new[] { V3, BrandedCore, Marker, Core, Shim }) File.Delete(p);
            Directory.Delete(App);
            Directory.Delete(Root);
        }
        public void WriteMarker(byte[] shim, string newline = "\n")
        {
            string sha = Convert.ToHexString(SHA256.HashData(shim)).ToLowerInvariant();
            File.WriteAllText(Marker, InstallationLayout.Magic + newline + sha + newline, new UTF8Encoding(false));
        }
    }

    [Fact] public void BrandedTargetRetainsLegacyStartupAndImportPaths()
    {
        using var f = new Fixture();
        byte[] shim = [3,1,4]; File.WriteAllBytes(f.Shim, shim);
        var digest = Convert.ToHexString(SHA256.HashData(shim)).ToLowerInvariant();
        File.WriteAllText(f.V3, InstallationLayout.BrandedMagic + "\r\n" + digest + "\r\n" + new string('a',64) + "\r\n" + new string('b',64) + "\r\n");
        Assert.Equal(f.Shim, InstallationLayout.StartupExecutable(f.BrandedCore));
        Assert.Equal(Path.Combine(f.Root, "Import"), InstallationLayout.PresetDirectory(f.App));
        File.WriteAllBytes(f.Shim, [1]); Assert.Equal(f.BrandedCore, InstallationLayout.StartupExecutable(f.BrandedCore));
    }

    [Fact] public void MalformedV3ReceiptNeverFallsBackToValidOldMarker()
    {
        using var f = new Fixture();
        File.WriteAllBytes(f.Shim, [9]); f.WriteMarker([9]);
        File.WriteAllText(f.V3, InstallationLayout.BrandedMagic + "\nmalformed");
        Assert.Equal(f.BrandedCore, InstallationLayout.StartupExecutable(f.BrandedCore));
        Assert.Equal(Path.Combine(f.App, "Import"), InstallationLayout.PresetDirectory(f.App));
    }

    [Theory][InlineData("\n")][InlineData("\r\n")]
    public void InstalledUsesStableEntryAndLegacyImportWithoutMovingAnything(string newline)
    {
        using var f = new Fixture();
        byte[] shim = [2,4,6,8];
        File.WriteAllBytes(f.Shim, shim); f.WriteMarker(shim, newline);
        Assert.Equal(Path.Combine(f.Root, "Import"), InstallationLayout.PresetDirectory(f.App));
        Assert.False(Directory.Exists(Path.Combine(f.Root, "Import")));
        Assert.Equal(f.Shim, InstallationLayout.StartupExecutable(f.Core));
        Assert.Equal(f.Core + ".other", InstallationLayout.StartupExecutable(f.Core + ".other"));
    }

    [Fact] public void PortableNamedAppDoesNotUseArbitraryParent()
    {
        using var f = new Fixture();
        File.WriteAllBytes(f.Shim, [1]);
        Assert.Equal(Path.Combine(f.App, "Import"), InstallationLayout.PresetDirectory(f.App));
        Assert.Equal(f.Core, InstallationLayout.StartupExecutable(f.Core));
    }

    [Fact] public void MissingOrChangedCompatibilityBinFallsBackToTheRealRunningExecutable()
    {
        using var f = new Fixture(); f.WriteMarker([1]);
        Assert.Equal(f.Core, InstallationLayout.StartupExecutable(f.Core));
        File.WriteAllBytes(f.Shim, [2]);
        Assert.Equal(f.Core, InstallationLayout.StartupExecutable(f.Core));
        Assert.Equal(Path.Combine(f.Root, "Import"), InstallationLayout.PresetDirectory(f.App));
    }

    [Theory]
    [InlineData("bad", 64, "a", "")]
    [InlineData("VANTUN-INSTALL-LAYOUT-2", 63, "a", "")]
    [InlineData("VANTUN-INSTALL-LAYOUT-2", 65, "0", "")]
    [InlineData("VANTUN-INSTALL-LAYOUT-2", 64, "G", "")]
    [InlineData("VANTUN-INSTALL-LAYOUT-2", 64, "A", "")]
    [InlineData("VANTUN-INSTALL-LAYOUT-2", 64, "0", "\nother")]
    public void InvalidMarkerNeverDeclaresAnInstalledLayout(string magic, int n, string c, string remainder)
    {
        string marker = magic + "\n" + new string(c[0], n) + remainder;
        Assert.False(InstallationLayout.TryDigest(marker, out _));
        using var f = new Fixture(); File.WriteAllText(f.Marker, marker);
        Assert.Equal(Path.Combine(f.App, "Import"), InstallationLayout.PresetDirectory(f.App));
        Assert.Equal(f.Core, InstallationLayout.StartupExecutable(f.Core));
    }
}
