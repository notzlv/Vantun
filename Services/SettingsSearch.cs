using System;

namespace XrayUI.Services;

internal enum SettingsSectionState { Hidden, Visible, AdvancedMatch }

internal static class SettingsSearch
{
    // New network and maintenance sections are advanced unless deliberately exposed here.
    internal static bool IsBasic(string tag) => tag is "Tun" or "Proxy" or "Routing" or "Recovery"
        or "PingMethod" or "Theme" or "Motion" or "Language" or "Start" or "Updates" or "Notify" or "Display";

    internal static SettingsSectionState Classify(string tag, string keywords, string query, bool advanced)
    {
        if (!Matches(keywords,query)) return SettingsSectionState.Hidden;
        if (advanced || IsBasic(tag)) return SettingsSectionState.Visible;
        return string.IsNullOrWhiteSpace(query) ? SettingsSectionState.Hidden : SettingsSectionState.AdvancedMatch;
    }

    internal static bool Matches(string keywords, string query)
    {
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!keywords.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
