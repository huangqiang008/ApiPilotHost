using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

[ApiController]
[Route("api/testpilot")]
[Route("api/apiverify")] // 旧版客户端兼容入口
[ServiceFilter<WorkspaceAccessFilter>]
public abstract class ApiControllerBase : ControllerBase;
