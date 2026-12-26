using System.Net;

namespace DigitalHeroes.UrlAudit.Api.Security;

public sealed class SecureAuditHttpFetcher
{
    private readonly HttpClient _httpClient;

    public SecureAuditHttpFetcher(HttpClient httpClient)
    {
        _httpClient = httpClient ??
            throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<HttpResponseMessage> FetchAsync(
        Uri initialUri,
        int maxRedirects,
        long maxResponseSizeBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(initialUri);

        if (maxRedirects is < 0 or > 5)
            throw new ArgumentOutOfRangeException(nameof(maxRedirects));

        if (maxResponseSizeBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResponseSizeBytes));

        using var timeoutCts =
            new CancellationTokenSource(_httpClient.Timeout);

        using var linkedCts =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutCts.Token);

        var fetchCancellationToken = linkedCts.Token;

        var currentUri = ValidateUri(initialUri);

        for (var redirectCount = 0; ; redirectCount++)
        {
            fetchCancellationToken.ThrowIfCancellationRequested();

            using var request = new HttpRequestMessage(
                HttpMethod.Get, currentUri);

            var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                fetchCancellationToken);

            if (IsRedirect(response.StatusCode))
            {
                var location = response.Headers.Location;

                if (location is null)
                {
                    response.Dispose();
                    throw new HttpRequestException(
                        "The server returned a redirect without a Location header.");
                }

                if (redirectCount >= maxRedirects)
                {
                    response.Dispose();
                    throw new HttpRequestException(
                        "The maximum number of redirects was exceeded.");
                }

                Uri redirectUri;

                try
                {
                    redirectUri = location.IsAbsoluteUri
                        ? location
                        : new Uri(currentUri, location);
                }
                catch (UriFormatException ex)
                {
                    response.Dispose();
                    throw new HttpRequestException(
                        "The server returned an invalid redirect URL.", ex);
                }

                try
                {
                    currentUri = ValidateUri(redirectUri);
                }
                catch
                {
                    response.Dispose();
                    throw;
                }

                response.Dispose();
                continue;
            }

            try
            {
                await BufferResponseBodyAsync(
                    response,
                    maxResponseSizeBytes,
                    fetchCancellationToken);

                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }

    private static Uri ValidateUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new HttpRequestException(
                "Only absolute HTTP or HTTPS URLs without user information are allowed.");
        }

        var host = uri.IdnHost.TrimEnd('.');

        if (string.IsNullOrWhiteSpace(host) ||
            host.Contains('%', StringComparison.Ordinal))
        {
            throw new HttpRequestException(
                "Invalid destination hostname or IPv6 zone identifier.");
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpRequestException(
                "Localhost destinations are not allowed.");
        }

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            if (!IPAddress.TryParse(uri.IdnHost, out var address) ||
                !PublicIpAddressValidator.IsPublic(address))
            {
                throw new HttpRequestException(
                    "The destination IP address is not publicly routable.");
            }
        }

        return uri;
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Redirect
            or HttpStatusCode.RedirectMethod
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static async Task BufferResponseBodyAsync(
        HttpResponseMessage response,
        long maxResponseSizeBytes,
        CancellationToken cancellationToken)
    {
        var originalContent = response.Content;

        if (originalContent.Headers.ContentLength is long contentLength &&
            contentLength > maxResponseSizeBytes)
        {
            throw new HttpRequestException(
                "The response exceeds the configured maximum size.");
        }

        byte[] body;

        await using (var input = await originalContent.ReadAsStreamAsync(
            cancellationToken))
        using (var output = new MemoryStream())
        {
            var buffer = new byte[81920];
            long totalBytes = 0;

            while (true)
            {
                var remaining = maxResponseSizeBytes - totalBytes;

                var bytesToRead = (int)Math.Min(
                    buffer.Length,
                    remaining + 1);

                var bytesRead = await input.ReadAsync(
                    buffer.AsMemory(0, bytesToRead),
                    cancellationToken);

                if (bytesRead == 0)
                    break;

                if (bytesRead > remaining)
                {
                    throw new HttpRequestException(
                        "The response exceeds the configured maximum size.");
                }

                await output.WriteAsync(
                    buffer.AsMemory(0, bytesRead),
                    cancellationToken);

                totalBytes += bytesRead;
            }

            body = output.ToArray();
        }

        var replacementContent = new ByteArrayContent(body);

        foreach (var header in originalContent.Headers)
        {
            if (!header.Key.Equals(
                "Content-Length",
                StringComparison.OrdinalIgnoreCase))
            {
                replacementContent.Headers.TryAddWithoutValidation(
                    header.Key, header.Value);
            }
        }

        response.Content = replacementContent;
        originalContent.Dispose();
    }
}
