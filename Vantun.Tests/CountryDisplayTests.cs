using XrayUI.Services;

namespace XrayUI.Tests;

public class CountryDisplayTests
{
    [Theory]
    [InlineData("de", "Германия")]
    [InlineData("DE", "Germany")]
    [InlineData("dE", "德国")]
    public void UsesCurrentUiResourceAndNeverTheRegionEndonym(string code, string display)
    {
        Assert.Equal(display, CountryFlag.RegionLabel(code, key => { Assert.Equal("RegionName_DE", key); return display; }));
    }

    [Fact]
    public void FollowingAChangedResourceLanguageDoesNotReuseAnOldCountryName()
    {
        string displayedName = "Германия";
        string Lookup(string _) => displayedName;
        Assert.Equal("Германия", CountryFlag.RegionLabel("de", Lookup));
        displayedName = "Germany";
        Assert.Equal("Germany", CountryFlag.RegionLabel("de", Lookup));
    }

    [Theory]
    [InlineData("zz", "ZZ")]
    [InlineData(null, "—")]
    [InlineData("", "—")]
    [InlineData("001", "—")]
    [InlineData("çé", "—")]
    [InlineData("a/", "—")]
    public void UnknownOrInvalidNeverUsedAsResourcePaths(string? input, string fallback)
        => Assert.Equal(fallback, CountryFlag.RegionLabel(input, k => throw new Exception("Unexpected lookup: " + k)));

    [Theory]
    [InlineData("xk", "Косово")]
    [InlineData("eu", "Европейский союз")]
    [InlineData("PC", "PC")]
    [InlineData("xx", "XX")]
    public void ExistingSyntheticFlagsRetainTheirCodeAndAcceptLocalizedLabels(string code, string display)
        => Assert.Equal(display, CountryFlag.RegionLabel(code, k => { Assert.Equal("RegionName_" + code.ToUpperInvariant(), k); return display; }));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MissingResourceSafelyShowsTheCode(string? missing)
        => Assert.Equal("GB", CountryFlag.RegionLabel("gb", _ => missing));

    [Fact]
    public void LocalizingActiveCountryNeverRenamesServerOrChangesFlag()
    {
        const string name = "🇩🇪 Germany · Frankfurt";
        string? code = CountryFlag.Code(name);
        Assert.Equal("de", code);
        Assert.Equal("Германия", CountryFlag.RegionLabel(code, _ => "Германия"));
        Assert.Equal("Germany · Frankfurt", CountryFlag.Display(name));
        Assert.Equal(code, CountryFlag.Code(name));
    }
}
