namespace TestPilot.Api.Middlewares;

internal sealed class ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try { await next(context); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted) context.Response.StatusCode = 499;
        }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            var (status, message) = ex switch
            {
                BusinessException { Kind: FailureKind.Invalid } => (400, ex.Message),
                KeyNotFoundException => (404, "项目或记录不存在，请刷新后重试。"),
                BusinessException { Kind: FailureKind.Missing } => (404, ex.Message),
                BusinessException { Kind: FailureKind.Conflict } => (409, ex.Message),
                BusinessException { Kind: FailureKind.Gone } => (410, ex.Message),
                MissingAttachmentException => (503, ex.Message),
                BadHttpRequestException bad => (bad.StatusCode, "请求格式或大小不符合要求。"),
                _ => (500, "工作台服务异常，请查阅服务日志。")
            };
            if (status >= 500) logger.LogError(ex, "Request {TraceId} failed", context.TraceIdentifier);
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new ErrorDto(message));
        }
    }
}
