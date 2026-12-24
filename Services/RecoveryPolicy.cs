using System;

namespace XrayUI.Services;

internal enum Health { Healthy, Offline, CoreExited, TunMissing, NoResponse }
internal enum RecoveryStep { Wait, Retry, Stop }

internal sealed class RecoveryPolicy
{
    private static readonly int[] Delays = [2, 5, 10, 30, 60];
    private int _failures;
    private int _attempts;
    internal int DelaySeconds => Delays[Math.Min(_attempts, Delays.Length - 1)];

    internal RecoveryStep Observe(Health state, bool enabled)
    {
        if (state == Health.Healthy)
        {
            _failures = _attempts = 0;
            return RecoveryStep.Wait;
        }
        if (!enabled) return state == Health.CoreExited ? RecoveryStep.Stop : RecoveryStep.Wait;
        if (state == Health.Offline)
        {
            _failures = 0;
            return RecoveryStep.Wait;
        }
        // Confirm transient adapter changes and failed HTTPS checks across polls.
        if (state != Health.CoreExited && ++_failures < 3) return RecoveryStep.Wait;
        return _attempts >= Delays.Length ? RecoveryStep.Stop : RecoveryStep.Retry;
    }

    internal void Attempted() => _attempts++;
}
