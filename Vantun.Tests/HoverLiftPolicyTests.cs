using XrayUI.Helpers;
using Xunit;

namespace Vantun.Tests;

public sealed class HoverLiftPolicyTests
{
    [Theory]
    [InlineData(true,true,true,true,true)]
    [InlineData(false,true,true,true,false)] // touch/stylus taps must not be lifted
    [InlineData(true,false,true,true,false)] // disabled
    [InlineData(true,true,false,true,false)] // OS or application reduced motion
    [InlineData(true,true,true,false,false)] // high contrast or contrast state unknown
    public void MouseAndAllAccessibilityGatesMustAllow(bool mouse,bool enabled,bool motion,bool contrast,bool expected)
        => Assert.Equal(expected,MotionPolicy.CanLift(mouse,enabled,motion,contrast));

    [Fact]
    public void MovementIsShortAndBounded()
    {
        Assert.InRange(MotionPolicy.HoverOffset,-2d,-1d);
        Assert.InRange(MotionPolicy.HoverDurationMs(true),150,200);
        Assert.InRange(MotionPolicy.HoverDurationMs(false),150,200);
    }
}
