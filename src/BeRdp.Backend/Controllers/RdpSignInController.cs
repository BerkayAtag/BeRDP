using System.Globalization;
using System.Security.Claims;
using BeRdp.Backend.Data;
using BeRdp.Backend.Dtos.Requests;
using BeRdp.Backend.Dtos.Responses;
using BeRdp.Backend.Models;
using BeRdp.Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace BeRdp.Backend.Controllers;

/// <summary>
/// Lets the desktop client sign in to Remote Desktop with the user's own Windows account. The
/// answers are only ever about the signed-in user, and a password is checked but never kept.
/// </summary>
[ApiController]
[Route("account/rdp-sign-in")]
[Authorize]
public sealed class RdpSignInController(
    AppDbContext dbContext,
    IActiveDirectoryConfigurationService activeDirectoryConfigurationService,
    IActiveDirectoryService activeDirectoryService,
    LoginThrottle throttle,
    ILogger<RdpSignInController> logger) : ControllerBase
{
    /// <summary>The version changes with the password, so the client can drop a saved password that is out of date.</summary>
    [HttpGet]
    public async Task<ActionResult<RdpSignInResponse>> Get(CancellationToken cancellationToken)
    {
        if (await FindDirectoryUserAsync(cancellationToken) is not { } user) return Ok(new RdpSignInResponse());
        try
        {
            ActiveDirectoryDirectoryUser? account = null;
            if (user.Sid is not null)
            {
                var configuration = await activeDirectoryConfigurationService.GetAsync(cancellationToken);
                account = await activeDirectoryService.FindBySidAsync(user.Sid, configuration, cancellationToken);
            }
            return Ok(new RdpSignInResponse
            {
                Username = ActiveDirectoryIdentity.RdpUsernameOf(user),
                PasswordVersion = account?.PasswordLastSetUtc?.Ticks.ToString(CultureInfo.InvariantCulture),
                Sid = user.Sid
            });
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Password version could not be read.");
            return Unavailable();
        }
    }

    [HttpPost("verify")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> Verify([FromBody] VerifyRdpPasswordRequest request, CancellationToken cancellationToken)
    {
        if (await FindDirectoryUserAsync(cancellationToken) is not { } user)
        {
            return BadRequest(new { message = "Bu hesap bir domain hesabı değil." });
        }
        var address = HttpContext.Connection.RemoteIpAddress;
        if (!throttle.TryBegin(user.Username, address, out var retryAfter))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new { code = "too_many_attempts", message = LoginThrottle.Describe(retryAfter) });
        }
        try
        {
            var configuration = await activeDirectoryConfigurationService.GetAsync(cancellationToken);
            if (await activeDirectoryService.AuthenticateAsync(
                    user.Sid ?? user.UserPrincipalName ?? user.Username, request.Password, configuration, cancellationToken) is null)
            {
                return BadRequest(new { code = "wrong_password", message = "Windows parolanız doğrulanamadı. Parolayı kontrol edip yeniden yazın." });
            }
            throttle.Succeed(user.Username, address);
            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            throttle.Cancel(user.Username, address);
            logger.LogWarning(ex, "Windows password could not be checked.");
            return Unavailable();
        }
    }

    private async Task<User?> FindDirectoryUserAsync(CancellationToken cancellationToken) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            ? await dbContext.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId && x.IsActiveDirectoryUser, cancellationToken)
            : null;

    private ObjectResult Unavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable, new
    {
        code = "directory_unavailable",
        message = "Şirket dizinine şu anda ulaşılamıyor. Biraz sonra yeniden deneyin."
    });
}
