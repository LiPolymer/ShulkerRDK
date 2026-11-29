// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal sealed class ModelPass : IMigrationPass {
    const string Models = McResource.Root + "models/";

    public string Name => "转换方块/物品模型与物品定义";

    public bool ShouldRun(MigrationContext ctx) => true;

    public void Execute(MigrationContext ctx) {
        if (!ctx.Forward && ctx.Crosses(McProtocol.V1_21_4)) {
            BackwardItems(ctx);
        }

        bool needsParentMerge = !ctx.Forward && ctx.Crosses(McProtocol.V1_9);
        string[] modelFiles = ctx.Vfs.Files(Models, ".json");
        Dictionary<string, JsonObject>? originals = needsParentMerge
            ? modelFiles.ToDictionary(file => file, file => McResource.ReadObject(ctx.Vfs, file), StringComparer.Ordinal)
            : null;

        foreach (string file in modelFiles) {
            JsonObject original = originals is not null ? originals[file] : McResource.ReadObject(ctx.Vfs, file);
            JsonObject model = (JsonObject)original.DeepClone();

            if (needsParentMerge) {
                model = MergeParent(ctx, model, originals!, new HashSet<string>(StringComparer.Ordinal) { file });
            }

            if (McResource.Text(model["parent"]) is { } parent) {
                model["parent"] = MapResourceReference(ctx, parent, isTexture: false, file);
            }

            if (!ctx.Forward && ctx.ToProtocol < McProtocol.V1_15_2) {
                model.Remove("gui_light");
            }

            if (model["textures"] is JsonObject textures) {
                foreach (string key in textures.Select(static x => x.Key).ToArray()) {
                    if (McResource.Text(textures[key]) is not { } value) continue;
                    if (ctx.Forward && ctx.Crosses(McProtocol.V1_9) && key == "layer0"
                        && !value.Contains('/') && !value.Contains(':') && !value.StartsWith('#')) {
                        value = (file.StartsWith(Models + "block/", StringComparison.Ordinal) ? "block/" : "item/") + value;
                    }
                    textures[key] = MapResourceReference(ctx, value, isTexture: true, file);
                }
            }

            if (model["display"] is JsonObject display && ctx.Crosses(McProtocol.V1_9)) {
                model["display"] = TransformDisplayBlock(ctx.Forward, display);
            }

            if (model["overrides"] is JsonArray overrides) {
                foreach (JsonObject entry in overrides.OfType<JsonObject>()) {
                    if (McResource.Text(entry["model"]) is { } reference) {
                        entry["model"] = MapResourceReference(ctx, reference, isTexture: false, file);
                    }
                }
            }

            if (ctx.Forward && ctx.Crosses(McProtocol.V1_21_4)
                && file.StartsWith(Models + "item/", StringComparison.Ordinal)
                && model["overrides"] is JsonArray oldOverrides) {
                ForwardItems(ctx, file, model, oldOverrides);
            }

            McResource.SaveIfChanged(ctx.Vfs, file, original, model);
        }
    }

    public static string MapResourceReference(MigrationContext ctx, string resource, bool isTexture, string file) {
        if (resource.StartsWith('#') || !McResource.IsVanilla(resource)) return resource;

        bool qualified = resource.StartsWith("minecraft:", StringComparison.Ordinal);
        string value = McResource.Unqualify(resource);

        if (ctx.Crosses(McProtocol.V1_13) || (ctx.Forward && ctx.Crosses(McProtocol.V1_11))) {
            value = McResource.CleanName(value).Replace(' ', '_');
        }

        if (ctx.Forward && ctx.Crosses(McProtocol.V1_13) && isTexture) {
            if (value.StartsWith("blocks/", StringComparison.Ordinal)) value = "block/" + value[7..];
            else if (value.StartsWith("items/", StringComparison.Ordinal)) value = "item/" + value[6..];
        }

        foreach ((int boundary, string version) in McResource.NameVersions(ctx.Forward)) {
            if (!ctx.Applies(boundary)) continue;
            if (value.StartsWith("block/", StringComparison.Ordinal)) {
                string name = value[6..];
                if (!ctx.Forward && isTexture && boundary == McProtocol.V1_13 && name == "snow") continue;
                if (boundary == McProtocol.V1_13 && !isTexture) {
                    if (ctx.Forward && name == "snow_layer") { value = "block/snow"; continue; }
                    if (ctx.Forward && name == "snow") { value = "block/snow_block"; continue; }
                    if (!ctx.Forward && name == "snow_block") { value = "block/snow"; continue; }
                }
                value = "block/" + ResourceRenamePass.MapName(ctx, "blocks", version, name, file);
            } else if (value.StartsWith("item/", StringComparison.Ordinal)) {
                value = "item/" + ResourceRenamePass.MapName(ctx, "items", version, value[5..], file);
            }
        }

        if (!ctx.Forward && ctx.Crosses(McProtocol.V1_13) && isTexture) {
            if (value.StartsWith("block/", StringComparison.Ordinal)) value = "blocks/" + value[6..];
            else if (value.StartsWith("item/", StringComparison.Ordinal)) value = "items/" + value[5..];
        }

        if (ctx.Crosses(McProtocol.V1_19_3)) qualified = ctx.Forward;
        return qualified ? "minecraft:" + value : value;
    }

    static JsonObject MergeParent(
        MigrationContext ctx,
        JsonObject current,
        Dictionary<string, JsonObject> originals,
        HashSet<string> chain) {
        string? reference = McResource.Text(current["parent"]);
        if (reference is null || !McResource.IsVanilla(reference)) return current;

        string target = McResource.Unqualify(MapResourceReference(ctx, reference, isTexture: false, chain.First()));
        string path = Models + target + ".json";
        if (!originals.TryGetValue(path, out JsonObject? parent)) return current;
        if (!chain.Add(path)) {
            throw new InvalidDataException($"检测到循环模型 parent 引用：{string.Join(" -> ", chain)} -> {path}。");
        }

        JsonObject merged = MergeParent(ctx, (JsonObject)parent.DeepClone(), originals, chain);
        chain.Remove(path);
        current.Remove("parent");

        foreach (KeyValuePair<string, JsonNode?> pair in current) {
            if (pair.Key == "textures" && pair.Value is JsonObject childTextures && merged["textures"] is JsonObject parentTextures) {
                foreach (KeyValuePair<string, JsonNode?> texture in childTextures) {
                    parentTextures[texture.Key] = texture.Value?.DeepClone();
                }
            } else {
                merged[pair.Key] = pair.Value?.DeepClone();
            }
        }

        if (merged["textures"] is JsonObject textures) {
            foreach (string key in textures.Select(static x => x.Key).ToArray()) {
                HashSet<string> visited = new(StringComparer.Ordinal) { key };
                string? value = McResource.Text(textures[key]);
                while (value?.StartsWith('#') == true && textures.ContainsKey(value[1..])) {
                    if (!visited.Add(value[1..])) {
                        throw new InvalidDataException($"模型 \"{path}\" 存在循环纹理引用：\"{value}\"。");
                    }
                    value = McResource.Text(textures[value[1..]]);
                }
                if (value is not null) textures[key] = value;
            }
        }

        return merged;
    }

    static JsonObject TransformDisplayBlock(bool forward, JsonObject old) {
        JsonObject display = (JsonObject)old.DeepClone();
        JsonObject defaults = RuleStore.Json((forward ? "forwards/" : "backwards/") + "display.json").AsObject();

        foreach (string kind in new[] { "firstperson", "thirdperson" }) {
            if (forward) {
                string right = kind + "_righthand";
                string left = kind + "_lefthand";
                if (display[kind] is JsonObject original) {
                    display[right] = TransformDisplayPose(original, kind == "firstperson", forward: true);
                    display.Remove(kind);
                } else if (display[right] is null) {
                    display[right] = defaults[right]!.DeepClone();
                }
                if (display[left] is null) {
                    display[left] = MirrorPose(display[right]!.AsObject());
                }
            } else {
                JsonObject? original = display[kind + "_righthand"] as JsonObject;
                if (original is null && display[kind + "_lefthand"] is JsonObject left) {
                    original = MirrorPose(left);
                }
                display.Remove(kind + "_righthand");
                display.Remove(kind + "_lefthand");
                display[kind] = original is null
                    ? defaults[kind]!.DeepClone()
                    : TransformDisplayPose(original, kind == "firstperson", forward: false);
            }
        }

        foreach (string key in new[] { "ground", "head" }) {
            if (!forward) display.Remove(key);
            else if (display[key] is null) display[key] = defaults[key]!.DeepClone();
        }
        return display;
    }

    static JsonObject MirrorPose(JsonObject source) {
        JsonObject result = (JsonObject)source.DeepClone();
        TransformVector(result, "rotation", static a => [a[0], -a[1], -a[2]]);
        return result;
    }

    static JsonObject TransformDisplayPose(JsonObject source, bool firstPerson, bool forward) {
        JsonObject result = (JsonObject)source.DeepClone();
        if (firstPerson) {
            TransformVector(result, "rotation", a => [a[0], a[1] + (forward ? 45 : -45), a[2]]);
            TransformVector(result, "translation", a => forward
                ? [a[0] * .4 + 1.13, (a[1] - 4) * .4 + 3.2, (a[2] - 2) * .4 + 1.13]
                : [(a[0] - 1.13) / .4, (a[1] - 3.2) / .4 + 4, (a[2] - 1.13) / .4 + 2]);
            TransformVector(result, "scale", a => a.Select(x => forward ? x * .4 : x / .4).ToArray());
        } else {
            TransformVector(result, "rotation", a => forward
                ? [a[0], -a[1], -a[2] + 20]
                : [a[0], -a[1], -(a[2] - 20)]);
            TransformVector(result, "translation", a => forward
                ? [a[0], a[1] + 2.75, -a[2] - 3]
                : [a[0], a[1] - 2.75, -(a[2] + 3)]);
        }
        return result;
    }

    static void TransformVector(JsonObject obj, string key, Func<double[], double[]> transform) {
        if (obj[key] is not JsonArray array) return;
        if (array.Count != 3) throw new InvalidDataException($"display 中的 \"{key}\" 必须包含 3 个数值。");
        double[] values = transform(array.Select(static x => x!.GetValue<double>()).ToArray());
        obj[key] = new JsonArray(values.Select(static x => (JsonNode?)JsonValue.Create(x)).ToArray());
    }

    static JsonObject ModelReference(string name) => new() {
        ["type"] = "minecraft:model",
        ["model"] = McResource.Qualify(name)
    };

    static void ForwardItems(MigrationContext ctx, string file, JsonObject model, JsonArray overrides) {
        string relative = file[Models.Length..^5];
        JsonObject dispatch = TryBuildCompactDispatch(overrides, relative) ?? ModelReference(relative);

        if (McResource.Unqualify(McResource.Text(dispatch["type"]) ?? "") != "range_dispatch") {
            foreach (JsonNode? entry in overrides) {
                if (entry is not JsonObject item || item["predicate"] is not JsonObject predicate || McResource.Text(item["model"]) is not { } name) {
                    throw new InvalidDataException($"模型 \"{file}\" 包含无效的 overrides 项。");
                }
                if (predicate.Any(static x => x.Key is not ("damage" or "custom_model_data"))) {
                    throw McResource.Unsupported("将除 damage/custom_model_data 之外的物品 predicate 迁移到 1.21.4", [file]);
                }

                JsonObject match = ModelReference(name);
                foreach (KeyValuePair<string, JsonNode?> property in predicate.Reverse()) {
                    if (property.Value is not JsonValue number || !number.TryGetValue(out double threshold) || !double.IsFinite(threshold)) {
                        throw new InvalidDataException($"模型 \"{file}\" 中存在非数值类型的 predicate \"{property.Key}\"。");
                    }
                    match = new JsonObject {
                        ["type"] = "minecraft:range_dispatch",
                        ["property"] = "minecraft:" + property.Key,
                        ["fallback"] = dispatch.DeepClone(),
                        ["entries"] = new JsonArray(new JsonObject {
                            ["threshold"] = threshold,
                            ["model"] = match
                        })
                    };
                }
                dispatch = match;
            }
        }

        string output = McResource.Root + "items/" + relative[5..] + ".json";
        JsonObject definition = new() { ["model"] = dispatch };
        if (ctx.Vfs.FileExists(output) && !JsonNode.DeepEquals(ctx.Vfs.ReadJson(output), definition)) {
            throw new InvalidDataException($"物品模型转换会覆盖已存在的定义文件 \"{output}\"。");
        }
        ctx.Vfs.WriteJson(output, definition);
        model.Remove("overrides");
    }

    static JsonObject? TryBuildCompactDispatch(JsonArray overrides, string fallback) {
        string? property = null;
        List<(double Threshold, int Order, string Model)> ranges = new(overrides.Count);

        for (int i = 0; i < overrides.Count; i++) {
            if (overrides[i] is not JsonObject item || item["predicate"] is not JsonObject predicate || predicate.Count != 1
                || McResource.Text(item["model"]) is not { } name) {
                return null;
            }
            KeyValuePair<string, JsonNode?> pair = predicate.First();
            if (pair.Key is not ("damage" or "custom_model_data")
                || (property is not null && property != pair.Key)
                || pair.Value is not JsonValue number
                || !number.TryGetValue(out double threshold)
                || !double.IsFinite(threshold)) {
                return null;
            }
            property = pair.Key;
            ranges.Add((threshold, i, name));
        }

        if (ranges.Count == 0) return null;
        ranges.Sort(static (a, b) => a.Threshold.CompareTo(b.Threshold));

        JsonArray entries = [];
        int selected = -1;
        for (int i = 0; i < ranges.Count;) {
            double threshold = ranges[i].Threshold;
            (double Threshold, int Order, string Model) best = ranges[i];
            do {
                if (ranges[i].Order > best.Order) best = ranges[i];
                i++;
            } while (i < ranges.Count && ranges[i].Threshold == threshold);

            if (best.Order <= selected) continue;
            selected = best.Order;
            entries.Add(new JsonObject {
                ["threshold"] = threshold,
                ["model"] = ModelReference(best.Model)
            });
        }

        return new JsonObject {
            ["type"] = "minecraft:range_dispatch",
            ["property"] = "minecraft:" + property,
            ["fallback"] = ModelReference(fallback),
            ["entries"] = entries
        };
    }

    static void BackwardItems(MigrationContext ctx) {
        foreach (string file in ctx.Vfs.Files(McResource.Root + "items", ".json")) {
            JsonObject definition = McResource.ReadObject(ctx.Vfs, file);
            if (definition.Any(static x => x.Key != "model") || definition["model"] is not JsonObject node) {
                throw McResource.Unsupported("降级该 1.21.4 物品定义", [file]);
            }

            JsonArray overrides = [];
            string fallback = Flatten(node);
            string itemPath = "item/" + file[(McResource.Root + "items/").Length..^5];
            string output = Models + McResource.Unqualify(MapResourceReference(ctx, itemPath, isTexture: false, file)) + ".json";
            string? fallbackPath = McResource.IsVanilla(fallback)
                ? Models + McResource.Unqualify(MapResourceReference(ctx, fallback, isTexture: false, file)) + ".json"
                : null;

            if (output == fallbackPath && !ctx.Vfs.FileExists(output)) {
                if (overrides.Count > 0) {
                    throw McResource.Unsupported("降级引用了自身但包内缺少基础模型的物品定义", [file]);
                }
                ctx.Vfs.Delete(file);
                continue;
            }

            JsonObject model = output == fallbackPath && ctx.Vfs.FileExists(output)
                ? McResource.ReadObject(ctx.Vfs, output)
                : new JsonObject { ["parent"] = fallback };

            if (overrides.Count > 0) model["overrides"] = overrides;
            if (ctx.Vfs.FileExists(output) && output != fallbackPath && !JsonNode.DeepEquals(ctx.Vfs.ReadJson(output), model)) {
                throw new InvalidDataException($"物品定义降级会覆盖已有模型 \"{output}\"。");
            }

            ctx.Vfs.WriteJson(output, model);
            ctx.Vfs.Delete(file);

            string Flatten(JsonObject current) {
                string type = McResource.Unqualify(McResource.Text(current["type"]) ?? "");
                if (type == "model" && current.All(static x => x.Key is "type" or "model")
                    && McResource.Text(current["model"]) is { } modelName) {
                    return modelName;
                }

                string property = McResource.Unqualify(McResource.Text(current["property"]) ?? "");
                if (type != "range_dispatch" || property is not ("damage" or "custom_model_data")
                    || current.Any(static x => x.Key is not ("type" or "property" or "fallback" or "entries"))
                    || current["fallback"] is not JsonObject defaultModel
                    || current["entries"] is not JsonArray entries) {
                    throw McResource.Unsupported("降级超出 damage/custom_model_data 范围分派之外的物品定义", [file]);
                }

                string fallbackName = Flatten(defaultModel);
                double previous = double.NegativeInfinity;
                foreach (JsonNode? entry in entries) {
                    if (entry is not JsonObject range
                        || range["threshold"] is not JsonValue thresholdNode
                        || !thresholdNode.TryGetValue(out double threshold)
                        || !double.IsFinite(threshold)
                        || threshold < previous
                        || range["model"] is not JsonObject match
                        || McResource.Unqualify(McResource.Text(match["type"]) ?? "") != "model"
                        || match.Any(static x => x.Key is not ("type" or "model"))
                        || McResource.Text(match["model"]) is not { } name) {
                        throw McResource.Unsupported("降级复杂或阈值未排序的物品范围分派项", [file]);
                    }
                    previous = threshold;
                    overrides.Add(new JsonObject {
                        ["predicate"] = new JsonObject { [property] = threshold },
                        ["model"] = name
                    });
                }
                return fallbackName;
            }
        }
    }
}

