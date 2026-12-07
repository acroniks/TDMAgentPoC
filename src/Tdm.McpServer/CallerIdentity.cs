namespace Tdm.McpServer;

/// <summary>
/// Works out who the reservation is for. The model never supplies this: it comes from the
/// MCP client's X-Tdm-User header, falling back to Tdm:DefaultUser for local testing.
/// Later this should come from an authenticated token instead of a plain header.
/// </summary>
public sealed class CallerIdentity(IHttpContextAccessor http, IConfiguration config)
{
    public const string HeaderName = "X-Tdm-User";

    public string? UserId
    {
        get
        {
            var header = http.HttpContext?.Request.Headers[HeaderName].ToString();
            if (!string.IsNullOrWhiteSpace(header)) return header.Trim();
            var fallback = config["Tdm:DefaultUser"];
            return string.IsNullOrWhiteSpace(fallback) ? null : fallback.Trim();
        }
    }
}
