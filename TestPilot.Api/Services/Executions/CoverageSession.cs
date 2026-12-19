using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace TestPilot.Api.Services.Executions;

/// <summary>只启动受信任目录的副本。探活必须返回本批实例标记，避免向占用该端口的其他服务发送业务或停止请求。</summary>
internal sealed class CoverageSession(CoverageProfile profile, BatchCoverage summary) : IAsyncDisposable
{
    private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { BaseAddress = new Uri(profile.BaseUrl), Timeout = TimeSpan.FromSeconds(3) };
    private readonly string instance = Guid.NewGuid().ToString("N");
    private readonly string work = Path.Combine(Path.GetTempPath(), "TestPilot-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, Dictionary<string, string>> symbols = [];
    private Process? process;
    private bool owned;
    private async Task<bool> MatchesAsync(CancellationToken ct) =>
        process is { HasExited: false } && (await client.GetStringAsync(profile.ReadyPath, ct)).Trim().Trim('"') == instance;

    internal async Task StartAsync(CancellationToken ct)
    {
        var build = summary.Build!;
        using (var listener = new TcpListener(IPAddress.Loopback, client.BaseAddress!.Port)) listener.Start();
        Directory.CreateDirectory(work);
        var copy = Path.Combine(work, "app");
        Directory.CreateDirectory(copy);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var directory in Directory.EnumerateDirectories(profile.Directory, "*", options))
            Directory.CreateDirectory(Path.Combine(copy, Path.GetRelativePath(profile.Directory, directory)));
        foreach (var file in Directory.EnumerateFiles(profile.Directory, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(copy, Path.GetRelativePath(profile.Directory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
        foreach (var (file, hash) in build.Hashes)
            if (CoverageProfile.Hash(Path.Combine(copy, file)) != hash) throw new IOException("构建在预检后已变化。");
        foreach (var module in profile.Modules.Distinct())
            symbols[module] = CoverageReader.Documents(Path.Combine(copy, module));

        var info = new ProcessStartInfo(profile.Tool) { WorkingDirectory = copy, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { profile.Entry, "--include-test-assembly", "--target", "dotnet", "--targetargs",
            profile.Entry, "--output", Path.Combine(work,"raw.json"), "--format", "json", "--exclude-assemblies-without-sources", "None" })
            info.ArgumentList.Add(arg);
        foreach (var rule in build.Rules.Split(',')) { info.ArgumentList.Add("--include"); info.ArgumentList.Add(rule); }
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("TESTPILOT_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("APIVERIFY_", StringComparison.OrdinalIgnoreCase)).ToArray()) info.Environment.Remove(key);
        info.Environment["ASPNETCORE_URLS"] = profile.BaseUrl;
        info.Environment["TESTPILOT_INSTANCE"] = instance;
        process = Process.Start(info) ?? throw new IOException("无法启动 Coverlet。");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!process.HasExited)
        {
            limit.Token.ThrowIfCancellationRequested();
            try
            {
                if (!await MatchesAsync(limit.Token)) throw new IOException("端口上的服务未返回本批实例标记。");
                owned = true;
                return;
            }
            catch (HttpRequestException e) when (e.StatusCode == null) { await Task.Delay(100, limit.Token); }
        }
        throw new IOException($"采集器提前退出，退出码 {process.ExitCode}。");
    }

    private async Task<string> ReadReportAsync()
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await File.ReadAllTextAsync(Path.Combine(work, "raw.json")); }
            catch (IOException) when (attempt < 3) { await Task.Delay(200 << attempt); }
        }
    }

    internal void Fail(Exception error)
    {
        summary.Status = "incomplete";
        summary.Diagnostic = error.Message;
        summary.Branches = summary.Lines = summary.Methods = null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!owned) return;
            if (!await MatchesAsync(default)) throw new IOException("服务异常退出或端口归属变化。");
            using var stop = await client.PostAsync(profile.StopPath, null);
            stop.EnsureSuccessStatusCode();
            await process!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
            if (process.ExitCode != 0) throw new IOException($"采集器异常退出，退出码 {process.ExitCode}。");
            if (profile.Inspect().Fingerprint != summary.Build!.Fingerprint)
                throw new IOException("原构建或采集配置已变化。");
            var raw = await ReadReportAsync();
            summary.Details = CoverageReader.Parse(raw, symbols, profile.SourceRoot, summary);
            summary.DetailState = "ready";
            summary.Status = "complete";
        }
        catch (Exception e) { Fail(e); }
        finally
        {
            client.Dispose();
            try
            {
                if (process is { HasExited: false })
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
                if (Directory.Exists(work)) Directory.Delete(work, true);
            }
            catch (Exception e) { summary.Diagnostic += " 临时实例回收异常：" + e.Message; }
            process?.Dispose();
        }
    }
}
