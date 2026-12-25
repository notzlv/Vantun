using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using XrayUI.Models;

namespace XrayUI.Services;

internal static class VantunReleaseSelector
{
    internal const string RepositoryUrl = "https://github.com/notzlv/Vantun";
    internal const string FeedUrl = "https://api.github.com/repos/notzlv/Vantun/releases?per_page=20";
    internal const string ReleasesUrl = RepositoryUrl + "/releases";

    private static bool TryParseTag(string? tag, out Version version, out int stage, out int iteration)
    {
        version = new Version(0, 0, 0);
        stage = 0;
        iteration = 0;
        if (tag is null || tag.Length > 60 || !tag.StartsWith('v')) return false;
        var parts = tag[1..].Split('-', 2);
        var numbers = parts[0].Split('.');
        if (numbers.Length != 3 || numbers.Any(n => n.Length == 0 || !n.All(char.IsAsciiDigit) || (n.Length > 1 && n[0] == '0'))) return false;
        if (!Version.TryParse(parts[0], out var parsed) || parsed.Build < 0) return false;
        version = parsed;
        if (parts.Length == 1) { stage = 3; return true; }
        var suffix = parts[1].Split('.');
        stage = suffix[0] switch { "alpha" => 0, "beta" => 1, "rc" => 2, _ => -1 };
        if (stage < 0 || suffix.Length > 2) return false;
        if (suffix.Length == 2 && (!int.TryParse(suffix[1], NumberStyles.None, CultureInfo.InvariantCulture, out iteration) || iteration < 1)) return false;
        return true;
    }

    internal static UpdateInfo? FindNewer(IEnumerable<GhRelease> items, Version installed, string installedTag)
    {
        // This fork is currently alpha. A stable version of the same number is newer.
        int currentStage = 3, currentIteration = 0; // Unknown installed labels fail closed to stable notifications.
        var synthetic = "v" + installedTag;
        if (TryParseTag(synthetic, out var actual, out var phase, out var round) && actual.Major == installed.Major && actual.Minor == installed.Minor && actual.Build == installed.Build)
        { currentStage = phase; currentIteration = round; }
        Version normalized = new(installed.Major, installed.Minor, Math.Max(0, installed.Build));
        UpdateInfo? best = null;
        (Version Version, int Stage, int Iteration) rank = (normalized, currentStage, currentIteration);
        foreach (var item in items)
        {
            if (item.Draft || !TryParseTag(item.TagName, out var ver, out var stage, out var iter)) continue;
            if (item.Prerelease != (stage != 3)) continue;

            // Installed stable is a stable channel, not just a rank within one version.
            // Joining previews is an explicit manual install; an ordinary notification
            // must never promote an alpha from a later development line to this user.
            if (currentStage == 3 && item.Prerelease) continue;
            var candidate = (ver, stage, iter);
            if (candidate.CompareTo(rank) <= 0) continue;
            rank = candidate;
            best = new UpdateInfo(ver, item.TagName!, ReleasesUrl + "/tag/" + Uri.EscapeDataString(item.TagName!));
        }
        return best;
    }
}
