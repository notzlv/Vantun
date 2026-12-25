using System;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Imaging;
using XrayUI.Helpers;
using XrayUI.Services;

namespace XrayUI.Controls;

public sealed partial class SiteStatusChip : UserControl
{
    private string? _slug;
    private string _title="", _meaning="", _action="", _technical="";
    private Flyout? _help;
    private TextBlock? _helpTitle, _helpMeaning, _helpAction, _helpTechnical;
    private ScrollViewer? _helpScroll;
    private Border? _inlineHelp;
    private TextBlock? _inlineText;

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

        var (reason, action) = HelpKeys(result);
        var label = state is null ? Loc.GetString("Sites_Idle") : state == SiteState.Available
            ? Loc.GetString("Sites_StatusResponded") : Loc.GetString("Sites_Compact" + state);
        string metric = label;
        _technical = "";
        if (result is SiteResult r && r.StatusCode > 0)
        {
            string elapsed = Loc.Format("Sites_Elapsed", r.ElapsedMs).Replace(' ', '\u00A0');
            _technical = "HTTP " + r.StatusCode + " · " + elapsed;
            metric = state == SiteState.Available ? elapsed : label + " ·\u00A0" + elapsed;
        }

        Metric.Text = metric;
        _title = ServiceName.Text + ": " + label;
        _meaning = Loc.GetString(reason);
        _action = Loc.GetString(action);
        HelpCue.Visibility = state is SiteState.Unclear or SiteState.Restricted or SiteState.Redirect or SiteState.Failed
            ? Visibility.Visible : Visibility.Collapsed;
        string explanation = _meaning + "\n" + _action;
        if (_technical.Length > 0) explanation += "\n" + _technical;
        ToolTipService.SetToolTip(Plate, explanation);
        AutomationProperties.SetName(Plate, _title);
        AutomationProperties.SetHelpText(Plate, explanation);
        if (_help != null) UpdateHelp();
    }

    // Only classified evidence and response numbers, never raw page text, exceptions or redirect URLs.
    internal static (string Reason, string Action) HelpKeys(SiteResult? result)
    {
        if (result is not SiteResult r) return ("Sites_HintIdle","Sites_ActionIdle");
        if (r.BrowserChallenge) return ("Sites_Challenge","Sites_ActionChallenge");
        switch (r.Evidence)
        {
            case SiteEvidence.GeminiShell: return ("Sites_EvidenceGeminiShell","Sites_ActionGeminiShell");
            case SiteEvidence.SignInRequired: return ("Sites_EvidenceSignInRequired","Sites_ActionSignIn");
            case SiteEvidence.RegionRestricted: return ("Sites_EvidenceRegionRestricted","Sites_ActionRegion");
            case SiteEvidence.CustomNotPublic: return ("Sites_EvidenceCustomNotPublic","Sites_ActionPublic");
            case SiteEvidence.RateLimited: return ("Sites_EvidenceRateLimited","Sites_ActionRetryLater");
        }
        return r.State switch
        {
            SiteState.Available => ("Sites_Available","Sites_ActionAvailable"),
            SiteState.Redirect => ("Sites_Redirect","Sites_ActionBrowser"),
            SiteState.Restricted => ("Sites_Restricted","Sites_ActionBrowser"),
            SiteState.Unclear when r.StatusCode is >=500 and <=599 => ("Sites_HintServerError","Sites_ActionRetryLater"),
            SiteState.Failed when r.Error == CheckState.Dns => ("Sites_HintDns","Sites_ActionDns"),
            SiteState.Failed when r.Error == CheckState.Tls => ("Sites_HintTls","Sites_ActionTls"),
            SiteState.Failed when r.Error == CheckState.Timeout => ("Sites_HintTimeout","Sites_ActionConnection"),
            SiteState.Failed when r.Error == CheckState.Refused => ("Sites_HintRefused","Sites_ActionConnection"),
            SiteState.Failed => ("Sites_Failed","Sites_ActionConnection"),
            _ => ("Sites_Unclear","Sites_ActionBrowser")
        };
    }

    private void ShowHelp_Click(object sender,RoutedEventArgs args)
    {
        // A click, tap, Enter or Space opens the same local flyout. Allocate the body only on demand.
        if (_inlineHelp?.Visibility==Visibility.Visible) { CloseInlineHelp(); return; }
        var root=Plate.XamlRoot;
        if(root==null || !Plate.IsLoaded) return;
        if (_help == null)
        {
            static TextBlock Paragraph() => new() { TextWrapping=TextWrapping.Wrap };
            _helpTitle=Paragraph(); _helpTitle.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
            _helpMeaning=Paragraph(); _helpAction=Paragraph(); _helpTechnical=Paragraph();
            _helpTechnical.FontSize=12;
            var body=new StackPanel { Spacing=7 };
            body.Children.Add(_helpTitle); body.Children.Add(_helpMeaning);
            body.Children.Add(_helpAction); body.Children.Add(_helpTechnical);
            _helpScroll=new ScrollViewer { Content=body, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            _help=new Flyout { Content=_helpScroll, Placement=Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
        }
        UpdateHelp();
        _helpScroll!.MaxWidth=Math.Max(1,Math.Min(292,root.Size.Width-64));
        _helpScroll.MaxHeight=Math.Max(1,Math.Min(300,root.Size.Height-64));
        try
        {
            // WinUI desktop can reject ShowAt when its window has no valid popup bounds
            // (off-screen, moving displays). Use the actual anchor root, not the application default.
            _help.XamlRoot=root;
            _help.ShowAt(Plate);
        }
        catch(Exception ex) when(ex.HResult==unchecked((int)0x80070057) ||
                                 ex.HResult==unchecked((int)0x8000000C) ||
                                 ex.HResult==unchecked((int)0x80000013))
        {
            // Placement failure must not discard keyboard/touch access to the explanation.
            // No window movement, focus stealing, or second popup attempt.
            if(Plate.IsLoaded && Plate.XamlRoot!=null) ShowInlineHelp();
        }
    }

    private void ShowInlineHelp()
    {
        if(_inlineHelp==null)
        {
            _inlineText=new TextBlock { TextWrapping=TextWrapping.Wrap, FontSize=13 };
            _inlineHelp=new Border { Padding=new Thickness(8), Child=_inlineText };
            Grid.SetRow(_inlineHelp,1); ChipLayout.Children.Add(_inlineHelp);
        }
        _inlineHelp.Visibility=Visibility.Visible;
        UpdateHelp();
    }

    private void CloseInlineHelp()
    {
        if(_inlineHelp!=null) _inlineHelp.Visibility=Visibility.Collapsed;
    }

    private void ChipLayout_KeyDown(object sender,Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if(args.Key==Windows.System.VirtualKey.Escape && _inlineHelp?.Visibility==Visibility.Visible)
        { CloseInlineHelp();args.Handled=true; }
    }

    private void UpdateHelp()
    {
        if(_inlineText!=null && _inlineHelp?.Visibility==Visibility.Visible)
            _inlineText.Text=_meaning+"\n"+_action+(_technical.Length==0 ? "" : "\n"+_technical);
        _helpTitle!.Text=_title; _helpMeaning!.Text=_meaning; _helpAction!.Text=_action;
        _helpTechnical!.Text=_technical;
        _helpTechnical.Visibility=_technical.Length==0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
