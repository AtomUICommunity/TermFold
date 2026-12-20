using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json.Serialization;

namespace TermFold.Protocol;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(Message))]
[JsonSerializable(typeof(LaunchSpec))]
[JsonSerializable(typeof(SessionInfo))]
[JsonSerializable(typeof(SessionInfo[]))]
[JsonSerializable(typeof(List<SessionInfo>))]
[JsonSerializable(typeof(HostInfo))]
[JsonSerializable(typeof(CloseRequest))]
[JsonSerializable(typeof(ShutdownRequest))]
[JsonSerializable(typeof(SessionId))]
[JsonSerializable(typeof(RestartRequest))]
[JsonSerializable(typeof(RenameRequest))]
[JsonSerializable(typeof(SetStateRequest))]
[JsonSerializable(typeof(ReadRequest))]
[JsonSerializable(typeof(NotifyRequest))]
[JsonSerializable(typeof(ResizeRequest))]
[JsonSerializable(typeof(InputRequest))]
[JsonSerializable(typeof(WriteInputRequest))]
[JsonSerializable(typeof(OutputFrame))]
[JsonSerializable(typeof(ExitFrame))]
[JsonSerializable(typeof(AttachResult))]
[JsonSerializable(typeof(SessionEvent))]
[JsonSerializable(typeof(TriggerDefinition))]
[JsonSerializable(typeof(List<TriggerDefinition>))]
[JsonSerializable(typeof(LaunchSpec[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(bool))]
public partial class ProtocolJsonContext : JsonSerializerContext
{
    public static ProtocolJsonContext Instance { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public static JsonTypeInfo<T> TypeInfo<T>()
    {
        if (typeof(T) == typeof(SessionInfo[])) return (JsonTypeInfo<T>)(object)Instance.SessionInfoArray;
        if (typeof(T) == typeof(LaunchSpec[])) return (JsonTypeInfo<T>)(object)Instance.LaunchSpecArray;
        return (JsonTypeInfo<T>)(Instance.GetTypeInfo(typeof(T))
            ?? throw new NotSupportedException($"No protocol JSON metadata registered for {typeof(T)}."));
    }
}
