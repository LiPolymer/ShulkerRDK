// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
using System.Globalization;
using System.Text.Json.Nodes;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal sealed class AnimationMcmetaPass : IMigrationPass {
    public string Name => "清理 1.13 动画帧尺寸字段";
    public bool ShouldRun(MigrationContext ctx) => ctx.Forward && ctx.Crosses(McProtocol.V1_13);

    public void Execute(MigrationContext ctx) {
        foreach (string kind in new[] { "block", "item" }) {
            foreach (string file in ctx.Vfs.Files(McResource.Root + "textures/" + kind, ".png.mcmeta", recursive: false)) {
                JsonObject json = McResource.ReadObject(ctx.Vfs, file);
                JsonNode before = json.DeepClone();
                if (json["animation"] is JsonObject animation) {
                    animation.Remove("width");
                    animation.Remove("height");
                }
                McResource.SaveIfChanged(ctx.Vfs, file, before, json);
            }
        }
    }
}

internal sealed class BlocksAtlasPass : IMigrationPass {
    public string Name => "生成 1.19.3 blocks 图集定义";
    public bool ShouldRun(MigrationContext ctx) => ctx.Forward && ctx.Crosses(McProtocol.V1_19_3);

    public void Execute(MigrationContext ctx) {
        const string output = McResource.Root + "atlases/blocks.json";
        if (ctx.Vfs.FileExists(output)) return;
        const string textures = McResource.Root + "textures";
        if (!ctx.Vfs.DirectoryExists(textures)) return;

        JsonArray sources = [];
        AddDirectories(textures, "");
        foreach (string file in ctx.Vfs.Files(textures, ".png", recursive: false)) {
            sources.Add(new JsonObject {
                ["type"] = "single",
                ["resource"] = Path.GetFileNameWithoutExtension(file)
            });
        }
        ctx.Vfs.WriteJson(output, new JsonObject { ["sources"] = sources });

        void AddDirectories(string directory, string prefix) {
            foreach (string name in ctx.Vfs.SubDirectories(directory)) {
                string source = prefix + name;
                sources.Add(new JsonObject {
                    ["type"] = "directory",
                    ["source"] = source,
                    ["prefix"] = source + "/"
                });
                AddDirectories(directory + "/" + name, source + "/");
            }
        }
    }
}

internal sealed class LanguagePass : IMigrationPass {
    public string Name => "转换语言文件 (.lang <-> .json)";
    public bool ShouldRun(MigrationContext ctx) => true;

