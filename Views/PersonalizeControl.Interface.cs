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
    // Cache the fixed wrappers, not the deferred editor bodies. Loc resolves text in
    // the process locale; changing the language already requires restarting the app.
    private sealed class FilterSection(FrameworkElement wrapper, string key)
    {
        internal readonly FrameworkElement Wrapper=wrapper;
        internal readonly string Key=key, Category=SettingsSearch.CategoryOf(key);
        internal readonly bool Basic=SettingsSearch.IsBasic(key);
        internal string? SearchText, AdvancedTitle;
        internal bool? Visible;
    }
    private readonly List<FilterSection> _filterSections=[];
    private (string Query,string Category,bool Advanced)? _lastFilter;
    private string? _resultsHeading;
#if ZLV_SMOKE_TEST
    internal int SearchTextsBuilt {get;private set;}
    internal int SettingsFilterPasses {get;private set;}
    internal int SectionVisibilityWrites {get;private set;}
#endif
    private void FilterInterfaceSections()
    {
        if(Sections==null || Search==null || ViewModel==null)return;
        var query=Search.Text.Trim();
        bool searching=query.Length!=0, advanced=ViewModel.AdvancedSettings;
        var category=CategoryItems[_categoryIndex];
        if(_lastFilter is {} last && last.Category==category.Key && last.Advanced==advanced &&
            string.Equals(last.Query,query,StringComparison.OrdinalIgnoreCase)) return;
        bool modeChanged=_lastFilter?.Advanced!=advanced;
        _lastFilter=(query,category.Key,advanced);
        if(_filterSections.Count==0)
            foreach(var element in Sections.Children)
                if(element is FrameworkElement { Tag:string key } section) _filterSections.Add(new(section,key));
        var terms=searching?SettingsSearch.Tokenize(query):Array.Empty<string>();
        SearchScopeHint.Visibility=searching?Visibility.Visible:Visibility.Collapsed;
        CategoryHeading.Text=searching?(_resultsHeading??=Loc.GetString("SettingsCategory_Results")):category.Label;
#if ZLV_SMOKE_TEST
        SettingsFilterPasses++;
#endif
        int visible=0;
        List<string>? advancedMatches=null;
        foreach(var item in _filterSections)
        {
            bool matches=item.Category==category.Key;
            if(searching)
            {
                if(item.SearchText==null)
                {
                    var group=Array.Find(CategoryItems, g=>g.Key==item.Category)!;
                    item.SearchText=Loc.GetString("Search_"+item.Key)+" "+group.Label;
#if ZLV_SMOKE_TEST
                    SearchTextsBuilt++;
#endif
                }
                matches=SettingsSearch.Matches(item.SearchText,terms);
            }
            bool show=matches && (advanced || item.Basic);
            if(show) visible++;
            if(searching && matches && !show)
            {
                item.AdvancedTitle??=Loc.GetString("SettingsMode_Section"+item.Key);
                (advancedMatches??=[]).Add(string.IsNullOrEmpty(item.AdvancedTitle)?item.Key:item.AdvancedTitle);
            }
            if(item.Visible!=show || modeChanged) Deferred.Update(item.Key,show,advanced);
            if(item.Visible!=show)
            {
                var v=show?Visibility.Visible:Visibility.Collapsed;
                if(item.Wrapper.Visibility!=v)
                {
                    item.Wrapper.Visibility=v;
#if ZLV_SMOKE_TEST
                    SectionVisibilityWrites++;
#endif
                }
                item.Visible=show;
            }
        }
        AdvancedMatches.Visibility=advancedMatches==null?Visibility.Collapsed:Visibility.Visible;
        AdvancedMatchesText.Text=advancedMatches==null?"":Loc.Format("SettingsMode_FoundAdvanced",string.Join(", ",advancedMatches));
        NoMatches.Visibility=visible==0 && advancedMatches==null?Visibility.Visible:Visibility.Collapsed;
        if(SettingsScroller.VerticalOffset!=0 || SettingsScroller.HorizontalOffset!=0) SettingsScroller.ScrollTo(0,0);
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
