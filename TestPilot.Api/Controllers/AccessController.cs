using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;

namespace TestPilot.Api.Controllers;

[ApiController]
[Route("access")]
public sealed class AccessController(IAccessService access) : ControllerBase
{
    [HttpGet("session")]
    public SessionDto Session() => new(User.Identity?.IsAuthenticated == true, User.Identity?.Name,
        access.SetupRequired, access.SetupRequired && TestPilotAccess.IsLoopback(HttpContext.Connection.RemoteIpAddress));

    [HttpPost("setup")]
    [EnableRateLimiting("login")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Setup([FromBody] LoginRequest request)
    {
        if (!TestPilotAccess.IsLoopback(HttpContext.Connection.RemoteIpAddress))
            return StatusCode(403, new ErrorDto("请在工作台所在电脑上创建账号。"));
        var user = access.Setup(request.Username, request.Password);
        await HttpContext.SignInAsync(TestPilotAccess.Scheme, user);
        return Ok(new LoginDto(true));
    }

    [HttpPost("login")]
    [EnableRateLimiting("login")]
    [RequestSizeLimit(8192)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        var user = access.Authenticate(request.Username, request.Password);
        if (user is null) return Unauthorized(new ErrorDto("账号或密码错误。"));
        await HttpContext.SignInAsync(TestPilotAccess.Scheme, user);
        return Ok(new LoginDto(true));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(TestPilotAccess.Scheme);
        return Ok();
    }
}
