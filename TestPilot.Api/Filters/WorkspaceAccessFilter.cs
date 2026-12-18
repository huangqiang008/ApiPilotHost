using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Filters;

/// <summary>
/// 按工作台访问策略检查接口来源和可选登录状态。
/// </summary>
internal sealed class WorkspaceAccessFilter(TestPilotAccess access, McpLanToken mcpToken) : Microsoft.AspNetCore.Mvc.Filters.IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(
        Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context,
        Microsoft.AspNetCore.Mvc.Filters.ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (context.Controller is McpController
            ? !mcpToken.Allows(http, access)
            : !TestPilotAccess.IsLoopback(http.Connection.RemoteIpAddress) && (!access.IsLanClient(http) || access.NeedsLogin(http)))
        {
            context.Result = new ObjectResult(new { error = "当前连接无权访问工作台。" }) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        if (!TestPilotAccess.SameOrigin(http.Request))
        {
            context.Result = new ObjectResult(new { error = "请求来源不符合工作台访问策略。" }) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        await next();
    }
}
