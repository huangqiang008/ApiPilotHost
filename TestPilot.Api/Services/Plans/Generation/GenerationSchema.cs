using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Plans.Generation;

internal static partial class TestPilotGenerationPolicy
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
          "points":{"type":"array","maxItems":300,"items":{"type":"object","properties":{
            "id":{"type":"string"},"title":{"type":"string"},"expected":{"type":"string"},
            "sourceIds":{"type":"array","items":{"type":"string"}}
          },"required":["id","title","expected","sourceIds"],"additionalProperties":false}},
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
