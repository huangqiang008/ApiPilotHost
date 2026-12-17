using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>定义保存计划时可提交的字段。新增字段要同时核对模型、工具说明和保存校验。</summary>
    /// <remarks>只列出现用字段，避免历史数据行、人工步骤等兼容模型进入工具契约。</remarks>
    private static object CompactPlanSchema() => new { type = "object", properties = new { id = new { type = "string" }, name = new { type = "string" }, category = new { type = "string", minLength = 1, maxLength = 60, description = "根据当前项目代码及风险确定的测试大分类，自由命名，不限固定目录" }, description = new { type = "string" }, environmentId = new { type = "string" }, source = new { type = "string" },
            parameters = new { type = "array", items = new { type = "object", properties = new {
                name = new { type = "string", pattern = "^[A-Za-z_][A-Za-z0-9_]*$" }, description = new { type = "string" }, type = new { type = "string", @enum = new[] { "auto", "string", "integer", "number", "boolean", "object", "array", "file" } }, choices = new { type = "array", items = new { } }, value = new { description = "用户待填写的 JSON 值，null 表示待补；可以保存但不能执行" }
            }, required = new[] { "name", "description" }, additionalProperties = false } },
            steps = new { type = "array", maxItems = 100, items = new { type = "object", properties = new {
                id = new { type = "string", description = "计划内唯一的步骤 ID" },
                apiId = new { type = "string", description = "接口库中的真实 API ID" },
                authRole = new { type = "string", maxLength = 80, description = "此步骤所需的环境角色名称，执行时自动使用对应token，不在parameters/input中重复填写凭据；anonymous不发送认证；空值兼容公共头或显式认证" },
                kind = new { type = "string", @enum = new[] { "api", "download" } },
                alwaysRun = new { type = "boolean", description = "清理步骤，本场景失败后仍尝试；用户取消后不执行" },
                poll = new { type = "object", properties = new { path = new { type = "string" }, equals = new { }, failureValues = new { type = "array", items = new { } }, intervalMs = new { type = "integer", minimum = 100, maximum = 60000 }, timeoutMs = new { type = "integer", minimum = 100, maximum = 300000 }, maxAttempts = new { type = "integer", minimum = 1, maximum = 300 } }, required = new[] { "path", "equals" }, additionalProperties = false },
                name = new { type = "string" },
                allowInvalidInput = new { type = "boolean", description = "显式缺参/非法类型负例；必须包含明确失败断言" },
                input = new { type = "object", properties = new {
                    query = new { type = "object", additionalProperties = true }, path = new { type = "object", additionalProperties = true },
                    headers = new { type = "object", additionalProperties = true }, cookies = new { type = "object", additionalProperties = true },
                    body = new { description = "请求体，可为任意 JSON 值" }, auth = new { type = "object", additionalProperties = true }
                }, additionalProperties = false },
                extract = new { type = "array", items = new { type = "object", properties = new {
                    name = new { type = "string" }, jsonPath = new { type = "string" }
                }, required = new[] { "name", "jsonPath" }, additionalProperties = false } },
                assertions = new { type = "array", items = new { type = "object", properties = new {
                    kind = new { type = "string", description = "全文 contains 需非空字符串 expected，equals/contains 表示命中，notEquals 表示未命中。jsonPath 支持 $、$.字段及 $.数组[0]，缺路径失败。", @enum = new[] { "httpStatus", "jsonPath", "contains" } },
                    path = new { type = "string" }, @operator = new { type = "string", @enum = new[] { "equals", "notEquals", "exists", "contains", "greaterThan" } },
                    expected = new { description = "断言期望值，可为任意 JSON 值" }, message = new { type = "string" }
                }, required = new[] { "kind", "operator" }, additionalProperties = false } }
            }, required = new[] { "id", "apiId", "name" }, additionalProperties = false } },
            generationId = new { type = "string" },
            design = ApiVerifyGenerationPolicy.DesignSchema()
        }, required = new[] { "name", "environmentId", "steps" } };
}

// 生成记录与设计依据的对外结构放在这里，业务校验见 Agent/ApiVerifyGenerationPolicy.cs。
internal static partial class ApiVerifyGenerationPolicy
{
    internal static JsonNode GenerationSchema() => JsonNode.Parse("""
        {"type":"object","properties":{
          "mode":{"type":"string","enum":["selfTest","testCases"]},
          "goal":{"type":"string","minLength":1,"maxLength":4000},
          "summary":{"type":"string","minLength":1,"maxLength":8000},
          "sources":{"type":"array","minItems":1,"maxItems":100,"items":{"type":"object","properties":{
            "id":{"type":"string"},"kind":{"type":"string","enum":["requirement","design","testCase","contract","sourceCode"]},
            "location":{"type":"string"},"version":{"type":"string"},"excerpt":{"type":"string"}
          },"required":["id","kind","location","excerpt"],"additionalProperties":false}},
          "gaps":{"type":"array","maxItems":200,"items":{"type":"object","properties":{
            "scenario":{"type":"string"},"reason":{"type":"string"},"impact":{"type":"string"}
          },"required":["scenario","reason","impact"],"additionalProperties":false}}
        },"required":["mode","goal","summary","sources","gaps"],"additionalProperties":false}
        """)!;

    internal static JsonNode DesignSchema() => JsonNode.Parse("""
        {"type":"object","properties":{
          "scenario":{"type":"string"},"preconditions":{"type":"string"},"operations":{"type":"string"},"expectedResult":{"type":"string"},
          "basis":{"type":"string","enum":["requirement","design","testCase","contract","implementation"]},
          "sourceIds":{"type":"array","minItems":1,"maxItems":100,"items":{"type":"string"}},
          "pendingConfirmations":{"type":"array","maxItems":30,"items":{"type":"string"}}
        },"required":["scenario","preconditions","operations","expectedResult","basis","sourceIds","pendingConfirmations"],"additionalProperties":false}
        """)!;
}
