#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Use real recycled ListViewItems with synthetic server objects only.
    private static async Task VerifyRowSelectionFramesAsync(Grid host, ServerListControl view, ListView list,
        ServerEntry[] rows, Func<Task> settle, string log)
    {
        static T? Find<T>(DependencyObject obj, string? name=null) where T:FrameworkElement
        {
            if(obj is T match && (name==null || match.Name==name)) return match;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                if(Find<T>(VisualTreeHelper.GetChild(obj,i), name) is { } child) return child;
            return null;
        }
        static Rect Bounds(FrameworkElement element,FrameworkElement reference) => element.TransformToVisual(reference)
            .TransformBounds(new Rect(0,0,element.ActualWidth,element.ActualHeight));
        static bool Close(double a,double b)=>Math.Abs(a-b)<0.6;
        static void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        ListViewItem Row(int i)=>(ListViewItem)(list.ContainerFromItem(rows[i]) ?? throw new InvalidOperationException("Missing visible fixture row"));
        (Rect Frame,Rect Content) Geometry(ListViewItem item)
        {
            var presenter=Find<ListViewItemPresenter>(item) ?? throw new InvalidOperationException("Native presenter was replaced");
            var hit=Find<Grid>(presenter,"ServerRowHitSurface") ?? throw new InvalidOperationException("Missing hit surface");
            Check(item.Padding==new Thickness(0) && item.Margin==new Thickness(0,2,0,2) && item.UseSystemFocusVisuals,
                "Container inset or native focus was replaced.");
            Check(presenter.CornerRadius.TopLeft==8 && presenter.CornerRadius.BottomRight==8 &&
                presenter.PointerOverBackground!=null && presenter.SelectedBackground!=null, "Missing shared rounded native state surface.");
            Check(hit.Children.Count==1 && hit.Children[0] is StackPanel && hit.Padding.Left==16 && hit.Padding.Right==12,
                "Unexpected nested card, offsets or drawing surface.");
            var panel=list.ItemsPanelRoot ?? throw new InvalidOperationException("Missing items panel.");
            // Geometry belongs to the scrollable rows, not their viewport. A legitimate
            // ScrollIntoView/focus changes viewport Y without moving content in the row.
            var frame=Bounds(presenter,panel); var content=Bounds(hit,panel);
            Check(frame.Width>100 && frame.Height>25 && content.Width>100 && content.Height>25 &&
                content.X>=frame.X-0.6 && content.Right<=frame.Right+0.6,
                "Row hit target does not fit its presenter.");
            return(frame,content);
        }
        static void Same((Rect Frame,Rect Content) a,(Rect Frame,Rect Content) b)
        {
            foreach(var pair in new[]{(a.Frame,b.Frame),(a.Content,b.Content)})
                Check(Close(pair.Item1.X,pair.Item2.X) && Close(pair.Item1.Y,pair.Item2.Y) &&
                      Close(pair.Item1.Width,pair.Item2.Width) && Close(pair.Item1.Height,pair.Item2.Height),
                      $"Selection, pointer-over or focus changed the row bounds: before frame={a.Frame} content={a.Content}; after frame={b.Frame} content={b.Content}.");
        }
        async Task<byte[]> Frame(FrameworkElement target, string? filename=null)
        {
            await settle();await Task.Delay(165);
            var bmp=new RenderTargetBitmap();await bmp.RenderAsync(target);
            var buf=await bmp.GetPixelsAsync();byte[] pixels=new byte[buf.Length];
            using(var reader=DataReader.FromBuffer(buf))reader.ReadBytes(pixels);
            if(filename!=null)
            {
                string dest=Path.Combine(AppContext.BaseDirectory,filename);
                File.WriteAllBytes(dest,Array.Empty<byte>());
                var file=await StorageFile.GetFileFromPathAsync(dest);
                using var stream=await file.OpenAsync(FileAccessMode.ReadWrite);
                var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bmp.PixelWidth,
                    (uint)bmp.PixelHeight,96,96,pixels);await encoder.FlushAsync();
            }
            return pixels;
        }
        var original=host.RequestedTheme; var oldBg=host.Background; bool oldActive=rows[0].IsActive;
        try
        {
            host.RequestedTheme=ElementTheme.Dark;
            host.Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,32,32,32));
            rows[0].IsActive=true;
            // Exercise the real one-shot startup reveal before sampling. The first
            // selection intentionally scrolls to the leading edge, independently of hover.
            view.ViewModel.SelectedServer=rows[0];await settle();
            view.ViewModel.SelectedServer=null;list.SelectedItems.Clear();await settle();
            var idle=Row(1);var active=Row(0);
            var a=Geometry(active);var b=Geometry(idle);
            Check(Close(a.Frame.X,b.Frame.X) && Close(a.Frame.Width,b.Frame.Width) &&
                  Close(a.Content.X,b.Content.X) && Close(a.Content.Width,b.Content.Width) &&
                  Close(b.Frame.Y-a.Frame.Bottom,4),
                  "Neighboring rows have different horizontal bounds or an uneven gap.");
            var normal=await Frame(idle);
            File.AppendAllText(log,$"Row baseline relative to items panel: active={a.Frame}, idle={b.Frame}, content={b.Content}.\n");
            view.ViewModel.SelectedServer=rows[1];await settle();
            Check(Row(1).IsSelected && !Row(0).IsSelected && rows[0].IsActive && !rows[1].IsActive,
                "Selecting a row changed the active server.");
            var activeBadge=Find<Border>(active,"ServerRowActiveBadge");
            var selectedBadge=Find<Border>(idle,"ServerRowActiveBadge");
            Check(activeBadge?.Visibility==Visibility.Visible && selectedBadge?.Visibility==Visibility.Collapsed,
                "Selected and active server badges got mixed up.");
            Same(b,Geometry(idle));
            var selected=await Frame(idle);Check(!normal.SequenceEqual(selected),"Selected row did not paint differently.");
            await Frame(list,"row-selected-dark.png");
            // Native ListViewItem can handle states internally rather than exposing VSM groups.
            // Never inject a pointer or move the real user's mouse in a smoke test.
            var before=await Frame(active);
            bool vsm=VisualStateManager.GoToState(active,"PointerOver",false);
            var over=await Frame(active);
            Same(a,Geometry(active));
            if(vsm && !before.SequenceEqual(over)) await Frame(list,"row-hover-dark.png");
            File.AppendAllText(log,"Row hover: "+(vsm && !before.SequenceEqual(over)?"native pointer-over state rendered":"native presenter retained; physical pointer not injected")+".\n");
            VisualStateManager.GoToState(active,"Normal",false);
            list.SelectedItems.Add(rows[2]);await settle();
            Check(list.SelectedItems.Count==2 && Row(1).IsSelected && Row(2).IsSelected,"Extended selection lost.");
            Same(b,Geometry(idle));
            bool focused=idle.Focus(FocusState.Keyboard);await settle();
            Check(idle.UseSystemFocusVisuals,"Native keyboard focus visuals disabled.");
            host.RequestedTheme=ElementTheme.Light;
            host.Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,247,247,247));
            await Frame(list,"row-multiple-light.png");
            Same(b,Geometry(idle));
            File.AppendAllText(log,$"PASS row geometry: one native selection/hover/focus surface, radius 8; {a.Frame.Width:0.#} DIP width, {b.Frame.Y-a.Frame.Bottom:0.#} DIP gap; stable content bounds, separate active badge, extended selection. Keyboard focus requested={focused}, actual={idle.FocusState}.\n");
        }
        finally
        {
            rows[0].IsActive=oldActive;view.ViewModel.SelectedServer=null;list.SelectedItems.Clear();
            host.RequestedTheme=original;host.Background=oldBg;await settle();
        }
    }
}
#endif
