using System.Text.Json;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class SettingsModeTests
{
    [Theory]
    [InlineData("Tun","",true)]
    [InlineData("Proxy","",true)]
    [InlineData("Routing","",true)]
    [InlineData("Recovery","",true)]
    [InlineData("Language","",true)]
    [InlineData("Motion","",true)]
    [InlineData("Start","",true)]
    [InlineData("Notify","",true)]
    [InlineData("Log","",false)]
    [InlineData("Port","",false)]
    [InlineData("Dns","",false)]
    [InlineData("TunAdvanced","",false)]
    [InlineData("Rules","",false)]
    [InlineData("Profile","",false)]
    [InlineData("unlisted-future-diagnostic","",false)]
    public void BasicVisibilityIsAnExplicitAllowList(string tag,string query,bool basic)
    {
        Assert.Equal(basic?SettingsSectionState.Visible:SettingsSectionState.Hidden,SettingsSearch.Classify(tag,tag,query,false));
        Assert.Equal(SettingsSectionState.Visible,SettingsSearch.Classify(tag,tag,query,true));
    }

    [Theory]
    [InlineData(true,false,false,true)]
    [InlineData(false,false,false,false)]
    [InlineData(true,true,false,false)]
    [InlineData(true,false,true,false)]
    public void HiddenOrMinimizedWindowsDoNotRender(bool visible,bool minimized,bool hidden,bool expected)
        => Assert.Equal(expected, MotionPolicy.CanRender(visible,minimized,hidden));

    [Theory]
    [InlineData("Recovery","Connection")][InlineData("Tun","Connection")][InlineData("PingMethod","Connection")]
    [InlineData("Theme","Appearance")][InlineData("Backdrop","Appearance")][InlineData("Colors","Appearance")]
    [InlineData("Subscriptions","Subscriptions")][InlineData("SecuritySummary","Security")][InlineData("Port","Security")]
    [InlineData("Maintenance","Security")][InlineData("Usage","More")][InlineData("Hotkeys","More")][InlineData("Data","More")]
    public void SettingsCategoryMapKeepsSensitiveCommandsInTheirOriginalMode(string key,string category)
    {
        Assert.Equal(category,SettingsSearch.CategoryOf(key));
        if(key is "Port" or "Maintenance" or "Colors" or "Data")
            Assert.Equal(SettingsSectionState.Hidden,SettingsSearch.Classify(key,key,"",false));
    }
    [Fact]
    public void BasicSearchReportsHiddenAdvancedMatchBeforeChangingMode()
    {
        Assert.Equal(SettingsSectionState.AdvancedMatch,SettingsSearch.Classify("Dns","dns fakedns settings","FakeDNS",false));
        Assert.Equal(SettingsSectionState.Visible,SettingsSearch.Classify("Dns","dns fakedns settings","FakeDNS",true));
        Assert.Equal(SettingsSectionState.Hidden,SettingsSearch.Classify("Dns","dns fakedns settings","unrelated",true));
        Assert.Equal(SettingsSectionState.Visible,SettingsSearch.Classify("Tun","tun connection","TUN",false));
    }
    [Theory]
    [InlineData(false,false,false)]
    [InlineData(false,true,true)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    public void WindowsAlwaysHasAVeto(bool reduced,bool systemAnimations,bool expected)
    {
        bool old=MotionPolicy.ReduceMotion;
        try { MotionPolicy.ReduceMotion=reduced; Assert.Equal(expected,MotionPolicy.Allow(systemAnimations)); }
        finally { MotionPolicy.ReduceMotion=old; }
    }
    [Fact]
    public void LegacyPreferencesDefaultToBasicAndSwitchingKeepsNetworkAndListChoices()
    {
        var p=JsonSerializer.Deserialize<ClientPreferences>("""{"AutoRecover":true,"Probe":"head","PreferTun":false,"Sort":"Latency","Group":"manual"}""")!;
        p.Normalize(true);
        Assert.False(p.AdvancedSettings); Assert.False(p.ReduceMotion);
        p.AdvancedSettings=true; p.ReduceMotion=true;
        var restored=JsonSerializer.Deserialize<ClientPreferences>(JsonSerializer.Serialize(p))!;
        restored.Normalize(true);
        Assert.True(restored.AdvancedSettings); Assert.True(restored.ReduceMotion);
        Assert.True(restored.AutoRecover); Assert.False(restored.PreferTun);
        Assert.Equal("head",restored.Probe); Assert.Equal("Latency",restored.Sort);Assert.Equal("manual",restored.Group);
    }
}
