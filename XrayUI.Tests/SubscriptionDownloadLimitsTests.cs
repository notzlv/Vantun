using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class SubscriptionDownloadLimitsTests
{
    [Fact]
    public async Task SmallPayloadRead()
    {
        using var content = new StringContent("test", Encoding.UTF8);
        Assert.Equal("test", await SubscriptionDownloadLimits.ReadBodyAsync(content, CancellationToken.None));
    }

    [Fact]
    public async Task OversizeDeclaredRejected()
    {
        using var content = new ByteArrayContent(new byte[SubscriptionDownloadLimits.MaxBodyBytes + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SubscriptionDownloadLimits.ReadBodyAsync(content, CancellationToken.None));
    }

    [Fact]
    public async Task ChunkedOversizeRejected()
    {
        using var stream = new UnknownLengthStream(new byte[SubscriptionDownloadLimits.MaxBodyBytes + 1]);
        using var content = new StreamContent(stream);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SubscriptionDownloadLimits.ReadBodyAsync(content, CancellationToken.None));
    }

    [Fact]
    public void ImportedInsecureFlagRemoved()
    {
        var entry = new ServerEntry { AllowInsecure = true };
        SubscriptionDownloadLimits.SecureImportedNode(entry);
        Assert.False(entry.AllowInsecure);
    }

    [Fact]
    public void OversizeTextRejectedBeforeParsing() =>
        Assert.Throws<InvalidDataException>(() =>
            SubscriptionParser.Parse(new string('x', SubscriptionDownloadLimits.MaxBodyBytes + 1)));

    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
    }
}