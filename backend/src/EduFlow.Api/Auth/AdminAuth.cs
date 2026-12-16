using EduFlow.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace EduFlow.Api.Auth;

/// <summary>MVP-авторизация веб-кабинета: статический токен в заголовке X-Admin-Token.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class AdminAuthAttribute : TypeFilterAttribute
{
    public AdminAuthAttribute() : base(typeof(AdminAuthFilter)) { }

    private class AdminAuthFilter : IAuthorizationFilter
    {
        private readonly AppSettings _settings;
        public AdminAuthFilter(AppSettings settings) => _settings = settings;

        public void OnAuthorization(AuthorizationFilterContext context)
        {
            var token = context.HttpContext.Request.Headers["X-Admin-Token"].FirstOrDefault();
            if (token != _settings.AdminToken)
                context.Result = new UnauthorizedObjectResult(new { error = "bad admin token" });
        }
    }
}

/// <summary>Авторизация telegram-бота: общий секретный токен в заголовке X-Bot-Token.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class BotAuthAttribute : TypeFilterAttribute
{
    public BotAuthAttribute() : base(typeof(BotAuthFilter)) { }

    private class BotAuthFilter : IAuthorizationFilter
    {
        private readonly AppSettings _settings;
        public BotAuthFilter(AppSettings settings) => _settings = settings;

        public void OnAuthorization(AuthorizationFilterContext context)
        {
            var token = context.HttpContext.Request.Headers["X-Bot-Token"].FirstOrDefault();
            if (string.IsNullOrEmpty(_settings.BotToken) || token != _settings.BotToken)
                context.Result = new UnauthorizedObjectResult(new { error = "bad bot token" });
        }
    }
}
