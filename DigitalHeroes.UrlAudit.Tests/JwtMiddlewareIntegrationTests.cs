using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using DigitalHeroes.UrlAudit.Api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace DigitalHeroes.UrlAudit.Tests;

public sealed class JwtTestApplicationFactory : WebApplicationFactory<Program>
{
    public const string TestIssuer = "DigitalHeroes.JwtTests";
    public const string TestAudience = "DigitalHeroes.JwtTests.Client";
    public const string TestSigningKey =
        "Jwt-Integration-Test-Key-Only-Not-For-Production-123456";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["DatabaseProvider"] = "SqlServer",
                ["ConnectionStrings:DefaultConnection"] =
                    "Server=(localdb)\\MSSQLLocalDB;Database=JwtMiddlewareTests;Trusted_Connection=True;",
                ["Resend:ApiKey"] = "test-only-not-a-real-api-key",
                ["Jwt:Key"] = TestSigningKey,
                ["Jwt:Issuer"] = TestIssuer,
                ["Jwt:Audience"] = TestAudience,
                ["Jwt:ExpiryMinutes"] = "60"
            };

            configuration.AddInMemoryCollection(settings);
        });

        builder.ConfigureServices(services =>
        {
            services
                .AddControllers()
                .AddApplicationPart(typeof(JwtProbeController).Assembly);
        });
    }
}

[ApiController]
[Route("__test/jwt")]
public sealed class JwtProbeController : ControllerBase
{
    [HttpGet]
    [Authorize]
    public IActionResult Get()
    {
        return Ok(new { Authenticated = User.Identity?.IsAuthenticated });
    }
}

public sealed class JwtMiddlewareIntegrationTests
    : IClassFixture<JwtTestApplicationFactory>
{
    private readonly HttpClient _client;

    public JwtMiddlewareIntegrationTests(JwtTestApplicationFactory factory)
    {
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
    }

    [Fact]
    public async Task ProtectedEndpoint_WithoutToken_ReturnsUnauthorized()
    {
        var response = await _client.GetAsync("/__test/jwt");

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedEndpoint_WithExpiredToken_ReturnsUnauthorized()
    {
        var token = CreateToken(
            JwtTestApplicationFactory.TestSigningKey,
            DateTime.UtcNow.AddMinutes(-5));

        var response = await SendWithBearerTokenAsync(token);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedEndpoint_WithInvalidSignature_ReturnsUnauthorized()
    {
        var token = CreateToken(
            "Different-Test-Signing-Key-Not-The-Configured-One-123456",
            DateTime.UtcNow.AddMinutes(5));

        var response = await SendWithBearerTokenAsync(token);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ProtectedEndpoint_WithValidToken_ReturnsOk()
    {
        var token = CreateToken(
            JwtTestApplicationFactory.TestSigningKey,
            DateTime.UtcNow.AddMinutes(5));

        var response = await SendWithBearerTokenAsync(token);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendWithBearerTokenAsync(string token)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/__test/jwt");

        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer",
                token);

        return await _client.SendAsync(request);
    }

    private static string CreateToken(string signingKey, DateTime expires)
    {
        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(signingKey));

        var credentials = new SigningCredentials(
            key,
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: JwtTestApplicationFactory.TestIssuer,
            audience: JwtTestApplicationFactory.TestAudience,
            claims: new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "jwt-integration-test-user")
            },
            notBefore: expires.AddMinutes(-10),
            expires: expires,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

