using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

internal sealed class TestTelegramProvider(TimeProvider clock) : HttpMessageHandler
{
    public const string Issuer = "https://oauth.telegram.org";
    public const string Client = "synthetic-client";
    public const string Secret = "synthetic-secret";
    private const string Kid = "synthetic-key";
    private readonly RSA key = RSA.Create(2048);
    private readonly RSA foreignKey = RSA.Create(2048);
    private readonly ConcurrentDictionary<string, Grant> grants = new();
    private int exchanges;

    public int Exchanges => Volatile.Read(ref exchanges);

    public Flow Authorize(string url, string purpose, string subject, string? fault = null)
    {
        var uri = new Uri(url);
        var query = QueryHelpers.ParseQuery(uri.Query);
        if (uri.GetLeftPart(UriPartial.Path) != Issuer + "/auth" ||
            query["client_id"] != Client || query["redirect_uri"] != "https://eduflow.example/api/v1/auth/telegram/callback" ||
            query["response_type"] != "code" || query["scope"] != "openid" || query["code_challenge_method"] != "S256" ||
            query["code_challenge"].ToString().Length != 43 || query["nonce"].ToString().Length != 64 ||
            query["state"].ToString().Length != 64 || query.ContainsKey("code_verifier"))
            throw new InvalidOperationException("Unexpected authorization request");

        var code = Guid.NewGuid().ToString("N");
        grants[code] = new(subject, query["nonce"].ToString(), query["code_challenge"].ToString(),
            query["redirect_uri"].ToString(), fault);
        return new(purpose, query["state"].ToString(), code);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == Issuer + "/.well-known/jwks.json")
        {
            var parameters = key.ExportParameters(false);
            return Json(new { keys = new[] { new
            {
                kty = "RSA", kid = Kid, use = "sig", alg = "RS256",
                n = WebEncoders.Base64UrlEncode(parameters.Modulus!), e = WebEncoders.Base64UrlEncode(parameters.Exponent!)
            } } });
        }

        if (request.Method != HttpMethod.Post || request.RequestUri?.AbsoluteUri != Issuer + "/token")
            throw new InvalidOperationException("Unexpected outbound test OIDC request");

        Interlocked.Increment(ref exchanges);
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
        if (!grants.TryRemove(form["code"].ToString(), out var grant) || form["grant_type"] != "authorization_code" ||
            form["client_id"] != Client || form["redirect_uri"] != grant.Redirect ||
            request.Headers.Authorization?.ToString() != "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(Client + ":" + Secret)) ||
            WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) != grant.Challenge)
            return new HttpResponseMessage(HttpStatusCode.BadRequest);

        var now = clock.GetUtcNow();
        var issued = (grant.Fault switch
        {
            "old iat" => now.AddMinutes(-6),
            "future iat" => now.AddMinutes(1),
            _ => now
        }).ToUnixTimeSeconds();
        var claims = new Dictionary<string, object>
        {
            ["iss"] = grant.Fault == "issuer" ? "https://foreign.example" : Issuer,
            ["aud"] = grant.Fault == "audience" ? "foreign" : Client,
            ["sub"] = grant.Fault == "subject" ? "" : grant.Subject,
            ["iat"] = issued,
            ["exp"] = (grant.Fault == "expiry" ? now.AddSeconds(-1) : now.AddMinutes(2)).ToUnixTimeSeconds(),
            ["id"] = 123456L,
            ["preferred_username"] = "synthetic_shared_name"
        };
        if (grant.Fault != "missing nonce")
            claims["nonce"] = grant.Fault == "nonce" ? new string('0', 64) : grant.Nonce;
        if (grant.Fault == "missing iat")
            claims.Remove("iat");
        var alg = grant.Fault == "algorithm" ? "RS512" : "RS256";
        var kid = grant.Fault == "key" ? "unknown" : Kid;
        var content = Encode(new { alg, kid }) + "." + Encode(claims);
        var signingKey = grant.Fault == "signature" ? foreignKey : key;
        var signature = signingKey.SignData(Encoding.ASCII.GetBytes(content),
            alg == "RS512" ? HashAlgorithmName.SHA512 : HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return Json(new { id_token = content + "." + Base64UrlEncoder.Encode(signature) });
    }

    private static string Encode<T>(T value) => WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(value));

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            key.Dispose();
            foreignKey.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed record Grant(string Subject, string Nonce, string Challenge, string Redirect, string? Fault);

    public sealed record Flow(string Purpose, string State, string Code);
}
