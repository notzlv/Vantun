using XrayUI.Helpers;

namespace XrayUI.ViewModels;

public partial class PersonalizeViewModel
{
    internal void SavePalette(XrayUI.Models.AppSettings settings) => settings.WindowPaletteSetting = WindowPalette.Current;

    [ObservableProperty]
    public partial int SelectedPaletteIndex { get; set; }
    partial void OnSelectedPaletteIndexChanged(int value)
    {
        // ComboBox has no selection while its items/template are being initialized.
        if (value is >= 0 and <= 5) WindowPalette.Select(WindowPalette.FromIndex(value));
    }
}
