using System.Threading.RateLimiting;
using EduFlow.Domain.Entities;
using EduFlow.Infrastructure.Accounts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace EduFlow.Api.Accounts;

internal static class AccountsSetup
{
    public static void AddAccounts(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(AccountOrigin.Parse(config["Accounts:PublicOrigin"]));
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AccountService>();
        services.AddScoped<AccountCredentials>();
        services.AddSingleton(TelegramOidcOptions.Load(config));
        services.AddHttpClient<TelegramOidc>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(8);
            client.MaxResponseContentBufferSize = 64 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        }).RemoveAllLoggers();
        services.AddScoped<AccountSessions>();
        services.AddScoped<AccountCsrf>();
        services.AddScoped<IAccountMail, SmtpAccountMail>();
        services.AddSingleton<AccountMailQueue>();
        services.AddHostedService<AccountMailWorker>();
        services.AddHostedService<AccountCleanup>();
        services.AddHostedService<AccountSecurityMailWorker>();
        services.AddSingleton<LoginPadding>();
        services.AddSingleton<IPasswordValidator<User>, CompromisedPasswordValidator>();
        services.AddIdentityCore<User>(options =>
        {
            options.User.AllowedUserNameCharacters = "";
            options.Password.RequiredLength = 12;
            options.Password.RequiredUniqueChars = 1;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            options.SignIn.RequireConfirmedEmail = true;
        }).AddUserStore<IdentityUserStore>().AddDefaultTokenProviders();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = AccountBrowser.CsrfHeader;
            options.SuppressReadingTokenFromFormBody = true;
            options.Cookie.Name = "__Host-eduflow-csrf";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
        });
        services.AddAuthentication(AccountAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, AccountAuthentication>(AccountAuthentication.SchemeName, _ => { });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = (rejected, _) =>
            {
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
                    rejected.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds)
                        .ToString(System.Globalization.CultureInfo.InvariantCulture);
                rejected.HttpContext.RequestServices.GetRequiredService<ILogger<AccountAuthentication>>()
                    .LogWarning("Account IP rate limit exceeded");
                return ValueTask.CompletedTask;
            };
            options.AddPolicy("accounts-mail", context => Limit(context, 12));
            options.AddPolicy("accounts-login", context => Limit(context, 30));
            options.AddPolicy("accounts-challenge", context => Limit(context, 30));
        });
    }

    private static RateLimitPartition<string> Limit(HttpContext context, int permits) =>
        RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
            });
}
