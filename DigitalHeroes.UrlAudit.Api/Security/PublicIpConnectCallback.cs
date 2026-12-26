using System.Net;
using System.Net.Sockets;

namespace DigitalHeroes.UrlAudit.Api.Security;

public sealed class PublicIpConnectCallback
{
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolveHost;

    public PublicIpConnectCallback()
        : this((host, cancellationToken) =>
            Dns.GetHostAddressesAsync(host, cancellationToken))
    {
    }

    public PublicIpConnectCallback(
        Func<string, CancellationToken, Task<IPAddress[]>> resolveHost)
    {
        _resolveHost = resolveHost ??
            throw new ArgumentNullException(nameof(resolveHost));
    }

    public ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return ConnectToEndpointAsync(
            context.DnsEndPoint,
            cancellationToken);
    }

    public async ValueTask<Stream> ConnectToEndpointAsync(
        DnsEndPoint endpoint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        if (string.IsNullOrWhiteSpace(endpoint.Host) ||
            endpoint.Port is < 1 or > 65535)
        {
            throw new HttpRequestException("Invalid outbound endpoint.");
        }

        IPAddress[] addresses;

        try
        {
            addresses = await _resolveHost(
                endpoint.Host,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SocketException ex)
        {
            throw new HttpRequestException(
                "Unable to resolve the destination hostname.", ex);
        }

        if (addresses.Length == 0)
        {
            throw new HttpRequestException(
                "The destination hostname did not resolve to an IP address.");
        }

        // Reject mixed public/private DNS results rather than selecting
        // only the public result. This prevents unsafe fallback behavior.
        if (addresses.Any(address =>
            !PublicIpAddressValidator.IsPublic(address)))
        {
            throw new HttpRequestException(
                "The destination hostname resolves to a non-public IP address.");
        }

        SocketException? lastSocketException = null;

        foreach (var address in addresses)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var socket = new Socket(
                address.AddressFamily,
                SocketType.Stream,
                ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                await socket.ConnectAsync(
                    new IPEndPoint(address, endpoint.Port),
                    cancellationToken);

                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                lastSocketException = ex;
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException(
            "Unable to connect to any validated public IP address.",
            lastSocketException);
    }
}
