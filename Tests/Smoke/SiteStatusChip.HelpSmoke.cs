#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using XrayUI.Helpers;
using XrayUI.Services;

namespace XrayUI.Controls;

public sealed partial class SiteStatusChip
{
    internal async Task VerifyHelpSmokeAsync(string log)
    {
        static void Check(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
        var cases = new (SiteResult? Result, string Meaning, string Action)[]
        {
            (null,"Sites_HintIdle","Sites_ActionIdle"),
            (new(200,SiteState.Available,38),"Sites_Available","Sites_ActionAvailable"),
            (new(302,SiteState.Redirect,41),"Sites_Redirect","Sites_ActionBrowser"),
            (new(403,SiteState.Restricted,48),"Sites_Restricted","Sites_ActionBrowser"),
            (new(200,SiteState.Restricted,48,BrowserChallenge:true),"Sites_Challenge","Sites_ActionChallenge"),
            (new(200,SiteState.Unclear,50,Evidence:SiteEvidence.GeminiShell),"Sites_EvidenceGeminiShell","Sites_ActionGeminiShell"),
            (new(401,SiteState.Restricted,50,Evidence:SiteEvidence.SignInRequired),"Sites_EvidenceSignInRequired","Sites_ActionSignIn"),
            (new(200,SiteState.Restricted,50,Evidence:SiteEvidence.RegionRestricted),"Sites_EvidenceRegionRestricted","Sites_ActionRegion"),
            (new(0,SiteState.Unclear,0,Evidence:SiteEvidence.CustomNotPublic),"Sites_EvidenceCustomNotPublic","Sites_ActionPublic"),
            (new(429,SiteState.Unclear,50,Evidence:SiteEvidence.RateLimited),"Sites_EvidenceRateLimited","Sites_ActionRetryLater"),
            (new(404,SiteState.Unclear,52),"Sites_Unclear","Sites_ActionBrowser"),
            (new(503,SiteState.Unclear,52),"Sites_HintServerError","Sites_ActionRetryLater"),
            (new(0,SiteState.Failed,8000,CheckState.Timeout),"Sites_HintTimeout","Sites_ActionConnection"),
            (new(0,SiteState.Failed,52,CheckState.Dns),"Sites_HintDns","Sites_ActionDns"),
            (new(0,SiteState.Failed,52,CheckState.Tls),"Sites_HintTls","Sites_ActionTls"),
            (new(0,SiteState.Failed,52,CheckState.Refused),"Sites_HintRefused","Sites_ActionConnection"),
            (new(0,SiteState.Failed,52,CheckState.Transport),"Sites_Failed","Sites_ActionConnection")
        };
        // Reloading the catalogue constructs new chips. Wait for the actual placement target rather than
        // invoking automation immediately on a just-created element with no layout or XamlRoot.
        for(int i=0;i<50 && (!Plate.IsLoaded || Plate.XamlRoot==null || Plate.ActualWidth<=0 || Plate.ActualHeight<=0);i++)
        { (XamlRoot?.Content as FrameworkElement)?.UpdateLayout();await Task.Delay(30); }
        Check(Plate.IsLoaded && Plate.XamlRoot!=null && Plate.ActualWidth>0 && Plate.ActualHeight>0,
            "New service card never became a rooted, laid-out button.");
        foreach(var c in cases)
        {
            Paint(c.Result);
            Check(HelpKeys(c.Result)==(c.Meaning,c.Action),"Wrong evidence-to-help mapping.");
            Check(!string.IsNullOrWhiteSpace(_meaning) && !string.IsNullOrWhiteSpace(_action) &&
                _meaning==Loc.GetString(c.Meaning) && _action==Loc.GetString(c.Action),"Missing localized reason/action.");
            if(c.Result is {StatusCode:>0} r)
                Check(Metric.Text.Contains(Loc.Format("Sites_Elapsed",r.ElapsedMs).Replace(' ','\u00A0'),StringComparison.Ordinal),
                    "Measured number and unit can split across lines.");
            string help=AutomationProperties.GetHelpText(Plate);
            Check(Plate.IsTabStop && Plate.UseSystemFocusVisuals && ToolTipService.GetToolTip(Plate) as string==help &&
                help.Contains(_meaning,StringComparison.Ordinal) && help.Contains(_action,StringComparison.Ordinal) &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(Plate)),"Tooltip and keyboard help disagree.");
            Check(c.Result is { StatusCode:>0 } ? _technical.Contains("HTTP",StringComparison.Ordinal) : _technical.Length==0,
                "Missing HTTP status or fabricated response time.");
        }
        Paint(cases[2].Result);
        bool hadFocus=Plate.Focus(FocusState.Keyboard);
        var peer=new ButtonAutomationPeer(Plate);
        if(peer.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
            throw new InvalidOperationException("Site status card lacks native Invoke.");
        invoke.Invoke();
        for(int i=0;i<30 && _help?.IsOpen!=true && _inlineHelp?.Visibility!=Visibility.Visible;i++) await Task.Delay(35);
        try
        {
            bool popup=_help?.IsOpen==true;
            bool inline=_inlineHelp?.Visibility==Visibility.Visible;
            Check(popup!=inline,"Native button invocation did not show exactly one explanation.");
            bool VisibleContentMatches() => popup ? _helpMeaning?.Text==_meaning && _helpAction?.Text==_action
                : _inlineText?.Text.Contains(_meaning,StringComparison.Ordinal)==true && _inlineText.Text.Contains(_action,StringComparison.Ordinal);
            Check(VisibleContentMatches(),"Visible help did not match the classified result.");
            FrameworkElement shown=popup?_helpScroll!:_inlineHelp!;
            TextBlock body=popup?_helpMeaning!:_inlineText!;
            shown.MaxWidth=156;await Task.Delay(180);shown.UpdateLayout();
            Check(shown.IsLoaded && shown.ActualWidth>0 && shown.ActualWidth<=157 &&
                (shown is not ScrollViewer scroll || scroll.ScrollableWidth<1) &&
                body.ActualHeight>18 && body.TextWrapping==TextWrapping.Wrap,"Explanation overflows at narrow width.");
            var image=new RenderTargetBitmap();await image.RenderAsync(shown);
            var buffer=await image.GetPixelsAsync();var pixels=new byte[buffer.Length];
            using(var reader=DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
            var path=Path.Combine(AppContext.BaseDirectory,"site-help-narrow.png");
            File.WriteAllBytes(path,Array.Empty<byte>());var file=await StorageFile.GetFileFromPathAsync(path);
            using(var stream=await file.OpenAsync(FileAccessMode.ReadWrite))
            {
                var png=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                png.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)image.PixelWidth,(uint)image.PixelHeight,96,96,pixels);
                await png.FlushAsync();
            }
            Paint(cases[9].Result);
            Check(VisibleContentMatches() && (popup?_helpTechnical?.Text:_inlineText?.Text)?.Contains("429")==true,
                "Open explanation still shows stale evidence.");
            File.AppendAllText(log,$"PASS service status help: {cases.Length} synthetic result cases, matching tooltip/keyboard help, native Button Invoke, rendered {(popup?"anchored flyout":"inline placement fallback")}; content updates in place; keyboard focus={hadFocus}; narrow body {shown.ActualWidth:0} DIP, number/unit stay together. No live website/window use.\n");
            if(inline) { invoke.Invoke();Check(_inlineHelp?.Visibility==Visibility.Collapsed,"Second activation did not collapse inline help."); }
        }
        finally { _help?.Hide();CloseInlineHelp();Paint(null); }
    }
}
#endif
