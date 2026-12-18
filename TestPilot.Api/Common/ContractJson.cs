using System.Text.Json;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Common;

internal static class ContractJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { MaxDepth = 48 };
    private static readonly Regex SafeId = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    internal static bool IsSafeId(string value) => SafeId.IsMatch(value);
}
