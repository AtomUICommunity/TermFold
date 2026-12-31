using System.Text.Json;
using System.Text.Json.Nodes;

namespace TermFold.Data;

/// <summary>
/// Puts one editor's changes onto the settings as they are stored now. Every window holds its own copy, so writing a
/// whole copy back would undo what another window saved since, including a removed API key.
/// </summary>
public static class SettingsMerge
{
    /// <summary>What tells the entries of a list apart; a list without one of these is taken whole.</summary>
    private static readonly string[] Keys = ["Id", "HostAlias", "Path"];

    public static AppSettings Clone(AppSettings settings) =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, DataJsonContext.Instance.AppSettings), DataJsonContext.Instance.AppSettings)!;

    public static bool Same(AppSettings left, AppSettings right) => JsonNode.DeepEquals(ToNode(left), ToNode(right));

    /// <summary>Returns <paramref name="stored"/> with everything that differs between <paramref name="before"/> and <paramref name="edited"/>.</summary>
    public static AppSettings Apply(AppSettings before, AppSettings edited, AppSettings stored) =>
        Merge(ToNode(before), ToNode(edited), ToNode(stored))!.Deserialize(DataJsonContext.Instance.AppSettings)!;

    private static JsonNode? ToNode(AppSettings settings) => JsonSerializer.SerializeToNode(settings, DataJsonContext.Instance.AppSettings);

    private static JsonNode? Merge(JsonNode? before, JsonNode? edited, JsonNode? stored)
    {
        if (JsonNode.DeepEquals(before, edited))
        {
            return stored?.DeepClone();
        }
        if (before is JsonObject oldObject && edited is JsonObject newObject && stored is JsonObject storedObject)
        {
            return MergeObjects(oldObject, newObject, storedObject);
        }
        if (before is JsonArray oldList && edited is JsonArray newList && stored is JsonArray storedList
            && Keys.FirstOrDefault(key => HasKey(oldList, key) && HasKey(newList, key) && HasKey(storedList, key)) is { } id)
        {
            var merged = MergeObjects(ByKey(oldList, id), ByKey(newList, id), ByKey(storedList, id));
            return new JsonArray(merged.Select(entry => entry.Value?.DeepClone()).ToArray());
        }
        return edited?.DeepClone();
    }

    private static JsonObject MergeObjects(JsonObject before, JsonObject edited, JsonObject stored)
    {
        var result = new JsonObject();
        foreach (var (name, value) in stored)
        {
            if (edited.ContainsKey(name) || !before.ContainsKey(name))
            {
                result[name] = before.ContainsKey(name) ? Merge(before[name], edited[name], value)
                    : edited.ContainsKey(name) ? edited[name]?.DeepClone() : value?.DeepClone();
            }
        }
        foreach (var (name, value) in edited)
        {
            // Not stored any more: another window removed it, which stands unless this editor changed it.
            if (!stored.ContainsKey(name) && !(before.ContainsKey(name) && JsonNode.DeepEquals(before[name], value)))
            {
                result[name] = value?.DeepClone();
            }
        }
        return result;
    }

    private static bool HasKey(JsonArray list, string key) =>
        list.All(item => item is JsonObject entry && entry[key]?.GetValueKind() == JsonValueKind.String)
        && list.Select(item => item![key]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Count() == list.Count;

    private static JsonObject ByKey(JsonArray list, string key)
    {
        var result = new JsonObject();
        foreach (var item in list)
        {
            result[item![key]!.GetValue<string>()] = item.DeepClone();
        }
        return result;
    }
}
