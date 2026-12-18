using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class RetiredController : ApiControllerBase
{
    /// <summary>保留已撤下的 HTTP 路径。无需绑定旧请求体，统一告知旧客户端升级。</summary>
    [HttpDelete("projects/{id}/apis")]
    [HttpPost("apis/scan")]
    [HttpPost("apis/import")]
    [HttpPatch("apis/notes")]
    [HttpPost("apis/try")]
    [HttpPut("plans/{id}")]
    [HttpDelete("plans/{id}")]
    [HttpPost("ai/generate-plan")]
    [HttpPost("plans/{id}/execute")]
    [HttpGet("ai/config")]
    [HttpPut("ai/config")]
    [HttpGet("projects/{id}/backup")]
    [HttpPost("backups/preview")]
    [HttpPost("backups/{id}/apply")]
    [HttpGet("runs/{id}/compare")]
    [HttpPost("scans/preview")]
    [HttpPost("scans/{id}/apply")]
    [HttpPost("plans/{id}/review")]
    [HttpPut("suites/{id}")]
    [HttpDelete("suites/{id}")]
    [HttpPost("suites/{id}/validate")]
    [HttpPost("suites/{id}/execute")]
    [HttpPost("plans/{id}/data-context")]
    [HttpPost("plans/{id}/generate-data")]
    [HttpPut("plans/{id}/data-rows")]
    public IActionResult RetiredEndpoint() => StatusCode(StatusCodes.Status410Gone, new
    {
        error = "当前版本已撤下此入口。接口与计划由智能体通过8个MCP工具维护，网页仅填写执行参数并运行。"
    });
}
