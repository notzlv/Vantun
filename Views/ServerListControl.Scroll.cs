using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using XrayUI.Models;

namespace XrayUI.Views;

public sealed partial class ServerListControl
{
    // Startup selection and navigation are different: restoring a saved selection must
    // not reveal it. Only an explicit search choice / jump-list action reveals a row.
    private ServerListViewModel? _scrollVm;
    private ScrollViewer? _scrollHost;
#if ZLV_SMOKE_TEST
    internal ScrollViewer? SmokeScrollHost=>_scrollHost;
#endif
    private bool _viewportOpened;
    private (ServerGroupChip.ChipKind?,string?,string) _listScope;
    private sealed record Position(string? Row, int Index, double RowY, double Offset);
    private Position? _pendingPosition;
    private uint _viewportGeneration;
    private static readonly Position Top = new(null,0,0,0);

    private (ServerGroupChip.ChipKind?,string?,string) CurrentScope() =>
        (ViewModel.SelectedChip?.Kind ?? ServerGroupChip.ChipKind.All,
         ViewModel.SelectedChip?.SubscriptionId, (ViewModel.SearchQuery ?? "").Trim());

    private static ScrollViewer? FindListViewer(DependencyObject root)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var c=VisualTreeHelper.GetChild(root,i);
            if(c is ScrollViewer viewer) return viewer;
            if(c is not ItemsPresenter && FindListViewer(c) is {} child) return child;
        }
        return null;
    }

    private void ServersListView_Loaded(object sender,RoutedEventArgs e)
    {
        if(_scrollVm!=null) DisconnectScroll();
        _scrollVm=ViewModel;
        _scrollHost=FindListViewer(ServersListView);
        _scrollVm.RevealSelectionRequested+=OnRevealSelectionRequested;
        _scrollVm.VisibleResetStarting+=CaptureVisibleAnchor;
        _scrollVm.VisibleResetFinished+=RestoreVisibleList;
        _scrollVm.PropertyChanged+=ScrollContextChanged;
        // Cancel any queued restoration before the user's wheel, thumb, touch or key
        // gesture takes over. Never consume the event: native keyboard scrolling stays native.
        ServersListView.AddHandler(UIElement.PointerWheelChangedEvent,new PointerEventHandler(ScrollPointerInput),true);
        ServersListView.AddHandler(UIElement.PointerPressedEvent,new PointerEventHandler(ScrollPointerInput),true);
        ServersListView.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler(ScrollKeyInput),true);
        Unloaded-=OnControlUnloaded; Unloaded+=OnControlUnloaded;
        var scope=CurrentScope();
        if(!_viewportOpened || scope!=_listScope)
        {
            _viewportOpened=true; _listScope=scope; QueuePosition(Top);
        }
    }
    private void OnControlUnloaded(object sender,RoutedEventArgs e)=>DisconnectScroll();
    private void DisconnectScroll()
    {
        if(_scrollVm==null) return;
        _scrollVm.RevealSelectionRequested-=OnRevealSelectionRequested;
        _scrollVm.VisibleResetStarting-=CaptureVisibleAnchor;
        _scrollVm.VisibleResetFinished-=RestoreVisibleList;
        _scrollVm.PropertyChanged-=ScrollContextChanged;
        ServersListView.RemoveHandler(UIElement.PointerWheelChangedEvent,new PointerEventHandler(ScrollPointerInput));
        ServersListView.RemoveHandler(UIElement.PointerPressedEvent,new PointerEventHandler(ScrollPointerInput));
        ServersListView.RemoveHandler(UIElement.KeyDownEvent,new KeyEventHandler(ScrollKeyInput));
        CancelPending(); _scrollVm=null;_scrollHost=null;
    }
    private void CancelPending(){ ++_viewportGeneration; _pendingPosition=null; }
    private void ScrollPointerInput(object sender,PointerRoutedEventArgs e)=>CancelPending();
    private void ScrollKeyInput(object sender,KeyRoutedEventArgs e)=>CancelPending();
    private void ScrollContextChanged(object? sender,PropertyChangedEventArgs args)
    {
        if(args.PropertyName is not (nameof(ServerListViewModel.SelectedChip) or nameof(ServerListViewModel.SearchQuery)))return;
        if(ViewModel.SelectedChip==null)return; // transient during group rebuild
        var scope=CurrentScope();if(scope==_listScope)return;
        _listScope=scope; QueuePosition(Top);
    }

    private void CaptureVisibleAnchor()
    {
        // A chain of resets in one dispatcher turn retains the last *displayed* anchor,
        // not an intermediate null/recycled container.
        ++_viewportGeneration;
        var scope=CurrentScope();
        if(scope!=_listScope) { _listScope=scope;_pendingPosition=Top;return; }
        if(_pendingPosition!=null)return;
        var list=ServersListView;
        var viewer=_scrollHost??=FindListViewer(list);
        if(viewer==null || viewer.VerticalOffset<.5){_pendingPosition=Top;return;}
        int i=list.ItemsPanelRoot is ItemsStackPanel p?p.FirstVisibleIndex:-1;
        if(i>=0 && i<list.Items.Count && list.Items[i] is ServerEntry row && list.ContainerFromIndex(i) is FrameworkElement fe)
        {
            double y=fe.TransformToVisual(viewer).TransformPoint(new Point()).Y;
            _pendingPosition=new(row.Id,i,y,viewer.VerticalOffset);
        }
        else _pendingPosition=new(null,-1,0,viewer.VerticalOffset);
    }

    private void RestoreVisibleList(IReadOnlyList<ServerEntry> kept)
    {
        var list=ServersListView;
        if(kept.Count<=1)list.SelectedItem=kept.Count==0?null:kept[0];
        else {list.SelectedItems.Clear();foreach(var row in kept)list.SelectedItems.Add(row);}
        if(_pendingPosition is {} pos) QueuePosition(pos);
    }

    private void QueuePosition(Position position)
    {
        _pendingPosition=position;uint gen=++_viewportGeneration;
        var list=ServersListView;
        list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,()=>
        {
            if(gen!=_viewportGeneration || !list.IsLoaded)return;
            _pendingPosition=null;
            var viewer=_scrollHost??=FindListViewer(list);if(viewer==null)return;
            void SetOffset(double offset)
            {
                offset=Math.Clamp(offset,0,viewer.ScrollableHeight);
                if(Math.Abs(viewer.VerticalOffset-offset)>.5)viewer.ChangeView(null,offset,null,true);
            }
            if(position.Row==null){SetOffset(position.Offset);return;}
            var row=position.Index>=0 && position.Index<list.Items.Count && list.Items[position.Index] is ServerEntry at && at.Id==position.Row
                ? at : ViewModel.VisibleServers.FirstOrDefault(r=>r.Id==position.Row);
            if(row==null){SetOffset(position.Offset);return;} // anchor gone: nearest valid position
            // The virtual extent is an *estimate*, not a stable coordinate space. After
            // a Reset the same on-screen pixel can legitimately have a different offset.
            // Leave native KeepItemsInView in charge of realization. Measure the actual
            // anchor in the viewport and correct only the visible discrepancy.
            void Align()
            {
                if(gen!=_viewportGeneration || !list.IsLoaded || list.ContainerFromItem(row) is not FrameworkElement fe)return;
                double y=fe.TransformToVisual(viewer).TransformPoint(new Point()).Y;
                SetOffset(viewer.VerticalOffset+y-position.RowY);
            }
            list.UpdateLayout();
            if(list.ContainerFromItem(row) is not FrameworkElement)
            {
                list.ScrollIntoView(row,ScrollIntoViewAlignment.Leading);
                list.UpdateLayout();
            }
            Align();
            // One finite post-layout reconciliation: native re-estimation may finish
            // after the first adjustment. Never correct after intervening user input,
            // a newer query, explicit reveal, reset or unloading; no recurring loop.
            list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,()=>
            {
                if(gen!=_viewportGeneration || !list.IsLoaded)return;
                list.UpdateLayout(); Align();
            });
        });
    }

    private void OnRevealSelectionRequested(object? sender,EventArgs e)
    {
        if(ViewModel.SelectedServer is {} selected)QueueExplicitReveal(selected);
    }
    private void QueueExplicitReveal(ServerEntry selected)
    {
        CancelPending();uint gen=_viewportGeneration;var list=ServersListView;
        list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,()=>
        {
            if(gen==_viewportGeneration && list.IsLoaded && ReferenceEquals(ViewModel.SelectedServer,selected) && list.Items.Contains(selected))
                list.ScrollIntoView(selected,ScrollIntoViewAlignment.Default);
        });
    }
    private void ServersListView_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(ViewModel==null || ViewModel.IsResettingVisible)return;
        ViewModel.SetSelectedServers(ServersListView.SelectedItems.OfType<ServerEntry>().ToArray());
    }
}
