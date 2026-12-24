namespace XrayUI.Models;

internal static class ProbeMethods
{
    internal static readonly string[] All = ["real", "head", "connect", "icmp"];
    internal static string Normalize(string? mode) => mode is "head" or "connect" or "icmp" ? mode : "real";
    internal static bool TcpApplicable(string? protocol) =>
        !string.Equals(protocol, "hysteria2", System.StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(protocol, "wireguard", System.StringComparison.OrdinalIgnoreCase);
    internal static bool ViaProxy(string mode) => mode is "head" or "real";
    internal static string CachePrefix(string mode) => mode switch
    {
        "real" => "cold-get", "head" => "cold-head", "connect" => "tcp-port", "icmp" => "icmp-host",
        _ => throw new System.ArgumentOutOfRangeException(nameof(mode))
    };
}

public sealed class ClientPreferences
{
    public bool AutoRecover { get; set; }
    public bool AdvancedSettings { get; set; } // Only affects which controls are shown.
    public bool ReduceMotion { get; set; } // Windows' accessibility preference still takes precedence.
    public bool SmartAutoEnabled { get; set; } // Off until the user explicitly enables it.
    public int QualityProfileIndex { get; set; }
    public string[] QualityExcludedIds { get; set; } = [];
    public bool? PreferTun { get; set; }
    public string Sort { get; set; } = "Default";
    public bool SortDescending { get; set; }
    public string? Group { get; set; }
    public string[]? VisibleSiteIds { get; set; } // null retains the original nine; [] means none.
    public string[] CustomSiteUrls { get; set; } = [];
    public string Probe { get; set; } = "real";

    public static ClientPreferences Fresh() => new() { PreferTun = true };

    public void Normalize(bool legacyTun)
    {
        PreferTun ??= legacyTun;
        if (Sort is not ("Active" or "Latency" or "Protocol")) Sort = "Default";
        Probe = ProbeMethods.Normalize(Probe);
        QualityProfileIndex = System.Math.Clamp(QualityProfileIndex,0,4);
        QualityExcludedIds ??= [];
    }
}
