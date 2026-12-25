using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace XrayUI.Services;

// A layout hint, not a signature or a trust decision. Only an explicit boot-task
// registration may use the compatibility executable; elevation/restarts use ProcessPath.
internal static class InstallationLayout
{
    internal const string MarkerName = "vantun-layout-v2.txt";
    internal const string Magic = "VANTUN-INSTALL-LAYOUT-2";
    internal const string ClientName = "ZLV-Proxy.exe";
    internal const string CanonicalClientName = "Vantun.exe";
    internal const string BrandedMarkerName = "vantun-layout-v3.txt";
    internal const string BrandedMagic = "VANTUN-INSTALL-LAYOUT-3";
    private const int MaxMarkerBytes = 256;
    private const int MaxLauncherBytes = 8 * 1024 * 1024;

    internal static string PresetDirectory(string baseDirectory)
    {
        if (TryLayout(baseDirectory, out var root, out _))
        {
            var candidate = Path.Combine(root, "Import");
            // Never start following a parent-level link merely because the layout changed.
            try
            {
                if ((File.GetAttributes(candidate) & FileAttributes.ReparsePoint) == 0)
                    return candidate;
            }
            catch (FileNotFoundException) { return candidate; }
            catch (DirectoryNotFoundException) { return candidate; }
            catch (Exception e) when (CanFallback(e)) { }
        }
        return Path.Combine(baseDirectory, "Import");
    }

    internal static string StartupExecutable(string currentExe)
    {
        if (string.IsNullOrEmpty(currentExe)) return currentExe;
        try
        {
            if (!Path.IsPathFullyQualified(currentExe) ||
                !(string.Equals(Path.GetFileName(currentExe), ClientName, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(Path.GetFileName(currentExe), CanonicalClientName, StringComparison.OrdinalIgnoreCase)) ||
                !TryLayout(Path.GetDirectoryName(currentExe)!, out var root, out var sha)) return currentExe;
            string shim = Path.Combine(root, ClientName);
            if ((File.GetAttributes(shim) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return currentExe;
            using var source = new FileStream(shim, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (source.Length is <= 0 or > MaxLauncherBytes) return currentExe;
            return string.Equals(Convert.ToHexString(SHA256.HashData(source)), sha, StringComparison.OrdinalIgnoreCase)
                ? shim : currentExe;
        }
        catch (Exception e) when (CanFallback(e)) { return currentExe; }
    }

    private static bool TryLayout(string baseDirectory, out string root, out string sha)
    {
        root = ""; sha = "";
        try
        {
            if (!Path.IsPathFullyQualified(baseDirectory)) return false;
            var payload = new DirectoryInfo(baseDirectory);
            var parent = payload.Parent;
            if (!string.Equals(payload.Name, "app", StringComparison.OrdinalIgnoreCase)
                || parent?.Parent == null || !payload.Exists || !parent.Exists
                || (payload.Attributes & FileAttributes.ReparsePoint) != 0
                || (parent.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            var marker = Path.Combine(payload.FullName, BrandedMarkerName);
            // Never fall back from a present but invalid v3 marker to stale v2 metadata.
            bool branded;
            try { _ = File.GetAttributes(marker); branded = true; }
            catch (FileNotFoundException) { branded = false; }
            catch (DirectoryNotFoundException) { branded = false; }
            if (!branded) marker = Path.Combine(payload.FullName, MarkerName);
            if ((File.GetAttributes(marker) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return false;
            using var stream = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > MaxMarkerBytes) return false;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            var text = Encoding.ASCII.GetString(bytes);
            if (!(branded ? TryBrandedDigest(text, out sha) : TryDigest(text, out sha))) return false;
            root = parent.FullName;
            return true;
        }
        catch (Exception e) when (CanFallback(e)) { return false; }
    }

    internal static bool TryDigest(string text, out string digest)
    {
        digest = "";
        if (text.Length > MaxMarkerBytes) return false;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (!(lines.Length == 2 || (lines.Length == 3 && lines[2] == "")) || lines[0] != Magic ||
            lines[1].Length != 64 || !lines[1].All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        digest = lines[1];
        return true;
    }

    internal static bool TryBrandedDigest(string text, out string digest)
    {
        digest = "";
        if (text.Length > MaxMarkerBytes) return false;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (!(lines.Length == 4 || (lines.Length == 5 && lines[4] == "")) || lines[0] != BrandedMagic ||
            !lines.Skip(1).Take(3).All(s => s.Length == 64 &&
                    s.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))) return false;
        digest = lines[1]; // only the root launcher's digest authorizes using the stable scheduled-task path.
        return true;
    }

    private static bool CanFallback(Exception e)
        => e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException;
}
