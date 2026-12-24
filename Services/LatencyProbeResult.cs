namespace XrayUI.Services
{
    public enum LatencyProbeStatus
    {
        Success,
        Timeout,
        Failed
    }

    public sealed class LatencyProbeResult
    {
        public LatencyProbeStatus Status { get; init; }

        public int? Milliseconds { get; init; }
    }
}
