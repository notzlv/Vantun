using XrayUI.Services;
using Xunit;

namespace XrayUI.Tests;

public sealed class SettingsSearchIndexTests
{
    [Theory]
    [InlineData("fakeDNS Прокси DNS", "ПРОКсИ  fake",true)]
    [InlineData("fakeDNS Прокси DNS", "ПРОКсИ  port",false)]
    [InlineData("App safety", "   ",true)]
    [InlineData("Appearance", "Appearance",true)]
    [InlineData("Search", "s ea",true)]
    public void PreparedTermsAreReusableAndPreserveMatching(string document,string query,bool expected)
    {
        var terms=SettingsSearch.Tokenize(query);
        Assert.Equal(expected,SettingsSearch.Matches(document,terms));
        Assert.Equal(expected,SettingsSearch.Matches(document,query));
        Assert.True(SettingsSearch.Matches(document,terms)==expected);
    }
}
