using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using XrayUI.Models;

namespace XrayUI.Services;

internal static class SiteSelectionIdentity
{
    // Use the persisted model contract, not a share URL (which can omit config fields).
    // Runtime ping/active flags are already JsonIgnore. Retain only a digest in memory;
    // never write the fingerprint, serialized server or hop credentials to disk/logs.
    internal static string? Capture(ServerEntry? selected, ServerEntry? entry, ServerEntry? exit,
        JsonTypeInfo<ServerEntry> schema)
    {
        if (selected is null) return null;
        using var memory = new MemoryStream();
        using var writer = new Utf8JsonWriter(memory);
        try
        {
            writer.WriteStartArray();
            Write(selected);
            if (selected.IsChain) { Write(entry); Write(exit); }
            writer.WriteEndArray();
            writer.Flush();
            return Convert.ToHexString(SHA256.HashData(memory.GetBuffer().AsSpan(0, (int)memory.Length)));
        }
        finally { CryptographicOperations.ZeroMemory(memory.GetBuffer().AsSpan(0, (int)memory.Length)); }

        void Write(ServerEntry? node)
        {
            if (node is null) { writer.WriteNullValue(); return; }
            var config = (JsonObject)JsonSerializer.SerializeToNode(node, schema)!;
            // Id is intentionally retained: equal endpoints in different rows must not share results.
            config.Remove(nameof(ServerEntry.Name));
            config.Remove(nameof(ServerEntry.IsFavorite));
            config.Remove(nameof(ServerEntry.SubscriptionId));
            config.WriteTo(writer);
        }
    }
}