    public void Execute(MigrationContext ctx) {
        const string directory = McResource.Root + "lang";

        if (ctx.Forward && ctx.ToProtocol >= McProtocol.V1_13) {
            foreach (string file in ctx.Vfs.Files(directory, ".lang", recursive: false)) {
                Dictionary<string, string> entries = LegacyPropertiesCodec.Read(ctx.Vfs, file);
                entries = Remap(entries, RuleStore.LangMap(forward: true, "1_13"), file);
                if (ctx.ToProtocol >= McProtocol.V1_14) {
                    entries = Remap(entries, RuleStore.LangMap(forward: true, "1_14"), file);
                }

                string output = file[..^5].ToLowerInvariant() + ".json";
                JsonObject json = [];
                foreach (KeyValuePair<string, string> entry in entries) json[entry.Key] = entry.Value;
                if (ctx.Vfs.FileExists(output) && !JsonNode.DeepEquals(ctx.Vfs.ReadJson(output), json)) {
                    throw new InvalidDataException($"转换 \"{file}\" 会覆盖内容冲突的语言文件 \"{output}\"。");
                }
                ctx.Vfs.WriteJson(output, json);
                ctx.Vfs.Delete(file);
            }

            if (ctx.Applies(McProtocol.V1_14)) {
                IReadOnlyDictionary<string, string> map114 = RuleStore.LangMap(forward: true, "1_14");
                foreach (string file in ctx.Vfs.Files(directory, ".json", recursive: false)) {
                    JsonObject original = McResource.ReadObject(ctx.Vfs, file);
                    Dictionary<string, string> entries = ExtractValues(original, file);
                    entries = Remap(entries, map114, file);
                    JsonObject updated = [];
                    foreach (KeyValuePair<string, string> entry in entries) updated[entry.Key] = entry.Value;
                    McResource.SaveIfChanged(ctx.Vfs, file, original, updated);
                }
            }
            return;
        }

        if (!ctx.Forward) {
            foreach (string file in ctx.Vfs.Files(directory, ".json", recursive: false)) {
                JsonObject original = McResource.ReadObject(ctx.Vfs, file);
                Dictionary<string, string> entries = ExtractValues(original, file);
                if (ctx.Crosses(McProtocol.V1_14)) {
                    entries = Remap(entries, RuleStore.LangMap(forward: false, "1_14"), file);
                }
                if (ctx.Crosses(McProtocol.V1_13)) {
                    entries = Remap(entries, RuleStore.LangMap(forward: false, "1_13"), file);
                    string output = file[..^5] + ".lang";
                    if (ctx.Vfs.FileExists(output)) {
                        Dictionary<string, string> existing = LegacyPropertiesCodec.Read(ctx.Vfs, output);
                        if (existing.Count != entries.Count
                            || existing.Any(x => !entries.TryGetValue(x.Key, out string? value) || value != x.Value)) {
                            throw new InvalidDataException($"转换 \"{file}\" 会覆盖内容冲突的语言文件 \"{output}\"。");
                        }
                    }
                    LegacyPropertiesCodec.Write(ctx.Vfs, output, entries);
                    ctx.Vfs.Delete(file);
                } else {
                    JsonObject updated = [];
                    foreach (KeyValuePair<string, string> entry in entries) updated[entry.Key] = entry.Value;
                    McResource.SaveIfChanged(ctx.Vfs, file, original, updated);
                }
            }
        }
    }

    static Dictionary<string, string> ExtractValues(JsonObject json, string file) {
        Dictionary<string, string> entries = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, JsonNode?> entry in json) {
            entries[entry.Key] = McResource.Text(entry.Value)
                ?? throw new InvalidDataException($"语言文件 \"{file}\" 中的键 \"{entry.Key}\" 值不是字符串。");
        }
        return entries;
    }

    static Dictionary<string, string> Remap(
        Dictionary<string, string> entries,
        IReadOnlyDictionary<string, string> map,
        string file) {
        Dictionary<string, string> output = new(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> entry in entries) {
            string key = map.GetValueOrDefault(entry.Key, entry.Key);
            if (output.TryGetValue(key, out string? value) && value != entry.Value) {
                throw new InvalidDataException($"语言文件 \"{file}\" 中多个旧键映射到了同一键 \"{key}\" 但值不一致。");
            }
            output[key] = entry.Value;
        }
        return output;
    }
}

internal sealed class OptiFinePropertiesPass : IMigrationPass {
    public string Name => "转换 OptiFine / MCPatcher 属性文件";
    public bool ShouldRun(MigrationContext ctx) => ctx.Crosses(McProtocol.V1_13);

