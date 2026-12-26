using System.Net;
using System.Net.Sockets;
using DigitalHeroes.UrlAudit.Api.Security;

namespace DigitalHeroes.UrlAudit.Tests;

public class PublicIpConnectCallbackTests
{
    private static DnsEndPoint CreateEndpoint() =>
        new("example.com", 443);

    [Fact]
    public async Task ConnectAsync_PrivateDnsAddress_RejectsConnection()
    {
        var callback = new PublicIpConnectCallback(
            (_, _) => Task.FromResult(new[]
            {
                IPAddress.Parse("127.0.0.1")
            }));

        await Assert.ThrowsAsync<HttpRequestException>(
            async () => await callback.ConnectToEndpointAsync(
                CreateEndpoint(), CancellationToken.None));
    }

    [Fact]
    public async Task ConnectAsync_MixedPublicAndPrivateDnsAddresses_RejectsConnection()
    {
        var callback = new PublicIpConnectCallback(
            (_, _) => Task.FromResult(new[]
            {
                IPAddress.Parse("8.8.8.8"),
                IPAddress.Parse("10.0.0.1")
            }));

        await Assert.ThrowsAsync<HttpRequestException>(
            async () => await callback.ConnectToEndpointAsync(
                CreateEndpoint(), CancellationToken.None));
    }

    [Fact]
    public async Task ConnectAsync_EmptyDnsResult_RejectsConnection()
    {
        var callback = new PublicIpConnectCallback(
            (_, _) => Task.FromResult(Array.Empty<IPAddress>()));

        await Assert.ThrowsAsync<HttpRequestException>(
            async () => await callback.ConnectToEndpointAsync(
                CreateEndpoint(), CancellationToken.None));
    }

    [Fact]
    public async Task ConnectAsync_DnsSocketException_WrapsException()
    {
        var callback = new PublicIpConnectCallback(
            (_, _) => Task.FromException<IPAddress[]>(
                new SocketException((int)SocketError.HostNotFound)));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            async () => await callback.ConnectToEndpointAsync(
                CreateEndpoint(), CancellationToken.None));

        Assert.IsType<SocketException>(exception.InnerException);
    }

    [Fact]
    public async Task ConnectAsync_DnsCancellation_PropagatesCancellation()
    {
        var callback = new PublicIpConnectCallback(
            (_, _) => Task.FromCanceled<IPAddress[]>(
                new CancellationToken(canceled: true)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await callback.ConnectToEndpointAsync(
                CreateEndpoint(), new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task SocketsHttpHandler_UsesConnectCallback_AndRejectsPrivateDnsAddress()
    {
        string? resolvedHost = null;

        var callback = new PublicIpConnectCallback(
            (host, _) =>
            {
                resolvedHost = host;
                return Task.FromResult(new[]
                {
                    IPAddress.Loopback
                });
            });

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = callback.ConnectAsync
        };

        using var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync("http://ssrf-test.invalid/"));

        Assert.Equal("ssrf-test.invalid", resolvedHost);
    }
}