using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Models;

namespace XrayUI.Services
{


    public sealed class LatencyProbeService
    {
        private readonly TcpConnectProbeService _tcpConnectProbe;
        private readonly PingProbeService _pingProbe;

        public LatencyProbeService(
            TcpConnectProbeService tcpConnectProbe,
            PingProbeService pingProbe)
        {
            _tcpConnectProbe = tcpConnectProbe;
            _pingProbe = pingProbe;
        }

        /// <param name="availableServers">The whole server list, read during this call. A chain
        /// is probed at its entry hop, the first connection it makes, resolved from this list.</param>
        public Task<LatencyProbeResult> ProbeAsync(
            ServerEntry server,
            IEnumerable<ServerEntry> availableServers,
            TimeSpan timeout, bool icmp,
            CancellationToken cancellationToken = default)
        {
            if (server is null
                || !XrayConfigBuilder.TryResolveHops(server, availableServers, out _, out var chainEntry))
            {
                return Task.FromResult(new LatencyProbeResult
                {
                    Status = LatencyProbeStatus.Failed
                });
            }

            var target = chainEntry ?? server;

            if (icmp) return _pingProbe.ProbeAsync(target.Host, timeout, cancellationToken);
            // A UDP-only service has no equivalent TCP handshake. Never substitute ICMP.
            return !ProbeMethods.TcpApplicable(target.Protocol)
                ? Task.FromResult(new LatencyProbeResult { Status = LatencyProbeStatus.Failed })
                : _tcpConnectProbe.ProbeAsync(target.Host, target.Port, timeout, cancellationToken);
        }
    }
}
