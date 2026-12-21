using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace TestPilot.Api.Services.Executions.Engine;

/// <summary>单个服务实例共享。同一身份并发请求共用一次登录及其结果，取消等待不影响其他请求。</summary>
public sealed class LoginTokenCache
{
    internal sealed record Key(string Project, string Environment, string Role, string Revision);
    internal sealed record Token(Key Key, string Value, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<Key, Token> tokens = new();
    private readonly ConcurrentDictionary<Key, Lazy<Task<Token>>> pending = new();
    private readonly TimeProvider clock;

    public LoginTokenCache(TimeProvider? clock = null) => this.clock = clock ?? TimeProvider.System;

    internal async Task<Token> GetAsync(TestPilotEnvironment env, LoginSettings login, LoginAccount account,
        Func<Task<string>> acquire, CancellationToken ct)
    {
        // 旧批次可继续使用冻结配置，不能覆盖修改后的账号或服务地址对应的缓存。
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(env, ContractJson.Options)));
        var key = new Key(login.ProjectId, env.Id, account.Role.ToUpperInvariant(), revision);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (tokens.TryGetValue(key, out var cached) && cached.Expires > clock.GetUtcNow()) return cached;
            var task = pending.GetOrAdd(key, _ => new Lazy<Task<Token>>(AcquireAsync)).Value;
            try { return await task.WaitAsync(ct); }
            // 最先发起登录的计划取消时，其余计划仍可重新登录。
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && task.IsCanceled) { }
        }

        async Task<Token> AcquireAsync()
        {
            try
            {
                var now = clock.GetUtcNow();
                if (tokens.TryGetValue(key, out var existing) && existing.Expires > now) return existing;
                foreach (var pair in tokens)
                    if (pair.Value.Expires <= now) tokens.TryRemove(pair);
                var token = new Token(key, await acquire(), clock.GetUtcNow().AddMinutes(login.LifetimeMinutes));
                tokens[key] = token;
                return token;
            }
            finally { pending.TryRemove(key, out _); }
        }
    }

    internal void Invalidate(Token token) => tokens.TryRemove(new KeyValuePair<Key, Token>(token.Key, token));

    internal void Clear(string project, string environment)
    {
        foreach (var pair in tokens)
            if (pair.Key.Project == project && pair.Key.Environment == environment) tokens.TryRemove(pair);
    }
}
