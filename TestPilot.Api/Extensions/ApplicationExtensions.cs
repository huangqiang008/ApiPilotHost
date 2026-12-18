namespace TestPilot.Api.Extensions;

internal static class ApplicationExtensions
{
    internal static async Task UseTestPilotAsync(this WebApplication app)
    {
        app.UseMiddleware<ExceptionMiddleware>();
        app.UseRouting();
        app.UseAuthentication();
        app.UseMiddleware<WorkspaceAccessMiddleware>();
        app.UseRateLimiter();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.MapControllers();

        await using var scope = app.Services.CreateAsyncScope();
        var initializer = scope.ServiceProvider.GetRequiredService<WorkspaceInitializer>();
        await initializer.InitializeAsync(app.Lifetime.ApplicationStopping);
    }
}
