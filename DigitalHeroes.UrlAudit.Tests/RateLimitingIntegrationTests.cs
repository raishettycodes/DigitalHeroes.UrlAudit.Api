using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using System.Net;

namespace DigitalHeroes.UrlAudit.Tests;

[ApiController]
[Route("__test/rate-limit")]
[EnableRateLimiting("FixedPolicy")]
public sealed class RateLimitProbeController : ControllerBase
{
    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new { Message = "Request accepted." });
    }
}

public sealed class RateLimitingIntegrationTests
    : IClassFixture<JwtTestApplicationFactory>
{
    private readonly HttpClient _client;
    private readonly JwtTestApplicationFactory _factory;

    public RateLimitingIntegrationTests(JwtTestApplicationFactory factory)
    {
        _factory = factory;

        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
    }

    [Fact]
    public async Task FixedPolicy_SixthRequest_ReturnsTooManyRequests()
    {
        for (var i = 0; i < 5; i++)
        {
            using var response = await _client.GetAsync("/__test/rate-limit");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var sixthResponse =
            await _client.GetAsync("/__test/rate-limit");

        Assert.Equal(
            HttpStatusCode.TooManyRequests,
            sixthResponse.StatusCode);

        var content = await sixthResponse.Content.ReadAsStringAsync();

        Assert.Contains(
            "Please try again after one minute.",
            content);
    }

    [Fact]
    public async Task FixedPolicy_DifferentClientIps_HaveIndependentLimits()
    {
        const string ipA = "192.0.2.10";
        const string ipB = "192.0.2.20";

        for (var i = 0; i < 5; i++)
        {
            var response = await SendFromIpAsync(ipA);

            Assert.Equal(
                StatusCodes.Status200OK,
                response.Response.StatusCode);
        }

        var blockedResponse = await SendFromIpAsync(ipA);

        Assert.Equal(
            StatusCodes.Status429TooManyRequests,
            blockedResponse.Response.StatusCode);

        for (var i = 0; i < 5; i++)
        {
            var response = await SendFromIpAsync(ipB);

            Assert.Equal(
                StatusCodes.Status200OK,
                response.Response.StatusCode);
        }

        var ipBSixthResponse = await SendFromIpAsync(ipB);

        Assert.Equal(
            StatusCodes.Status429TooManyRequests,
            ipBSixthResponse.Response.StatusCode);
    }

    private Task<HttpContext> SendFromIpAsync(string ipAddress)
    {
        return _factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress =
                IPAddress.Parse(ipAddress);

            context.Request.Method = HttpMethods.Get;
            context.Request.Path = "/__test/rate-limit";
            context.Request.Scheme = "https";
            context.Request.Host = new HostString("localhost");
        });
    }
}
