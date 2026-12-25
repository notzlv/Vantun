using XrayUI.Models;
using Xunit;

namespace XrayUI.Tests;

public sealed class LiquidGlassPaletteTests
{
    [Theory]
    [InlineData(true,true,true,true,0)]
    [InlineData(null,true,true,true,0)]
    [InlineData(false,false,true,true,1)]
    [InlineData(false,true,false,true,1)]
    [InlineData(false,true,true,false,1)]
    [InlineData(false,true,true,true,2)]
    public void NativeContrastAndVetoAlwaysWin(bool? contrast,bool backdrop,bool effects,bool power,int expected)
        => Assert.Equal(expected,(int)GlassPalette.Resolve(contrast,backdrop,effects,power));

    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public void WorstCaseDesktopBehindAnyStopRetainsReadableInk(bool dark,bool translucent)
    {
        var stops=dark?GlassPalette.Dark:GlassPalette.Light;
        Assert.Equal(0d,stops[0].Offset);Assert.Equal(1d,stops[^1].Offset);
        double last=-1;
        foreach(var stop in stops)
        {
            Assert.True(last<stop.Offset);last=stop.Offset;
            for(int mask=0;mask<8;mask++)
            {
                double Lin(byte v,int bit)
                {
                    double a=translucent?stop.A/255d:1d;
                    double s=v/255d*a+(((mask>>bit)&1)*(1-a));
                    return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);
                }
                double l=.2126*Lin(stop.R,0)+.7152*Lin(stop.G,1)+.0722*Lin(stop.B,2);
                Assert.True((dark?1.05/(l+.05):(l+.05)/.05)>=7,"Not enough white/black foreground contrast");
            }
        }
    }
}
