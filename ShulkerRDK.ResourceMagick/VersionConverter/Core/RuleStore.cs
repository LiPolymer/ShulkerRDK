using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class RuleStore {
    const string Prefix = "ShulkerRDK.ResourceMagick.VersionConverter.Rules.";
    static readonly Assembly ResourceAssembly = typeof(RuleStore).Assembly;

    static readonly ConcurrentDictionary<string, JsonNode> JsonCache = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, byte[]> BinaryCache = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> StringMapCache = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string[]>> DeleteTableCache = new(StringComparer.Ordinal);

    public static JsonNode Json(string relative) {
        return JsonCache.GetOrAdd(relative, static path => {
            using Stream stream = Open(path);
            return JsonNode.Parse(stream) ?? throw new InvalidDataException($"转换映射为空：{path}");
        });
    }

    public static byte[] Bytes(string relative) {
        return BinaryCache.GetOrAdd(relative, static path => {
            using Stream input = Open(path);
            using MemoryStream output = new();
            input.CopyTo(output);
            return output.ToArray();
        });
    }

    public static IReadOnlyDictionary<string, string> NameMap(bool forward, string table, string version) {
        string cacheKey = $"name:{(forward ? 'f' : 'b')}:{table}:{version}";
        return StringMapCache.GetOrAdd(cacheKey, _ =>
            LoadStringMap((forward ? "forwards/" : "backwards/") + table + ".json", version));
    }

    public static IReadOnlyDictionary<string, string> EntityMap(bool forward) {
        string cacheKey = $"entity:{(forward ? 'f' : 'b')}";
        return StringMapCache.GetOrAdd(cacheKey, _ =>
            LoadStringMap((forward ? "forwards/" : "backwards/") + "entities.json", "*"));
    }

    public static IReadOnlyDictionary<string, string> IdMap(bool forward) {
        string cacheKey = $"ids:{(forward ? 'f' : 'b')}";
        return StringMapCache.GetOrAdd(cacheKey, _ =>
            LoadStringMap((forward ? "forwards/" : "backwards/") + "ids.json", "regular"));
    }

    public static IReadOnlyDictionary<string, string> LangMap(bool forward, string version) {
        string cacheKey = $"lang:{(forward ? 'f' : 'b')}:{version}";
        return StringMapCache.GetOrAdd(cacheKey, _ =>
            LoadStringMap((forward ? "forwards/" : "backwards/") + "lang.json", version, reverseEntries: !forward && version == "1_13"));
    }

    public static IReadOnlyDictionary<string, string[]> DeleteTable(string kind) {
        return DeleteTableCache.GetOrAdd(kind, static k => {
            using Stream stream = Open("backwards/delete/" + k + ".json");
            using JsonDocument doc = JsonDocument.Parse(stream);
            Dictionary<string, string[]> table = new(StringComparer.Ordinal);
            foreach (JsonProperty version in doc.RootElement.EnumerateObject()) {
                if (version.Value.ValueKind != JsonValueKind.Array) continue;
                List<string> names = new(version.Value.GetArrayLength());
                foreach (JsonElement item in version.Value.EnumerateArray()) {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text) {
                        names.Add(text);
                    }
                }
                table[version.Name] = [.. names];
            }
            return table;
        });
    }

    static IReadOnlyDictionary<string, string> LoadStringMap(string relative, string sectionName, bool reverseEntries = false) {
        using Stream stream = Open(relative);
        using JsonDocument doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty(sectionName, out JsonElement section) || section.ValueKind != JsonValueKind.Object) {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (JsonProperty prop in section.EnumerateObject()) {
            if (prop.Value.ValueKind != JsonValueKind.String || prop.Value.GetString() is not { } value) continue;
            if (reverseEntries) {
                result.TryAdd(value, prop.Name);
            } else {
                result[prop.Name] = value;
            }
        }
        return result;
    }

    static Stream Open(string relative) {
        return ResourceAssembly.GetManifestResourceStream(Prefix + relative.Replace('/', '.'))
            ?? throw new InvalidDataException($"缺少内置的转换规则资源：{relative}");
    }
}
