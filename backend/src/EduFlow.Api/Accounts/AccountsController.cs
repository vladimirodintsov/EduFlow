using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using System.Security.Claims;
using EduFlow.Api.Workspaces;
using System.Text.Json.Serialization;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EduFlow.Api.Accounts;

[ApiController]
[Route("api/v1")]
[RequestSizeLimit(8192)]
[ServiceFilter<AccountCsrf>]
public sealed class AccountsController(AccountService accounts, AccountSessions sessions, IAccountMail mail,
    AccountMailQueue mailQueue, TimeProvider clock, ILogger<AccountsController> log) : ControllerBase
{
    [HttpGet("auth/csrf")]
    public IActionResult Csrf([FromServices] IAntiforgery antiforgery)
    {
        var browser = Request.Cookies[AccountBrowser.BrowserCookie];
        Response.Cookies.Append(AccountBrowser.BrowserCookie,
            AccountSecret.IsValid(browser) ? browser! : AccountSecret.Generate(),
            AccountBrowser.Cookie(clock.GetUtcNow().AddDays(7)));
        return Ok(new { token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
    }

    [HttpPost("auth/register")]
    [EnableRateLimiting("accounts-mail")]
    public IActionResult Register(EmailRequest request) => Enqueue(request, ChallengePurpose.ConfirmEmail);

    [HttpPost("auth/forgot-password")]
    [EnableRateLimiting("accounts-mail")]
    public IActionResult ForgotPassword(EmailRequest request) => Enqueue(request, ChallengePurpose.ResetPassword);

    [HttpGet("auth/confirm-email")]
    [HttpGet("auth/reset-password")]
    public IActionResult ChallengeLanding()
    {
        if (AccountBrowser.WantsHtml(Request))
            return Redirect(Request.Path.Value!.EndsWith("/reset-password", StringComparison.OrdinalIgnoreCase)
                ? "/reset" : "/verify");
        return Ok(new { method = "POST", csrf = "/api/v1/auth/csrf" });
    }

    [HttpPost("auth/confirm-email")]
    [EnableRateLimiting("accounts-challenge")]
    public Task<IActionResult> ConfirmEmail(PasswordChallenge request, CancellationToken ct) =>
        CompleteAsync(request, ChallengePurpose.ConfirmEmail, ct);

    [HttpPost("auth/reset-password")]
    [EnableRateLimiting("accounts-challenge")]
    public Task<IActionResult> ResetPassword(PasswordChallenge request, CancellationToken ct) =>
        CompleteAsync(request, ChallengePurpose.ResetPassword, ct);

    [HttpPost("auth/login")]
    [EnableRateLimiting("accounts-login")]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        if (!TryEmail(request.Email, out var email))
            return BadRequest(new { code = "invalid_email" });

        var device = Request.Headers.UserAgent.ToString();
        var token = await accounts.LoginAsync(email, request.Password, device[..Math.Min(device.Length, 256)],
            Request.Cookies[AccountBrowser.SessionCookie], ct);
        if (token is null)
        {
            log.LogInformation("Account login denied");
            return Unauthorized(new { code = "invalid_credentials" });
        }

        WriteSession(token, clock.GetUtcNow() + AccountSessions.AbsoluteLifetime);
        return NoContent();
    }

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var session = await sessions.GetCurrentAsync(UserId, SessionId, ct);
        if (session is null)
            return Unauthorized();
        var memberships = await sessions.MembershipsAsync(UserId, ct);
        return Ok(new
        {
            userId = UserId,
            memberships,
            activeMembershipId = memberships.Any(m => m.MembershipId == session.ActiveMemberId)
                ? session.ActiveMemberId : null,
            session.WorkspaceVersion
        });
    }

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("session/workspace")]
    public async Task<IActionResult> SelectWorkspace(WorkspaceRequestSelection request, CancellationToken ct)
    {
        if (!WorkspaceHttp.TryVersion(Request, out var version))
            return WorkspaceHttp.VersionRequired();
        var result = await sessions.SelectWorkspaceAsync(UserId, SessionId, request.MembershipId, version, ct);
        return result.Result == WorkspaceResult.Allowed
            ? Ok(new { result.WorkspaceVersion })
            : WorkspaceHttp.Reject(result.Result);
    }

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("auth/logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await sessions.RevokeDeviceAsync(UserId, SessionId, ct);
        ClearSession();
        return NoContent();
    }

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpGet("sessions")]
    public Task<List<DeviceSession>> Devices(CancellationToken ct) => sessions.ListAsync(UserId, SessionId, ct);

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("sessions/{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        await sessions.RevokeDeviceAsync(UserId, id, ct);
        if (id == SessionId)
            ClearSession();
        return NoContent();
    }

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("workspaces/become-teacher")]
    public async Task<IActionResult> BecomeTeacher(WorkspaceRequest request, CancellationToken ct)
    {
        var name = request.Name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            return BadRequest(new { code = "invalid_workspace_name" });

        var workspace = await sessions.BecomeTeacherAsync(UserId, SessionId, name, ct);
        if (workspace is null)
            return Unauthorized();
        if (workspace.Token is not null)
            WriteSession(workspace.Token, workspace.ExpiresAt!.Value);
        return Ok(new { workspace.TenantId });
    }

    private IActionResult Enqueue(EmailRequest request, ChallengePurpose purpose)
    {
        if (!TryEmail(request.Email, out var email))
            return BadRequest(new { code = "invalid_email" });
        var browser = BrowserHash();
        if (browser is null)
            return BadRequest(new { code = "invalid_csrf" });
        if (!mail.Available)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        return mailQueue.TryWrite(new(email, browser, purpose))
            ? Accepted()
            : StatusCode(StatusCodes.Status429TooManyRequests);
    }

    private async Task<IActionResult> CompleteAsync(PasswordChallenge request, ChallengePurpose purpose, CancellationToken ct)
    {
        var browser = BrowserHash();
        if (browser is null || !await accounts.CompleteAsync(request.Token, browser, request.Password, purpose, ct))
        {
            log.LogInformation("Account challenge denied for {Purpose}", purpose);
            return BadRequest(new { code = "invalid_challenge" });
        }
        return NoContent();
    }

    private string? BrowserHash()
    {
        var browser = Request.Cookies[AccountBrowser.BrowserCookie];
        return AccountSecret.IsValid(browser) ? AccountSecret.Hash(browser!) : null;
    }

    internal static bool TryEmail(string input, out string email)
    {
        email = input.Trim();
        return !email.Any(char.IsControl) && MailAddress.TryCreate(email, out var address) &&
            string.Equals(email, address.Address, StringComparison.Ordinal) && address.Host.Contains('.');
    }

    private Guid UserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private Guid SessionId => Guid.Parse(User.FindFirstValue(AccountAuthentication.SessionId)!);

    private void WriteSession(string token, DateTimeOffset expires) =>
        Response.Cookies.Append(AccountBrowser.SessionCookie, token, AccountBrowser.Cookie(expires));

    private void ClearSession() => Response.Cookies.Delete(AccountBrowser.SessionCookie, AccountBrowser.Cookie());

    public sealed record EmailRequest([Required, StringLength(254)] string Email);
    public sealed record LoginRequest([Required, StringLength(254)] string Email,
        [Required, StringLength(256)] string Password);
    public sealed record PasswordChallenge([Required, StringLength(64, MinimumLength = 64)] string Token,
        [Required, StringLength(256, MinimumLength = 12)] string Password);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record WorkspaceRequestSelection(Guid MembershipId);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record WorkspaceRequest([Required, StringLength(120)] string Name);
}
