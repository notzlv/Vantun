namespace XrayUI.Helpers;

// Per-user preference complements (never overrides) the Windows accessibility setting.
// Read at the point an animation would start, not only when the view is created.
internal static class MotionPolicy
{
    private static bool _reduceMotion;
    internal static event System.Action? Changed;
    internal static bool ReduceMotion
    {
        get => _reduceMotion;
        set { if(_reduceMotion==value)return; _reduceMotion=value; Changed?.Invoke(); }
    }
    internal static bool CanRender(bool visible,bool minimized,bool hidden) => visible && !minimized && !hidden;
    internal static bool Allow(bool systemAnimationsEnabled) => systemAnimationsEnabled && !ReduceMotion;
}
