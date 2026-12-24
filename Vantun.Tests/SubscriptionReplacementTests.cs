using System.Net;
using System.Net.Http.Headers;
using System.Text;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public class SubscriptionReplacementTests
{
    const string Valid = "socks5://one.example:1080#One";
    static ServerEntry S(string name, string host="node.example", string pwd="test") =>
        new() { Protocol="socks", Host=host, Port=1080, Name=name, Password=pwd, SubscriptionId="fixture" };

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("garbage")]
    [InlineData("proxies: [")]
    [InlineData("proxies: []")]
    [InlineData("<!doctype html>\nsocks5://one.example:1080#One\n</html>")]
    [InlineData(Valid+"\nvmess://e30=")]
    [InlineData(Valid+"\nsocks5://")]
    [InlineData(Valid+"\ntruncated row")]
    [InlineData("proxies:\n- {name: Good, type: socks5, server: good.example, port: 1080}\n- {name: Bad, type: vless, port: 443}")]
    [InlineData("proxies:\n- {name: Good, type: socks5, server: good.example, port: 1080}\n- {name: Bad, type: trojan, server: no.example, port: 443}")]
    public async Task MalformedReplacementLeavesExistingListAndStoreUntouched(string body)
    {
        var good=S("Working"); good.IsActive=good.IsFavorite=true; var oldId=good.Id; ServerEntry[] existing=[good];
        int writes=0,changes=0;
        await Assert.ThrowsAsync<DamagedSubscriptionException>(async () =>
        {
            var fresh=SubscriptionParser.Parse(body,requireComplete:true);
            await SubscriptionReplacement.CommitAsync(existing,fresh,_=>{writes++;return Task.CompletedTask;},_=>changes++,()=>true);
        });
        Assert.Equal(0,writes);Assert.Equal(0,changes);Assert.Same(good,existing[0]);Assert.Equal(oldId,good.Id);
        Assert.True(good.IsActive && good.IsFavorite);
    }

    [Fact]
    public void IgnoresCommentsAndExplicitlyUnsupportedProtocolsNotBrokenKnownLinks()
    {
        var fresh=SubscriptionParser.Parse("# provider\n"+Valid+"\nhttp://two.example:80#unsupported",true);
        Assert.Equal("One",Assert.Single(fresh).Name);
        Assert.Single(SubscriptionParser.Parse("proxies:\n- {name: A, type: socks5, server: a.example, port: 1080}\n- {name: B, type: http, server: b.example, port: 80}",true));
    }

    [Fact]
    public async Task FailureWhileSavingRetainsActiveObjectConfigurationAndFavorite()
    {
        var old=S("old");old.IsActive=old.IsFavorite=true;old.Sni="first.example";
        var fresh=S("new");fresh.Sni="updated.example";
        var thrown=await Assert.ThrowsAsync<IOException>(()=>SubscriptionReplacement.CommitAsync([old],[fresh],
            _=>throw new IOException("synthetic disk full"),_=>throw new InvalidOperationException("apply after failure"),()=>true));
        Assert.Equal("synthetic disk full",thrown.Message);
        Assert.Equal("first.example",old.Sni);Assert.Equal("old",old.Name);Assert.True(old.IsActive && old.IsFavorite);
    }

    [Fact]
    public async Task ReorderedAliasesAndOneRenameKeepTheirOwnIdentitiesAndFavourites()
    {
        var first=S("One");var second=S("Two");second.IsFavorite=true;
        var third=S("Three");third.IsActive=true;
        var fresh=new List<ServerEntry> { S("Renamed"), S("Three"), S("One") };
        await SubscriptionReplacement.CommitAsync([first,second,third],fresh,
            rows=>{Assert.NotSame(third,rows[1]);return Task.CompletedTask;},_=>{},()=>true);
        Assert.Equal(new[]{second.Id,third.Id,first.Id},fresh.Select(s=>s.Id));
        Assert.True(fresh[0].IsFavorite);Assert.False(fresh[2].IsFavorite);Assert.Same(third,fresh[1]);
    }

    [Fact]
    public async Task UniqueNamedEndpointSurvivesPasswordRotationButNamesAloneNeverMatch()
    {
        var old=S("Primary");old.IsFavorite=true;
        var fresh=new List<ServerEntry>{S("Primary",pwd:"new-test")};
        await SubscriptionReplacement.CommitAsync([old],fresh,_=>Task.CompletedTask,_=>{},()=>true);
        Assert.Equal(old.Id,fresh[0].Id);Assert.True(fresh[0].IsFavorite);Assert.Equal("new-test",fresh[0].Password);
        var other=new List<ServerEntry>{S("Primary","other.example","new-test")};
        await SubscriptionReplacement.CommitAsync([old],other,_=>Task.CompletedTask,_=>{},()=>true);
        Assert.NotEqual(old.Id,other[0].Id);Assert.False(other[0].IsFavorite);
    }

    [Fact]
    public async Task StructuralIdentityCannotConfuseDelimiterCharactersOrPasswordSpaces()
    {
        var orig=S("A",pwd:"b|c");orig.Username="a";orig.IsFavorite=true;
        var other=S("B",pwd:"c");other.Username="a|b";
        var space=S("C",pwd:"b|c ");space.Username="a";
        await SubscriptionReplacement.CommitAsync([orig],[other,space],_=>Task.CompletedTask,_=>{},()=>true);
        Assert.NotEqual(orig.Id,other.Id);Assert.NotEqual(orig.Id,space.Id);
        Assert.False(other.IsFavorite);Assert.False(space.IsFavorite);
    }

    [Fact]
    public async Task CountCanShrinkLegitimatelyAndStaleRequestNeverApplies()
    {
        var one=S("One","one.example");var two=S("Two","two.example");
        var input=SubscriptionParser.Parse(Valid,true);
        int applied=0; await SubscriptionReplacement.CommitAsync([one,two],input, _=>Task.CompletedTask,rows=>applied=rows.Count,()=>true);
        Assert.Equal(1,applied);
        await SubscriptionReplacement.CommitAsync([one,two],[S("Two")],_=>Task.CompletedTask,_=>throw new InvalidOperationException("stale apply"),()=>false);
    }

    [Fact]
    public async Task RejectsPartialStatusRangeAndMismatchedDeclaredByteCount()
    {
        using var resp=new HttpResponseMessage(HttpStatusCode.PartialContent){Content=new StringContent(Valid)};
        Assert.True(SubscriptionDownloadLimits.IsPartial(resp));resp.StatusCode=HttpStatusCode.OK;Assert.False(SubscriptionDownloadLimits.IsPartial(resp));
        resp.Content.Headers.ContentRange=new ContentRangeHeaderValue(0,2,10);Assert.True(SubscriptionDownloadLimits.IsPartial(resp));
        using var body=new ByteArrayContent(Encoding.UTF8.GetBytes(Valid));body.Headers.ContentLength=1024;
        await Assert.ThrowsAsync<DamagedSubscriptionException>(()=>SubscriptionDownloadLimits.ReadBodyAsync(body,TestContext.Current.CancellationToken));
    }
}
