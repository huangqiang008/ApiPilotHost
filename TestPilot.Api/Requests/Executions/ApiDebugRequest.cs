using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TestPilot.Api.Requests.Executions;

// 调试仅允许引用当前目录与环境，目标地址和 HTTP 方法由服务端读取。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApiDebugRequest(string ProjectId, string EnvironmentRevision,
    string EnvironmentId, string ApiId, JsonObject Input, string AuthRole = "");
