using System.Text;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class SubscriptionWorkTests
{
    [Fact] public async Task DetachedWorkerPreservesStrictValidationAndInputOrder()
    {
        var lines=Enumerable.Range(0,1200).Select(i=>$"socks5://n-{i}.invalid:1080#Fixture-{i}").ToArray();
        var text=string.Join("\r\n",lines);
        var actual=await SubscriptionParser.ParseDetachedAsync(text,TestContext.Current.CancellationToken);
        Assert.Equal(1200,actual.Count);
        Assert.Equal("Fixture-0",actual[0].Name);
        Assert.Equal("Fixture-1199",actual[^1].Name);
        await Assert.ThrowsAsync<DamagedSubscriptionException>(()=>SubscriptionParser.ParseDetachedAsync(text+"\rbroken",TestContext.Current.CancellationToken));
    }
    [Fact] public async Task OversizeOrCancelledDetachedDecodeDoesNotReturnPartialRows()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>SubscriptionParser.ParseDetachedAsync("socks5://n.invalid:1080",new CancellationToken(true)));
        await Assert.ThrowsAsync<InvalidDataException>(()=>SubscriptionParser.ParseDetachedAsync(new string('x',SubscriptionDownloadLimits.MaxBodyBytes+1),TestContext.Current.CancellationToken));
        var excessive=string.Join('\n',Enumerable.Repeat("socks5://n.invalid:1080#N",SubscriptionDownloadLimits.MaxNodes+1));
        await Assert.ThrowsAsync<InvalidDataException>(()=>SubscriptionParser.ParseDetachedAsync(excessive,TestContext.Current.CancellationToken));
    }
    [Fact] public async Task CompleteReadUsesOnlyLogicalLengthAndKeepsCharset()
    {
        var text="Яндекс\r\nузлы";
        using var c=new ByteArrayContent(Encoding.Unicode.GetBytes(text));
        c.Headers.ContentType=new("text/plain"){CharSet="utf-16"};
        Assert.Equal(text,await SubscriptionDownloadLimits.ReadBodyAsync(c,TestContext.Current.CancellationToken));
    }
    private static ServerEntry Node(string n)=>new(){Protocol="socks",Host="a.invalid",Port=1080,Name=n};
    [Fact] public async Task UnchangedDuplicateAliasesPreserveFifoAndLiveIdentity()
    {
        var a=Node("same");a.IsFavorite=true;var b=Node("same");b.IsActive=true;
        var fresh=new List<ServerEntry>{Node("same"),Node("same")}; var staged=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applied=false;
        var task=SubscriptionReplacement.CommitAsync([a,b],fresh,_=>staged.Task,rows=>applied=true,()=>true);
        Assert.False(applied);Assert.NotSame(b,fresh[1]);a.IsFavorite=false;
        staged.SetResult();await task;
        Assert.True(applied);Assert.Equal(a.Id,fresh[0].Id);Assert.False(fresh[0].IsFavorite);Assert.Same(b,fresh[1]);
    }
    [Fact] public async Task AlignedFastPathStillRejectsChangedTransactionAfterPersistence()
    {
        var old=Node("same");old.IsActive=true;var fresh=new List<ServerEntry>{Node("same")};
        var staged=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);bool current=true;
        var task=SubscriptionReplacement.CommitAsync([old],fresh,_=>staged.Task,_=>throw new InvalidOperationException("stale result committed"),()=>current);
        current=false;staged.SetResult();await task;Assert.NotSame(old,fresh[0]);
    }
}
