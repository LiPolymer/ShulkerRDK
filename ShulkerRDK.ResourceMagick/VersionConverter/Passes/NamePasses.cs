// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal sealed class ResourceRenamePass : IMigrationPass {
    const string Root = McResource.Root;
    static readonly HashSet<string> SharedDyes = new(StringComparer.Ordinal) {
        "ink_sac", "lapis_lazuli", "cocoa_beans", "bone_meal"
    };

    public string Name => "资源路径与名称映射";

    public bool ShouldRun(MigrationContext ctx) => true;

    public void Execute(MigrationContext ctx) {
        if (ctx.Crosses(McProtocol.V1_13)) {
            if (ctx.Forward) {
                NormalizeLowercaseTree(ctx);
                MoveIfPresent(ctx, Root + "mcpatcher", Root + "optifine");
                foreach (string folder in new[] { "models", "textures" }) {
                    MoveIfPresent(ctx, Root + folder + "/blocks", Root + folder + "/block");
                    MoveIfPresent(ctx, Root + folder + "/items", Root + folder + "/item");
                }
            } else {
                MoveIfPresent(ctx, Root + "optifine", Root + "mcpatcher");
            }
        }

        foreach ((int protocol, string version) in McResource.NameVersions(ctx.Forward)) {
            if (!ctx.Applies(protocol)) continue;
            foreach (string table in new[] { "blocks", "items" }) {
                string kind = table == "blocks" ? "block" : "item";
                RenameDirectory(ctx, Root + "models/" + kind, ".json", table, version, protocol);
                foreach (string suffix in new[] { ".png", ".png.mcmeta" }) {
                    RenameDirectory(ctx, Root + "textures/" + kind, suffix, table, version, protocol);
                }
            }
            RenameDirectory(ctx, Root + "blockstates", ".json", "blocks", version, protocol);
        }

        if (ctx.Crosses(McProtocol.V1_13)) {
            string entityRoot = Root + "textures/entity/";
            MoveIfPresent(ctx,
                entityRoot + (ctx.Forward ? "endercrystal" : "end_crystal"),
                entityRoot + (ctx.Forward ? "end_crystal" : "endercrystal"));

            IReadOnlyDictionary<string, string> entityMap = RuleStore.EntityMap(ctx.Forward);
            string[] entityDirs = ctx.Vfs.Files(entityRoot)
                .Select(static p => p[..p.LastIndexOf('/')])
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            foreach (string directory in entityDirs) {
                foreach (string suffix in new[] { ".png", ".png.mcmeta" }) {
                    RenameFiles(ctx, directory, suffix, name => entityMap.GetValueOrDefault(name, name));
                }
            }

            if (!ctx.Forward) {
                foreach (string kind in new[] { "block", "item" }) {
                    MoveIfPresent(ctx, Root + "textures/" + kind, Root + "textures/" + kind + "s");
                }
                ctx.Vfs.Delete(Root + "models/item/banner.json");
            }
        }

        if ((ctx.Forward && ctx.Applies(McProtocol.V1_15)) || (!ctx.Forward && ctx.Crosses(McProtocol.V1_16))) {
            MoveEntity(ctx, "iron_golem");
        }
        if (ctx.Crosses(McProtocol.V1_17)) {
            MoveEntity(ctx, "squid");
        }
    }

    public static void MoveIfPresent(MigrationContext ctx, string source, string destination) {
        if (ctx.Vfs.Exists(source)) {
            ctx.Vfs.Move(source, destination);
        }
    }

    public static string MapName(MigrationContext ctx, string table, string version, string name, string file) {
        string mapped = McResource.Map(ctx.Forward, table, version, name);
        if (ctx.Forward && version == "1_14" && table == "items" && SharedDyes.Contains(name) && ctx.AmbiguousSourceAt(McProtocol.V1_14)) {
            throw new InvalidDataException(
                $"格式 4 同时涵盖 Minecraft 1.13 与 1.14；\"{file}\" 使用了无法安全推断染料语义的名称 \"{name}\"，请显式指定原游戏版本。");
        }
        return mapped;
    }

    static void NormalizeLowercaseTree(MigrationContext ctx) {
        RenameVfsTree(ctx.Vfs, Root.TrimEnd('/'), McResource.CleanName);
    }

    public static void RenameVfsTree(PackVfs vfs, string rootDirectory, Func<string, string> renameSegment) {
        string prefix = rootDirectory + "/";
        string[] files = vfs.Files(rootDirectory);
        if (files.Length == 0) return;

        List<(string Source, string Destination, bool KeepCopy)> ops = [];
        foreach (string file in files) {
            string suffix = file[prefix.Length..];
            string[] parts = suffix.Split('/');
            for (int i = 0; i < parts.Length; i++) {
                parts[i] = renameSegment(parts[i]);
            }
            string target = prefix + string.Join('/', parts);
            if (!string.Equals(file, target, StringComparison.Ordinal)) {
                ops.Add((file, target, false));
            }
        }

        vfs.BatchRename(ops);
    }

    static void MoveEntity(MigrationContext ctx, string name) {
        foreach (string suffix in new[] { ".png", ".png.mcmeta" }) {
            string flat = Root + "textures/entity/" + name + suffix;
            string nested = Root + "textures/entity/" + name + "/" + name + suffix;
            MoveIfPresent(ctx, ctx.Forward ? flat : nested, ctx.Forward ? nested : flat);
        }
    }

    static void RenameDirectory(
        MigrationContext ctx,
        string directory,
        string suffix,
        string table,
        string version,
        int protocol) {
        RenameFiles(ctx, directory, suffix, name => {
            string mapped = MapName(ctx, table, version, name, directory + "/" + name + suffix);
            if (protocol == McProtocol.V1_13 && table == "blocks") {
                if (suffix == ".json") {
                    if (ctx.Forward && name == "snow_layer") return "snow";
                    if (ctx.Forward && name == "snow") return "snow_block";
                } else if (!ctx.Forward && (name == "snow" || name == "snow_layer")) {
                    return name;
                }
            }
            return mapped;
        }, ctx.Forward && protocol == McProtocol.V1_14 && table == "items" ? SharedDyes : null);
    }

    static void RenameFiles(
        MigrationContext ctx,
        string directory,
        string suffix,
        Func<string, string> map,
        HashSet<string>? copyNames = null) {
        (string Source, string Name, string Destination)[] changes = ctx.Vfs.Files(directory, suffix, recursive: false)
            .Select(source => {
                string name = Path.GetFileName(source)[..^suffix.Length];
                return (Source: source, Name: name, Destination: directory + "/" + map(name) + suffix);
            })
            .Where(x => !string.Equals(x.Source, x.Destination, StringComparison.Ordinal))
            .ToArray();

        if (changes.Length == 0) return;

        List<(string Source, string Destination, bool KeepCopy)> ops = new(changes.Length);
        foreach ((string source, string name, string destination) in changes) {
            ops.Add((source, destination, copyNames?.Contains(name) == true));
        }
        ctx.Vfs.BatchRename(ops);
    }
}