internal sealed class BlockStatePass : IMigrationPass {
    public string Name => "转换方块状态定义 (blockstates)";

    public bool ShouldRun(MigrationContext ctx) => true;

    public void Execute(MigrationContext ctx) {
        foreach (string file in ctx.Vfs.Files(McResource.Root + "blockstates", ".json", recursive: false)) {
            JsonObject json = McResource.ReadObject(ctx.Vfs, file);
            JsonNode before = json.DeepClone();

            if (!ctx.Forward && ctx.ToProtocol < McProtocol.V1_9 && json["multipart"] is JsonArray) {
                throw McResource.Unsupported("在 Minecraft 1.9 之前表示 multipart 方块状态", [file]);
            }

            if (ctx.Crosses(McProtocol.V1_13) && json["variants"] is JsonObject variants) {
                string source = ctx.Forward ? "normal" : "";
                string destination = ctx.Forward ? "" : "normal";
                if (variants[source] is JsonObject or JsonArray) {
                    if (variants.ContainsKey(destination)) {
                        throw new InvalidDataException($"Blockstate \"{file}\" 同时包含 \"{source}\" 与 \"{destination}\" 变体。");
                    }
                    JsonNode? value = variants[source];
                    variants.Remove(source);
                    variants[destination] = value;
                }
            }

            if (json["variants"] is JsonObject states) {
                foreach (KeyValuePair<string, JsonNode?> state in states) {
                    UpdateBlockModel(state.Value);
                }
            }
            if (json["multipart"] is JsonArray multipart) {
                foreach (JsonObject part in multipart.OfType<JsonObject>()) {
                    UpdateBlockModel(part["apply"]);
                }
            }

            McResource.SaveIfChanged(ctx.Vfs, file, before, json);

            void UpdateBlockModel(JsonNode? node) {
                if (node is JsonArray array) {
                    foreach (JsonNode? entry in array) UpdateBlockModel(entry);
                    return;
                }
                if (node is not JsonObject obj || McResource.Text(obj["model"]) is not { } reference || !McResource.IsVanilla(reference)) {
                    return;
                }

                string value = McResource.Unqualify(reference);
                int slash = value.LastIndexOf('/');
                string prefix = slash < 0 ? "" : value[..(slash + 1)];
                string name = slash < 0 ? value : value[(slash + 1)..];

                if (ctx.Forward && ctx.Crosses(McProtocol.V1_9) && !prefix.StartsWith("block/", StringComparison.Ordinal)) {
                    prefix = "block/" + prefix;
                }

                foreach ((int boundary, string version) in McResource.NameVersions(ctx.Forward)) {
                    if (!ctx.Applies(boundary)) continue;
                    if (boundary == McProtocol.V1_13 && ctx.Forward) {
                        name = name switch {
                            "snow_layer" => "snow",
                            "snow" => "snow_block",
                            _ => ResourceRenamePass.MapName(ctx, "blocks", version, name, file)
                        };
                        prefix = prefix.Replace("blocks/", "block/", StringComparison.Ordinal);
                    } else if (boundary == McProtocol.V1_13 && !ctx.Forward && name == "snow_block") {
                        name = "snow";
                    } else {
                        name = ResourceRenamePass.MapName(ctx, "blocks", version, name, file);
                    }
                }

                if (!ctx.Forward && (ctx.Crosses(McProtocol.V1_13) || ctx.ToProtocol < McProtocol.V1_9)) {
                    prefix = "";
                }
                bool qualified = reference.StartsWith("minecraft:", StringComparison.Ordinal);
                if (ctx.Crosses(McProtocol.V1_19_3)) qualified = ctx.Forward;
                obj["model"] = (qualified ? "minecraft:" : "") + prefix + name;
            }
        }
    }
}
