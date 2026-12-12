using System.Text.Json.Serialization;
using Cclean.Config;

namespace Cclean.Serialization;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RawCcleanConfig))]
public sealed partial class CcleanJsonContext : JsonSerializerContext
{
}
