using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using Tdm.McpServer;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<GuardrailOptions>()
    .Bind(builder.Configuration.GetSection("Guardrails"))
    .Validate(o => o.AllowedEnvironments.Length > 0 && o.AllowedEnvironments.All(e => !string.IsNullOrWhiteSpace(e)),
        "Guardrails:AllowedEnvironments must list at least one environment, with no blank entries.")
    .ValidateOnStart();
builder.Services.AddSingleton<Guardrails>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CallerIdentity>();

builder.Services.AddHttpClient<TdmApiClient>(c =>
{
    var baseUrl = builder.Configuration["TdmApi:BaseUrl"] ?? throw new InvalidOperationException("TdmApi:BaseUrl is not configured.");
    c.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(10);
});

// Enums as strings so tool schemas list allowed values ("Chequing") instead of numbers.
var toolJson = new JsonSerializerOptions(McpJsonUtilities.DefaultOptions);
toolJson.Converters.Add(new JsonStringEnumConverter());

builder.Services
    .AddMcpServer(o => o.ServerInfo = new() { Name = "tdm", Version = "0.1.0" })
    .WithHttpTransport(o => o.Stateless = true) // each call is independent; no session state to manage
    .WithTools<TdmTools>(toolJson);

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapMcp("/mcp");

app.Run();
