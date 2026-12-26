using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyProject.Server.Protocol;

/// <summary>
/// Source-generated serializers for the protocol: no reflection at run time, and a message that
/// does not match its record fails to parse instead of half-binding. Field names are camelCase.
/// </summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    AllowOutOfOrderMetadataProperties = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    MaxDepth = 16)]
[JsonSerializable(typeof(ClientMessage))]
[JsonSerializable(typeof(ServerMessage))]
internal sealed partial class ProtocolJson : JsonSerializerContext;