internal sealed class RemoveSpacesPass : IMigrationPass {
    public string Name => "移除路径中的空格";
    public bool ShouldRun(MigrationContext ctx) => ctx.Forward && ctx.Crosses(McProtocol.V1_11);
    public void Execute(MigrationContext ctx) =>
        ResourceRenamePass.RenameVfsTree(ctx.Vfs, McResource.Root.TrimEnd('/'), static name => name.Replace(' ', '_'));
}

internal sealed class ArmorEquipmentPass : IMigrationPass {
    public string Name => "迁移 1.21.2 盔甲装备贴图路径";
    public bool ShouldRun(MigrationContext ctx) => ctx.Forward && ctx.Crosses(McProtocol.V1_21_2);

    public void Execute(MigrationContext ctx) {
        const string oldRoot = McResource.Root + "textures/models/armor/";
        const string equipmentRoot = McResource.Root + "textures/entity/equipment/";

        foreach (string material in new[] { "chainmail", "diamond", "gold", "iron", "leather", "netherite" }) {
            for (int layer = 1; layer <= 2; layer++) {
                foreach (string suffix in new[] { ".png", ".png.mcmeta" }) {
                    string directory = layer == 1 ? "humanoid/" : "humanoid_leggings/";
                    ResourceRenamePass.MoveIfPresent(ctx,
                        oldRoot + material + "_layer_" + layer + suffix,
                        equipmentRoot + directory + material + suffix);
                    if (material == "leather") {
                        ResourceRenamePass.MoveIfPresent(ctx,
                            oldRoot + material + "_layer_" + layer + "_overlay" + suffix,
                            equipmentRoot + directory + "leather_overlay" + suffix);
                    }
                }
            }
        }

        foreach (string suffix in new[] { ".png", ".png.mcmeta" }) {
            ResourceRenamePass.MoveIfPresent(ctx,
                oldRoot + "turtle_layer_1" + suffix,
                equipmentRoot + "humanoid/turtle_scute" + suffix);
        }
    }
}

