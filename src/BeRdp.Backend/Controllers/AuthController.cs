using System.Net;
using System.Security.Claims;
using System.Security.Principal;
using System.Text;
using BeRdp.Backend.Data;
using BeRdp.Backend.Dtos.Auth;
using BeRdp.Backend.Dtos.Requests;
using BeRdp.Backend.Models;
using BeRdp.Backend.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace BeRdp.Backend.Controllers;

[ApiController]
[Route("")]
public class AuthController(
    AppDbContext dbContext,
    IJwtTokenService jwtTokenService,
    IActiveDirectoryConfigurationService activeDirectoryConfigurationService,
    IActiveDirectoryService activeDirectoryService,
    DirectorySignInService directorySignInService,
    UserAuthorizationService authorizationService,
    LoginThrottle throttle,
    ILogger<AuthController> logger) : ControllerBase
{
    // Verified for unknown names, so that they take as long to refuse as a wrong password.
    private static readonly Lazy<string> UnknownUserHash = new(() => BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString()));

    [AllowAnonymous]
    [HttpGet("login/options")]
    public async Task<IActionResult> GetLoginOptions(
        [FromServices] IConfiguration configuration, [FromServices] IDomainMembership membership, CancellationToken cancellationToken) =>
        Ok(new
        {
            windowsSso = WindowsSignIn.IsEnabled(configuration, membership) &&
                (await activeDirectoryConfigurationService.GetAsync(cancellationToken)).Enabled
        });

    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("login")]
    public async Task<ActionResult<LoginResponse>> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var identifier = (request.Username ?? string.Empty).Trim();
        if (identifier.Length == 0 || string.IsNullOrWhiteSpace(request.Password))
        {
            return InvalidCredentials();
        }
        if (!throttle.TryBegin(identifier, ClientAddress, out var retryAfter))
        {
            return TooManyAttempts(retryAfter);
        }

        var (local, isExactLocal) = await LoginIdentityResolver.FindLocalUserAsync(dbContext, identifier, cancellationToken);
        // Local accounts never depend on the directory; they are the way in when it is broken.
        if (!isExactLocal && await activeDirectoryConfigurationService.GetAsync(cancellationToken) is { Enabled: true } configuration)
        {
            try
            {
                var account = await activeDirectoryService.AuthenticateAsync(identifier, request.Password, configuration, cancellationToken);
                if (account is not null)
                {
                    throttle.Succeed(identifier, ClientAddress);
                    return await SignInDirectoryUserAsync(account, configuration, cancellationToken);
                }
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(ex, "AD login could not be completed.");
                if (local is null)
                {
                    throttle.Cancel(identifier, ClientAddress);
                    return DirectoryUnavailable();
                }
            }
        }

        var isValid = BCrypt.Net.BCrypt.Verify(request.Password,
            string.IsNullOrEmpty(local?.PasswordHash) ? UnknownUserHash.Value : local.PasswordHash);
        if (local is null || string.IsNullOrEmpty(local.PasswordHash) || !isValid)
        {
            return InvalidCredentials();
        }

        throttle.Succeed(identifier, ClientAddress);
        // Console access is enforced by the Admin Console UI and the protected
        // admin endpoints; entitlement-only users still need a client token.
        return Ok(await CreateLoginResponseAsync(local, [], cancellationToken));
    }

    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [HttpPost("login/windows")]
    public async Task<ActionResult<LoginResponse>> LoginWithWindows(
        [FromServices] IConfiguration configuration, [FromServices] IDomainMembership membership, CancellationToken cancellationToken)
    {
        var directoryConfiguration = await activeDirectoryConfigurationService.GetAsync(cancellationToken);
        if (!OperatingSystem.IsWindows() || !WindowsSignIn.IsEnabled(configuration, membership) || !directoryConfiguration.Enabled)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { code = "sso_disabled", message = "Windows hesabıyla giriş bu sunucuda kapalı. Kullanıcı adı ve parolanızla giriş yapın." });
        }
        var result = await HttpContext.AuthenticateAsync(NegotiateDefaults.AuthenticationScheme);
        if (!result.Succeeded || result.Principal?.Identity is not WindowsIdentity { User: not null } identity)
        {
            return Challenge(NegotiateDefaults.AuthenticationScheme);
        }
        if (!WindowsSignIn.IsKerberos(identity))
        {
            return Unauthorized(new { code = "kerberos_required", message = WindowsSignIn.KerberosRequired });
        }
        try
        {
            var account = await activeDirectoryService.FindBySidAsync(identity.User.Value, directoryConfiguration, cancellationToken);
            return account is null
                ? NoAccess("Windows hesabınız BeRDP'nin bağlı olduğu domainde bulunamadı veya etkin değil.")
                : await SignInDirectoryUserAsync(account, directoryConfiguration, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            logger.LogWarning(ex, "Windows SSO AD identity resolution failed.");
            return DirectoryUnavailable();
        }
    }

    [Authorize]
    [EnableRateLimiting("login")]
    [HttpPost("account/password")]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var user = await dbContext.Users.SingleAsync(x => x.Id == userId, cancellationToken);
        if (user.IsActiveDirectoryUser)
        {
            return BadRequest(new { message = "AD parolası domain üzerinden değiştirilmelidir." });
        }
        if (Encoding.UTF8.GetByteCount(request.NewPassword) > 72)
        {
            return BadRequest(new { message = "Yeni parola UTF-8 olarak en fazla 72 byte olabilir." });
        }
        // A stolen session must not become a way to guess the password.
        if (!throttle.TryBegin(user.Username, ClientAddress, out var retryAfter))
        {
            return TooManyAttempts(retryAfter);
        }
        if (!BCrypt.Net.BCrypt.Verify(request.CurrentPassword, user.PasswordHash))
        {
            return BadRequest(new { message = "Mevcut parola hatalı." });
        }

        throttle.Succeed(user.Username, ClientAddress);
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await dbContext.SaveChangesAsync(cancellationToken);
        return Ok(new { message = "Parola değiştirildi. Tüm oturumlar iptal edildi; yeniden giriş yapın." });
    }

    private IPAddress? ClientAddress => HttpContext.Connection.RemoteIpAddress;

    private async Task<ActionResult<LoginResponse>> SignInDirectoryUserAsync(
        ActiveDirectoryDirectoryUser account, ActiveDirectoryConfiguration configuration, CancellationToken cancellationToken)
    {
        var result = await directorySignInService.SignInAsync(account, configuration, cancellationToken);
        return result.User is null
            ? NoAccess(result.Refusal!)
            : Ok(await CreateLoginResponseAsync(result.User, result.Groups, cancellationToken));
    }

    private async Task<LoginResponse> CreateLoginResponseAsync(
        User user, IReadOnlyList<string> adGroupNames, CancellationToken cancellationToken)
    {
        var effectiveIsAdmin = await authorizationService.IsAdminAsync(user, adGroupNames, cancellationToken);

        var previousLastLogin = user.LastLoginAtUtc;
        user.LastLoginAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(cancellationToken);

        var token = jwtTokenService.GenerateToken(user, effectiveIsAdmin);
        var console = UserAuthorizationService.EffectiveConsoleAccess(user, effectiveIsAdmin);
        return new LoginResponse
        {
            UserId = user.Id,
            Username = user.Username,
            DisplayName = user.DisplayName,
            IsAdmin = effectiveIsAdmin,
            IsActiveDirectoryUser = user.IsActiveDirectoryUser,
            RdpUsername = ActiveDirectoryIdentity.RdpUsernameOf(user) ?? user.Username,
            Token = token,
            LastLoginAtUtc = previousLastLogin,
            CanAccessAdminConsole = console.CanAccess,
            ConsoleRole = console.Role
        };
    }

    // One answer for every wrong combination, so that it does not reveal which accounts exist.
    private UnauthorizedObjectResult InvalidCredentials() =>
        Unauthorized(new { message = "Kullanıcı adı veya parola hatalı." });

    private ObjectResult NoAccess(string message) =>
        StatusCode(StatusCodes.Status403Forbidden, new { code = "no_access", message });

    private ObjectResult DirectoryUnavailable() => StatusCode(StatusCodes.Status503ServiceUnavailable, new
    {
        code = "directory_unavailable",
        message = "Şirket dizinine şu anda ulaşılamıyor. Biraz sonra yeniden deneyin; sürerse BT yöneticinize haber verin."
    });

    private ObjectResult TooManyAttempts(TimeSpan retryAfter) =>
        StatusCode(StatusCodes.Status429TooManyRequests, new { code = "too_many_attempts", message = LoginThrottle.Describe(retryAfter) });
}
