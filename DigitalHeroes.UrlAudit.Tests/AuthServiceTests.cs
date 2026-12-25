using DigitalHeroes.UrlAudit.Api.Configuration;
using DigitalHeroes.UrlAudit.Api.Data;
using DigitalHeroes.UrlAudit.Api.DTOs.Auth;
using DigitalHeroes.UrlAudit.Api.Helpers;
using DigitalHeroes.UrlAudit.Api.Models;
using DigitalHeroes.UrlAudit.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DigitalHeroes.UrlAudit.Api.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;

namespace DigitalHeroes.UrlAudit.Tests;

public class AuthServiceTests
{
    private sealed class FakeEmailService : IEmailService
    {
        public bool ShouldFail { get; set; }

        public Task SendPasswordResetEmailAsync(
            string recipientEmail,
            string resetLink)
        {
            if (ShouldFail)
            {
                throw new InvalidOperationException(
                    "Simulated email delivery failure.");
            }

            return Task.CompletedTask;
        }
    }
    private static (UrlAuditDbContext Context, AuthService Service) CreateService()
    {
        var options = new DbContextOptionsBuilder<UrlAuditDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var context = new UrlAuditDbContext(options);

        var jwtSettings = Options.Create(new JwtSettings
        {
            Key = "ThisIsATestJwtSecretKey12345678901234567890",
            Issuer = "DigitalHeroes",
            Audience = "DigitalHeroesUsers"
        });

        var jwtGenerator = new JwtTokenGenerator(jwtSettings);

        var configuration = new ConfigurationBuilder()
      .AddInMemoryCollection(new Dictionary<string, string?>
      {
          ["PasswordReset:FrontendBaseUrl"] = "http://localhost:4200"
      })
      .Build();

        var logger = new LoggerFactory().CreateLogger<AuthService>();

        var service = new AuthService(
    context,
    jwtGenerator,
    new FakeEmailService(),
    configuration,
    logger);

        return (context, service);
    }
    private static (SqliteConnection Connection, UrlAuditDbContext Context, AuthService Service)
    CreateSqliteService()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<UrlAuditDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new UrlAuditDbContext(options);
        context.Database.EnsureCreated();

        var jwtSettings = Options.Create(new JwtSettings
        {
            Key = "ThisIsATestJwtSecretKey12345678901234567890",
            Issuer = "DigitalHeroes",
            Audience = "DigitalHeroesUsers"
        });

