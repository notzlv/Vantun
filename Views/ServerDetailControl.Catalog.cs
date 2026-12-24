using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Controls;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Views;

public sealed partial class ServerDetailControl
{
    private void ApplySiteTargets(SiteTarget[] targets)
    {
        if(_siteTargets.SequenceEqual(targets)) return;
        _siteRun?.Cancel(); _siteRun=null;
        _siteTargets=targets;
        SiteGrid.Children.Clear(); SiteGrid.ColumnDefinitions.Clear(); SiteGrid.RowDefinitions.Clear();
        _siteChips=new SiteStatusChip[targets.Length];
        for(int i=0;i<targets.Length;i++)
        {
            var chip=new SiteStatusChip();
            chip.Configure(targets[i].Name,targets[i].Icon); _siteChips[i]=chip; SiteGrid.Children.Add(chip);
        }
        LayoutSites(SiteGrid.ActualWidth);
        if (_siteLoaded) ResetSites();
    }

    private async Task LoadSiteCatalogAsync()
    {
        int generation=++_siteLoadVersion;
        try
        {
            var p=await ViewModel.LoadSitePreferences();
            if (!_siteLoaded || generation!=_siteLoadVersion) return;
            _sitePrefs=new ClientPreferences {VisibleSiteIds=p.VisibleSiteIds?.ToArray(), CustomSiteUrls=p.CustomSiteUrls?.ToArray()??[]};
            _sitePrefsReady=true; EditSiteCatalog.IsEnabled=true;
            ApplySiteTargets(SiteCatalog.Selected(_sitePrefs));
            CheckSites.IsEnabled=ViewModel.SelectedServer!=null && _siteTargets.Length>0;
        }
        catch
        {
            if(!_siteLoaded || generation!=_siteLoadVersion) return;
            _sitePrefsReady=false; CheckSites.IsEnabled=EditSiteCatalog.IsEnabled=false;
            SiteSummary.Text=Loc.GetString("Sites_SettingsFailed");
        }
    }

    private bool _siteDialogOpen;
    private async void EditSiteCatalog_Click(object sender,RoutedEventArgs args) => await OpenSiteCatalogAsync();
    private async Task OpenSiteCatalogAsync()
    {
        if(!_sitePrefsReady || _siteDialogOpen) return;
        _siteDialogOpen=true;
        try
        {
            var built=SiteCatalog.BuiltIns;
            var custom=SiteCatalog.All(_sitePrefs).Where(t=>t.Custom).ToList();
            var chosen=_siteTargets.Select(t=>t.Id).ToHashSet(StringComparer.Ordinal);
            var form=new StackPanel{Spacing=8,MinWidth=265};
            form.Children.Add(new TextBlock{Text=Loc.GetString("Sites_SelectHelp"),TextWrapping=TextWrapping.Wrap});
            var list=new StackPanel{Spacing=2}; form.Children.Add(list);
            var url=new TextBox{Header=Loc.GetString("Sites_CustomHeader"),PlaceholderText="https://www.example.com/",MaxLength=SiteCatalog.MaxUrlLength};
            form.Children.Add(url);
            form.Children.Add(new TextBlock{Text=Loc.GetString("Sites_CustomPrivacy"),TextWrapping=TextWrapping.Wrap,FontSize=12});
            var feedback=new TextBlock{TextWrapping=TextWrapping.Wrap};
            var add=new Button{Content=Loc.GetString("Sites_Add")}; form.Children.Add(add); form.Children.Add(feedback);
            var defaults=new Button{Content=Loc.GetString("Sites_Defaults")}; form.Children.Add(defaults);
            void Rows()
            {
                list.Children.Clear();
                foreach(var item in built.Concat(custom))
                {
                    var check=new CheckBox{Content=item.Name,IsChecked=chosen.Contains(item.Id),HorizontalAlignment=HorizontalAlignment.Stretch};
                    check.Checked+=(_,_)=>chosen.Add(item.Id); check.Unchecked+=(_,_)=>chosen.Remove(item.Id);
                    if(!item.Custom){list.Children.Add(check);continue;}
                    var row=new Grid{ColumnSpacing=6};
                    row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                    row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                    ToolTipService.SetToolTip(check,item.Url.AbsoluteUri);
                    row.Children.Add(check);
                    var remove=new Button{Content=Loc.GetString("Sites_Remove"),FontSize=12,Padding=new Thickness(8,2,8,2)};
                    remove.Click+=(_,_)=>{chosen.Remove(item.Id);custom.Remove(item);Rows();};
                    Grid.SetColumn(remove,1);row.Children.Add(remove);list.Children.Add(row);
                }
                add.IsEnabled=custom.Count<SiteCatalog.MaxCustom;
            }
            Rows();
            void AddPending()
            {
                if(!SiteCatalog.TryCustom(url.Text,out var item) || custom.Count>=SiteCatalog.MaxCustom || built.Concat(custom).Any(t=>t.Url==item.Url))
                {feedback.Text=Loc.GetString("Sites_InvalidUrl");return;}
                custom.Add(item);chosen.Add(item.Id);url.Text="";feedback.Text="";Rows();
            }
            add.Click+=(_,_)=>AddPending();
            defaults.Click+=(_,_)=>{chosen=SiteCatalog.Defaults.Select(t=>t.Id).ToHashSet(StringComparer.Ordinal);Rows();};
            var dialog=new ContentDialog{XamlRoot=XamlRoot,RequestedTheme=ActualTheme, Title=Loc.GetString("Sites_Select"),
                Content=new ScrollViewer{MaxHeight=420,Content=form},PrimaryButtonText=Loc.GetString("Sites_Save"),CloseButtonText=L.Dialog_Cancel};
            dialog.PrimaryButtonClick+=(_,e)=>{if(!string.IsNullOrWhiteSpace(url.Text)){e.Cancel=true;feedback.Text=Loc.GetString("Sites_AddFirst");}};
#if ZLV_SMOKE_TEST
            var result=_siteSmokePresenter is {} present ? present(dialog,url,list,AddPending) : await dialog.ShowAsync();
#else
            var result=await dialog.ShowAsync();
#endif
            if(result!=ContentDialogResult.Primary) return;
            var newPrefs=new ClientPreferences{VisibleSiteIds=built.Concat(custom).Where(t=>chosen.Contains(t.Id)).Select(t=>t.Id).ToArray(),
                CustomSiteUrls=custom.Select(t=>t.Url.AbsoluteUri).ToArray()};
            if(!await CommitSiteCatalogAsync(newPrefs)) SiteSummary.Text=Loc.GetString("Sites_SettingsFailed");
        }
        catch (Exception) {SiteSummary.Text=Loc.GetString("Sites_SettingsFailed");}
        finally {_siteDialogOpen=false;}
    }

    private async Task<bool> CommitSiteCatalogAsync(ClientPreferences p)
    {
        if(!await ViewModel.SaveSitePreferences(p.VisibleSiteIds??[],p.CustomSiteUrls)) return false;
        _sitePrefs=p; ApplySiteTargets(SiteCatalog.Selected(p)); return true;
    }
}
