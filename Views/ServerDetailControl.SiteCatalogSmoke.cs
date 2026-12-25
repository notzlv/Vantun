#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Views;

public sealed partial class ServerDetailControl
{
    private Func<ContentDialog,TextBox,StackPanel,Action,ContentDialogResult>? _siteSmokePresenter;
    internal async Task VerifySiteCatalogSmokeAsync(string log)
    {
        // The WinUI dialog/form/rows, add handler, save path, rebuild and reload are real.
        // Only the modal decision and the settings store are replaced in this isolated fixture.
        var load=ViewModel.LoadSitePreferences;var save=ViewModel.SaveSitePreferences;
        var persisted=new ClientPreferences();int writes=0;
        try
        {
            ViewModel.LoadSitePreferences=()=>Task.FromResult(persisted);
            ViewModel.SaveSitePreferences=(ids,urls)=>{writes++;persisted=new(){VisibleSiteIds=ids,CustomSiteUrls=urls};return Task.FromResult(true);};
            await LoadSiteCatalogAsync();
            if(!_sitePrefsReady || _siteTargets.Length!=9) throw new InvalidOperationException("Expected nine initial site cards");
            bool oldHit=IsHitTestVisible;
            try { IsHitTestVisible=true;await _siteChips[0].VerifyHelpSmokeAsync(log); }
            finally { IsHitTestVisible=oldHit; }
            ContentDialogResult Preview(ContentDialog dialog,TextBox input,StackPanel rows,Action add)
            {
                if(dialog.Content is not ScrollViewer || rows.Children.Count!=23) throw new InvalidOperationException("Expected all built-in choices");
                foreach(var check in rows.Children.OfType<CheckBox>()) check.IsChecked=check.Content is "Gmail" or "OpenAI API";
                input.Text="https://127.0.0.1/";add();
                if(rows.Children.Count!=23) throw new InvalidOperationException("Private address accepted");
                input.Text="https://www.wikipedia.org/";add();
                if(rows.Children.Count!=24 || input.Text!="") throw new InvalidOperationException("Custom add did not reach form");
                return ContentDialogResult.None;
            }
            _siteSmokePresenter=Preview;
            await OpenSiteCatalogAsync();
            if(writes!=0 || _siteTargets.Length!=9) throw new InvalidOperationException("Cancel altered site choices");
            _siteSmokePresenter=(d,u,r,a)=>{Preview(d,u,r,a);return ContentDialogResult.Primary;};
            await OpenSiteCatalogAsync();
            if(writes!=1 || !_siteTargets.Select(t=>t.Id).SequenceEqual(new[]{"gmail","openaiapi","custom:https://www.wikipedia.org/"}))
                throw new InvalidOperationException("Confirmed selection was not saved/displayed");
            if(_siteChips.Length!=3 || _siteTargets[^1].Icon!="custom") throw new InvalidOperationException("Expected three chips and a neutral custom icon");
            ApplySiteTargets(SiteCatalog.Defaults);await LoadSiteCatalogAsync();
            if(_siteChips.Length!=3) throw new InvalidOperationException("Saved selection did not reload");
            if(!await CommitSiteCatalogAsync(new(){VisibleSiteIds=[]}) || CheckSites.IsEnabled || _siteChips.Length!=0)
                throw new InvalidOperationException("Empty choice did not disable checks");
            File.AppendAllText(log,"PASS Site catalog: real WinUI picker 23 options, rejected private input, custom add, cancel/save and settings reload, 3 cards/neutral custom icon, empty disables checks. No network or real user preferences.\n");
        }
        finally
        {
            _siteSmokePresenter=null;ViewModel.LoadSitePreferences=load;ViewModel.SaveSitePreferences=save;await LoadSiteCatalogAsync();
        }
    }
}
#endif
