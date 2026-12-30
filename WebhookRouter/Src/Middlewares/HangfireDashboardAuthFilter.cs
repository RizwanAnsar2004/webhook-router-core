using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Hangfire.Dashboard;

namespace WebhookRouter.Middlewares;

/// <summary>
/// Protects /hangfire with HTTP Basic auth when a username and password are configured.
/// Without them, only direct requests from the server itself are allowed (an SSH tunnel), never ones through nginx.
/// </summary>
public class HangfireDashboardAuthFilter(string? username, string? password) : IDashboardAuthorizationFilter
{
    private readonly byte[]? _expected = string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password)
        ? null
        : Encoding.UTF8.GetBytes($"{username}:{password}");

    private static readonly LocalRequestsOnlyAuthorizationFilter LocalOnly = new();

    public bool Authorize(DashboardContext context)
    {
        var http = context.GetHttpContext();

        // nginx connects from 127.0.0.1, so a proxied request looks local to Hangfire.
        // nginx always sets these headers; an SSH-tunnelled request has neither.
        if (_expected is null)
            return !http.Request.Headers.ContainsKey("X-Forwarded-For")
                && !http.Request.Headers.ContainsKey("X-Real-IP")
                && LocalOnly.Authorize(context);

        if (TryReadBasicCredentials(http.Request.Headers.Authorization, out var supplied)
            && CryptographicOperations.FixedTimeEquals(supplied, _expected))
            return true;

        http.Response.Headers.WWWAuthenticate = "Basic realm=\"Hangfire\", charset=\"UTF-8\"";
        return false;
    }

    private static bool TryReadBasicCredentials(string? header, out byte[] credentials)
    {
        credentials = [];
        if (!AuthenticationHeaderValue.TryParse(header, out var value)
            || !"Basic".Equals(value.Scheme, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(value.Parameter))
            return false;

        try
        {
            credentials = Convert.FromBase64String(value.Parameter);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
