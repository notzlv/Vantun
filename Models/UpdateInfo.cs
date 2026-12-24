using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace XrayUI.Models;

internal sealed class GhRelease
{
    [JsonPropertyName("tag_name")] public string? TagName { get; set; }
    [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
    [JsonPropertyName("draft")] public bool Draft { get; set; }
}

public sealed record UpdateInfo(Version NewVersion, string TagName, string ReleaseUrl);
