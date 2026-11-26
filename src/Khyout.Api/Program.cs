using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Khyout.Api.Authorization;
using Khyout.Api.Middleware;
using Khyout.Api.Security;
using Khyout.Application;
using Khyout.Application.Abstractions;
using Khyout.Infrastructure;
using Khyout.Infrastructure.Messaging.Sms;
using Khyout.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApplication();

builder.Services.AddControllers()
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
builder.Services.AddEndpointsApiExplorer();

// Swagger (Development). Bearer tokens are supplied through client tooling; the
// Swagger security-requirement UI will be revisited when Swashbuckle/OpenApi 2.x
// APIs settle (Phase 4 polish).
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Khyout API", Version = "v1" });
});

// Authentication: JWT bearer; claims are sub / name / role / companyId.
// Options are configured through DI so the final (post-build) configuration is
// used — important for WebApplicationFactory-based test hosts.
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IConfiguration, IDateTimeProvider>((options, configuration, clock) =>
    {
        // Keep original claim names (sub / role / companyId) — no inbound claim mapping.
        options.MapInboundClaims = false;

        var jwtSection = configuration.GetSection("Auth:Jwt");
        var signingKey = jwtSection["SigningKey"]
            ?? throw new InvalidOperationException("Auth:Jwt:SigningKey is not configured.");

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtSection["Issuer"] ?? "khyout",
            ValidateAudience = true,
            ValidAudience = jwtSection["Audience"] ?? "khyout",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "name",
            RoleClaimType = "role",

            // Validate against the injected clock rather than DateTime.UtcNow. Tokens are issued
            // from the same clock, so a host whose clock is fixed (the test suite) issues and
            // validates consistently; using system time there made every token look expired.
            LifetimeValidator = (notBefore, expires, _, parameters) =>
            {
                var now = clock.UtcNow.UtcDateTime;
                var skew = parameters.ClockSkew;

                if (expires is not null && now > expires.Value.Add(skew))
                {
                    return false;
                }

                return notBefore is null || now.Add(skew) >= notBefore.Value;
            }
        };
    });

builder.Services.AddScoped<IAuthorizationHandler, VerifiedCompanyHandler>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("BuyerOnly", p => p.RequireClaim("role", "Buyer"));
    options.AddPolicy("SupplierOnly", p => p.RequireClaim("role", "Supplier"));
    options.AddPolicy("SupplierOrAdmin", p => p.RequireClaim("role", "Supplier", "Admin"));
    options.AddPolicy("AdminOnly", p => p.RequireClaim("role", "Admin"));
    options.AddPolicy("VerifiedBuyer", p =>
    {
        p.RequireClaim("role", "Buyer");
        p.AddRequirements(new VerifiedCompanyRequirement());
    });
    options.AddPolicy("VerifiedSupplier", p =>
    {
        p.RequireClaim("role", "Supplier");
        p.AddRequirements(new VerifiedCompanyRequirement());
    });
});

// Rate limiting for OTP-issuing endpoints (per client IP).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("otp", context =>
    {
        var limitConfig = context.RequestServices.GetRequiredService<IConfiguration>()["RateLimiting:OtpPermitLimit"];
        var permitLimit = int.TryParse(limitConfig, out var parsed) ? parsed : 10;

        return RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                Window = TimeSpan.FromMinutes(1),
                PermitLimit = permitLimit,
                QueueLimit = 0
            });
    });
});

var app = builder.Build();

// Fail fast on missing auth configuration (checked after the host is built, so
// test-host overrides have been applied).
var signingKey = app.Configuration["Auth:Jwt:SigningKey"];
if (string.IsNullOrWhiteSpace(signingKey))
{
    throw new InvalidOperationException(
        "Auth:Jwt:SigningKey is not configured. Set it via appsettings.Development.json or environment variables.");
}

// A short key is brute-forceable regardless of algorithm; 32 bytes is the HS256 minimum.
if (signingKey.Length < 32)
{
    throw new InvalidOperationException(
        "Auth:Jwt:SigningKey must be at least 32 characters. Generate one with: openssl rand -base64 48");
}

// The development convenience sender writes OTP codes to the log and delivers nothing. Booting
// production with it means no user can ever sign in, so refuse rather than fail silently later.
// Testing is allowed because the integration suite swaps in its own ISmsSender.
var smsProvider = app.Configuration["Sms:Provider"] ?? SmsProviders.Logging;
if (!app.Environment.IsDevelopment()
    && !app.Environment.IsEnvironment("Testing")
    && string.Equals(smsProvider, SmsProviders.Logging, StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException(
        "Sms:Provider is 'Logging' outside Development. That sender only writes OTP codes to the log " +
        "and delivers nothing, so no user could sign in. Configure Sms:Provider=Http with Sms:Endpoint " +
        "(and Sms:ApiKey) before deploying.");
}

app.UseMiddleware<ExceptionHandlingMiddleware>();

// Media library: uploaded WebP images served with immutable caching.
var mediaRoot = app.Configuration["Storage:MediaRoot"];
if (string.IsNullOrWhiteSpace(mediaRoot))
{
    mediaRoot = Path.Combine(app.Environment.ContentRootPath, "media");
}

Directory.CreateDirectory(mediaRoot);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(mediaRoot),
    RequestPath = "/media",
    OnPrepareResponse = context =>
        context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable"
});

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));
app.MapGet("/health/ready", async (AppDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable));

app.Run();

/// <summary>Exposed for integration-test hosting (WebApplicationFactory).</summary>
public partial class Program { }
