using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EduFlow.Api.Accounts;

[ApiController]
[Route("api/v1/auth")]
[RequestSizeLimit(8192)]
[ServiceFilter<AccountCsrf>]
[EnableRateLimiting("accounts-challenge")]
public sealed class AccountCredentialsController(AccountCredentials credentials, TelegramOidc telegram,
    IDataProtectionProvider protection, IAccountMail mail, AccountMailQueue mailQueue,
    TimeProvider clock, ILogger<AccountCredentialsController> log) : ControllerBase
{
    private readonly IDataProtector verifierProtector = protection.CreateProtector("EduFlow.TelegramOidc.Pkce.v1");

    [HttpPost("telegram/start")]
    public async Task<IActionResult> TelegramStart(TelegramStartRequest request, CancellationToken ct)
    {
        if (!telegram.Enabled)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var context = Browser();
        if (context is null || ParsePurpose(request.Purpose) is not { } purpose)
            return Denied("telegram.start");

        var state = AccountSecret.Generate();
        var nonce = AccountSecret.Generate();
        var verifier = AccountSecret.Generate();
        if (!await credentials.StartTelegramAsync(context, purpose, state, verifierProtector.Protect(verifier),
                AccountSecret.HashText(nonce), request.FreshProof, ct))
            return Denied("telegram.start");
        return Ok(new { authorizationUrl = telegram.Authorize(state, nonce, verifier) });
    }

    // Move the callback parameters to a fragment on the same-origin UI. Completion still requires POST.
    [HttpGet("telegram/callback")]
    public IActionResult TelegramLanding()
    {
        if (!AccountBrowser.WantsHtml(Request))
            return Ok(new { method = "POST", csrf = "/api/v1/auth/csrf" });
        var fragment = QueryString.Create(new Dictionary<string, string?>
        {
            ["code"] = Request.Query["code"].ToString(),
            ["state"] = Request.Query["state"].ToString()
        }).Value![1..];
        // RedirectResultExecutor logs its destination, which contains the OAuth parameters here.
        Response.Headers.Location = "/auth/callback#" + fragment;
        return StatusCode(StatusCodes.Status302Found);
    }

    [HttpPost("telegram/callback")]
    public async Task<IActionResult> TelegramComplete(TelegramCompleteRequest request, CancellationToken ct)
    {
        if (!telegram.Enabled)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        var context = Browser();
        if (context is null || ParsePurpose(request.Purpose) is not { } purpose)
            return Denied("telegram.callback");

        var state = await credentials.TakeTelegramStateAsync(context, purpose, request.State, ct);
        if (state is null)
            return Denied("telegram.callback");

        string verifier;
        try { verifier = verifierProtector.Unprotect(state.ProtectedVerifier!); }
        catch (CryptographicException) { return Denied("telegram.callback"); }

        var subject = await telegram.ExchangeAsync(request.Code, verifier, state.NonceHash!, state.IssuedAt, ct);
        if (subject is null || state.ExpiresAt <= clock.GetUtcNow())
            return Denied("telegram.callback");

        if (purpose == CredentialPurpose.TelegramLogin)
            return SessionResult(await credentials.TelegramLoginAsync(TelegramOidc.Issuer, subject, Device,
                Request.Cookies[AccountBrowser.SessionCookie], state.ExpiresAt, ct), "telegram.login");

        var proof = await credentials.TelegramProofAsync(context, state, TelegramOidc.Issuer, subject, ct);
        return proof is null ? Denied("telegram.proof") : Ok(new { proof });
    }

    [HttpPost("telegram/recover")]
    public async Task<IActionResult> TelegramRecover(ProofRequest request, CancellationToken ct)
    {
        var context = Browser();
        return context is null ? Denied("telegram.recovery") : SessionResult(
            await credentials.RecoverAsync(context, request.Proof, Device, Request.Cookies[AccountBrowser.SessionCookie], ct),
            "telegram.recovery");
    }

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpGet("methods")]
    public Task<CredentialMethods> Methods(CancellationToken ct) =>
        credentials.MethodsAsync(Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!), ct);

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("methods/email/reauthenticate")]
    [EnableRateLimiting("accounts-login")]
    public async Task<IActionResult> EmailReauthenticate(PasswordRequest request, CancellationToken ct)
    {
        var context = Browser();
        var proof = context is null ? null : await credentials.ReauthenticateEmailAsync(context, request.Password, ct);
        return proof is null ? Denied("email.reauthentication") : Ok(new { proof });
    }

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("methods/email/start")]
    [EnableRateLimiting("accounts-mail")]
    public IActionResult EmailStart(LinkEmailStartRequest request)
    {
        var context = Browser();
        if (context is null || !AccountsController.TryEmail(request.Email, out var email))
            return Denied("email.link.start");
        if (!mail.Available)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        return mailQueue.TryWrite(new(email, context.BrowserHash, ChallengePurpose.LinkEmail, context, request.FreshProof))
            ? Accepted()
            : StatusCode(StatusCodes.Status429TooManyRequests);
    }

    [HttpGet("methods/email/confirm")]
    public IActionResult EmailLanding() => AccountBrowser.WantsHtml(Request)
        ? Redirect("/settings/email/confirm")
        : Ok(new { method = "POST", csrf = "/api/v1/auth/csrf" });

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("methods/email/confirm")]
    public Task<IActionResult> EmailConfirm(LinkEmailConfirmRequest request, CancellationToken ct) =>
        ChangeAsync(CredentialChange.LinkEmail, request.FreshProof, request.Token, request.Password, ct);

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("methods/telegram/confirm")]
    public Task<IActionResult> TelegramConfirm(LinkTelegramRequest request, CancellationToken ct) =>
        ChangeAsync(CredentialChange.LinkTelegram, request.FreshProof, request.Proof, null, ct);

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("methods/email/unlink")]
    public Task<IActionResult> EmailUnlink(ProofRequest request, CancellationToken ct) =>
        ChangeAsync(CredentialChange.UnlinkEmail, request.Proof, null, null, ct);

    [Authorize(AuthenticationSchemes = AccountAuthentication.SchemeName)]
    [HttpPost("methods/telegram/unlink")]
    public Task<IActionResult> TelegramUnlink(ProofRequest request, CancellationToken ct) =>
        ChangeAsync(CredentialChange.UnlinkTelegram, request.Proof, null, null, ct);

    private async Task<IActionResult> ChangeAsync(CredentialChange change, string freshProof, string? newProof,
        string? password, CancellationToken ct)
    {
        var context = Browser();
        return context is null ? Denied(change.ToString()) : SessionResult(
            await credentials.ChangeAsync(context, change, freshProof, newProof, password, TelegramOidc.Issuer, ct),
            change.ToString());
    }

    private CredentialContext? Browser()
    {
        var browser = Request.Cookies[AccountBrowser.BrowserCookie];
        if (!AccountSecret.IsValid(browser))
            return null;
        return new(AccountSecret.Hash(browser!),
            Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : null,
            Guid.TryParse(User.FindFirstValue(AccountAuthentication.SessionId), out var sessionId) ? sessionId : null);
    }

    private string Device
    {
        get
        {
            var agent = Request.Headers.UserAgent.ToString();
            return agent[..Math.Min(agent.Length, 256)];
        }
    }

    private IActionResult SessionResult(CredentialSession? session, string action)
    {
        if (session is null)
            return Denied(action);
        Response.Cookies.Append(AccountBrowser.SessionCookie, session.Token, AccountBrowser.Cookie(session.ExpiresAt));
        return NoContent();
    }

    private BadRequestObjectResult Denied(string action)
    {
        log.LogInformation("Account credential operation denied ({Action})", action);
        return BadRequest(new { code = "invalid_credential_proof" });
    }

    private static CredentialPurpose? ParsePurpose(string value) => value switch
    {
        "login" => CredentialPurpose.TelegramLogin,
        "recovery" => CredentialPurpose.TelegramRecovery,
        "link" => CredentialPurpose.TelegramLink,
        "reauthenticate" => CredentialPurpose.TelegramReauthenticate,
        _ => null
    };

    public sealed record TelegramStartRequest([Required, StringLength(20)] string Purpose,
        [StringLength(64)] string? FreshProof);
    public sealed record TelegramCompleteRequest([Required, StringLength(20)] string Purpose,
        [Required, StringLength(64, MinimumLength = 64)] string State,
        [Required, StringLength(2048)] string Code);
    public sealed record ProofRequest([Required, StringLength(64, MinimumLength = 64)] string Proof);
    public sealed record PasswordRequest([Required, StringLength(256)] string Password);
    public sealed record LinkTelegramRequest([Required, StringLength(64, MinimumLength = 64)] string Proof,
        [Required, StringLength(64, MinimumLength = 64)] string FreshProof);
    public sealed record LinkEmailStartRequest([Required, StringLength(254)] string Email,
        [Required, StringLength(64, MinimumLength = 64)] string FreshProof);
    public sealed record LinkEmailConfirmRequest([Required, StringLength(64, MinimumLength = 64)] string Token,
        [Required, StringLength(64, MinimumLength = 64)] string FreshProof,
        [Required, StringLength(256, MinimumLength = 12)] string Password);
}
