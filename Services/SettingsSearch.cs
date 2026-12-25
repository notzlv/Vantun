using System;

namespace XrayUI.Services;

internal enum SettingsSectionState { Hidden, Visible, AdvancedMatch }

internal static class SettingsSearch
{
    // New network and maintenance sections are advanced unless deliberately exposed here.
    internal static bool IsBasic(string tag) => tag is "Tun" or "Proxy" or "Routing" or "Recovery"
        or "Subscriptions" or "SecuritySummary" or "PingMethod" or "Theme" or "Motion" or "Language" or "Start" or "Updates" or "Notify" or "Display";

    internal static string CategoryOf(string tag) => tag switch
    {
        "Recovery" or "PingMethod" or "Tun" or "Proxy" or "TunAdvanced" or "Routing" or "Rules" or "Dns" or "Profile" or "Start" => "Connection",
        "Theme" or "Motion" or "Backdrop" or "Language" or "Colors" or "Display" => "Appearance",
        "Subscriptions" => "Subscriptions",
        "SecuritySummary" or "Port" or "Maintenance" => "Security",
        _ => "More"
    };

    internal static SettingsSectionState Classify(string tag, string keywords, string query, bool advanced)
    {
        if (!Matches(keywords,query)) return SettingsSectionState.Hidden;
        if (advanced || IsBasic(tag)) return SettingsSectionState.Visible;
        return string.IsNullOrWhiteSpace(query) ? SettingsSectionState.Hidden : SettingsSectionState.AdvancedMatch;
    }

    internal static bool Matches(string keywords, string query)
    {
        return Matches(keywords, Tokenize(query));
    }

    internal static string[] Tokenize(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    internal static bool Matches(string keywords, ReadOnlySpan<string> terms)
    {
        foreach (var term in terms)
            if (!keywords.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
