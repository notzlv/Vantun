using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace XrayUI.Views;

// Style the real vertical part, not a second ScrollBar synchronized by events.
// A template/initial load may replace the part. Apply to each new native viewer
// on list load; do not walk items, subscribe to ViewChanged, or poll the tree.
public sealed partial class ServerScrollRail : DependencyObject
{
    public static readonly DependencyProperty EnabledProperty=DependencyProperty.RegisterAttached(
        "Enabled",typeof(bool),typeof(ServerScrollRail),new PropertyMetadata(false,Changed));
    public static void SetEnabled(DependencyObject target,bool value)=>target.SetValue(EnabledProperty,value);
    public static bool GetEnabled(DependencyObject target)=>(bool)target.GetValue(EnabledProperty);

    private static void Changed(DependencyObject target,DependencyPropertyChangedEventArgs args)
    {
        if(target is not ListView list) return;
        list.Loaded-=Loaded;
        if(args.NewValue is true)
        {
            list.Loaded+=Loaded;
            if(list.IsLoaded) Apply(list);
        }
    }

    private static void Loaded(object sender,RoutedEventArgs args)
    {
        var list=(ListView)sender;
        if(!Apply(list)) list.DispatcherQueue.TryEnqueue(() => { if(list.IsLoaded && GetEnabled(list)) Apply(list); });
    }

    // Native template chrome only: never traverse the ItemsPresenter or its realized rows.
    private static T? Part<T>(DependencyObject root,string name) where T:FrameworkElement
    {
        if(root is T element && element.Name==name) return element;
        if(root is ItemsPresenter or ScrollContentPresenter) return null;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(Part<T>(VisualTreeHelper.GetChild(root,i),name) is {} result) return result;
        return null;
    }
    private static bool Apply(ListView list)
    {
        list.ApplyTemplate();
        if(Part<ScrollViewer>(list,"ScrollViewer") is not {} viewer) return false;
        viewer.ApplyTemplate();
        if(Part<ScrollBar>(viewer,"VerticalScrollBar") is not { Orientation: Orientation.Vertical } bar) return false;
        var style=(Style)list.Resources["ServerVerticalRailStyle"];
        if(!ReferenceEquals(bar.Style,style)) bar.Style=style;
        return true;
    }
}
