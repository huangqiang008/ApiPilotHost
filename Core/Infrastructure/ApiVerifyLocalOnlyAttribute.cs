using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 工作台访问由入口认证处理；此处检查接口来源。
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ApiVerifyLocalOnlyAttribute : Attribute, Microsoft.AspNetCore.Mvc.Filters.IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(
        Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context,
        Microsoft.AspNetCore.Mvc.Filters.ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (!ApiVerifyAccess.IsLoopback(http.Connection.RemoteIpAddress) &&
            (http.RequestServices.GetService<ApiVerifyAccess>()?.LanEnabled != true || http.User.Identity?.IsAuthenticated != true))
        {
            context.Result = new ObjectResult(new { error = "请先登录已开启局域网访问的工作台。" }) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        if (!ApiVerifyAccess.SameOrigin(http.Request))
        {
            context.Result = new ObjectResult(new { error = "请求来源不符合工作台访问策略。" }) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        await next();
    }
}