internal static class EnchantGlintPathPass {
    const string Misc = McResource.Root + "textures/misc/";

    public static readonly IMigrationPass ForwardPass = new DelegateMigrationPass(
        "正向拆分发亮闪烁贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_19_3 && ctx.ToProtocol >= McProtocol.V1_19_4,
        static ctx => {
            foreach (string suffix in new[] { ".png", ".png.mcmeta" }) {
                string old = Misc + "enchanted_item_glint" + suffix;
                if (!ctx.Vfs.FileExists(old)) continue;
                ctx.Vfs.Copy(old, Misc + "enchanted_glint_entity" + suffix);
                ctx.Vfs.Copy(old, Misc + "enchanted_glint_item" + suffix);
                ctx.Vfs.Delete(old);
            }
        });

    public static readonly IMigrationPass BackwardPass = new DelegateMigrationPass(
        "反向合并发亮闪烁贴图",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_19_4),
        static ctx => {
            foreach (string suffix in new[] { ".png", ".png.mcmeta" }) {
                string item = Misc + "enchanted_glint_item" + suffix;
                string entity = Misc + "enchanted_glint_entity" + suffix;
                string target = Misc + "enchanted_item_glint" + suffix;
                if (ctx.Vfs.FileExists(item)) ctx.Vfs.Move(item, target, overwrite: true);
                else if (ctx.Vfs.FileExists(entity)) ctx.Vfs.Move(entity, target, overwrite: true);
                ctx.Vfs.Delete(item);
                ctx.Vfs.Delete(entity);
            }
        });
}

internal static class ConduitParticlePass {
    const string ParticlesRoot = McResource.Root + "particles/";

    public static readonly IMigrationPass ForwardPass = new DelegateMigrationPass(
        "正向迁移 block_marker 粒子定义",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_17_1 && ctx.ToProtocol >= McProtocol.V1_18,
        static ctx => {
            if (ctx.Vfs.FileExists(ParticlesRoot + "barrier.json")) {
                ctx.Vfs.Move(ParticlesRoot + "barrier.json", ParticlesRoot + "block_marker.json");
            } else if (ctx.Vfs.FileExists(ParticlesRoot + "light.json")) {
                ctx.Vfs.Move(ParticlesRoot + "light.json", ParticlesRoot + "block_marker.json");
            }
        });

    public static readonly IMigrationPass BackwardPass = new DelegateMigrationPass(
        "反向迁移 block_marker 粒子定义",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_18),
        static ctx => {
            string source = ParticlesRoot + "block_marker.json";
            if (ctx.Vfs.FileExists(source)) {
                ctx.Vfs.Move(source, ParticlesRoot + "light.json");
            }
        });
}
