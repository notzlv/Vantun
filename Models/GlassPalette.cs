namespace XrayUI.Models;

// Static art direction: an ice-blue edge, diagonal pearl reflection and a quiet teal foot.
// All mixtures retain strong contrast even over a fully black or fully white desktop.
internal static class GlassPalette
{
    internal enum Material { NativeContrast, Opaque, Translucent }
    internal readonly record struct Stop(double Offset, byte R, byte G, byte B, byte A);

    // Without an actual supported backdrop, effects permission or current power state,
    // show the *opaque* design. Unknown contrast yields entirely to native brushes.
    internal static Material Resolve(bool? highContrast,bool supportedBackdrop,bool effects,bool normalPower) =>
        highContrast!=false ? Material.NativeContrast :
        supportedBackdrop && effects && normalPower ? Material.Translucent : Material.Opaque;

    internal static readonly Stop[] Dark = [
        new(0.00, 46, 63, 83, 235), new(.22, 22, 34, 48, 213), new(.39, 35, 46, 65, 229),
        new(.455, 53, 67, 84, 243), new(.51, 33, 46, 62, 233), new(.78, 18, 33, 40, 213),
        new(1.00, 35, 60, 65, 235) ];
    internal static readonly Stop[] Light = [
        new(0.00, 243, 251, 255, 243), new(.22, 210, 231, 245, 225), new(.39, 224, 234, 249, 237),
        new(.455, 254, 254, 255, 250), new(.51, 226, 232, 246, 237), new(.78, 218, 233, 240, 230),
        new(1.00, 228, 245, 241, 242) ];
}
