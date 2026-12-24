using System;
using System.Threading.Tasks;
using XrayUI.Helpers;

namespace XrayUI.Views;

public sealed partial class ServerListControl
{
    private void ToolbarSizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool narrow = args.NewSize.Width < 248;
        Grid.SetColumn(ToolbarActions, narrow ? 0 : 1);
        Grid.SetRow(ToolbarActions, narrow ? 1 : 0);
        ToolbarActions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        ToolbarActions.Margin = narrow ? new Thickness(0,4,0,0) : new Thickness(0);
    }

    private void TestModeHeadItem_Click(object sender, RoutedEventArgs e) => ViewModel.LatencyTestMode = "head";
    private void TestModeIcmpItem_Click(object sender, RoutedEventArgs e) => ViewModel.LatencyTestMode = "icmp";

#if ZLV_SMOKE_TEST
    // The host can load/capture this real toolbar; the VM check drives the same command as its button,
    // using a synthetic subscription callback. No MainWindow, live subscription or probe is required.
    internal static async Task<ServerListControl> CreateToolbarSmokeAsync() =>
        new ServerListControl { ViewModel = await ServerListViewModel.CreateToolbarSmokeAsync(), IsHitTestVisible = false };
#endif
}
