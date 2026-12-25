#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using XrayUI.Helpers;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Use the real sort toolbar child. Inject only pointer kind/direction at the same
    // policy boundary used by the mouse event; never inject desktop input or touch VPN.
    private static async Task ExerciseHoverLiftAsync(ServerListControl view,string log)
    {
        var sort=(DropDownButton)view.FindName("SortButton");
        var child=(FrameworkElement)sort.Content;
        if(!HoverLift.SmokeAttached(child)) throw new InvalidOperationException("Toolbar hover target not connected to its button.");
        bool old=MotionPolicy.ReduceMotion;
        var slot=Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(sort);
        try
        {
            MotionPolicy.ReduceMotion=false;
            HoverLift.SmokePointer(child,true,false);
            if(!HoverLift.SmokeIdle(child)) throw new InvalidOperationException("Touch started custom hover.");
            if(HoverLift.SmokeCanRun(child))
            {
                HoverLift.SmokePointer(child,true);
                await Task.Delay(360);
                if(!HoverLift.SmokeHot(child) || child.RenderTransform is not TranslateTransform raised || Math.Abs(raised.Y+2)>0.01)
                    throw new InvalidOperationException("Actual toolbar decoration did not rise to -2.");
                HoverLift.SmokePointer(child,false);
                HoverLift.SmokePointer(child,true); // reverse an in-flight return
                MotionPolicy.ReduceMotion=true;
                if(!HoverLift.SmokeIdle(child)) throw new InvalidOperationException("In-flight motion did not snap on reduce motion.");
                MotionPolicy.ReduceMotion=false;
                HoverLift.SmokePointer(child,true);
                HoverLift.SmokePointer(child,false);
                await Task.Delay(360);
                if(!HoverLift.SmokeIdle(child)) throw new InvalidOperationException("Completed hover retained its transform/subscription.");
                File.AppendAllText(log,"PASS actual sort decoration lifted 2px, reversed and settled with stationary hit target.\n");
            }
            else File.AppendAllText(log,"INFO host accessibility veto active: animated path not exercised.\n");
            MotionPolicy.ReduceMotion=true; HoverLift.SmokePointer(child,true);
            if(!HoverLift.SmokeIdle(child)) throw new InvalidOperationException("Reduced motion started hover.");
            MotionPolicy.ReduceMotion=false; UiMotion.TestSystemVeto(true); HoverLift.SmokePointer(child,true);
            if(!HoverLift.SmokeIdle(child)) throw new InvalidOperationException("OS veto started hover.");
            if(!slot.Equals(Microsoft.UI.Xaml.Controls.Primitives.LayoutInformation.GetLayoutSlot(sort)))
                throw new InvalidOperationException("Hover changed toolbar layout.");
            File.AppendAllText(log,"PASS hover policy: mouse-only, reduced motion and system veto, no layout change.\n");
        }
        finally { UiMotion.TestSystemVeto(false); MotionPolicy.ReduceMotion=old; }
    }
}
#endif