    public void Execute(MigrationContext ctx) {
        string directory = McResource.Root + (ctx.Forward ? "optifine" : "mcpatcher");
        IReadOnlyDictionary<string, string> ids = RuleStore.IdMap(ctx.Forward);

        foreach (string file in ctx.Vfs.Files(directory, ".properties")) {
            Dictionary<string, string> properties = LegacyPropertiesCodec.Read(ctx.Vfs, file);
            Dictionary<string, string> before = new(properties, StringComparer.Ordinal);

            if (properties.TryGetValue("texture", out string? texture) && texture.StartsWith("textures/", StringComparison.Ordinal)) {
                properties["texture"] = "textures/" + ModelPass.MapResourceReference(ctx, texture[9..], isTexture: true, file);
            }

            string[] metadata = properties.TryGetValue("metadata", out string? meta) ? ExpandTokens(meta).ToArray() : [];
            bool usedMetadata = false;
            bool allMetadataResolved = true;

            foreach (string key in new[] { "matchItems", "items", "matchBlocks" }) {
                if (!properties.TryGetValue(key, out string? value)) continue;
                List<string> remapped = [];
                foreach (string token in ExpandTokens(value)) {
                    if (ctx.Forward && metadata.Length > 0 && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out _)) {
                        List<string> converted = [];
                        foreach (string data in metadata) {
                            string combined = data == "0" && !ids.ContainsKey(token + ":0") ? token : token + ":" + data;
                            if (ids.TryGetValue(combined, out string? mapped)) {
                                converted.Add(McResource.Qualify(mapped));
                            } else {
                                throw new InvalidDataException(
                                    $"属性文件 \"{file}\" 中的旧数字 ID \"{combined}\" 没有对应的扁平化映射，无法保留选择器。");
                            }
                        }
                        if (converted.Count > 0) {
                            remapped.AddRange(converted);
                            usedMetadata = true;
                            continue;
                        }
                    }

                    string lookup = ctx.Forward ? token : McResource.Qualify(token);
                    bool found = ids.TryGetValue(lookup, out string? mappedId);
                    remapped.Add(!found ? token : ctx.Forward ? McResource.Qualify(mappedId!) : mappedId!);
                    if (metadata.Length > 0 && !found) allMetadataResolved = false;
                }
                properties[key] = string.Join(" ", remapped.Distinct(StringComparer.Ordinal));
            }

            if (usedMetadata && !allMetadataResolved) {
                throw new InvalidDataException($"属性文件 \"{file}\" 混用了未映射 ID 与 metadata，无法安全展开。");
            }
            if (usedMetadata) properties.Remove("metadata");
            if (before.Count != properties.Count
                || before.Any(x => !properties.TryGetValue(x.Key, out string? value) || value != x.Value)) {
                LegacyPropertiesCodec.Write(ctx.Vfs, file, properties);
            }
        }
    }

    static IEnumerable<string> ExpandTokens(string text) {
        foreach (string token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) {
            int dash = token.IndexOf('-');
            if (dash > 0
                && int.TryParse(token.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out int start)
                && int.TryParse(token.AsSpan(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int end)
                && end >= start && end - start <= 65535) {
                for (int i = start; i <= end; i++) yield return i.ToString(CultureInfo.InvariantCulture);
            } else {
                yield return token;
            }
        }
    }
}

internal sealed class PostEffectPass : IMigrationPass {
    public string Name => "迁移 1.21.2 后处理着色器 (post_effect)";
    public bool ShouldRun(MigrationContext ctx) => ctx.Forward && ctx.Crosses(McProtocol.V1_21_2);

