using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PMS.Application.Modules.Identity;
using PMS.Contracts.Common;
using PMS.Contracts.V1.Auth;

namespace PMS.Api.Controllers.V1;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(LoginHandler loginHandler) : ControllerBase
{
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        {
            return BadRequest(ApiError.For("VALIDATION_FAILED", "Username and password are required."));
        }

        var result = await loginHandler.HandleAsync(request, cancellationToken);

        return result.Status switch
        {
            LoginStatus.Success => Ok(result.Response),
            LoginStatus.Locked => StatusCode(StatusCodes.Status423Locked,
                ApiError.For("ACCOUNT_LOCKED", "Too many failed sign-in attempts. Try again in a few minutes.")),
            LoginStatus.Disabled => StatusCode(StatusCodes.Status403Forbidden,
                ApiError.For("ACCOUNT_DISABLED", "This account is disabled.")),
            _ => Unauthorized(ApiError.For("INVALID_CREDENTIALS", "Invalid username or password."))
        };
    }
}
