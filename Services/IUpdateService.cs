using System;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Models;

namespace XrayUI.Services;

public interface IUpdateService
{
    /// <summary>Checks the public fork release feed; never downloads or installs software.</summary>
    Task<UpdateInfo?> CheckAsync(string? proxyUrl, CancellationToken ct);
}
