using System.Text.Json.Serialization;
using Cclean.Config;
using Cclean.Execution;
using Cclean.Planning;
using Cclean.Portable;

namespace Cclean.Serialization;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RawCcleanConfig))]
[JsonSerializable(typeof(CleanupPlan))]
[JsonSerializable(typeof(ApplyAuditReport))]
[JsonSerializable(typeof(PortableSettings))]
[JsonSerializable(typeof(PortableCleanAuditReport))]
[JsonSerializable(typeof(DevRelocationResult))]
public sealed partial class CcleanJsonContext : JsonSerializerContext
{
}