    public void Execute(MigrationContext ctx) {
        const string legacy = McResource.Root + "shaders/post";
        const string effects = McResource.Root + "post_effect";
        if (!ctx.Vfs.DirectoryExists(legacy)) return;

        string[] files = ctx.Vfs.Files(legacy, ".json", recursive: false);
        HashSet<string> programs = new(StringComparer.Ordinal);

        foreach (string file in files) {
            JsonObject json = McResource.ReadObject(ctx.Vfs, file);

            if (json["targets"] is JsonArray oldTargets) {
                JsonObject targets = [];
                foreach (JsonNode? entry in oldTargets) {
                    string name;
                    JsonObject target;
                    if (McResource.Text(entry) is { } text) {
                        name = MapTargetName(text);
                        target = [];
                    } else if (entry is JsonObject obj && McResource.Text(obj["name"]) is { } named) {
                        name = MapTargetName(named);
                        target = (JsonObject)obj.DeepClone();
                        target.Remove("name");
                    } else {
                        throw new InvalidDataException($"后处理文件 \"{file}\" 包含无效的 target 项。");
                    }

                    if (targets.ContainsKey(name)) {
                        throw new InvalidDataException($"后处理文件 \"{file}\" 存在重复的 target \"{name}\"。");
                    }
                    targets[name] = target;
                }
                json["targets"] = targets;
            }

            if (json["passes"] is JsonArray passes) {
                foreach (JsonNode? entry in passes) {
                    if (entry is not JsonObject pass) {
                        throw new InvalidDataException($"后处理文件 \"{file}\" 包含无效的 pass 项。");
                    }
                    if (McResource.Text(pass["name"]) is { } name) {
                        pass.Remove("name");
                        int colon = name.IndexOf(':');
                        string program = colon < 0 ? "minecraft:post/" + name : name[..(colon + 1)] + "post/" + name[(colon + 1)..];
                        pass["program"] = program;
                        if (McResource.IsVanilla(name)) programs.Add(McResource.Unqualify(name));
                    }

                    JsonArray inputs = pass["inputs"] as JsonArray ?? [];
                    if (McResource.Text(pass["intarget"]) is { } input) {
                        pass.Remove("intarget");
                        JsonObject node = new() {
                            ["sampler_name"] = "In",
                            ["target"] = McResource.Qualify(MapTargetName(input))
                        };
                        if (pass["use_linear_filter"] is { } filter) node["bilinear"] = filter.DeepClone();
                        inputs.Add(node);
                    }
                    pass.Remove("use_linear_filter");

                    if (pass["auxtargets"] is JsonArray auxiliary) {
                        foreach (JsonNode? auxiliaryEntry in auxiliary) {
                            if (auxiliaryEntry is not JsonObject old) {
                                throw new InvalidDataException($"后处理文件 \"{file}\" 包含无效的 auxtarget 项。");
                            }
                            JsonObject target = (JsonObject)old.DeepClone();
                            if (McResource.Text(target["name"]) is { } sampler) {
                                target.Remove("name");
                                target["sampler_name"] = sampler;
                            }
                            if (McResource.Text(target["id"]) is { } id) {
                                target.Remove("id");
                                if (id.EndsWith(":depth", StringComparison.Ordinal)) {
                                    id = id[..^6];
                                    target["use_depth_buffer"] = true;
                                }
                                target["target"] = McResource.Qualify(MapTargetName(id));
                            }
                            inputs.Add(target);
                        }
                        pass.Remove("auxtargets");
                    }

                    if (inputs.Count > 0 && pass["inputs"] is null) pass["inputs"] = inputs;
                    if (McResource.Text(pass["outtarget"]) is { } output) {
                        pass.Remove("outtarget");
                        pass["output"] = MapTargetName(output);
                    }
                }
            }

            string destination = effects + "/" + Path.GetFileName(file);
            if (ctx.Vfs.FileExists(destination) && !JsonNode.DeepEquals(ctx.Vfs.ReadJson(destination), json)) {
                throw new InvalidDataException($"后处理定义迁移会覆盖已有文件 \"{destination}\"。");
            }
            ctx.Vfs.WriteJson(destination, json);
            ctx.Vfs.Delete(file);
            programs.Add(Path.GetFileNameWithoutExtension(file));
        }

        if (ctx.Vfs.Files(legacy).Length > 0) ctx.Vfs.Move(legacy, effects);
        else ctx.Vfs.Delete(legacy);

        foreach (string program in programs) {
            ResourceRenamePass.MoveIfPresent(ctx,
                McResource.Root + "shaders/program/" + program + ".json",
                legacy + "/" + program + ".json");
        }
    }

    static string MapTargetName(string value) => value switch {
        "largeBlur" => "large_blur",
        "smallBlur" => "small_blur",
        "itemEntity" => "item_entity",
        _ => value
    };
}
