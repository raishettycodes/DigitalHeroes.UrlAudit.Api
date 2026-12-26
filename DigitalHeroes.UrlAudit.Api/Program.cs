using Serilog;
using DigitalHeroes.UrlAudit.Api.Services;
using DigitalHeroes.UrlAudit.Api.Middleware;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using DigitalHeroes.UrlAudit.Api.Configuration;
using Microsoft.EntityFrameworkCore;
using DigitalHeroes.UrlAudit.Api.Data;
using DigitalHeroes.UrlAudit.Api.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using DigitalHeroes.UrlAudit.Api.Helpers;
using DigitalHeroes.UrlAudit.Api.Security;
using DigitalHeroes.UrlAudit.Api.Models;
using ResendSdk = Resend;




Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json")
        .Build())
    .CreateLogger();

try
{
    Log.Information("Application Starting");


    var builder = WebApplication.CreateBuilder(args);

    var renderPort = Environment.GetEnvironmentVariable("PORT");

    if (!string.IsNullOrWhiteSpace(renderPort))
    {
        builder.WebHost.UseUrls($"http://0.0.0.0:{renderPort}");
    }


    builder.Services.Configure<RazorpayOptions>(
    builder.Configuration.GetSection("Razorpay"));
    builder.Services.AddScoped<RazorpayService>();

    // Add services to the container.
    builder.Host.UseSerilog();
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("AllowAngular", policy =>
        {
            if (builder.Environment.IsDevelopment())
            {
                policy
                    .WithOrigins(
                        "http://localhost:4200",
                        "https://localhost:4200"
                    )
                    .AllowAnyHeader()
                    .AllowAnyMethod();
            }
            else
            {
                policy
                    .WithOrigins(
                        "https://digitalheroes-url-audit-ui.onrender.com"
                    )
                    .AllowAnyHeader()
                    .AllowAnyMethod();
            }
        });
    });
    builder.Services.AddControllers();
    builder.Services.AddOptions<JwtSettings>()
    .Bind(builder.Configuration.GetSection("Jwt"))
    .Validate(
        settings => !string.IsNullOrWhiteSpace(settings.Key)
            && Encoding.UTF8.GetByteCount(settings.Key) >= 32,
        "JWT signing key must contain at least 32 bytes.")
    .Validate(
        settings => !string.IsNullOrWhiteSpace(settings.Issuer),
        "JWT issuer must be configured.")
    .Validate(
        settings => !string.IsNullOrWhiteSpace(settings.Audience),
        "JWT audience must be configured.")
    .Validate(
        settings => settings.ExpiryMinutes >= 1
            && settings.ExpiryMinutes <= 1440,
        "JWT expiry must be between 1 and 1440 minutes.")
    .ValidateOnStart();
    var databaseProvider =
    builder.Configuration["DatabaseProvider"] ?? "SqlServer";

    if (databaseProvider.Equals(
            "PostgreSQL",
            StringComparison.OrdinalIgnoreCase))
    {
        var connectionString =
            builder.Configuration.GetConnectionString("PostgreSqlConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "PostgreSqlConnection is not configured.");
        }

       builder.Services.AddDbContext<PostgreSqlUrlAuditDbContext>(options =>
    options.UseNpgsql(
        connectionString,
        npgsqlOptions =>
        {
            npgsqlOptions.MigrationsHistoryTable(
                "__EFMigrationsHistory_PostgreSQL");

            npgsqlOptions.EnableRetryOnFailure(
                maxRetryCount: 5,
                maxRetryDelay: TimeSpan.FromSeconds(10),
                errorCodesToAdd: null);
        }));

builder.Services.AddScoped<UrlAuditDbContext>(serviceProvider =>
    serviceProvider.GetRequiredService<PostgreSqlUrlAuditDbContext>());
    }
    else if (databaseProvider.Equals(
                 "SqlServer",
                 StringComparison.OrdinalIgnoreCase))
    {
        builder.Services.AddDbContext<UrlAuditDbContext>(options =>
            options.UseSqlServer(
                builder.Configuration.GetConnectionString("DefaultConnection"),
                sqlServerOptions =>
                {
                    sqlServerOptions.EnableRetryOnFailure(
                        maxRetryCount: 5,
                        maxRetryDelay: TimeSpan.FromSeconds(10),
                        errorNumbersToAdd: null);
                }));
    }
    else
    {
        throw new InvalidOperationException(
            $"Unsupported database provider: {databaseProvider}");
    }
    builder.Services.AddOptions<AuditSettings>()
        .Bind(builder.Configuration.GetSection("AuditSettings"))
        .Validate(
            settings => settings.TimeoutSeconds is >= 1 and <= 120,
            "AuditSettings:TimeoutSeconds must be between 1 and 120.")
        .Validate(
            settings => settings.CacheDurationMinutes > 0,
            "AuditSettings:CacheDurationMinutes must be greater than zero.")
        .Validate(
            settings => settings.MaxResponseSizeBytes is >= 1 and <= 25 * 1024 * 1024,
            "AuditSettings:MaxResponseSizeBytes must be between 1 byte and 25 MB.")
        .Validate(
            settings => settings.MaxRedirects is >= 0 and <= 5,
            "AuditSettings:MaxRedirects must be between 0 and 5.")
        .ValidateOnStart();
    builder.Services.AddHealthChecks();
    builder.Services.AddMemoryCache();
    builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("FixedPolicy", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.User.Identity?.IsAuthenticated == true
                ? httpContext.User.FindFirst(
                    System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                    ?? httpContext.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous"
                : httpContext.Connection.RemoteIpAddress?.ToString()
                    ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            }));

    options.AddPolicy("RegisterPolicy", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0
            }));

    options.AddPolicy("LoginPolicy", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    options.AddPolicy("ForgotPasswordPolicy", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0
            }));

    options.AddPolicy("ResetPasswordPolicy", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0
            }));

    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "application/json";

        var retryAfter = TimeSpan.FromMinutes(1);

        if (context.Lease.TryGetMetadata(
            MetadataName.RetryAfter,
            out var leaseRetryAfter))
        {
            retryAfter = leaseRetryAfter;
        }

        context.HttpContext.Response.Headers.RetryAfter =
            Math.Ceiling(retryAfter.TotalSeconds)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);

        var retryMessage = retryAfter.TotalMinutes >= 1
            ? Math.Ceiling(retryAfter.TotalMinutes) == 1
                ? "Please try again after one minute."
                : $"Please try again after {Math.Ceiling(retryAfter.TotalMinutes)} minutes."
            : Math.Ceiling(retryAfter.TotalSeconds) == 1
                ? "Please try again after one second."
                : $"Please try again after {Math.Ceiling(retryAfter.TotalSeconds)} seconds.";

        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            Success = false,
            StatusCode = 429,
            Message = $"Too many requests. {retryMessage}"
        }, token);
    };
});

    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(options =>
    {
        options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
        {
            Title = "DigitalHeroes URL Audit API",
            Version = "v1"
        });

        options.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
        {
            Description = "JWT Authorization header using the Bearer scheme. Example: Bearer {token}",
            Name = "Authorization",
            In = Microsoft.OpenApi.Models.ParameterLocation.Header,
            Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT"
        });

        options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
    });


    // Register the SSRF-protected audit HTTP fetcher.
    builder.Services.AddSingleton<PublicIpConnectCallback>();

    builder.Services.AddHttpClient<SecureAuditHttpFetcher>()
        .ConfigureHttpClient((serviceProvider, client) =>
        {
            var settings = serviceProvider
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<AuditSettings>>()
                .Value;

            client.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        })
        .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
        {
            var connectCallback = serviceProvider
                .GetRequiredService<PublicIpConnectCallback>();

            return new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                ConnectCallback = connectCallback.ConnectAsync,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
        });

    builder.Services.AddScoped<AuditService>();
    builder.Services.AddScoped<SeoAuditService>();
    builder.Services.AddScoped<IAuditHistoryService, AuditHistoryService>();
    builder.Services.AddScoped<IAuthService, AuthService>();
    Resend.ResendDiExtensions.AddResend(
    builder.Services,
    options =>
    {
        options.ApiToken =
            builder.Configuration["Resend:ApiKey"]
            ?? throw new InvalidOperationException(
                "Resend:ApiKey is not configured.");
    });
    builder.Services.AddScoped<IEmailService, ResendEmailService>();
    builder.Services.AddScoped<IWebsiteService, WebsiteService>();
    builder.Services.AddScoped<JwtTokenGenerator>();
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        var jwt = builder.Configuration.GetSection("Jwt");

        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.SaveToken = true;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,

            ValidIssuer = jwt["Issuer"],
            ValidAudience = jwt["Audience"],

            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwt["Key"]!)),

            ClockSkew = TimeSpan.Zero
        };
    });

    builder.Services.AddAuthorization();

    Console.WriteLine("===== BEFORE BUILD =====");
    var app = builder.Build();
    Console.WriteLine("===== AFTER BUILD =====");



    // Request ID Middleware (FIRST)
    app.UseMiddleware<RequestIdMiddleware>();

    // Exception Middleware
    app.UseMiddleware<ExceptionMiddleware>();

    // Serilog Request Logging
    app.UseSerilogRequestLogging();

    // Configure the HTTP request pipeline.
    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    app.MapGet("/", () => "DigitalHeroes URL Audit API is running successfully.");



    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.Use(async (context, next) =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Permissions-Policy"] =
            "camera=(), microphone=(), geolocation=()";

        await next();
    });

    app.UseHttpsRedirection();
    app.UseCors("AllowAngular");
    app.UseAuthentication();
    app.UseRateLimiter();
    app.UseAuthorization();
    app.MapControllers();
    app.MapHealthChecks("/health");
    Console.WriteLine("===== BEFORE RUN =====");
    app.Run();
    Console.WriteLine("===== AFTER RUN =====");
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
public partial class Program { }

