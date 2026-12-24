namespace XrayUI.Helpers;

// Per-user preference complements (never overrides) the Windows accessibility setting.
// Read at the point an animation would start, not only when the view is created.
internal static class MotionPolicy
{
    internal static bool ReduceMotion { get; set; }
    internal static bool Allow(bool systemAnimationsEnabled) => systemAnimationsEnabled && !ReduceMotion;
}
