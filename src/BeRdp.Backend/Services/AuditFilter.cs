using BeRdp.Backend.Dtos.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace BeRdp.Backend.Services;

/// <summary>
/// Records who signed in and who changed what. Request contents are never written, because
/// they can hold passwords. On a Windows server the entries go to the Application event log.
/// </summary>
public sealed class AuditFilter(ILogger<AuditFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();
        var request = context.HttpContext.Request;
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) return;

        var status = executed.Exception is not null && !executed.ExceptionHandled
            ? StatusCodes.Status500InternalServerError
            : executed.Result switch
            {
                IStatusCodeActionResult result => result.StatusCode ?? StatusCodes.Status200OK,
                ChallengeResult => StatusCodes.Status401Unauthorized,
                ForbidResult => StatusCodes.Status403Forbidden,
                _ => StatusCodes.Status200OK
            };
        var user = executed.Result is ObjectResult { Value: LoginResponse signedIn }
            ? signedIn.Username
            : context.HttpContext.User.FindFirst("username")?.Value ?? "-";
        logger.LogInformation("{User} from {Address}: {Method} {Path} -> {Status}",
            user, context.HttpContext.Connection.RemoteIpAddress, request.Method, request.Path.Value, status);
    }
}
