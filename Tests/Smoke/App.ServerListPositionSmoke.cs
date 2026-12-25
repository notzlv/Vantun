#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private static async Task VerifyServerListPositionAsync(ServerListControl view,ListView list,ServerEntry[] rows,Func<Task> settle,string log)
    {
        var vm=view.ViewModel;
        var scroller=view.SmokeScrollHost ?? throw new InvalidOperationException("Missing list ScrollViewer.");
        var panel=(ItemsStackPanel)list.ItemsPanelRoot;
        void Check(bool condition,string step)
        {
            if(!condition)throw new InvalidOperationException($"List scroll {step}, first={panel.FirstVisibleIndex}, px={scroller.VerticalOffset:0.##}.");
        }
        async Task Idle() {await settle();await Task.Delay(60);await settle();}
        await Idle();
        Check(ReferenceEquals(list.SelectedItem,rows[80]) && panel.FirstVisibleIndex==0 && scroller.VerticalOffset<1,"restored selection before load must not reveal");
        vm.SelectedServer=rows[64];await Idle();
        Check(panel.FirstVisibleIndex==0,"ordinary deep selection must not reveal");
        scroller.ChangeView(null,Math.Min(1107,scroller.ScrollableHeight/2),null,true);await Idle();
        double before=scroller.VerticalOffset;int first=panel.FirstVisibleIndex;
        Check(first>1 && before>100,"fixture did not actually scroll");
        vm.SelectedServer=rows[first+1];rows[first+1].LatencyMs=42;await Idle();
        Check(Math.Abs(scroller.VerticalOffset-before)<1,"selecting/pinging visible row moved viewport");
        // Simulate refresh with a new instance of an unchanged row; keep the partial row offset.
        // Read real row coordinates relative to the fixed ListView viewport (not the
        // virtual items panel or numeric scroll thumb). The native extent is estimated.
        double RowTop(int index) => list.ContainerFromIndex(index) is FrameworkElement fe
            ? fe.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point()).Y : double.NaN;
        var original=rows[first]; double beforeY=RowTop(first);
        File.AppendAllText(log,$"List refresh baseline: id={original.Id}, first={first}, rowY={beforeY:0.##}, offset={before:0.##}, extent={scroller.ExtentHeight:0.##}.\n");
        vm.Servers[first]=new ServerEntry{Id=original.Id,Name=original.Name,Protocol=original.Protocol,Host=original.Host,Port=original.Port};
        await Idle();
        int after=panel.FirstVisibleIndex;double afterY=RowTop(first);
        var shown=after>=0 && after<list.Items.Count ? (list.Items[after] as ServerEntry)?.Id : null;
        File.AppendAllText(log,$"List refresh result: id={shown}, first={after}, rowY={afterY:0.##}, offset={scroller.VerticalOffset:0.##}, extent={scroller.ExtentHeight:0.##}.\n");
        Check(shown==original.Id && Math.Abs(afterY-beforeY)<2,"same-ID replacement moved the visible server or its clipped edge");
        vm.Servers[first]=original;await Idle();
        vm.SearchQuery="Row";await Idle(); // same projection; no collection Reset
        Check(panel.FirstVisibleIndex==0 && scroller.VerticalOffset<1,"new search must open at top even with identical projection");
        vm.RevealServer(rows[80]);await Idle();
        int target=list.Items.IndexOf(rows[80]);
        Check(panel.FirstVisibleIndex<=target && panel.LastVisibleIndex>=target && ReferenceEquals(list.SelectedItem,rows[80]),"explicit reveal lost");
        var fav=vm.GroupChips.Single(c=>c.Kind==ServerGroupChip.ChipKind.Favorites);
        var all=vm.GroupChips.Single(c=>c.Kind==ServerGroupChip.ChipKind.All);
        vm.SelectedChip=fav;await Idle();vm.SelectedChip=all;await Idle();
        Check(panel.FirstVisibleIndex==0 && scroller.VerticalOffset<1,"group switch reused old offset");
        vm.SelectedServer=null;list.SelectedItems.Clear();await Idle();
        File.AppendAllText(log,$"PASS list scroll: restored offscreen selection at top; manual offset {before:0.##} DIP retained after selection/ping; visible ID and clipped edge retained after same-ID refresh; search and group at top; explicit reveal reached index {target}.\n");
    }
}
#endif
