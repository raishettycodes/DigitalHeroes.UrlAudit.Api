using System.Net;
using System.Text;
using DigitalHeroes.UrlAudit.Api.Security;

namespace DigitalHeroes.UrlAudit.Tests;

public class SecureAuditHttpFetcherTests
{
    private static HttpClient CreateClient(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
    {
        var handler = new TestHttpMessageHandler(responseFactory);
        return new HttpClient(handler);
    }

    [Fact]
    public async Task FetchAsync_SuccessfulResponse_ReturnsBufferedBody()
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>Success</html>")
            });

        var fetcher = new SecureAuditHttpFetcher(client);

        using var response = await fetcher.FetchAsync(
            new Uri("https://example.com"),
            5,
            1024);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "<html>Success</html>",
            await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FetchAsync_RelativeRedirect_FollowsDestination()
    {
        var requestCount = 0;

        using var client = CreateClient(request =>
        {
            requestCount++;

            if (requestCount == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.Redirect)
                {
                    Headers =
                    {
                        Location = new Uri("/final", UriKind.Relative)
                    }
                };
            }

            Assert.Equal(
                "https://example.com/final",
                request.RequestUri!.ToString());

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("Final")
            };
        });

        var fetcher = new SecureAuditHttpFetcher(client);

        using var response = await fetcher.FetchAsync(
            new Uri("https://example.com/start"),
            5,
            1024);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, requestCount);
    }

    [Fact]
    public async Task FetchAsync_RedirectToLocalhost_RejectsDestination()
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers =
                {
                    Location = new Uri("http://127.0.0.1/admin")
                }
            });

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(
                new Uri("https://example.com"),
                5,
                1024));
    }

    [Theory]
    [InlineData("http://[fe80::1%25eth0]/")]
    [InlineData("http://[::1%25lo]/")]
    public async Task FetchAsync_InitialUrlWithIpv6ZoneIdentifier_RejectsRequest(
        string url)
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.OK));

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(new Uri(url), 5, 1024));
    }

    [Theory]
    [InlineData("http://localhost/admin")]
    [InlineData("http://internal.localhost/admin")]
    public async Task FetchAsync_RedirectToLocalHostname_RejectsDestination(
        string destination)
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers =
                {
                    Location = new Uri(destination)
                }
            });

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(
                new Uri("https://example.com"),
                5,
                1024));
    }
    [Fact]
    public async Task FetchAsync_TooManyRedirects_Throws()
    {
        var requestCount = 0;

        using var client = CreateClient(_ =>
        {
            requestCount++;

            return new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers =
                {
                    Location = new Uri(
                        $"/redirect{requestCount}",
                        UriKind.Relative)
                }
            };
        });

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(
                new Uri("https://example.com/start"),
                2,
                1024));

        Assert.Equal(3, requestCount);
    }

    [Fact]
    public async Task FetchAsync_OversizedResponse_Throws()
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    new string('A', 100))
            });

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(
                new Uri("https://example.com"),
                5,
                20));
    }

    [Fact]
    public async Task FetchAsync_OversizedResponseWithoutContentLength_Throws()
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new UnknownLengthContent(
                    new string('A', 100))
            });

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(
                new Uri("https://example.com"),
                5,
                20));
    }

    [Theory]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://[::1]")]
    [InlineData("http://[fc00::1]")]
    [InlineData("http://[fe80::1]")]
    [InlineData("https://localhost")]
    [InlineData("ftp://example.com")]
    [InlineData("https://user:password@example.com")]
    public async Task FetchAsync_InvalidInitialUrl_RejectsRequest(
        string url)
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.OK));

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(
                new Uri(url),
                5,
                1024));
    }

    [Fact]
    public async Task FetchAsync_TimeoutDuringBodyRead_CancelsRequest()
    {
        using var client = CreateClient(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new BlockingReadStream())
            });

        client.Timeout = TimeSpan.FromMilliseconds(100);

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fetcher.FetchAsync(
                new Uri("https://example.com"),
                5,
                1024));
    }
    [Fact]
    public async Task FetchAsync_DishonestContentLength_OversizedActualBody_Throws()
    {
        using var client = CreateClient(_ =>
        {
            var content = new UnknownLengthContent(
                new string('A', 100));

            content.Headers.ContentLength = 1;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content
            };
        });

        var fetcher = new SecureAuditHttpFetcher(client);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            fetcher.FetchAsync(
                new Uri("https://example.com"),
                5,
                20));
    }
    private sealed class BlockingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;

        public override long Length =>
            throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) =>
            throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);

            return 0;
        }
    }
    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly byte[] _body;

        public UnknownLengthContent(string body)
        {
            _body = Encoding.UTF8.GetBytes(body);
        }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            System.Net.TransportContext? context)
        {
            return stream.WriteAsync(_body, 0, _body.Length);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class TestHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage>
            _responseFactory;

        public TestHttpMessageHandler(
            Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        {
            _responseFactory = responseFactory;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(_responseFactory(request));
        }
    }
}
