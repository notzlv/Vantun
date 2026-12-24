using System;
using System.Linq;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.ViewModels;

namespace XrayUI.Views;

public sealed partial class ServerListControl
{
    private void ListHeaderSizeChanged(object sender,SizeChangedEventArgs e)
    {
        if(BtnAdd==null) return;
        bool narrow=e.NewSize.Width<260;
        Grid.SetRow(BtnAdd,narrow?1:0);
        Grid.SetColumn(BtnAdd,narrow?0:1);
        Grid.SetColumnSpan(BtnAdd,narrow?2:1);
        BtnAdd.HorizontalAlignment=HorizontalAlignment.Right;
    }

    // Native controls/assets only; the tabs are a projection of the existing group
    // state, not a second list or a second saved preference.
    public static Visibility AllScopeVisibility(ServerGroupChip? chip) =>
        chip is null || chip.Kind == ServerGroupChip.ChipKind.All ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility FavoritesScopeVisibility(ServerGroupChip? chip) =>
        chip?.Kind == ServerGroupChip.ChipKind.Favorites ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility SubscriptionsScopeVisibility(ServerGroupChip? chip) =>
        chip?.Kind is ServerGroupChip.ChipKind.Subscription or ServerGroupChip.ChipKind.Ungrouped ? Visibility.Visible : Visibility.Collapsed;
    private static string Status(Visibility value) => value==Visibility.Visible ? Loc.GetString("PreviewList_Selected") : string.Empty;
    public static string AllScopeStatus(ServerGroupChip? chip) => Status(AllScopeVisibility(chip));
    public static string FavoritesScopeStatus(ServerGroupChip? chip) => Status(FavoritesScopeVisibility(chip));
    public static string SubscriptionsScopeStatus(ServerGroupChip? chip) => Status(SubscriptionsScopeVisibility(chip));
    public static string SubscriptionScopeCaption(ServerGroupChip? chip) =>
        SubscriptionsScopeVisibility(chip)==Visibility.Visible ? chip!.DisplayName : Loc.GetString("PreviewList_Subscriptions");
    public static string SubscriptionScopeName(ServerGroupChip? chip) => SubscriptionsScopeVisibility(chip)==Visibility.Visible
        ? Loc.Format("PreviewList_SubscriptionScope",chip!.DisplayName) : Loc.GetString("PreviewList_Subscriptions");
    public static string RowActionName(string? name) => Loc.Format("PreviewList_RowActions",name ?? "");
    public static Visibility ListEmptyVisibility(int count) => count==0 ? Visibility.Visible : Visibility.Collapsed;
    public static string ListEmptyHint(ServerGroupChip? chip, string? query) => Loc.GetString(!string.IsNullOrWhiteSpace(query)
        ? "PreviewList_NoMatches" : chip?.Kind==ServerGroupChip.ChipKind.Favorites ? "PreviewList_NoFavorites" :
            SubscriptionsScopeVisibility(chip)==Visibility.Visible ? "PreviewList_EmptyGroup" : "PreviewList_NoServers");

    private void ScopeAll_Click(object sender,RoutedEventArgs e) => ChooseScope(ServerGroupChip.ChipKind.All);
    private void ScopeFavorites_Click(object sender,RoutedEventArgs e) => ChooseScope(ServerGroupChip.ChipKind.Favorites);
    private void ChooseScope(ServerGroupChip.ChipKind kind,string? id=null)
    {
        var chip=ViewModel.GroupChips.FirstOrDefault(c=>c.Kind==kind &&
            (kind!=ServerGroupChip.ChipKind.Subscription || c.SubscriptionId==id));
        if(chip==null) return; // subscription could be removed while flyout is open
        ViewModel.SelectedChip=chip;
        var q=ViewModel.SearchQuery?.Trim();
        ServerSearchBox.ItemsSource=string.IsNullOrEmpty(q) ? null : ViewModel.SearchServers(q);
    }

