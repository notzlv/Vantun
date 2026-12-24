#if ZLV_SMOKE_TEST
using System;
using System.Threading.Tasks;
using XrayUI.Helpers;

namespace XrayUI.Views;

public sealed partial class ServerDetailControl
{
    // Exercise the actual rendered TextBlock binding on the UI thread, not just a key lookup.
    // CurrentProbeMode and its notification are the same interface connected to the toolbar and settings.
    internal async Task VerifyProbeLabelBindingsAsync()
    {
        var restoreMode = ViewModel.CurrentProbeMode;
        try
        {
            foreach (var (input, key, direct) in new[]
            {
                ("real", "real", false), ("head", "head", false),
                ("connect", "connect", true), ("icmp", "icmp", true),
                ("unknown", "real", false)
            })
            {
                ViewModel.CurrentProbeMode = () => input;
                ViewModel.ProbeMethodChanged();
                await Task.Yield();
                string name = Loc.GetString("PingMethod_Name_" + key);
                string expected = direct ? Loc.Format("ServerDetail_DirectProbe", name) : name;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(expected) ||
                    ProbeMethodCaption.Text != expected ||
                    ToolTipService.GetToolTip(ProbeMethodCaption) as string != Loc.GetString("PingMethod_Help_" + key))
                    throw new InvalidOperationException("Method caption or help failed for " + input);
            }
        }
        finally
        {
            ViewModel.CurrentProbeMode = restoreMode;
            ViewModel.ProbeMethodChanged();
        }
    }
}
#endif
