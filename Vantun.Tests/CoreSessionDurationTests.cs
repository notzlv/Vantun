using System;
using Xunit;
using XrayUI.Models;

namespace Vantun.Tests;

public sealed class CoreSessionDurationTests
{
    [Fact]
    public void BeginsOnlyAfterConfirmationAndOnlyOnce()
    {
        TimeSpan now=TimeSpan.Zero; var clock=new CoreSessionDuration(()=>now);var owner=new object();
        clock.Starting(owner);Assert.Null(clock.Elapsed);
        now=TimeSpan.FromSeconds(4);clock.Confirm(owner); Assert.Equal(TimeSpan.Zero,clock.Elapsed);
        now+=TimeSpan.FromSeconds(59);clock.Confirm(owner);Assert.Equal("00:00:59",CoreSessionDuration.Format(clock.Elapsed));
    }

    [Fact]
    public void ReapplyOnSameNodeIsANewInstanceAndLateExitCannotResetIt()
    {
        TimeSpan now=TimeSpan.Zero; var clock=new CoreSessionDuration(()=>now);var a=new object();var b=new object();
        clock.Starting(a);clock.Confirm(a); now=TimeSpan.FromHours(2);
        clock.Starting(b);Assert.Null(clock.Elapsed);
        clock.Confirm(a);Assert.Null(clock.Elapsed);
        clock.Confirm(b);clock.End(a);now+=TimeSpan.FromSeconds(1);Assert.Equal(TimeSpan.FromSeconds(1),clock.Elapsed);
        clock.End(b);clock.Confirm(b);Assert.Null(clock.Elapsed);
    }

    [Fact]
    public void FailedAttemptAndExitBeforeReadyDoNotReviveAnEpoch()
    {
        var clock=new CoreSessionDuration(()=>TimeSpan.Zero);var owner=new object();
        clock.Starting(owner);clock.End(owner);clock.Confirm(owner);Assert.Null(clock.Elapsed);
    }

    [Fact]
    public void ObservedSleepIsNotCreditedAndDuplicateSignalsAreHarmless()
    {
        TimeSpan now=TimeSpan.Zero;var c=new CoreSessionDuration(()=>now);var owner=new object();c.Starting(owner);c.Confirm(owner);
        now+=TimeSpan.FromSeconds(12);c.Power(4);now+=TimeSpan.FromDays(1);c.Power(4);
        Assert.Equal(TimeSpan.FromSeconds(12),c.Elapsed);c.Power(18);
        now+=TimeSpan.FromSeconds(2);c.Power(18);Assert.Equal(TimeSpan.FromSeconds(14),c.Elapsed);
    }

    [Fact]
    public void NewCoreDuringSuspendWaitsForResume()
    {
        TimeSpan now=TimeSpan.Zero;var c=new CoreSessionDuration(()=>now);var owner=new object();
        c.Power(4);c.Starting(owner);c.Confirm(owner);now+=TimeSpan.FromHours(3);Assert.Equal(TimeSpan.Zero,c.Elapsed);
        c.Power(18);now+=TimeSpan.FromSeconds(1);Assert.Equal(TimeSpan.FromSeconds(1),c.Elapsed);
    }

    [Theory]
    [InlineData(0,"00:00:00")]
    [InlineData(59,"00:00:59")]
    [InlineData(60,"00:01:00")]
    [InlineData(3601,"01:00:01")]
    [InlineData(90061,"25:01:01")]
    public void SecondsAndHoursDoNotWrapAtMidnight(int seconds,string expected)
        => Assert.Equal(expected,CoreSessionDuration.Format(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void NoSessionIsNotDisplayedAsAConnectedZeroSecondSession()
        =>Assert.Equal("\u2014",CoreSessionDuration.Format(null));
}
