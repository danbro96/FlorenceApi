using System.Text.Json;
using System.Text.Json.Serialization;
using FlorenceApi.Dependencies;
using FlorenceApi.Endpoints;
using FlorenceApi.Handlers;
using FlorenceApi.Services;
using Lupira.Auth.Service.AspNetCore;
using Lupira.Depz;
using Lupira.Hosting.Defaults;
using Lupira.Hosting.Health;
using Lupira.Hosting.LanEdge;
using Lupira.Hosting.Observability;
using Lupira.Hosting.OpenApi;
using Lupira.Hosting.Problems;
using Lupira.Hosting.RateLimiting;
using Lupira.Mcp;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<FlorenceOptions>(builder.Configuration.GetSection("Florence"));

builder.Services.AddMemoryCache();

builder.Services.AddHttpClient<FlorenceClient>((sp, http) =>
{
    var opts = sp.GetRequiredService<IOptions<FlorenceOptions>>().Value;
    http.BaseAddress = new Uri(opts.WorkerUrl);
    http.Timeout = TimeSpan.FromSeconds(opts.RequestTimeoutSeconds);
});

var florenceOptions = builder.Configuration.GetSection("Florence").Get<FlorenceOptions>() ?? new FlorenceOptions();
builder.Services.AddLupiraDepz(o =>
{
    builder.Configuration.GetSection(DepzOptions.SectionName).Bind(o);
    o.ServiceName = "florence-api";
    o.MeterName = "FlorenceApi.Depz";
    o.MetricPrefix = "florence";
});
builder.Services.AddLupiraDepzTargets(DependencyTargets.From(florenceOptions));

builder.Services.AddScoped<RecognitionHandler>();
builder.Services.AddScoped<OptionsHandler>();

// MCP agent surface. The [McpServerToolType] tools in this assembly call the same
// RecognitionHandler as the REST endpoints (no second source of truth), behind the same service
// policy, and stay LAN/WireGuard-only (UseLanOnlySurfaces below).
builder.Services.AddLupiraMcp().WithToolsFromAssembly();

builder.Services.AddLupiraHealth().AddReadyCheck<WorkerHealthCheck>("worker", TimeSpan.FromSeconds(3));

var serviceAuth = builder.Configuration.GetSection(ServiceAuthOptions.SectionName).Get<ServiceAuthOptions>() ?? new();
builder.Services.AddAuthentication().AddLupiraServiceAuth(serviceAuth);
builder.Services.AddAuthorization(o => o.AddLupiraServicePolicy(serviceAuth));

builder.Services.AddLupiraRateLimiter(builder.Configuration, defaultRequestsPerMinute: 60);

builder.AddLupiraDefaults(o =>
{
    o.StrictNumbers = false;
    o.CaseInsensitiveProperties = true;
    o.ForwardedHeaders = ForwardedHeaders.None;
});
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    // Ahead of the platform's PascalCase enum converter: the wire contract is snake_case throughout.
    o.SerializerOptions.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
});

var maxImageBytes = builder.Configuration.GetValue("Florence:MaxImageBytes", 8 * 1024 * 1024);

// JSON-with-base64 inflates payload by ~4/3; add headroom for the surrounding JSON envelope.
builder.WebHost.ConfigureKestrel(o =>
    o.Limits.MaxRequestBodySize = (long) (maxImageBytes * 4 / 3) + (128 * 1024));

builder.Services.AddLupiraProblems();

builder.Services.AddOpenApi("v1", options => options.AddLupiraConventions(o =>
{
    o.Title = "FlorenceApi";
    o.Description =
        "Self-hosted image recognition API powered by Microsoft Florence-2 (OpenVINO/Intel Arc). " +
        "All requests are JSON with the image base64-encoded in the body.";
    o.Security = ApiSecurity.Bearer(
        "Authentik client-credentials token for an allowlisted Lupira service. Send as `Authorization: Bearer <token>`.");
}));

builder.AddLupiraTelemetry("florence-api");

var app = builder.Build();

app.UseLanOnlySurfaces("/mcp");
app.UseLupiraDefaults();
app.UseStaticFiles();
app.UseExceptionHandler();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapLupiraOpenApi(o => o.Title = "FlorenceApi");
app.MapLupiraHealth();
app.MapDepz();
app.MapOptionsEndpoint().RequireAuthorization(ServiceAuthHandler.SchemeName);

app.MapCaptions().RequireAuthorization(ServiceAuthHandler.SchemeName);
app.MapDetections().RequireAuthorization(ServiceAuthHandler.SchemeName);
app.MapGrounding().RequireAuthorization(ServiceAuthHandler.SchemeName);
app.MapOcr().RequireAuthorization(ServiceAuthHandler.SchemeName);
app.MapOcrRegions().RequireAuthorization(ServiceAuthHandler.SchemeName);
app.MapSegmentations().RequireAuthorization(ServiceAuthHandler.SchemeName);

app.MapLupiraMcp(policy: ServiceAuthHandler.SchemeName);

app.Run();

// Exposed for WebApplicationFactory<Program> in the integration tests.
public partial class Program;
