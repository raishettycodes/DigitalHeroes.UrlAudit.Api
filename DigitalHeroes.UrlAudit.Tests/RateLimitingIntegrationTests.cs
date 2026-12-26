using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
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

    [Fact]
    public async Task FixedPolicy_DifferentAuthenticatedUsers_HaveIndependentLimits()
    {
        const string sharedIp = "192.0.2.30";
        const string userA = "rate-limit-user-A";
        const string userB = "rate-limit-user-B";

        for (var i = 0; i < 5; i++)
        {
            var response = await SendAuthenticatedFromIpAsync(userA, sharedIp);

            Assert.Equal(
                StatusCodes.Status200OK,
                response.Response.StatusCode);
        }

        var userASixthResponse =
            await SendAuthenticatedFromIpAsync(userA, sharedIp);

        Assert.Equal(
            StatusCodes.Status429TooManyRequests,
            userASixthResponse.Response.StatusCode);

        for (var i = 0; i < 5; i++)
        {
            var response = await SendAuthenticatedFromIpAsync(userB, sharedIp);

            Assert.Equal(
                StatusCodes.Status200OK,
                response.Response.StatusCode);
        }

        var userBSixthResponse =
            await SendAuthenticatedFromIpAsync(userB, sharedIp);

        Assert.Equal(
            StatusCodes.Status429TooManyRequests,
            userBSixthResponse.Response.StatusCode);
    }
    [Fact]
    public async Task RegisterPolicy_SixthRequest_ReturnsTooManyRequests()
    {
        const string path = "/__test/auth-rate-limit/register";

        for (var i = 0; i < 5; i++)
        {
            var response = await SendFromIpAsync("192.0.2.41", path);
            Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        }

        var blocked = await SendFromIpAsync("192.0.2.41", path);

        Assert.Equal(StatusCodes.Status429TooManyRequests, blocked.Response.StatusCode);
        Assert.True(blocked.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task LoginPolicy_SixthRequest_ReturnsTooManyRequests()
    {
        const string path = "/__test/auth-rate-limit/login";

        for (var i = 0; i < 5; i++)
        {
            var response = await SendFromIpAsync("192.0.2.42", path);
            Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        }

        var blocked = await SendFromIpAsync("192.0.2.42", path);

        Assert.Equal(StatusCodes.Status429TooManyRequests, blocked.Response.StatusCode);
        Assert.True(blocked.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task ForgotPasswordPolicy_FourthRequest_ReturnsTooManyRequests()
    {
        const string path = "/__test/auth-rate-limit/forgot-password";

        for (var i = 0; i < 3; i++)
        {
            var response = await SendFromIpAsync("192.0.2.43", path);
            Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        }

        var blocked = await SendFromIpAsync("192.0.2.43", path);

        Assert.Equal(StatusCodes.Status429TooManyRequests, blocked.Response.StatusCode);
        Assert.True(blocked.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task ResetPasswordPolicy_SixthRequest_ReturnsTooManyRequests()
    {
        const string path = "/__test/auth-rate-limit/reset-password";

        for (var i = 0; i < 5; i++)
        {
            var response = await SendFromIpAsync("192.0.2.44", path);
            Assert.Equal(StatusCodes.Status200OK, response.Response.StatusCode);
        }

        var blocked = await SendFromIpAsync("192.0.2.44", path);

        Assert.Equal(StatusCodes.Status429TooManyRequests, blocked.Response.StatusCode);
        Assert.True(blocked.Response.Headers.ContainsKey("Retry-After"));
    }
    private Task<HttpContext> SendFromIpAsync(
    string ipAddress,
    string path = "/__test/rate-limit")
    {
        return _factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress =
                IPAddress.Parse(ipAddress);

            context.Request.Method = HttpMethods.Get;
            context.Request.Path = path;
            context.Request.Scheme = "https";
            context.Request.Host = new HostString("localhost");
        });
    }
    private Task<HttpContext> SendAuthenticatedFromIpAsync(
        string userId,
        string ipAddress)
    {
        var token = CreateToken(userId);

        return _factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress =
                IPAddress.Parse(ipAddress);

            context.Request.Method = HttpMethods.Get;
            context.Request.Path = "/__test/rate-limit";
            context.Request.Scheme = "https";
            context.Request.Host = new HostString("localhost");
            context.Request.Headers.Authorization = $"Bearer {token}";
        });
    }

    private static string CreateToken(string userId)
    {
        var key = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(JwtTestApplicationFactory.TestSigningKey));

        var credentials = new SigningCredentials(
            key,
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: JwtTestApplicationFactory.TestIssuer,
            audience: JwtTestApplicationFactory.TestAudience,
            claims: new[]
            {
                new Claim(ClaimTypes.NameIdentifier, userId)
            },
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

[ApiController]
[Route("__test/auth-rate-limit")]
public sealed class AuthRateLimitProbeController : ControllerBase
{
    [HttpGet("register")]
    [EnableRateLimiting("RegisterPolicy")]
    public IActionResult Register() => Ok();

    [HttpGet("login")]
    [EnableRateLimiting("LoginPolicy")]
    public IActionResult Login() => Ok();

    [HttpGet("forgot-password")]
    [EnableRateLimiting("ForgotPasswordPolicy")]
    public IActionResult ForgotPassword() => Ok();

    [HttpGet("reset-password")]
    [EnableRateLimiting("ResetPasswordPolicy")]
    public IActionResult ResetPassword() => Ok();
}
