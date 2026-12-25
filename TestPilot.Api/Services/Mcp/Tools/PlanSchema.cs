namespace TestPilot.Api.Services.Mcp.Tools;

internal static class PlanSchema
{
    private static object AssertionList() => new { type = "array", items = new { type = "object", properties = new {
                    kind = new { type = "string", description = "全文 contains 需非空字符串 expected，equals/contains 表示命中，notEquals 表示未命中。jsonPath 支持 $、$.字段及 $.数组[0]，缺路径失败。断言和提取可用 $.data[?name={{label}}][0].code 按参数或前序提取值精确筛选。arrayLength 检查数组长度，expected 为非负整数。", @enum = new[] { "httpStatus", "jsonPath", "contains" } },
                    path = new { type = "string" }, @operator = new { type = "string", @enum = new[] { "equals", "notEquals", "exists", "contains", "greaterThan", "arrayLength" } },
                    groupName = new { type = "string", minLength = 1, maxLength = 40, description = "按用例预期分组。仅标题，不填凭据或实际值，保持原断言下标。" },
                    expected = new { description = "断言期望值，可为任意 JSON 值" }, message = new { type = "string" }
                }, required = new[] { "kind", "operator" }, additionalProperties = false } };

    internal static object AppendAssertions() => new { type = "object", properties = new {
        planId = new {type="string"}, additions = new { type="array", minItems=1, maxItems=100,
            items = new {type="object", properties = new {
                stepId = new {type="string"}, rowId = new {type="string"}, evidence = new {type="string"},
                assertions = AssertionList()
            }, required = new[] {"stepId","evidence","assertions"}, additionalProperties=false }
        }
    }, required = new[] {"planId","additions"}, additionalProperties=false };

    /// <summary>定义保存计划时可提交的字段。新增字段要同时核对模型、工具说明和保存校验。</summary>
    /// <remarks>只列出现用字段，避免历史数据行、人工步骤等兼容模型进入工具契约。</remarks>
    internal static object CompactPlanSchema() => new { type = "object", properties = new { id = new { type = "string" }, name = new { type = "string" }, category = new { type = "string", minLength = 1, maxLength = 60, description = "根据当前项目代码及风险确定的测试大分类，自由命名，不限固定目录" }, description = new { type = "string" }, environmentId = new { type = "string" }, source = new { type = "string" },
            useSetupFrom = new { type = "string", description = "新计划复用本环境来源计划 ID。仅提交业务步骤，预览后确认展开；同名参数在目标中赋值" },
            profile = new { type = "object", properties = new {
                projectId = new { type = "string" }, environmentId = new { type = "string" },
                id = new { type = "string" }, version = new { type = "integer", minimum = 1 },
                parameters = new { type = "object", additionalProperties = new { type = "string" } },
                useRole = new { type = "boolean" }
            }, required = new[] { "projectId", "environmentId", "id", "version", "parameters", "useRole" }, additionalProperties = false },
            setupTemplate = new { type = "object", properties = new { name = new {type="string"}, lastStepId = new {type="string"} },
                required = new[] {"name","lastStepId"}, additionalProperties = false },
            parameters = new { type = "array", items = new { type = "object", properties = new {
                name = new { type = "string", pattern = "^[A-Za-z_][A-Za-z0-9_]*$" }, description = new { type = "string" }, type = new { type = "string", @enum = new[] { "auto", "string", "integer", "number", "boolean", "object", "array", "file" } }, choices = new { type = "array", items = new { } }, value = new { description = "用户待填写的 JSON 值，null 表示待补；可以保存但不能执行。string 参数值可嵌入 {{runKey}}，每次运行替换为同一组12位十六进制字符" }
            }, required = new[] { "name", "description" }, additionalProperties = false } },
            checks = new { type = "array", maxItems = 500, items = new { type = "object", properties = new {
                pointId = new { type = "string" }, stepId = new { type = "string" }, rowId = new { type = "string" },
                assertionIndex = new { type = "integer", minimum = 0 }
            }, required = new[] { "pointId","stepId","assertionIndex" }, additionalProperties = false } },
            dataRowsVersion = new { type = "integer", @enum = new[] { 1 } },
            dataRows = new { type = "array", maxItems = 50, items = new { type = "object", properties = new {
                id = new { type = "string", maxLength = 100 }, name = new { type = "string", maxLength = 120 },
                enabled = new { type = "boolean" }, goal = new { type = "string" }, evidence = new { type = "string" },
                values = new { type = "object", additionalProperties = true },
                assertions = new { type = "object", additionalProperties = AssertionList() },
                pendingConfirmations = new { type = "array", items = new { type = "string" } },
                allowInvalidInputSteps = new { type = "array", items = new { type = "string" } }
            }, required = new[] { "id", "name", "goal", "evidence" }, additionalProperties = false } },
            steps = new { type = "array", maxItems = 100, items = new { type = "object", properties = new {
                id = new { type = "string", description = "计划内唯一的步骤 ID" },
                validateResponse = new { type="boolean", description="按实际状态码和媒体类型检查快照 JSON 响应结构" },
                attachment = new { type="object", properties = new {
                    format = new { type="string", @enum = new[] {"csv","xlsx","zip"} }, sheet = new {type="string"}
                }, required = new[] {"format"}, additionalProperties=false },
                lookup = new { type="object", properties = new {
                    matchesPath = new {type="string"}, idPath = new {type="string"}, createStepId = new {type="string"}
                }, required = new[] {"matchesPath","idPath","createStepId"}, additionalProperties=false },
                onlyWhenCreated = new { type="string", description="仅新建时执行，填紧邻的创建步骤 ID" },
                transition = new { type="object", properties = new {
                    beforeStepId = new {type="string"}, afterStepId = new {type="string"}, path = new {type="string"},
                    from = new {}, to = new {}, rejected = new {type="boolean"}
                }, required = new[] {"beforeStepId","afterStepId","path","from","to"}, additionalProperties=false },
                resource = new { type = "object", properties = new {
                    name = new { type = "string" }, idVariable = new { type = "string" }, cleanupStepId = new { type = "string" },
                    policy = new { type = "string", @enum = new[] { "keep", "always", "manual" } }
                }, required = new[] { "name","idVariable","policy" }, additionalProperties = false },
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
                assertions = AssertionList()
            }, required = new[] { "id", "apiId", "name" }, additionalProperties = false } },
            generationId = new { type = "string" },
            design = TestPilotGenerationPolicy.DesignSchema()
        }, required = new[] { "name", "environmentId", "steps" } };
}

// 生成记录与设计依据的对外结构放在这里，业务校验见 Agent/TestPilotGenerationPolicy.cs。
