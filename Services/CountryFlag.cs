using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace XrayUI.Services;

internal static class CountryFlag
{
    private static readonly Dictionary<string,string> Names = Build();
    private static Dictionary<string,string> Build()
    {
        var names = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in FlagData.Names.Split('\n',StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            names[row[3..]] = row[..2];
        foreach (var row in new[] {
            "us США|америка|USA|New York|Los Angeles|Нью-Йорк","gb UK|Англия|Лондон|London|Великобритания",
            "nl Голландия|Амстердам|Amsterdam","de Frankfurt|Франкфурт|Berlin|Берлин","ru Москва|Петербург|Moscow|РФ",
            "fi Хельсинки|Helsinki","fr Paris|Париж","se Stockholm|Стокгольм","jp Tokyo|Токио",
            "eu Европа|Europe","ae ОАЭ|Дубай|Dubai","tr Istanbul|Стамбул","pl Warsaw|Варшава",
            "ch Zurich|Цюрих","lv Riga|Рига","at Vienna|Вена","cz Prague|Прага","es Madrid|Мадрид"})
            foreach(var name in row[3..].Split('|')) names[name] = row[..2];
        return names;
    }

    private static readonly Regex Emoji = new(@"(?:\uD83C[\uDDE6-\uDDFF]){2}", RegexOptions.CultureInvariant);
    private static readonly Regex Words = new(@"[\p{L}]+(?:-[\p{L}]+)*",RegexOptions.CultureInvariant);
    private static bool Valid(string code) => FlagData.Codes.Contains(" "+code+" ",StringComparison.Ordinal);
    internal static string? Code(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var emoji = Emoji.Match(name);
        if (emoji.Success)
        {
            var code = new string(new[] { (char)('a'+emoji.Value[1]-0xdde6), (char)('a'+emoji.Value[3]-0xdde6) });
            if (Valid(code)) return code;
        }
        var words = Words.Matches(name);
        for (int i=0; i<Math.Min(24,words.Count); i++)
        {
            var word = words[i].Value;
            if (i+1 < words.Count && Names.TryGetValue(word+" "+words[i+1].Value, out var pair)) return pair;
            if (Names.TryGetValue(word,out var code)) return code;
            if (word.Length==2 && word is not ("AI" or "ai" or "SS" or "ss") && word==word.ToUpperInvariant() && Valid(word.ToLowerInvariant()))
                return word.ToLowerInvariant();
        }
        return null;
    }
    // Presentation only: lookup uses the same WinUI resource language/fallback as
    // all other labels, not Windows region, the endpoint locale or thread culture.
    // Only known bundled flag codes may be passed to the resource loader.
    internal static string RegionLabel(string? code, Func<string, string?> lookup)
    {
        if (code is not { Length: 2 } || !char.IsAsciiLetter(code[0]) || !char.IsAsciiLetter(code[1]))
            return "—";
        string id = code.ToUpperInvariant();
        if (!Valid(id.ToLowerInvariant())) return id;
        string? name = lookup("RegionName_" + id);
        return string.IsNullOrWhiteSpace(name) ? id : name;
    }
    internal static string Display(string? name) =>
        string.IsNullOrEmpty(name) ? "" : Emoji.Replace(name,"",1).Trim();
}
