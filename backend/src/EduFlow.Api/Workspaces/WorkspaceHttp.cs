using EduFlow.Application.Interfaces;
using System.Globalization;
using System.Security.Claims;
using EduFlow.Api.Accounts;
using EduFlow.Infrastructure.Accounts;
using EduFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace EduFlow.Api.Workspaces;

internal static class WorkspaceHttp
{
    internal const string SessionPolicy = "workspace-session";

    internal static bool TryVersion(HttpRequest request, out long version) =>
        long.TryParse(request.Headers["X-Workspace-Version"], NumberStyles.None, CultureInfo.InvariantCulture,
            out version);

    internal static IActionResult VersionRequired() =>
        new BadRequestObjectResult(new { code = "workspace_version_required" });

    internal static IActionResult Reject(WorkspaceResult result) => result switch
    {
        WorkspaceResult.Unauthenticated => new UnauthorizedResult(),
        WorkspaceResult.Stale => new ConflictObjectResult(new { code = "workspace_changed" }),
        WorkspaceResult.Unavailable => new NotFoundObjectResult(new { code = "workspace_unavailable" }),
        WorkspaceResult.Forbidden => new ObjectResult(new { code = "workspace_forbidden" }) { StatusCode = 403 },
        _ => throw new ArgumentOutOfRangeException(nameof(result))
    };
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class WorkspaceOwnerAttribute() : AuthorizeAttribute(WorkspaceHttp.SessionPolicy), IFilterFactory
{
    public bool IsReusable => false;

    public IFilterMetadata CreateInstance(IServiceProvider services) =>
        services.GetRequiredService<WorkspaceScopeFilter>();
}

internal sealed class WorkspaceScopeFilter(TenantOperation operation, AppDbContext db) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (!WorkspaceHttp.TryVersion(http.Request, out var version))
        {
            context.Result = WorkspaceHttp.VersionRequired();
            return;
        }

        var result = await operation.RunSessionAsync(
            Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!),
            Guid.Parse(http.User.FindFirstValue(AccountAuthentication.SessionId)!),
            version, http.TraceIdentifier, async () =>
            {
                await new CoreService(db, db.TenantContext!).ExpireRequestsAsync();
                var executed = await next();
                return executed.Exception is null &&
                    (executed.Result as IStatusCodeActionResult)?.StatusCode is not >= 400;
            }, http.RequestAborted);
        if (result != WorkspaceResult.Allowed)
            context.Result = WorkspaceHttp.Reject(result);
    }
}
