using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class VersionCatalog {
    sealed class CatalogData {
        public required Dictionary<string, VersionSpec> ByGameVersion { get; init; }
        public required SortedDictionary<PackFormat, (int MinProtocol, int MaxProtocol)> ByPackFormat { get; init; }
        public required string SupportedFormatsSummary { get; init; }
    }

    static readonly Lazy<CatalogData> Data = new(LoadCatalog);

    public static string SupportedFormatsSummary => Data.Value.SupportedFormatsSummary;

    public static bool Supports(PackFormat format) {
        return Data.Value.ByPackFormat.ContainsKey(format);
    }

    public static VersionSpec FromPackFormat(PackFormat format) {
        if (Data.Value.ByPackFormat.TryGetValue(format, out (int MinProtocol, int MaxProtocol) band)) {
            return new VersionSpec(format, band.MinProtocol, band.MaxProtocol);
        }
        throw new InvalidDataException($"没有包格式 {format} 的转换规则。当前支持：{SupportedFormatsSummary}。");
    }

    public static VersionSpec ParseUserSpec(string input) {
        ArgumentNullException.ThrowIfNull(input);
        string trimmed = input.Trim();
        if (trimmed.Length == 0) {
            throw new FormatException("版本号不能为空。");
        }

        string gameKey = trimmed;
        if ((trimmed[0] == 'v' || trimmed[0] == 'V') && trimmed.Length > 1 && char.IsAsciiDigit(trimmed[1])) {
            gameKey = trimmed[1..];
        }

        if (Data.Value.ByGameVersion.TryGetValue(gameKey, out VersionSpec byGame)) {
            return byGame;
        }

        PackFormat format = PackFormat.ParseStrictFormat(trimmed);
        if (Data.Value.ByPackFormat.TryGetValue(format, out (int MinProtocol, int MaxProtocol) band)) {
            return new VersionSpec(format, band.MinProtocol, band.MaxProtocol);
        }

        throw new FormatException(
            $"未找到版本 \"{input}\" 对应的转换规则。支持 pack_format（{SupportedFormatsSummary}）或游戏版本（如 1.8.9、1.12.2、1.20.1、1.21.4）。");
    }

    public static IReadOnlyList<PackFormat> FormatsInRange(PackFormat minimum, PackFormat maximum) {
        List<PackFormat> matches = [];
        foreach (PackFormat format in Data.Value.ByPackFormat.Keys) {
            if (format.CompareTo(minimum) >= 0 && format.CompareTo(maximum) <= 0) {
                matches.Add(format);
            }
        }
        return matches;
    }

    static CatalogData LoadCatalog() {
        Dictionary<string, VersionSpec> byGameVersion = new(StringComparer.OrdinalIgnoreCase);
        SortedDictionary<PackFormat, (int MinProtocol, int MaxProtocol)> byPackFormat = new();

        foreach ((string gameVersion, JsonNode? entry) in RuleStore.Json("protocol.json").AsObject()) {
            if (entry is not JsonObject obj) continue;
            PackFormat format = ParseCatalogPackFormat(obj["pack_format"], gameVersion);
            int protocol = obj["protocol_version"]!.GetValue<int>();
            byGameVersion[gameVersion] = new VersionSpec(format, protocol, protocol, gameVersion);

            if (byPackFormat.TryGetValue(format, out (int MinProtocol, int MaxProtocol) existing)) {
                byPackFormat[format] = (Math.Min(protocol, existing.MinProtocol), Math.Max(protocol, existing.MaxProtocol));
            } else {
                byPackFormat.Add(format, (protocol, protocol));
            }
        }

        string summary = string.Join(", ", byPackFormat.Keys.Select(static f => f.ToString()));
        return new CatalogData {
            ByGameVersion = byGameVersion,
            ByPackFormat = byPackFormat,
            SupportedFormatsSummary = summary
        };
    }

    static PackFormat ParseCatalogPackFormat(JsonNode? node, string gameVersion) {
        if (node is JsonArray parts && parts.Count is >= 1 and <= 2) {
            int major = parts[0]!.GetValue<int>();
            int minor = parts.Count == 2 ? parts[1]!.GetValue<int>() : 0;
            return new PackFormat(major, minor);
        }

        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number) {
            string raw = value.ToJsonString().Trim();
            int dot = raw.IndexOf('.');
            if (dot < 0) {
                return new PackFormat(int.Parse(raw, NumberStyles.None, CultureInfo.InvariantCulture));
            }
            int major = int.Parse(raw[..dot], NumberStyles.None, CultureInfo.InvariantCulture);
            int minor = int.Parse(raw[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture);
            return new PackFormat(major, minor);
        }

        throw new InvalidDataException($"内置版本表 protocol.json 中 \"{gameVersion}\" 的 pack_format 格式无效。");
    }
}
