using System.Security.Claims;
using System.Text.Encodings.Web;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace EduFlow.Api.Accounts;

public sealed record AccountOrigin(string Value)
{
    public static AccountOrigin Parse(string? configured)
    {
        if (!Uri.TryCreate(configured ?? "https://localhost", UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Accounts:PublicOrigin must be an HTTPS origin.");
        return new(uri.GetLeftPart(UriPartial.Authority));
    }
}

internal static class AccountBrowser
{
    public const string SessionCookie = "__Host-eduflow";
    public const string BrowserCookie = "__Host-eduflow-browser";
    public const string CsrfHeader = "X-CSRF-Token";

    public static bool WantsHtml(HttpRequest request) =>
        request.GetTypedHeaders().Accept?.Any(value =>
            value.MediaType.Value == "text/html" && value.Quality != 0) == true;

    public static CookieOptions Cookie(DateTimeOffset? expires = null) => new()
    {
        Secure = true, HttpOnly = true, SameSite = SameSiteMode.Lax, Path = "/", Expires = expires
    };
}

internal sealed class AccountCsrf(IAntiforgery antiforgery, AccountOrigin origin) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var request = context.HttpContext.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) ||
            HttpMethods.IsOptions(request.Method))
            return;

        if (!string.Equals(request.Headers.Origin, origin.Value, StringComparison.Ordinal) ||
            string.IsNullOrEmpty(request.Headers[AccountBrowser.CsrfHeader]) ||
            !await antiforgery.IsRequestValidAsync(context.HttpContext))
            context.Result = new BadRequestObjectResult(new { code = "invalid_csrf" });
    }
}

internal sealed class AccountAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    AccountSessions sessions) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "EduFlowSession";
    public const string SessionId = "eduflow_session_id";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var session = await sessions.AuthenticateAsync(Request.Cookies[AccountBrowser.SessionCookie], Context.RequestAborted);
        if (session is null)
            return AuthenticateResult.NoResult();

        Claim[] claims = [
            new(ClaimTypes.NameIdentifier, session.UserId.ToString()),
            new(SessionId, session.Id.ToString())
        ];
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
            new ClaimsIdentity(claims, SchemeName)), SchemeName));
    }
}
