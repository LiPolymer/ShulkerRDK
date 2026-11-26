using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class PackMetadata {
    const string ExplicitSourceHint = " 请通过命令行显式指定原版本。";
    static readonly JsonSerializerOptions OutputOptions = new() { WriteIndented = true };

    public static JsonObject Read(Stream input) {
        ArgumentNullException.ThrowIfNull(input);
        try {
            return JsonNode.Parse(input, documentOptions: new JsonDocumentOptions {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            }) as JsonObject ?? throw new InvalidDataException("pack.mcmeta 根节点必须是 JSON 对象。");
        } catch (JsonException exception) {
            throw new InvalidDataException("pack.mcmeta 包含无效的 JSON 内容。", exception);
        }
    }

    public static PackFormat? Detect(JsonObject root) {
        ArgumentNullException.ThrowIfNull(root);
        if (!root.TryGetPropertyValue("pack", out JsonNode? packNode)) return null;
        if (packNode is not JsonObject pack) throw DetectionError("pack 字段必须是一个 JSON 对象。");

        bool hasMinimum = pack.TryGetPropertyValue("min_format", out JsonNode? minimumNode);
        bool hasMaximum = pack.TryGetPropertyValue("max_format", out JsonNode? maximumNode);
        if (hasMinimum || hasMaximum) {
            if (!hasMinimum || !hasMaximum) {
                throw DetectionError("需要同时存在 min_format 与 max_format 才能推断唯一的原包格式。");
            }
            PackFormat minimum = ReadBound(minimumNode, "min_format", isMaxBound: false);
            PackFormat maximum = ReadBound(maximumNode, "max_format", isMaxBound: true);
            return ResolveUniqueRange(minimum, maximum, "min_format/max_format");
        }

        if (pack.TryGetPropertyValue("pack_format", out JsonNode? formatNode)) {
            return ValidateFormat(ReadInteger(formatNode, "pack_format"), 0, "pack_format");
        }

        if (!pack.TryGetPropertyValue("supported_formats", out JsonNode? supportedNode)) return null;
        if (supportedNode is JsonArray range) {
            if (range.Count != 2) throw DetectionError("supported_formats 数组必须包含恰好两个整数端点。");
            PackFormat minimum = ValidateFormat(ReadInteger(range[0], "supported_formats[0]"), 0, "supported_formats[0]");
            PackFormat maximum = ValidateFormat(ReadInteger(range[1], "supported_formats[1]"), 0, "supported_formats[1]");
            return ResolveUniqueRange(minimum, maximum, "supported_formats");
        }
        if (supportedNode is JsonObject bounds) {
            PackFormat minimum = ValidateFormat(ReadInteger(bounds["min_inclusive"], "supported_formats.min_inclusive"), 0, "supported_formats.min_inclusive");
            PackFormat maximum = ValidateFormat(ReadInteger(bounds["max_inclusive"], "supported_formats.max_inclusive"), 0, "supported_formats.max_inclusive");
            return ResolveUniqueRange(minimum, maximum, "supported_formats");
        }
        return ValidateFormat(ReadInteger(supportedNode, "supported_formats"), 0, "supported_formats");
    }

    public static byte[] Rewrite(JsonObject root, PackFormat target) {
        ArgumentNullException.ThrowIfNull(root);
        if (!VersionCatalog.Supports(target)) {
            throw new InvalidDataException($"不支持的目标包格式 {target}。");
        }

        JsonObject result = (JsonObject)root.DeepClone();
        JsonObject pack;
        if (!result.TryGetPropertyValue("pack", out JsonNode? packNode)) {
            pack = new JsonObject();
            result["pack"] = pack;
        } else {
            pack = packNode as JsonObject
                ?? throw new InvalidDataException("pack.mcmeta 中的 pack 字段必须是 JSON 对象。");
        }

        pack.Remove("pack_format");
        pack.Remove("supported_formats");
        pack.Remove("min_format");
        pack.Remove("max_format");
        if (target.Major >= 65) {
            pack["min_format"] = new JsonArray(target.Major, target.Minor);
            pack["max_format"] = new JsonArray(target.Major, target.Minor);
        } else {
            pack["pack_format"] = target.Major;
        }
        return JsonSerializer.SerializeToUtf8Bytes(result, OutputOptions);
    }

    static PackFormat ReadBound(JsonNode? node, string field, bool isMaxBound) {
        int major;
        int minor;
        if (node is JsonArray parts) {
            if (parts.Count is < 1 or > 2) {
                throw DetectionError($"{field} 必须是整数或包含 1～2 个整数的数组。");
            }
            major = ReadInteger(parts[0], $"{field}[0]");
            minor = parts.Count == 2 ? ReadInteger(parts[1], $"{field}[1]") : (isMaxBound ? int.MaxValue : 0);
        } else {
            major = ReadInteger(node, field);
            minor = isMaxBound ? int.MaxValue : 0;
        }

        if (minor == int.MaxValue && isMaxBound) {
            ValidateFormat(major, 0, field);
            return new PackFormat(major, int.MaxValue);
        }
        return ValidateFormat(major, minor, field);
    }

    static int ReadInteger(JsonNode? node, string field) {
        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number
            && value.TryGetValue(out decimal number)
            && number >= 0 && number <= int.MaxValue
            && decimal.Truncate(number) == number) {
            return checked((int)number);
        }
        throw DetectionError($"{field} 必须是非负 32 位 JSON 整数，不能是小数、字符串或游戏版本号。");
    }

    static PackFormat ValidateFormat(int major, int minor, string field) {
        PackFormat format = new(major, minor);
        if (!VersionCatalog.Supports(format)) {
            throw DetectionError($"{field} 中的资源包格式 {format} 不受支持（支持：{VersionCatalog.SupportedFormatsSummary}）。");
        }
        return format;
    }

    static PackFormat ResolveUniqueRange(PackFormat minimum, PackFormat maximum, string field) {
        if (minimum.CompareTo(maximum) > 0) {
            throw DetectionError($"{field} 的下限大于上限。");
        }
        IReadOnlyList<PackFormat> matches = VersionCatalog.FormatsInRange(minimum, maximum);
        if (matches.Count == 0) {
            throw DetectionError($"{field} 覆盖的格式范围 {minimum}–{maximum} 不包含任何受支持的格式。");
        }
        if (matches.Count > 1) {
            throw DetectionError($"{field} 描述的是跨版本范围（{minimum}–{maximum}），无法推断唯一的原包格式。");
        }
        return matches[0];
    }

    static InvalidDataException DetectionError(string message) {
        return new InvalidDataException(message + ExplicitSourceHint);
    }
}
