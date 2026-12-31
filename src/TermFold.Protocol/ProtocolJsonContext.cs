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
[JsonSerializable(typeof(EventsRequest))]
[JsonSerializable(typeof(TriggerDefinition))]
[JsonSerializable(typeof(List<TriggerDefinition>))]
[JsonSerializable(typeof(LaunchSpec[]))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(bool))]
public partial class ProtocolJsonContext : JsonSerializerContext
{
    public static ProtocolJsonContext Instance { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        // A reader, of any version, fills in a missing null, 0 or false itself, and most fields of an idle session
        // are one of these. No message type has a number or a flag whose default is another value and that may be 0.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        // Titles in Chinese would take six characters per letter as \u escapes, against the limit of a line.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });

    /// <summary>Writes every field, for output that scripts read (<c>--full</c>).</summary>
    public static ProtocolJsonContext Complete { get; } = new(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public static JsonTypeInfo<T> TypeInfo<T>()
    {
        if (typeof(T) == typeof(SessionInfo[])) return (JsonTypeInfo<T>)(object)Instance.SessionInfoArray;
        if (typeof(T) == typeof(LaunchSpec[])) return (JsonTypeInfo<T>)(object)Instance.LaunchSpecArray;
        return (JsonTypeInfo<T>)(Instance.GetTypeInfo(typeof(T))
            ?? throw new NotSupportedException($"No protocol JSON metadata registered for {typeof(T)}."));
    }
}
