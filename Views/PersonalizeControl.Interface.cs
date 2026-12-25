using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Services;

namespace XrayUI.Views;

public sealed partial class PersonalizeControl
{
    private PersonalizeViewModel? _modeVm;
    private bool _syncingInterfaceControls;

    private void InterfaceView_Loaded(object sender, RoutedEventArgs e)
    {
        if (_modeVm!=null) _modeVm.PropertyChanged-=InterfaceViewModelChanged;
        _modeVm=ViewModel;
        if (_modeVm!=null) _modeVm.PropertyChanged+=InterfaceViewModelChanged;
        InitializeCategoryNavigation();
        SyncInterfaceControls();
        FilterInterfaceSections();
    }
    private void InterfaceView_Unloaded(object sender, RoutedEventArgs e)
    {
        _categoryReveal.Stop();
        if (_modeVm!=null) _modeVm.PropertyChanged-=InterfaceViewModelChanged;
        _modeVm=null;
    }
    private void InterfaceViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if(args.PropertyName is nameof(PersonalizeViewModel.AdvancedSettings) or nameof(PersonalizeViewModel.ReduceMotion))
        {
            SyncInterfaceControls();
            if(args.PropertyName==nameof(PersonalizeViewModel.AdvancedSettings)) FilterInterfaceSections();
        }
    }
    private void SyncInterfaceControls()
    {
        if(_modeVm==null) return;
        _syncingInterfaceControls=true;
        try
        {
            AdvancedModePicker.SelectedIndex=_modeVm.AdvancedSettings?1:0;
            if(ReduceMotionToggle!=null) ReduceMotionToggle.IsOn=_modeVm.ReduceMotion;
        }
        finally { _syncingInterfaceControls=false; }
    }
    private void FilterInterfaceSections()
    {
        if(Sections==null || Search==null || ViewModel==null)return;
        var query=Search.Text.Trim();
        bool searching=query.Length!=0;
        var category=CategoryItems[_categoryIndex];
        SearchScopeHint.Visibility=searching?Visibility.Visible:Visibility.Collapsed;
        CategoryHeading.Text=searching?Loc.GetString("SettingsCategory_Results"):category.Label;
        int visible=0;
        var advanced=new List<string>();
        foreach(var element in Sections.Children)
        {
            if(element is not FrameworkElement { Tag: string key } section)continue;
            string group=SettingsSearch.CategoryOf(key);
            var state=searching
                ? SettingsSearch.Classify(key,Loc.GetString("Search_"+key)+" "+Loc.GetString("SettingsCategory_"+group),query,ViewModel.AdvancedSettings)
                : group==category.Key && (ViewModel.AdvancedSettings || SettingsSearch.IsBasic(key))
                    ? SettingsSectionState.Visible : SettingsSectionState.Hidden;
            Deferred.Update(key,state==SettingsSectionState.Visible,ViewModel.AdvancedSettings);
            section.Visibility=state==SettingsSectionState.Visible?Visibility.Visible:Visibility.Collapsed;
            if(state==SettingsSectionState.Visible) visible++;
            if(state==SettingsSectionState.AdvancedMatch)
            {
                string name=Loc.GetString("SettingsMode_Section"+key);
                advanced.Add(string.IsNullOrEmpty(name)?key:name);
            }
        }
        AdvancedMatches.Visibility=advanced.Count==0?Visibility.Collapsed:Visibility.Visible;
        AdvancedMatchesText.Text=advanced.Count==0?"":Loc.Format("SettingsMode_FoundAdvanced",string.Join(", ",advanced));
        NoMatches.Visibility=visible==0 && advanced.Count==0?Visibility.Visible:Visibility.Collapsed;
        SettingsScroller.ScrollTo(0,0);
    }
    private async Task CommitInterfaceControlAsync(bool? advanced=null,bool? reduceMotion=null)
    {
        if(_modeVm==null || _syncingInterfaceControls)return;
        var vm=_modeVm;
        bool saved=await vm.SetInterfacePreferenceAsync(advanced,reduceMotion);
        if(!ReferenceEquals(vm,_modeVm))return;
        InterfaceSaveError.Visibility=saved?Visibility.Collapsed:Visibility.Visible;
        SyncInterfaceControls();
    }
    private async void SettingsMode_Changed(object sender,SelectionChangedEventArgs args)
    {
        if(_modeVm==null || _syncingInterfaceControls || AdvancedModePicker.SelectedIndex is not (0 or 1))return;
        await CommitInterfaceControlAsync(advanced:AdvancedModePicker.SelectedIndex==1);
    }
    private async void ReduceMotion_Toggled(object sender,RoutedEventArgs args)
    {
        if(_modeVm==null || _syncingInterfaceControls)return;
        await CommitInterfaceControlAsync(reduceMotion:ReduceMotionToggle.IsOn);
    }
    private async void ShowAdvancedMatches_Click(object sender,RoutedEventArgs args)
        => await CommitInterfaceControlAsync(advanced:true);
}
