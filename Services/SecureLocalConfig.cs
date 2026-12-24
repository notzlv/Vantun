using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XrayUI.Services;

/// <summary>Local Windows user protection. Explicit preset exports are portable plaintext.</summary>
internal static class SecureLocalConfig
{
    private const string Format = "vantun-dpapi-v1";
    private const string ProtectedField = "VantunProtectedCredentials";
    private static readonly string[] SensitiveFields = ["Subscriptions", "LanPassword"];

    public static string ProtectSettings(string plaintext)
    {
        var root = JsonNode.Parse(plaintext) as JsonObject ?? throw new JsonException("Settings must be an object.");
        if (root.ContainsKey(ProtectedField)) throw new JsonException("Invalid settings envelope.");
        var sensitive = new JsonObject();
        foreach (var key in SensitiveFields)
        {
            if (!root.TryGetPropertyValue(key, out var value)) continue;
            if (value is not null) sensitive[key] = value.DeepClone();
            root.Remove(key);
        }
        if (sensitive.Count != 0) root[ProtectedField] = ProtectEnvelope(sensitive.ToJsonString());
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static (string Json, bool NeedsMigration) ReadSettings(string text)
    {
        var root = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("Settings must be an object.");
        if (!root.TryGetPropertyValue(ProtectedField, out var envelope))
        {
            foreach (var field in SensitiveFields)
                if (root[field] is not null) return (text, true);
            return (text, false);
        }
        var decoded = JsonNode.Parse(UnprotectEnvelope(envelope)) as JsonObject
                      ?? throw new JsonException("Protected credentials must be an object.");
        foreach (var field in SensitiveFields)
        {
            if (root[field] is not null) throw new JsonException("Conflicting credential fields.");
            if (decoded.TryGetPropertyValue(field, out var value)) root[field] = value?.DeepClone();
        }
        root.Remove(ProtectedField);
        return (root.ToJsonString(), false);
    }

    public static string ProtectServers(string plaintext)
    {
        if (JsonNode.Parse(plaintext) is not JsonArray) throw new JsonException("Servers must be an array.");
        return ProtectEnvelope(plaintext).ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static (string Json, bool NeedsMigration) ReadServers(string text)
    {
        var node = JsonNode.Parse(text);
        if (node is JsonArray) return (text, true);
        var plaintext = UnprotectEnvelope(node);
        if (JsonNode.Parse(plaintext) is not JsonArray) throw new JsonException("Protected server data must be an array.");
        return (plaintext, false);
    }

    internal static byte[] TransformProxyLease(byte[] input, bool protect) => Transform(input, protect);

    internal static string ProtectQuality(string json) => ProtectEnvelope(json).ToJsonString();
    internal static string ReadQuality(string envelope) => UnprotectEnvelope(JsonNode.Parse(envelope));

    private static JsonObject ProtectEnvelope(string text) => new()
    {
        ["format"] = Format,
        ["data"] = Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(text), true))
    };

    private static string UnprotectEnvelope(JsonNode? node)
    {
        if (node is not JsonObject obj || obj["format"]?.GetValue<string>() != Format || obj["data"] is null)
            throw new JsonException("Invalid protected data format.");
        var decoded = Transform(Convert.FromBase64String(obj["data"]!.GetValue<string>()), false);
        try { return Encoding.UTF8.GetString(decoded); }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Length; public IntPtr Data; }
    private const uint UiForbidden = 1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);

    private static byte[] Transform(byte[] input, bool protect)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows DPAPI is required.");
        var pin = GCHandle.Alloc(input, GCHandleType.Pinned);
        Blob output = default;
        try
        {
            var blob = new Blob { Length = input.Length, Data = pin.AddrOfPinnedObject() };
            var success = protect
                ? CryptProtectData(ref blob, "Vantun local data", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output)
                : CryptUnprotectData(ref blob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!success) throw new CryptographicException("Windows could not protect or restore local data.", new Win32Exception(Marshal.GetLastWin32Error()));
            var result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, output.Length);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero) _ = LocalFree(output.Data);
            pin.Free();
            CryptographicOperations.ZeroMemory(input);
        }
    }
}
