using System;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Imaging;
using XrayUI.Helpers;
using XrayUI.Services;

namespace XrayUI.Controls;

public sealed partial class SiteStatusChip : UserControl
{
    private string? _slug;

    public SiteStatusChip()
    {
        InitializeComponent();
        // A high-contrast palette can change without changing ActualTheme. The theme dictionary selects the art and matte together.
        Logo.RegisterPropertyChangedCallback(FrameworkElement.TagProperty, (_, _) => RefreshIcon());
    }

    internal void Configure(string name, string? icon=null)
    {
        ServiceName.Text = name;
        _slug = icon ?? name.ToLowerInvariant();
        RefreshIcon();
        Paint(null);
    }

    private void RefreshIcon()
    {
        if (_slug == null) return;
        // A bundled transparent logo on a theme-aware circle; opening the view makes no network requests.
        string suffix = Logo.Tag as string == "dark" ? "-dark" : "";
        var uri = new Uri($"ms-appx:///Assets/SiteIcons/{_slug}{suffix}.svg");
        if (Logo.Source is not SvgImageSource existing || existing.UriSource != uri)
            Logo.Source = new SvgImageSource(uri);
    }

    internal void Paint(SiteResult? result)
    {
        var state = result?.State;
        Dot.Style = (Style)Resources[state switch
        {
            SiteState.Available => "SiteDotGood",
            SiteState.Failed => "SiteDotFail",
            null => "SiteDotIdle",
            _ => "SiteDotWarn"
        }];

        string detail = Loc.GetString("Sites_Help");
        string metric = Loc.GetString("Sites_Idle");
        if (result is SiteResult r)
        {
            var reason = r.BrowserChallenge ? "Sites_Challenge" :
                r.Evidence != SiteEvidence.None ? "Sites_Evidence" + r.Evidence :
                r.Error is CheckState error ? "Check_" + error : "Sites_" + r.State;
            detail = Loc.GetString(reason);
            if (r.StatusCode > 0) detail += " · HTTP " + r.StatusCode;
            string elapsed = Loc.Format("Sites_Elapsed", r.ElapsedMs);
            if(r.Evidence != SiteEvidence.CustomNotPublic) detail += " · " + elapsed;
            // Do not display a timeout as a measured site response time.
            metric = r.Evidence==SiteEvidence.CustomNotPublic ? Loc.GetString("Sites_CompactUnclear") : r.State switch
            {
                SiteState.Available => elapsed,
                SiteState.Failed => Loc.GetString("Sites_CompactFailed"),
                _ => Loc.GetString("Sites_Compact" + r.State) + " · " + elapsed
            };
        }

        Metric.Text = metric;
        string description = ServiceName.Text + ": " + detail;
        ToolTipService.SetToolTip(Plate, description);
        AutomationProperties.SetName(ServiceName, description);
    }
}