        var jwtGenerator = new JwtTokenGenerator(jwtSettings);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PasswordReset:FrontendBaseUrl"] = "http://localhost:4200"
            })
            .Build();

        var logger = new LoggerFactory().CreateLogger<AuthService>();

        var service = new AuthService(
            context,
            jwtGenerator,
            new FakeEmailService(),
            configuration,
            logger);

        return (connection, context, service);
    }

    [Fact]
    public async Task RegisterAsync_WithNewEmail_ReturnsTrue()
    {
        var (context, service) = CreateService();
        await using (context)
        {
            var request = new RegisterRequestDto
            {
                FullName = "Test User",
                Email = "test@example.com",
                Password = "Test@12345"
            };

            var result = await service.RegisterAsync(request);

            Assert.True(result);

            var user = await context.Users
                .SingleOrDefaultAsync(x => x.Email == "test@example.com");

            Assert.NotNull(user);
            Assert.Equal("Test User", user.FullName);
            Assert.True(user.IsActive);
            Assert.NotEqual("Test@12345", user.PasswordHash);
        }
    }

    [Fact]
    public async Task RegisterAsync_WithExistingEmail_ReturnsFalse()
    {
        var (context, service) = CreateService();
        await using (context)
        {
            var request = new RegisterRequestDto
            {
                FullName = "Test User",
                Email = "test@example.com",
                Password = "Test@12345"
            };

            var firstResult = await service.RegisterAsync(request);
            var secondResult = await service.RegisterAsync(request);

            Assert.True(firstResult);
            Assert.False(secondResult);

            Assert.Equal(
                1,
                await context.Users.CountAsync(x => x.Email == "test@example.com"));
        }
    }

    [Fact]
    public async Task LoginAsync_WithValidCredentials_ReturnsToken()
    {
        var (context, service) = CreateService();
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Login User",
                Email = "login@example.com",
                Password = "Test@12345"
            });

            var result = await service.LoginAsync(new LoginRequestDto
            {
                Email = "login@example.com",
                Password = "Test@12345"
            });

            Assert.NotNull(result);
            Assert.False(string.IsNullOrWhiteSpace(result.Token));
            Assert.Equal("Login User", result.FullName);
            Assert.Equal("login@example.com", result.Email);
        }
    }

    [Fact]
    public async Task LoginAsync_WithLegacyPasswordHash_UpgradesHash()
    {
        var (context, service) = CreateService();

        await using (context)
        {
            const string password = "Test@12345";

            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Legacy User",
                Email = "legacy@example.com",
                Password = password
            });

            var user = await context.Users
                .SingleAsync(x => x.Email == "legacy@example.com");

            var legacyHasher = new PasswordHasher<User>(
                Options.Create(new PasswordHasherOptions
                {
                    CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2
                }));

            var legacyHash = legacyHasher.HashPassword(user, password);
            user.PasswordHash = legacyHash;
            await context.SaveChangesAsync();

            var currentHasher = new PasswordHasher<User>();

            Assert.Equal(
                PasswordVerificationResult.SuccessRehashNeeded,
                currentHasher.VerifyHashedPassword(user, legacyHash, password));

            var result = await service.LoginAsync(new LoginRequestDto
            {
                Email = "legacy@example.com",
                Password = password
            });

            Assert.NotNull(result);
            Assert.NotEqual(legacyHash, user.PasswordHash);

            Assert.Equal(
                PasswordVerificationResult.Success,
                currentHasher.VerifyHashedPassword(
                    user,
                    user.PasswordHash,
                    password));
        }
    }
    [Fact]
    public async Task LoginAsync_WithInactiveAccount_ReturnsNull()
    {
        var (context, service) = CreateService();
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Inactive User",
                Email = "inactive@example.com",
                Password = "Test@12345"
            });

            var user = await context.Users
                .SingleAsync(x => x.Email == "inactive@example.com");

            user.IsActive = false;
            await context.SaveChangesAsync();

            var result = await service.LoginAsync(new LoginRequestDto
            {
                Email = "inactive@example.com",
                Password = "Test@12345"
            });

            Assert.Null(result);
        }
    }

    [Fact]
    public async Task LoginAsync_WithInvalidPassword_ReturnsNull()
    {
        var (context, service) = CreateService();
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Login User",
                Email = "login@example.com",
                Password = "Test@12345"
            });

            var result = await service.LoginAsync(new LoginRequestDto
            {
                Email = "login@example.com",
                Password = "WrongPassword"
            });

            Assert.Null(result);
        }
    }

    [Fact]
    public async Task LoginAsync_WithUnknownEmail_ReturnsNull()
    {
        var (context, service) = CreateService();
        await using (context)
        {
            var result = await service.LoginAsync(new LoginRequestDto
            {
                Email = "unknown@example.com",
                Password = "Test@12345"
            });

            Assert.Null(result);
        }
    }

    [Fact]
    public async Task CreatePasswordResetTokenAsync_MissingFrontendUrl_PreservesExistingToken()
    {
        var (connection, context, service) = CreateSqliteService();

        await using (connection)
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Config Test User",
                Email = "config@example.com",
                Password = "OldPassword@123"
            });

            var existingToken = await service.CreatePasswordResetTokenAsync(
                new ForgotPasswordRequestDto
                {
                    Email = "config@example.com"
                });

            Assert.NotNull(existingToken);

            var jwtSettings = Options.Create(new JwtSettings
            {
                Key = "ThisIsATestJwtSecretKey12345678901234567890",
                Issuer = "DigitalHeroes",
                Audience = "DigitalHeroesUsers"
            });

            var missingConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>())
                .Build();

            var serviceWithMissingConfig = new AuthService(
                context,
                new JwtTokenGenerator(jwtSettings),
                new FakeEmailService(),
                missingConfig,
                new LoggerFactory().CreateLogger<AuthService>());

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                serviceWithMissingConfig.CreatePasswordResetTokenAsync(
                    new ForgotPasswordRequestDto
                    {
                        Email = "config@example.com"
                    }));

            var tokenHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(existingToken)));

            var savedToken = await context.PasswordResetTokens
                .SingleAsync(x => x.TokenHash == tokenHash);

            Assert.False(savedToken.IsUsed);
        }
    }
    [Fact]
    public async Task CreatePasswordResetTokenAsync_NewRequest_InvalidatesPreviousToken()
    {
        var (connection, context, service) = CreateSqliteService();

        await using (connection)
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Token User",
                Email = "token@example.com",
                Password = "OldPassword@123"
            });

            var firstToken = await service.CreatePasswordResetTokenAsync(
                new ForgotPasswordRequestDto
                {
                    Email = "token@example.com"
                });

            var secondToken = await service.CreatePasswordResetTokenAsync(
                new ForgotPasswordRequestDto
                {
                    Email = "token@example.com"
                });

            Assert.NotNull(firstToken);
            Assert.NotNull(secondToken);
            Assert.NotEqual(firstToken, secondToken);

            var tokens = await context.PasswordResetTokens
                .OrderBy(x => x.CreatedAt)
                .ToListAsync();

            Assert.Equal(2, tokens.Count);
            Assert.True(tokens[0].IsUsed);
            Assert.False(tokens[1].IsUsed);
        }
    }
    [Fact]
    public async Task CreatePasswordResetTokenAsync_EmailFails_PreservesPreviousToken()
    {
        var (connection, context, service) = CreateSqliteService();

        await using (connection)
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Email Failure User",
                Email = "failure@example.com",
                Password = "OldPassword@123"
            });

            var firstToken = await service.CreatePasswordResetTokenAsync(
                new ForgotPasswordRequestDto
                {
                    Email = "failure@example.com"
                });

            Assert.NotNull(firstToken);

            var failingEmailService = new FakeEmailService
            {
                ShouldFail = true
            };

            var jwtSettings = Options.Create(new JwtSettings
            {
                Key = "ThisIsATestJwtSecretKey12345678901234567890",
                Issuer = "DigitalHeroes",
                Audience = "DigitalHeroesUsers"
            });

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PasswordReset:FrontendBaseUrl"] = "http://localhost:4200"
                })
                .Build();

            var failingService = new AuthService(
                context,
                new JwtTokenGenerator(jwtSettings),
                failingEmailService,
                configuration,
                new LoggerFactory().CreateLogger<AuthService>());

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                failingService.CreatePasswordResetTokenAsync(
                    new ForgotPasswordRequestDto
                    {
                        Email = "failure@example.com"
                    }));

            var firstTokenHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(firstToken)));

            var tokens = await context.PasswordResetTokens
                .OrderBy(x => x.CreatedAt)
                .ToListAsync();

            Assert.Equal(2, tokens.Count);

            var previousToken = tokens.Single(
                x => x.TokenHash == firstTokenHash);

            var failedToken = tokens.Single(
                x => x.TokenHash != firstTokenHash);

            Assert.False(previousToken.IsUsed);
            Assert.True(failedToken.IsUsed);
        }
    }
    [Fact]
    public async Task ResetPasswordAsync_WithValidToken_ConsumesTokenOnlyOnce()
    {
        var (connection, context, service) = CreateSqliteService();

        await using (connection)
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Reset User",
                Email = "reset@example.com",
                Password = "OldPassword@123"
            });

            var user = await context.Users
                .SingleAsync(x => x.Email == "reset@example.com");

            //const string rawToken = "test-reset-token";

            var rawToken = await service.CreatePasswordResetTokenAsync(
            new ForgotPasswordRequestDto
            {
                Email = "reset@example.com"
            });


            Assert.NotNull(rawToken);

            var tokenHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

            context.ChangeTracker.Clear();

            var firstResult = await service.ResetPasswordAsync(
                new ResetPasswordRequestDto
                {
                    Token = rawToken,
                    NewPassword = "NewPassword@123"
                });

            var secondResult = await service.ResetPasswordAsync(
                new ResetPasswordRequestDto
                {
                    Token = rawToken,
                    NewPassword = "AnotherPassword@123"
                });

            Assert.True(firstResult);
            Assert.False(secondResult);

            var resetToken = await context.PasswordResetTokens
                .SingleAsync(x => x.TokenHash == tokenHash);

            Assert.True(resetToken.IsUsed);

            var loginResult = await service.LoginAsync(new LoginRequestDto
            {
                Email = "reset@example.com",
                Password = "NewPassword@123"
            });

            Assert.NotNull(loginResult);
        }
    }

    [Fact]
    public async Task ResetPasswordAsync_WithExpiredToken_ReturnsFalse()
    {
        var (connection, context, service) = CreateSqliteService();

        await using (connection)
        await using (context)
        {
            await service.RegisterAsync(new RegisterRequestDto
            {
                FullName = "Expired User",
                Email = "expired@example.com",
                Password = "OldPassword@123"
            });

            var user = await context.Users
                .SingleAsync(x => x.Email == "expired@example.com");

            const string rawToken = "expired-reset-token";

            var tokenHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

            context.PasswordResetTokens.Add(new PasswordResetToken
            {
                UserId = user.Id,
                TokenHash = tokenHash,
                ExpiresAt = DateTime.UtcNow.AddMinutes(-5),
                IsUsed = false,
                CreatedAt = DateTime.UtcNow.AddMinutes(-35)
            });

            await context.SaveChangesAsync();

            var result = await service.ResetPasswordAsync(
                new ResetPasswordRequestDto
                {
                    Token = rawToken,
                    NewPassword = "NewPassword@123"
                });

            Assert.False(result);

            var resetToken = await context.PasswordResetTokens
                .SingleAsync(x => x.TokenHash == tokenHash);

            Assert.False(resetToken.IsUsed);
        }
    }
}