    private MenuFlyout BuildSubscriptionScopes()
    {
        var menu=new MenuFlyout();
        foreach (var chip in ViewModel.GroupChips.Where(c=>c.Kind is ServerGroupChip.ChipKind.Subscription or ServerGroupChip.ChipKind.Ungrouped))
        {
            var item=new MenuFlyoutItem{Text=chip.DisplayName, Tag=chip.SubscriptionId};
            if(ReferenceEquals(chip,ViewModel.SelectedChip))
            {
                item.Icon=new FontIcon{Glyph="\uE73E"};
                AutomationProperties.SetItemStatus(item,Loc.GetString("PreviewList_Selected"));
            }
            var kind=chip.Kind; var id=chip.SubscriptionId;
            item.Click+=(_,_)=>ChooseScope(kind,id);
            menu.Items.Add(item);
        }
        if(menu.Items.Count>0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem{Text=Loc.GetString("Subscription_DialogTitle_Manage"),
            Command=ViewModel.OpenSubscriptionsCommand, Icon=new FontIcon{Glyph="\uE713"}});
        return menu;
    }

    private void ScopeSubscriptions_Click(object sender,RoutedEventArgs e) => BuildSubscriptionScopes().ShowAt(ScopeSubscriptionsButton);

    // In Extended selection, a menu on a selected row offers a clearly marked bulk
    // operation. A menu on any different row first selects ONLY that row. Neither
    // action calls the connection/switch command. Check identity again at invocation.
    private void RowMore_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {DataContext:ServerEntry row} button || !ViewModel.VisibleServers.Contains(row))return;
        if(ServersListView.SelectedItems.Count>1 && ServersListView.SelectedItems.Contains(row))
        {
            var targets=ServersListView.SelectedItems.OfType<ServerEntry>().ToArray();
            var menu=new MenuFlyout();
            var del=CreateMenuItem(Loc.Format("PreviewList_DeleteSelected",targets.Length),"\uE74D");
            del.IsEnabled=ViewModel.CanRemoveSelectedServer;
            del.Click+=(_,_)=>{
                if(ViewModel.CanRemoveSelectedServer && ServersListView.SelectedItems.Count==targets.Length &&
                   ServersListView.SelectedItems.OfType<ServerEntry>().SequenceEqual(targets))
                    ViewModel.RemoveServerCommand.Execute(null);
            };
            menu.Items.Add(del);menu.ShowAt(button);return;
        }
        if(!ReferenceEquals(ServersListView.SelectedItem,row) || ServersListView.SelectedItems.Count!=1)
        {
            ServersListView.SelectedItems.Clear(); ServersListView.SelectedItem=row;
        }
        if(ReferenceEquals(ViewModel.SelectedServer,row) && !ViewModel.HasMultipleSelectedServers)
            CreateSelectedServerContextFlyout().ShowAt(button);
    }

    private void RowMore_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => e.Handled=true;
    private static bool IsButtonOrigin(DependencyObject? source, FrameworkElement stop)
    {
        for(var item=source;item!=null && !ReferenceEquals(item,stop);item=VisualTreeHelper.GetParent(item))
            if(item is Button) return true;
        return false;
    }

#if ZLV_SMOKE_TEST
    internal void ExercisePreviewScopes()
    {
        var old=ViewModel.SelectedChip; var original=ViewModel.SelectedServer;
        var fav=ViewModel.GroupChips.Single(c=>c.Kind==ServerGroupChip.ChipKind.Favorites);
        try
        {
            ChooseScope(ServerGroupChip.ChipKind.Favorites);
            if(!ReferenceEquals(fav,ViewModel.SelectedChip) || ViewModel.VisibleServers.Any(s=>!s.IsFavorite))throw new InvalidOperationException("Favorites scope failed.");
            ViewModel.SearchQuery="Demo";
            if(!ReferenceEquals(fav,ViewModel.SelectedChip) || ViewModel.SearchServers("Demo").Any(s=>!s.IsFavorite))throw new InvalidOperationException("Search escaped scope.");
            ViewModel.SearchQuery="";
            var menu=BuildSubscriptionScopes();
            if(menu.Items.OfType<MenuFlyoutItem>().All(i=>!ReferenceEquals(i.Command,ViewModel.OpenSubscriptionsCommand)))throw new InvalidOperationException("Subscription management action missing.");
            ChooseScope(ServerGroupChip.ChipKind.All);
            if(ViewModel.SelectedChip?.Kind!=ServerGroupChip.ChipKind.All || ViewModel.IsProxyRunning)throw new InvalidOperationException("Scope activated VPN or failed to switch.");
        }
        finally {ViewModel.SearchQuery="";ViewModel.SelectedChip=old;ViewModel.SelectedServer=original;}
    }
#endif
}