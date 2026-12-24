using System;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public sealed partial class ServerListViewModel
{
    // One allowlisted sample, kept in memory only. Do not retain the contributing row or its ID.
    internal DiagnosticProbeSample? LastDiagnosticProbe { get; private set; }
    internal int DiagnosticSubscriptionCount => _knownSubscriptions.Count;
    private void ObserveDiagnosticProbe(string mode,int result)
        => LastDiagnosticProbe = new(SafeDiagnosticReport.ProbeCode(mode),result,DateTimeOffset.UtcNow);
}
