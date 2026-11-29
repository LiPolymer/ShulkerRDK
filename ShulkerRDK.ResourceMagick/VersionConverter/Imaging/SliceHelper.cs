// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class SliceHelper {
    const string ButtonMetadataJson = """{"gui":{"scaling":{"type":"nine_slice","width":200,"height":20,"border":{"left":20,"top":4,"right":20,"bottom":4}}}}""";

    public static void Run(
        MigrationContext ctx,
        string manifest,
        string root,
        bool metadata = false,
        int? width = null,
        int? height = null,
        bool ignorePredicates = false) {
        JsonNode rule = RuleStore.Json("forwards/" + manifest);
        if (rule is JsonArray array) {
            foreach (JsonNode? entry in array) {
                RunSlice(ctx, entry!.AsObject(), root, metadata, width, height, ignorePredicates);
            }
        } else {
            RunSlice(ctx, rule.AsObject(), root, metadata, width, height, ignorePredicates);
        }
    }

    static void RunSlice(
        MigrationContext ctx,
        JsonObject slice,
        string root,
        bool metadata,
        int? width,
        int? height,
        bool ignorePredicates) {
        string source = Join(root, ReadString(slice, "path"));
        if (!ctx.Vfs.FileExists(source)) return;
        if (!Matches(ctx, slice["predicate"], source, ignorePredicates)) return;

        string imagePath = slice["name"] is JsonValue name
            ? Join(Parent(source), name.GetValue<string>())
            : source;

        using TextureCanvas image = new(width ?? ReadInt(slice, "width"), height ?? ReadInt(slice, "height"), ctx.Vfs, source);
        List<(string Destination, byte[] PngBytes, JsonNode? Metadata)> outputs = [];

        foreach (JsonNode? entry in slice["textures"]!.AsArray()) {
            JsonObject texture = entry!.AsObject();
            if (!Matches(ctx, texture["predicate"], source, ignorePredicates)) continue;
            string destination = Join(root, ReadString(texture, "path"));
            PackVfs.ValidatePath(destination);

            JsonObject box = texture["box"]!.AsObject();
            int x = ReadInt(box, "x");
            int y = ReadInt(box, "y");
            int w = ReadInt(box, "width");
            int h = ReadInt(box, "height");
            byte[] pngBytes = image.RenderSliceBytes(x, y, w, h);
            if (texture["remove"]?.GetValue<bool>() == true) {
                image.FillEmpty(x, y, w, h);
            }
            JsonNode? textureMetadata = metadata ? ParseMetadata(texture["metadata"]) : null;
            outputs.Add((destination, pngBytes, textureMetadata));
        }

        bool delete = slice["delete"]?.GetValue<bool>() ?? true;
        byte[]? retainedBytes = delete ? null : image.ToPngBytes();

        foreach ((string destination, byte[] pngBytes, JsonNode? textureMetadata) in outputs) {
            ctx.Vfs.WriteBytes(destination, pngBytes, isConvertedImage: true);
            if (textureMetadata is not null) {
                ctx.Vfs.WriteJson(destination + ".mcmeta", textureMetadata);
            }
        }

        if (delete || !string.Equals(source, imagePath, StringComparison.Ordinal)) {
            ctx.Vfs.Delete(source);
        }

        if (retainedBytes is not null) {
            ctx.Vfs.WriteBytes(imagePath, retainedBytes, isConvertedImage: true);
        }
    }

    static bool Matches(MigrationContext ctx, JsonNode? predicate, string source, bool ignore) {
        if (ignore || predicate?["protocol"] is not JsonObject protocol) return true;
        int min = protocol["min_inclusive"]?.GetValue<int>() ?? McProtocol.V1_7_2;
        int max = protocol["max_inclusive"]?.GetValue<int>() ?? int.MaxValue;
        bool matches = ctx.FromProtocol >= min && ctx.FromProtocol <= max;
        bool any = ctx.MinimumSourceProtocol <= max && ctx.FromProtocol >= min;
        bool all = ctx.MinimumSourceProtocol >= min && ctx.FromProtocol <= max;
        if (any && !all) {
            throw new InvalidDataException(
                $"无法为 \"{source}\" 选择历史图集切片布局：原包格式跨越协议 {ctx.MinimumSourceProtocol}–{ctx.FromProtocol}，而规则要求 {min}–{max}，请显式指定精确的原游戏版本。");
        }
        return matches;
    }

    static JsonNode? ParseMetadata(JsonNode? metadata) {
        if (metadata is JsonObject obj) return obj.Count == 0 ? null : obj.DeepClone();
        if (metadata is JsonValue value && value.GetValue<string>() == "button_widget") {
            return JsonNode.Parse(ButtonMetadataJson)!;
        }
        return null;
    }

    static int ReadInt(JsonObject obj, string key) => obj[key]!.GetValue<int>();
    static string ReadString(JsonObject obj, string key) => obj[key]!.GetValue<string>();
    static string Join(string root, string child) => root.Length == 0 ? child : root + "/" + child;

    static string Parent(string path) {
        int separator = path.LastIndexOf('/');
        return separator < 0 ? "" : path[..separator];
    }
}
