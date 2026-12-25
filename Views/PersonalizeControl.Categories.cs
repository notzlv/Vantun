using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI.Xaml.Controls.Primitives;
using XrayUI.Helpers;
using XrayUI.Services;

namespace XrayUI.Views;

public sealed partial class SettingsCategoryItem(string key,string glyph)
{
    public string Key { get; } = key;
    public string Glyph { get; } = glyph;
    public string Label { get; } = Loc.GetString("SettingsCategory_"+key);
    public override string ToString() => Label;
}

// x:Load observes only individual section availability. Never enumerate servers here.
// Cache visited controls for keyboard/edit state; release advanced bodies on returning to Basic.
public sealed partial class SettingsDeferredSections : INotifyPropertyChanged
{
    private readonly HashSet<string> _ready = new(StringComparer.Ordinal);
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Update(string key,bool visible,bool advanced)
    {
        bool changed=visible ? _ready.Add(key) : !advanced && !SettingsSearch.IsBasic(key) && _ready.Remove(key);
        if(changed) PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(key));
    }
    public bool Recovery => _ready.Contains(nameof(Recovery));
    public bool Subscriptions => _ready.Contains(nameof(Subscriptions));
    public bool SecuritySummary => _ready.Contains(nameof(SecuritySummary));
    public bool Tun => _ready.Contains(nameof(Tun));
    public bool Proxy => _ready.Contains(nameof(Proxy));
    public bool Routing => _ready.Contains(nameof(Routing));
    public bool Updates => _ready.Contains(nameof(Updates));
    public bool Notify => _ready.Contains(nameof(Notify));
    public bool Motion => _ready.Contains(nameof(Motion));
    public bool Theme => _ready.Contains(nameof(Theme));
    public bool Language => _ready.Contains(nameof(Language));
    public bool Start => _ready.Contains(nameof(Start));
    public bool Display => _ready.Contains(nameof(Display));
    public bool PingMethod => _ready.Contains(nameof(PingMethod));
    public bool TunAdvanced => _ready.Contains(nameof(TunAdvanced));
    public bool Port => _ready.Contains(nameof(Port));
    public bool Rules => _ready.Contains(nameof(Rules));
    public bool Dns => _ready.Contains(nameof(Dns));
    public bool Profile => _ready.Contains(nameof(Profile));
    public bool Maintenance => _ready.Contains(nameof(Maintenance));
    public bool Usage => _ready.Contains(nameof(Usage));
    public bool Log => _ready.Contains(nameof(Log));
    public bool Colors => _ready.Contains(nameof(Colors));
    public bool Backdrop => _ready.Contains(nameof(Backdrop));
    public bool Hotkeys => _ready.Contains(nameof(Hotkeys));
    public bool Data => _ready.Contains(nameof(Data));
}

public sealed partial class PersonalizeControl
{
    public SettingsDeferredSections Deferred { get; } = new();
    public SettingsCategoryItem[] CategoryItems { get; } =
    [
        new("Connection","\uE774"), new("Appearance","\uE790"),
        new("Subscriptions","\uE71B"), new("Security","\uEA18"), new("More","\uE713")
    ];
    public string CategoryLabel => Loc.GetString("SettingsCategory_Label");
    private readonly NavigationReveal _categoryReveal=new();
#if ZLV_SMOKE_TEST
    internal NavigationReveal CategoryReveal=>_categoryReveal;
#endif
    private int _categoryIndex;
    private bool _syncCategories;
    private (bool Wide, bool Tiny)? _lastLayout;
    private void SettingsSizeChanged(object sender,SizeChangedEventArgs e) => LayoutCategories(e.NewSize.Width);
    private void LayoutCategories(double width)
    {
        if(width<=0 || CategoryRail==null || CategoryPicker==null) return;
        bool wide=width>=740, tiny=width<345;
        if(_lastLayout==(wide,tiny)) return;
        var focused=XamlRoot==null?null:Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot);
        bool moveFocus=wide ? ReferenceEquals(focused,CategoryPicker) : focused is ListViewItem item && CategoryRail.ContainerFromItem(item.Content)==item;
        _lastLayout=(wide,tiny);
        CategoryRail.Visibility=wide?Visibility.Visible:Visibility.Collapsed;
        CategoryHeading.Visibility=wide?Visibility.Visible:Visibility.Collapsed;
        CategoryPicker.Visibility=wide?Visibility.Collapsed:Visibility.Visible;
        Grid.SetRow(AdvancedModePicker,tiny?1:0);
        Grid.SetColumn(AdvancedModePicker,tiny?0:1);
        Grid.SetColumnSpan(AdvancedModePicker,tiny?2:1);
        Grid.SetColumnSpan(CategoryPicker,tiny?2:1);
        Grid.SetRow(Search,tiny?1:0);
        Grid.SetColumn(Search,tiny?0:1);Grid.SetColumnSpan(Search,tiny?2:1);
        if(moveFocus)(wide?(Microsoft.UI.Xaml.Controls.Control)CategoryRail:CategoryPicker).Focus(FocusState.Programmatic);
    }
    private void InitializeCategoryNavigation()
    {
        _syncCategories=true;
        try { CategoryRail.SelectedIndex=CategoryPicker.SelectedIndex=_categoryIndex; }
        finally { _syncCategories=false; }
        // FilterInterfaceSections owns the heading, including global search.
        LayoutCategories(ActualWidth);
    }
    private void CategoryChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_syncCategories || _modeVm==null || sender is not Selector select ||
           select.SelectedIndex<0 || select.SelectedIndex>=CategoryItems.Length) return;
        bool changed=_categoryIndex!=select.SelectedIndex;
        _categoryIndex=select.SelectedIndex;
        InitializeCategoryNavigation();
        // Choosing a section intentionally exits global search; typing never resets selection.
        if(Search.Text.Length!=0) Search.Text=string.Empty;
        else FilterInterfaceSections();
        if(changed && IsLoaded) _categoryReveal.Enter(SettingsScroller);
    }
    private void MotionBodyLoaded(object sender,RoutedEventArgs e)=>SyncInterfaceControls();
    public string LanPreferenceText(bool allowed)=>Loc.GetString(allowed?"SettingsCategory_LanAllowed":"SettingsCategory_LanOff");
}