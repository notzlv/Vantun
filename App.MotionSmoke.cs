#if ZLV_SMOKE_TEST
using System;
using System.Linq;
using System.Numerics;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using XrayUI.Helpers;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Review the same attached effects and custom settings template the production dashboard uses.
    // OS-off is simulated only as a veto. This branch cannot force on an animation disabled by Windows.
    private static async Task VerifyMotionSmokeAsync(Grid host, ControlPanelControl controls)
    {
        bool old=MotionPolicy.ReduceMotion;
        var badge=new Border{Width=1,Height=1};
        MotionEffect.SetKind(badge,"Badge");
        var dict=new ResourceDictionary { Source=new Uri("ms-appx:///Styles/AppSettingsExpander.xaml") };
        var settings=new Expander {Header="Fixture",Content=new TextBlock{Text="Fixture content"},Width=240,
            Style=(Style)dict["AppSettingsExpanderStyle"]};
        host.Children.Add(badge);host.Children.Add(settings);
        try
        {
            await Task.Yield();host.UpdateLayout();
            var glyph=(FontIcon)controls.FindName("StatusGlyph");
            foreach(bool osVeto in new[]{false,true})
            {
                MotionPolicy.ReduceMotion=!osVeto; UiMotion.TestSystemVeto(osVeto);
                await Task.Yield();
                if(UiMotion.Allowed || glyph.OpacityTransition != null || badge.ScaleTransition != null || badge.OpacityTransition != null)
                    throw new InvalidOperationException("Reduced motion left an implicit transition active.");
                WindowModeTransition.PrepareHidden(badge);
                WindowModeTransition.FadeIn(badge);
                var v=ElementCompositionPreview.GetElementVisual(badge);
                if(v.Opacity!=1 || v.Scale!=Vector3.One) throw new InvalidOperationException("Skipped window effect did not snap to final state.");
                settings.IsExpanded=true;settings.UpdateLayout();await Task.Yield();
                var content=Descendants(settings).OfType<Border>().Single(x=>x.Name=="ExpanderContent");
                if(content.Visibility!=Visibility.Visible) throw new InvalidOperationException("Reduced settings expansion delayed content.");
                settings.IsExpanded=false;settings.UpdateLayout();await Task.Yield();
                if(content.Visibility!=Visibility.Collapsed) throw new InvalidOperationException("Reduced settings collapse delayed controls.");
            }
        }
        finally
        {
            host.Children.Remove(badge);host.Children.Remove(settings);
            UiMotion.TestSystemVeto(false); MotionPolicy.ReduceMotion=old;
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);yield return child;
            foreach(var descendant in Descendants(child)) yield return descendant;
        }
    }
}
#endif
