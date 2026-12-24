using System;

namespace XrayUI.Services;

internal static class SettingsSearch
{
    internal static bool Matches(string keywords, string query)
    {
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!keywords.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
