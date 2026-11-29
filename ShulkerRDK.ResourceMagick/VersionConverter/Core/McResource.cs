// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class McResource {
    public const string Root = "assets/minecraft/";

    static readonly (int Protocol, string Key)[] NameVersionTables = [
        (McProtocol.V1_13, "1_13"),
        (McProtocol.V1_14, "1_14"),
        (McProtocol.V1_17, "1_17"),
        (McProtocol.V1_19, "1_19"),
        (McProtocol.V1_20_3, "1_20_3")
    ];

    public static JsonObject ReadObject(PackVfs vfs, string file) {
        return vfs.ReadJsonObject(file);
    }

    public static string? Text(JsonNode? node) {
        return node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
    }

    public static bool IsVanilla(string resource) {
        return !resource.Contains(':') || resource.StartsWith("minecraft:", StringComparison.Ordinal);
    }

    public static string Unqualify(string resource) {
        return resource.StartsWith("minecraft:", StringComparison.Ordinal) ? resource[10..] : resource;
    }

    public static string Qualify(string resource) {
        return resource.Contains(':') ? resource : "minecraft:" + resource;
    }

    public static string CleanName(string value) {
        return value.ToLowerInvariant().Replace("(", "", StringComparison.Ordinal).Replace(")", "", StringComparison.Ordinal);
    }

    public static string Map(bool forward, string table, string version, string value) {
        IReadOnlyDictionary<string, string> map = RuleStore.NameMap(forward, table, version);
        return map.GetValueOrDefault(value, value);
    }

    public static void SaveIfChanged(PackVfs vfs, string file, JsonNode before, JsonNode after) {
        if (!JsonNode.DeepEquals(before, after)) {
            vfs.WriteJson(file, after);
        }
    }

    public static IEnumerable<(int Protocol, string Key)> NameVersions(bool forward) {
        return forward ? NameVersionTables : NameVersionTables.Reverse();
    }

    public static InvalidDataException Unsupported(string operation, IEnumerable<string> files) {
        return new InvalidDataException($"无法{operation}。受影响文件：{string.Join(", ", files)}");
    }
}

internal static class LegacyPropertiesCodec {
    public static Dictionary<string, string> Read(PackVfs vfs, string file) {
        byte[] bytes = vfs.ReadBytes(file);
        string text;
        try {
            text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        } catch (DecoderFallbackException) {
            text = Encoding.Latin1.GetString(bytes);
        }

        Dictionary<string, string> result = new(StringComparer.Ordinal);
        using StringReader reader = new(text);
        string? line;
        while ((line = reader.ReadLine()) != null) {
            line = line.TrimStart(' ', '\t', '\f');
            if (line.Length == 0 || line[0] is '#' or '!') continue;
            while (Continues(line)) {
                string? next = reader.ReadLine();
                line = line[..^1] + (next?.TrimStart(' ', '\t', '\f') ?? "");
                if (next == null) break;
            }

            int separator = 0;
            for (; separator < line.Length; separator++) {
                if (line[separator] == '\\') {
                    separator++;
                    continue;
                }
                if (line[separator] is '=' or ':' or ' ' or '\t' or '\f') break;
            }

            int valueStart = separator;
            while (valueStart < line.Length && line[valueStart] is ' ' or '\t' or '\f') valueStart++;
            if (valueStart < line.Length && line[valueStart] is '=' or ':') valueStart++;
            while (valueStart < line.Length && line[valueStart] is ' ' or '\t' or '\f') valueStart++;

            try {
                result[Unescape(line[..Math.Min(separator, line.Length)])] = Unescape(line[valueStart..]);
            } catch (FormatException error) {
                throw new InvalidDataException($"Java properties 文件 \"{file}\" 包含无效的转义序列。", error);
            }
        }
        return result;
    }

    public static void Write(PackVfs vfs, string file, IReadOnlyDictionary<string, string> values) {
        StringBuilder result = new();
        foreach ((string key, string value) in values) {
            result.Append(Escape(key, isKey: true)).Append('=').Append(Escape(value, isKey: false)).Append('\n');
        }
        vfs.WriteBytes(file, new UTF8Encoding(false).GetBytes(result.ToString()));
    }

    static bool Continues(string line) {
        int slashes = 0;
        for (int i = line.Length - 1; i >= 0 && line[i] == '\\'; i--) slashes++;
        return slashes % 2 == 1;
    }

    static string Unescape(string value) {
        StringBuilder result = new(value.Length);
        for (int i = 0; i < value.Length; i++) {
            char c = value[i];
            if (c != '\\' || i + 1 == value.Length) {
                result.Append(c);
                continue;
            }
            c = value[++i];
            if (c == 'u') {
                if (i + 4 >= value.Length) throw new FormatException("不完整的 Unicode 转义序列。");
                result.Append((char)ushort.Parse(value.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 4;
            } else {
                result.Append(c switch { 't' => '\t', 'r' => '\r', 'n' => '\n', 'f' => '\f', _ => c });
            }
        }
        return result.ToString();
    }

    static string Escape(string value, bool isKey) {
        StringBuilder result = new(value.Length);
        for (int i = 0; i < value.Length; i++) {
            char c = value[i];
            switch (c) {
                case '\\': result.Append("\\\\"); break;
                case '\n': result.Append("\\n"); break;
                case '\r': result.Append("\\r"); break;
                case '\t': result.Append("\\t"); break;
                case '\f': result.Append("\\f"); break;
                default:
                    if ((isKey && c is '=' or ':' or '#' or '!' or ' ') || (!isKey && i == 0 && c == ' ')) {
                        result.Append('\\');
                    }
                    result.Append(c);
                    break;
            }
        }
        return result.ToString();
    }
}
