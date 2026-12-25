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

    public RateLimitingIntegrationTests(JwtTestApplicationFactory factory)
    {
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
}
