using System.Net;
using System.Net.Http.Headers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public class BoundedSpeedProbeTests
{
    private sealed class Clock : TimeProvider
    {
        internal long Value;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Value;
    }

    private sealed class CountingStream(int available, Action? onRead = null) : Stream
    {
        public int BytesRead { get; private set; }
        public int Calls { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> data, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            int n = Math.Min(data.Length, available - BytesRead);
            data.Span[..n].Clear();
            BytesRead += n;
            onRead?.Invoke();
            return ValueTask.FromResult(n);
        }
        public override int Read(byte[] b,int off,int len) => throw new NotSupportedException();
        public override long Seek(long off,SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] b,int off,int len) => throw new NotSupportedException();
        public override void Flush() {}
    }

    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct) => send(req,ct);
    }

    private static HttpResponseMessage Good(CountingStream stream)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StreamContent(stream) };
        response.Content.Headers.ContentLength = BoundedSpeedProbe.SampleBytes;
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, BoundedSpeedProbe.SampleBytes - 1, 100 * 1024 * 1024);
        return response;
    }

    [Fact]
    public async Task UsesOnlyFixedRangeAndComputesMbpsFromExactBytesAndTime()
    {
        var clock = new Clock();
        var payload = new CountingStream(BoundedSpeedProbe.SampleBytes + 100, () => clock.Value += 10);
        using var client = new HttpClient(new Handler((request, ct) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://fsn1-speed.hetzner.com/100MB.bin", request.RequestUri!.ToString());
            var range = Assert.Single(request.Headers.Range!.Ranges);
            Assert.Equal(0L, range.From);
            Assert.Equal((long)BoundedSpeedProbe.SampleBytes-1, range.To);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Equal("identity", Assert.Single(request.Headers.AcceptEncoding).Value);
            clock.Value += 90; // 90 ms to response headers + 16 reads of 10 ms each = 250 ms.
            return Task.FromResult(Good(payload));
        }));
        var measured = await BoundedSpeedProbe.MeasureHttpAsync(client,TestContext.Current.CancellationToken,clock);
        Assert.Equal(8.388608, measured!.Value, 6);
        Assert.Equal(BoundedSpeedProbe.SampleBytes,payload.BytesRead); // No extra bytes even if handed an oversized stream.
    }

    [Theory]
    [InlineData("full")]
    [InlineData("redirect")]
    [InlineData("auth")]
    [InlineData("forbidden")]
    [InlineData("length")]
    [InlineData("range")]
    [InlineData("missing_range")]
    [InlineData("no_total")]
    [InlineData("missing_length")]
    [InlineData("html")]
    [InlineData("compressed")]
    public async Task RejectsUnverifiedResponseBeforeReadingBody(string kind)
    {
        var payload = new CountingStream(BoundedSpeedProbe.SampleBytes);
        using var client = new HttpClient(new Handler((_, _) =>
        {
            var r = Good(payload);
            switch (kind)
            {
                case "full": r.StatusCode=HttpStatusCode.OK;break;
                case "redirect": r.StatusCode=HttpStatusCode.Found;break;
                case "auth": r.StatusCode=HttpStatusCode.ProxyAuthenticationRequired;break;
                case "forbidden": r.StatusCode=HttpStatusCode.Forbidden;break;
                case "length": r.Content.Headers.ContentLength=BoundedSpeedProbe.SampleBytes+1;break;
                case "range": r.Content.Headers.ContentRange=new ContentRangeHeaderValue(1,BoundedSpeedProbe.SampleBytes,100*1024*1024);break;
                case "missing_range": r.Content.Headers.ContentRange=null;break;
                case "no_total": r.Content.Headers.ContentRange=new ContentRangeHeaderValue(0,BoundedSpeedProbe.SampleBytes-1);break;
                case "missing_length": r.Content.Headers.ContentLength=null;break;
                case "html": r.Content.Headers.ContentType=new MediaTypeHeaderValue("text/html");break;
                case "compressed": r.Content.Headers.ContentEncoding.Add("gzip");break;
            }
            return Task.FromResult(r);
        }));
        Assert.Null(await BoundedSpeedProbe.MeasureHttpAsync(client, TestContext.Current.CancellationToken));
        Assert.Equal(0, payload.Calls);
    }

    [Fact]
    public async Task DeadlineOrTransportFailureWithoutCallerCancellationIsUnknown()
    {
        foreach (Exception error in new Exception[] { new TaskCanceledException(), new IOException(), new HttpRequestException() })
        {
            using var c = new HttpClient(new Handler((_, _) => Task.FromException<HttpResponseMessage>(error)));
            Assert.Null(await BoundedSpeedProbe.MeasureHttpAsync(c, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task IncompleteAndUntimedSamplesAreUnknown()
    {
        foreach(var n in new[]{512,BoundedSpeedProbe.SampleBytes})
        {
            using var client = new HttpClient(new Handler((_,_) => Task.FromResult(Good(new CountingStream(n)))));
            Assert.Null(await BoundedSpeedProbe.MeasureHttpAsync(client, TestContext.Current.CancellationToken, new Clock()));
        }
    }

    [Fact]
    public async Task CancellationIsNotEncodedAsZeroSpeed()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var client = new HttpClient(new Handler((_,_) =>
        {
            var body=new CountingStream(BoundedSpeedProbe.SampleBytes, ()=>cts.Cancel());
            return Task.FromResult(Good(body));
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>BoundedSpeedProbe.MeasureHttpAsync(client,cts.Token));
    }

    [Fact]
    public async Task ThreeUniqueRankedCandidatesSequentiallyNoRetriesAndUnknownOnFailure()
    {
        var nodes = new[]{"a","a","b","c","d"}.Select(id=>new ServerEntry{Id=id}).ToArray();
        var calls=new List<string>();
        int active=0;
        var r=await BoundedSpeedProbe.MeasureRankedAsync(nodes, async (node, token) =>
        {
            Assert.Equal(1,Interlocked.Increment(ref active));
            try
            {
                calls.Add(node.Id);
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                return node.Id switch { "a"=>10, "b"=>throw new HttpRequestException(), _=>double.NaN };
            }
            finally { Interlocked.Decrement(ref active); }
        },TestContext.Current.CancellationToken);
        Assert.Equal(new[]{"a","b","c"},calls);
        Assert.Equal(3,r.Count);
        Assert.Equal(10d,r["a"]);
        Assert.Null(r["b"]);Assert.Null(r["c"]);
    }

    [Fact]
    public async Task CancelStopsBeforeSecondNode()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int calls=0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>BoundedSpeedProbe.MeasureRankedAsync(
            [new ServerEntry(),new ServerEntry()], (_,_) =>
            {
                calls++;cts.Cancel();return Task.FromResult<double?>(13d);
            },cts.Token));
        Assert.Equal(1,calls);
    }
}
