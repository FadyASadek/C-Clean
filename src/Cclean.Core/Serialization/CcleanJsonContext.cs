using System.Text.Json.Serialization;
using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;

namespace Cclean.Serialization;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RawCcleanConfig))]
[JsonSerializable(typeof(CleanupPlan))]
[JsonSerializable(typeof(ApplyAuditReport))]
public sealed partial class CcleanJsonContext : JsonSerializerContext
{
}
