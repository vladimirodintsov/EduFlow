using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EduFlow.Api.Accounts;

public sealed class TelegramOidcOptions(string? clientId, string? clientSecret)
{
    internal string ClientId { get; } = clientId ?? "";
    internal string ClientSecret { get; } = clientSecret ?? "";
    internal bool Enabled => ClientId.Length != 0 && ClientSecret.Length != 0;

    internal static TelegramOidcOptions Load(IConfiguration configuration)
    {
        var clientId = configuration["Accounts:Telegram:ClientId"];
        var secretFile = configuration["Accounts:Telegram:ClientSecretFile"];
        if (clientId is null && secretFile is null)
            return new(null, null);
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secretFile))
            throw new InvalidOperationException("Telegram OIDC requires a client ID and a client secret file.");
        var secret = File.ReadAllText(secretFile).Trim();
        if (secret.Length == 0)
            throw new InvalidOperationException("Telegram OIDC client secret file is empty.");
        return new(clientId, secret);
    }
}

public sealed class TelegramOidc(HttpClient http, TelegramOidcOptions options, AccountOrigin origin, TimeProvider clock,
    ILogger<TelegramOidc> log)
{
    internal const string Issuer = "https://oauth.telegram.org";
    internal const string Callback = "/api/v1/auth/telegram/callback";
    private const string JwtAlgorithm = SecurityAlgorithms.RsaSha256;
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);
    internal bool Enabled => options.Enabled;
    private string RedirectUri => origin.Value + Callback;

    internal string Authorize(string state, string nonce, string verifier) => QueryHelpers.AddQueryString(
        Issuer + "/auth", new Dictionary<string, string?>
        {
            ["client_id"] = options.ClientId, ["redirect_uri"] = RedirectUri, ["response_type"] = "code",
            ["scope"] = "openid", ["state"] = state, ["nonce"] = nonce,
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        });

    internal async Task<string?> ExchangeAsync(string code, string verifier, string nonceHash, DateTimeOffset started,
        CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Issuer + "/token");
            var credentials = $"{FormEncode(options.ClientId)}:{FormEncode(options.ClientSecret)}";
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.ASCII.GetBytes(credentials)));
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri,
                ["client_id"] = options.ClientId, ["code_verifier"] = verifier
            });
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            if (body.RootElement.ValueKind != JsonValueKind.Object ||
                !body.RootElement.TryGetProperty("id_token", out var idToken) ||
                idToken.ValueKind != JsonValueKind.String || idToken.GetString() is not { Length: > 0 and <= 16384 } token)
                return null;

            var jwks = await http.GetStringAsync(Issuer + "/.well-known/jwks.json", ct);
            return await ValidateAsync(token, jwks, nonceHash, started);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is
            HttpRequestException or OperationCanceledException or JsonException or ArgumentException or SecurityTokenException)
        {
            // Provider payloads, exception messages and credentials are sensitive.
            log.LogInformation("Telegram OIDC exchange rejected ({ErrorType})", ex.GetType().Name);
            return null;
        }
    }

    private async Task<string?> ValidateAsync(string token, string jwks, string nonceHash, DateTimeOffset started)
    {
        var handler = new JsonWebTokenHandler { MaximumTokenSizeInBytes = 16384 };
        if (!handler.CanReadToken(token))
            return null;
        var jwt = handler.ReadJsonWebToken(token);
        if (jwt.Alg != JwtAlgorithm || string.IsNullOrEmpty(jwt.Kid))
            return null;

        var keys = new JsonWebKeySet(jwks).Keys.Where(key => key.Kid == jwt.Kid && key.Kty == "RSA" &&
            key.D is null && (key.Use is null or "sig") && (key.Alg is null or JwtAlgorithm)).ToArray();
        if (keys.Length != 1)
            return null;
        var now = clock.GetUtcNow();
        var result = await handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = Issuer, ValidAudience = options.ClientId, IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidAlgorithms = [JwtAlgorithm], IssuerSigningKeys = keys, TryAllIssuerSigningKeys = false,
            RequireSignedTokens = true, ValidateIssuerSigningKey = true, RequireExpirationTime = true,
            LifetimeValidator = (notBefore, expires, _, _) =>
                expires > now.UtcDateTime && (notBefore is null || notBefore <= now.UtcDateTime + ClockSkew) &&
                (notBefore is null || notBefore <= expires)
        });
        if (!result.IsValid)
            return null;

        using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(jwt.EncodedHeader));
        using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(jwt.EncodedPayload));
        if (HasDuplicateProperties(header.RootElement) || HasDuplicateProperties(payload.RootElement) ||
            header.RootElement.TryGetProperty("crit", out _) || header.RootElement.TryGetProperty("b64", out _))
            return null;
        var claims = payload.RootElement;
        var subject = StringClaim(claims, "sub");
        var nonce = StringClaim(claims, "nonce");
        if (subject is not { Length: > 0 and <= 255 } || subject.Any(c => c is < '!' or > '~') ||
            !AccountSecret.IsValid(nonce) || !CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(AccountSecret.HashText(nonce!)), Convert.FromHexString(nonceHash)))
            return null;

        // Require a single audience for this client, and validate azp when present.
        if (!jwt.Audiences.SequenceEqual([options.ClientId], StringComparer.Ordinal) ||
            (claims.TryGetProperty("azp", out _) && StringClaim(claims, "azp") != options.ClientId) ||
            StringClaim(claims, "iss") != Issuer ||
            !TryNumericDate(claims, "iat", out var iat) || !TryNumericDate(claims, "exp", out var exp) ||
            iat < (started - ClockSkew).ToUnixTimeSeconds() || iat > (now + ClockSkew).ToUnixTimeSeconds() ||
            exp <= now.ToUnixTimeSeconds() || exp <= iat)
            return null;

        return subject;
    }

    private static bool HasDuplicateProperties(JsonElement element) =>
        element.ValueKind != JsonValueKind.Object ||
        element.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal).Any(group => group.Count() > 1);

    private static string? StringClaim(JsonElement claims, string name) =>
        claims.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryNumericDate(JsonElement claims, string name, out long date)
    {
        date = 0;
        return claims.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out date);
    }

    private static string FormEncode(string value) =>
        System.Net.WebUtility.UrlEncode(value);
}
