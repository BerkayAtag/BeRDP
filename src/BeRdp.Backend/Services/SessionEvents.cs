using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace BeRdp.Backend.Services;

/// <summary>Checks the session behind every token and explains a refusal in the user's words.</summary>
public sealed class SessionEvents : JwtBearerEvents
{
    public override async Task TokenValidated(TokenValidatedContext context)
    {
        var validator = context.HttpContext.RequestServices.GetRequiredService<SessionTokenValidator>();
        try
        {
            if (context.Principal is null || !await validator.ValidateAsync(context.Principal, context.HttpContext.RequestAborted))
            {
                context.Fail("The session was revoked.");
            }
        }
        catch (DirectoryUnavailableException ex) { context.Fail(ex); }
    }

    public override Task Challenge(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        // Clients sign out on 401. A session that merely cannot be checked at the moment goes on later.
        return context.AuthenticateFailure is DirectoryUnavailableException
            ? WriteAsync(context.Response, StatusCodes.Status503ServiceUnavailable, DirectoryUnavailableException.Answer)
            : WriteAsync(context.Response, StatusCodes.Status401Unauthorized, new
            {
                code = "session_expired",
                message = "Oturum geçersiz, iptal edilmiş veya süresi dolmuş. Lütfen yeniden giriş yapın."
            });
    }

    public override Task Forbidden(ForbiddenContext context) =>
        WriteAsync(context.Response, StatusCodes.Status403Forbidden, new
        {
            code = "admin_required",
            message = "Bu işlem için yönetici yetkisi gerekiyor."
        });

    private static Task WriteAsync(HttpResponse response, int statusCode, object answer)
    {
        response.StatusCode = statusCode;
        return response.WriteAsJsonAsync(answer);
    }
}
