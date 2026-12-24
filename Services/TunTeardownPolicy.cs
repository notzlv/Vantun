using System;
using System.Threading.Tasks;

namespace XrayUI.Services;

internal enum TunMarkerDisposition { NoMarker, DiscardUnprovenMarker }

/// <summary>
/// Xray's TUN inbound (including custom JSON) configures Windows; Vantun holds no
/// write receipt for its routes or DNS. The only teardown operations allowed here
/// are stopping the owned child handle and releasing Vantun's own session metadata.
/// A future privileged repair policy needs a separately validated write ledger.
/// </summary>
internal static class TunTeardownPolicy
{
    internal static TunMarkerDisposition Classify(string? legacyHost) =>
        legacyHost is null ? TunMarkerDisposition.NoMarker : TunMarkerDisposition.DiscardUnprovenMarker;

    // The delegate can retire only a value in Vantun's settings. This API has no
    // route/DNS executor, so even hostile text or a real address from an old backup
    // cannot cause a Windows operation. The diagnostic never includes the stored value.
    internal static TunMarkerDisposition RetireLegacyMarker(string? value, Action forgetLocalMarker, Action<string>? log)
    {
        var result = Classify(value);
        if (result == TunMarkerDisposition.NoMarker) return result;
        forgetLocalMarker();
        try { log?.Invoke("[TUN] Discarded legacy session marker. No ownership record; routes and adapter DNS left unchanged."); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[TUN] Diagnostic log unavailable: " + ex.GetType().Name); }
        return result;
    }

    internal static async Task StopThenReleaseAsync(Func<Task> stopOwnedCore, Func<Task> releaseLocalState)
    {
        await stopOwnedCore();
        await releaseLocalState();
    }
}