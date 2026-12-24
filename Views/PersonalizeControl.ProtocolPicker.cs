using Windows.UI;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace XrayUI.Views;

public sealed partial class PersonalizeControl
{
    // One flyout per view, allocated only on an explicit edit, never on navigation.
    private ColorPicker? _protocolPicker;
    private Flyout? _protocolFlyout;
    private string? _colorKey;

    private void EditProtocolColor_Click(object sender,RoutedEventArgs e)
    {
        if (sender is not Button {Tag: string key} b || ViewModel is null) return;
        Color initial;
        switch(key)
        {
            case "Ss": initial=ViewModel.SsColor; break;
            case "Vless": initial=ViewModel.VlessColor; break;
            case "Vmess": initial=ViewModel.VmessColor; break;
            case "Hysteria2": initial=ViewModel.Hysteria2Color; break;
            case "Fallback": initial=ViewModel.FallbackColor; break;
            default:return;
        }
        if(_protocolPicker is null)
        {
            _protocolPicker=new ColorPicker{IsAlphaEnabled=false,IsHexInputVisible=true,IsAlphaTextInputVisible=false,IsMoreButtonVisible=false};
            _protocolFlyout=new Flyout{Placement=FlyoutPlacementMode.Left,Content=_protocolPicker};
            _protocolPicker.ColorChanged+=ProtocolPicker_Changed;
        }
        _colorKey=null;
        _protocolPicker.Color=initial;
        _colorKey=key;
        _protocolFlyout!.ShowAt(b);
    }
    private void ProtocolPicker_Changed(ColorPicker sender,ColorChangedEventArgs args)
    {
        if(_colorKey is null || ViewModel is null)return;
        switch(_colorKey)
        {
            case "Ss": ViewModel.SsColor=args.NewColor;break;
            case "Vless": ViewModel.VlessColor=args.NewColor;break;
            case "Vmess": ViewModel.VmessColor=args.NewColor;break;
            case "Hysteria2": ViewModel.Hysteria2Color=args.NewColor;break;
            case "Fallback": ViewModel.FallbackColor=args.NewColor;break;
        }
    }
#if ZLV_SMOKE_TEST
    internal ColorPicker? MaterializedProtocolPicker=>_protocolPicker;
    internal void CloseProtocolPickerForTest()=>_protocolFlyout?.Hide();
#endif
}
