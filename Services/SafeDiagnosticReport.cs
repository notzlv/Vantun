using System;
using System.Globalization;
using System.Text;

namespace XrayUI.Services;

internal enum DiagnosticMode { Unknown, Tun, SystemProxy, LocalProxy }
internal enum DiagnosticRouting { Unknown, Global, Smart, Custom }
internal enum DiagnosticProbe { Unknown, ProxyGet, ProxyHead, NodeTcp, NodeIcmp }

/// <summary>One actual result, not a combination of the currently chosen method
/// and a result recorded in a different mode. Negative values are legacy result sentinels.</summary>
internal readonly record struct DiagnosticProbeSample(DiagnosticProbe Method, int ResultMs, DateTimeOffset? MeasuredAt);

/// <summary>Allowlist only. No raw text, objects from profiles, log fragments,
/// adapter/address lists, session IDs, URLs, paths or computer/user names.</summary>
internal sealed class SafeDiagnosticSnapshot
{
    // Use trusted assembly/file/OS numeric metadata only; leave an unavailable version null.
    internal Version? ClientVersion { get; init; }
    internal Version? CoreVersion { get; init; }
    internal Version? WindowsVersion { get; init; }
    internal DiagnosticMode Mode { get; init; }
    internal DiagnosticRouting Routing { get; init; }
    internal bool? CoreRunning { get; init; }
    internal Health? LastHealth { get; init; }
    internal CoreStartupProblem? LastCoreProblem { get; init; }
    internal int? ServerCount { get; init; }
    internal int? SubscriptionCount { get; init; }
    internal DiagnosticProbeSample? LastProbe { get; init; }
}

internal static class SafeDiagnosticReport
{
    // These are exact internal settings codes, never localized display strings.
    internal static DiagnosticMode ConfiguredMode(bool tun, bool systemProxy) =>
        tun ? DiagnosticMode.Tun : systemProxy ? DiagnosticMode.SystemProxy : DiagnosticMode.LocalProxy;

    internal static DiagnosticRouting ConfiguredRouting(string? code, bool customConfig) =>
        customConfig ? DiagnosticRouting.Custom : code switch
        {
            "smart" => DiagnosticRouting.Smart, "global" => DiagnosticRouting.Global, _ => DiagnosticRouting.Unknown
        };

    internal static DiagnosticProbe ProbeCode(string? code) => code switch
    {
        "real" => DiagnosticProbe.ProxyGet, "head" => DiagnosticProbe.ProxyHead,
        "connect" => DiagnosticProbe.NodeTcp, "icmp" => DiagnosticProbe.NodeIcmp, _ => DiagnosticProbe.Unknown
    };

    // Intentionally no TextWriter/clipboard/system APIs. The caller chooses whether to share.
    internal static string Build(SafeDiagnosticSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var b = new StringBuilder(512);
        void Add(string key, string value) => b.Append(key).Append('=').Append(value).Append('\n');

        Add("vantun-diagnostics", "1");
        Add("client.version", ProductVersion(snapshot.ClientVersion));
        Add("core.version", ProductVersion(snapshot.CoreVersion));
        var w = snapshot.WindowsVersion;
        Add("windows.version", w is not null && Valid(w.Major) && Valid(w.Minor) && Valid(w.Build)
            ? FormattableString.Invariant($"{w.Major}.{w.Minor} (build {w.Build})") : "unknown");
        Add("mode.configured", snapshot.Mode switch
        {
            DiagnosticMode.Tun => "tun", DiagnosticMode.SystemProxy => "system-proxy",
            DiagnosticMode.LocalProxy => "local-proxy", _ => "unknown"
        });
        Add("routing.configured", snapshot.Routing switch
        {
            DiagnosticRouting.Global => "global", DiagnosticRouting.Smart => "smart",
            DiagnosticRouting.Custom => "custom", _ => "unknown"
        });
        Add("core.running", snapshot.CoreRunning switch { true => "yes", false => "no", null => "unknown" });
        Add("health.last", snapshot.LastHealth switch
        {
            Health.Healthy => "healthy", Health.Offline => "offline", Health.CoreExited => "core-exited",
            Health.TunMissing => "tun-missing", Health.NoResponse => "no-response",
            null => "not-recorded", _ => "unknown"
        });
        Add("core.last-error", snapshot.LastCoreProblem switch
        {
            CoreStartupProblem.PortInUse => "port-in-use", CoreStartupProblem.MissingGeoCategory => "missing-rule-data",
            CoreStartupProblem.UnknownCipher => "unsupported-cipher", CoreStartupProblem.PlaintextProxy => "plaintext-proxy",
            null => "not-recorded", _ => "unknown"
        });
        Add("servers.count", Count(snapshot.ServerCount));
        Add("subscriptions.count", Count(snapshot.SubscriptionCount));

        var p = snapshot.LastProbe;
        var method = p?.Method switch
        {
            DiagnosticProbe.ProxyGet => "proxy-get", DiagnosticProbe.ProxyHead => "proxy-head",
            DiagnosticProbe.NodeTcp => "node-tcp", DiagnosticProbe.NodeIcmp => "node-icmp",
            null => "not-recorded", _ => "unknown"
        };
        bool knownMethod = method != "unknown" && p.HasValue;
        Add("probe.method", method);
        Add("probe.result", !p.HasValue ? "not-recorded" : !knownMethod ? "unknown" : p.Value.ResultMs switch
        {
            >= 0 and <= 120000 => "success", -1 => "timeout", -2 => "failed", _ => "unknown"
        });
        Add("probe.elapsed-ms", knownMethod && p!.Value.ResultMs is >= 0 and <= 120000
            ? p.Value.ResultMs.ToString(CultureInfo.InvariantCulture) : "n/a");
        Add("probe.age", knownMethod && p!.Value.MeasuredAt is { } time && time <= now ? Age(now - time) : "unknown");
        return b.ToString();
    }

    private static bool Valid(int component) => component is >= 0 and <= 65535;
    private static string ProductVersion(Version? value) =>
        value is not null && Valid(value.Major) && Valid(value.Minor) && Valid(value.Build) &&
        (value.Major != 0 || value.Minor != 0 || value.Build != 0)
            ? FormattableString.Invariant($"{value.Major}.{value.Minor}.{value.Build}") : "unknown";
    private static string Count(int? n) => n is >= 0 and <= 1000000 ? n.Value.ToString(CultureInfo.InvariantCulture) : "unknown";
    private static string Age(TimeSpan elapsed) => elapsed.TotalMinutes < 1 ? "under-1m" :
        elapsed.TotalHours < 1 ? "under-1h" : elapsed.TotalDays < 1 ? "under-1d" :
        elapsed.TotalDays < 7 ? "under-7d" : "7d-or-older";
}
