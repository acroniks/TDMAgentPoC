using Ai.Gateway;

var builder = WebApplication.CreateBuilder(args);

// Secrets (provider keys, virtual keys, admin key) live in appsettings.Local.json (git-ignored) or env vars.
// Order matters: later sources win. Re-add env vars and command line after the local file so
// deployments can still override it (e.g. Gateway__Providers__openai__ApiKey from a secret store).
builder.Configuration
    .AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args);

builder.Services.AddOptions<GatewayOptions>()
    .Bind(builder.Configuration.GetSection("Gateway"))
    .Validate(o => o.Keys.All(k => !string.IsNullOrWhiteSpace(k.Key) && !string.IsNullOrWhiteSpace(k.Name)),
        "Every Gateway:Keys entry needs a Key and a Name.")
    .Validate(o => o.Keys.Select(k => k.Key).Distinct().Count() == o.Keys.Count, "Gateway:Keys contains duplicate keys.")
    .Validate(o => o.Keys.SelectMany(k => k.AllowedModels).All(o.Models.ContainsKey),
        "A virtual key allows a model that is not defined under Gateway:Models.")
    .Validate(o => o.Models.Values.All(m => o.Providers.ContainsKey(m.Provider)),
        "A model routes to a provider that is not defined under Gateway:Providers.")
    .ValidateOnStart();

builder.Services.AddSingleton<UsageLedger>();
builder.Services.AddHttpClient(ChatCompletions.UpstreamClient, (sp, c) =>
    c.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue("Gateway:UpstreamTimeoutSeconds", 120)));

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGatewayEndpoints();

app.Run();
