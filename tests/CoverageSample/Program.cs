var app = WebApplication.CreateBuilder(args).Build();
app.MapGet("/ready", () => Results.Ok(Environment.GetEnvironmentVariable("TESTPILOT_INSTANCE") ?? Environment.ProcessId.ToString()));
app.MapGet("/query", (int library) => new { result = Catalog.Query(library) });
app.MapPost("/stop", (IHostApplicationLifetime lifetime) =>
{
    lifetime.StopApplication();
    return Results.Ok();
});
app.Run();

public static class Catalog
{
    public static string Query(int library)
    {
        if (library == 1)
            return "standard";
        return "custom";
    }

    public static string Uncalled(int id)
    {
        if (id > 0)
            return "present";
        return "absent";
    }
}
