using System;

namespace XrayUI.Services;

internal static class ProbePathGuard
{
    internal const int Unmeasurable = -3; // Local prerequisite missing, not a failed node.
    internal static bool CanMeasure(bool isTunActive, string? verifiedEgress, string? firstHopProtocol) =>
        !isTunActive || (!string.IsNullOrWhiteSpace(verifiedEgress) &&
            !string.Equals(verifiedEgress, "auto", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(firstHopProtocol) &&
            !string.Equals(firstHopProtocol, "wireguard", StringComparison.OrdinalIgnoreCase));
}
