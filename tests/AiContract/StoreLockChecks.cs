using FarmPaperlessService.ApiVerify;

internal static class StoreLockChecks
{
    internal static async Task RunAsync(ApiVerifyStore store)
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR")!, "data", "workspace.json");
        var originalName = await store.ReadAsync(s => s.Workspace.Plans[0].Name);
        var lockedFile = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var write = store.WriteAsync(s => { s.Workspace.Plans[0].Name = "lock-retry-check"; return true; });
        try
        {
            await Task.Delay(70);
            if (write.IsCompleted) throw new Exception("状态文件被占用时未等待重试");
        }
        finally { lockedFile.Dispose(); }
        await write;
        if (await store.ReadAsync(s => s.Workspace.Plans[0].Name) != "lock-retry-check") throw new Exception("文件释放后状态未保存");
        using (var blockedFile = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { await store.WriteAsync(s => { s.Workspace.Plans[0].Name = "must-not-save"; return true; }); throw new Exception("持续占用未报错"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (await store.ReadAsync(s => s.Workspace.Plans[0].Name) != "lock-retry-check") throw new Exception("保存失败后内存状态被更改");
        if (Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any()) throw new Exception("失败保存留下临时文件");
        await store.WriteAsync(s => { s.Workspace.Plans[0].Name = originalName; return true; });
        Console.WriteLine("PASS: bounded Windows state-file replacement retry, eventual success, persistent lock error and failed-write rollback.");
    }
}
