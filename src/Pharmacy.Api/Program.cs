using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using Pharmacy.Api.Middleware;
using Pharmacy.Application.Modules.Identity;
using Pharmacy.Infrastructure;
using Pharmacy.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Pms")
    ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwtOptions.Key))
{
    if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
    {
        throw new InvalidOperationException("Jwt:Key is not configured. Set it through configuration or the Jwt__Key environment variable.");
    }

    jwtOptions.Key = "development-only-signing-key-do-not-use-in-production";
}

// A short key is a forgeable token. The development and test keys are known, so the check is only for
// the environments where somebody could actually deploy.
if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing")
    && Encoding.UTF8.GetByteCount(jwtOptions.Key) < 32)
{
    throw new InvalidOperationException("Jwt:Key must be at least 32 bytes (256 bits) for HS256.");
}

builder.Services.AddInfrastructure(connectionString, jwtOptions);
builder.Services.AddScoped<LoginHandler>();
builder.Services.AddControllers();

// Sign-in is the one endpoint where one request costs a full Argon2id hash. A per-IP window keeps an
// unauthenticated caller from turning the CPU into a denial of service.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments("/auth/login") && !path.StartsWithSegments("/api/v1/auth/login"))
        {
            return RateLimitPartition.GetNoLimiter("unlimited");
        }

        return RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });
});

// Behind a reverse proxy the client address and the scheme are in the forwarded headers, not on the
// connection. Without this every request looks like it came from the proxy, and HTTPS looks like HTTP.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwtOptions.Issuer,
            ValidAudience = jwtOptions.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key)),
            ValidateIssuerSigningKey = true,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            // Pin the algorithm: accepting whatever the token's header names is the classic algorithm
            // confusion hole.
            ValidAlgorithms = ["HS256"],
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

var isTest = app.Environment.IsEnvironment("Testing");
var isDevelopment = app.Environment.IsDevelopment();

if (!isDevelopment && !isTest)
{
    app.UseForwardedHeaders();
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();

// The API answers JSON that must not sit in a browser or proxy cache, and must not be sniffed into
// something other than JSON.
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.ContentType?.Contains("json") == true)
    {
        context.Response.Headers.CacheControl = "no-store";
    }

    await next();
});

app.UseAuthentication();
app.UseMiddleware<SessionAndBranchMiddleware>();
app.UseAuthorization();

if (!isTest)
{
    app.UseRateLimiter();
}

app.MapControllers();

app.Run();

public partial class Program;
