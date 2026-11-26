// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal sealed class RejectUnsupportedBackwardsPass : IMigrationPass {
    static readonly (int Boundary, string Directory, string Description)[] UnsupportedBackwardsDirectories = [
        (McProtocol.V1_20_2, "textures/gui/sprites", "从 1.20.2 散装 GUI 精灵图逆向重建旧版 GUI 图集"),
        (McProtocol.V1_20_5, "textures/map/decorations", "从 1.20.5 散装地图装饰贴图逆向重建旧版地图图标图集"),
        (McProtocol.V1_21_2, "textures/entity/equipment", "降级 1.21.2 装备与盔甲贴图目录结构"),
        (McProtocol.V1_21_2, "equipment", "降级 1.21.2 装备定义文件"),
        (McProtocol.V1_21_2, "post_effect", "降级 1.21.2 后处理着色器定义"),
        (McProtocol.V1_21_11, "textures/environment/celestial", "逆向重建 1.21.11 之前的天体图集")
    ];

    public string Name => "反向降级前置检查";

    public bool ShouldRun(MigrationContext ctx) => !ctx.Forward;

    public void Execute(MigrationContext ctx) {
        if (ctx.Crosses(McProtocol.V1_20)) {
            string[] titles = ctx.Vfs.Files(McResource.Root + "textures/gui/title", "minecraft.png", recursive: false);
            if (titles.Length > 0) {
                throw McResource.Unsupported("从 1.20 标题贴图逆向重建旧版标题图集", titles);
            }
        }

        foreach ((int boundary, string directory, string description) in UnsupportedBackwardsDirectories) {
            if (!ctx.Crosses(boundary)) continue;
            string[] files = ctx.Vfs.Files(McResource.Root + directory);
            if (files.Length > 0) {
                throw McResource.Unsupported(description, files);
            }
        }
    }
}

internal sealed class DeleteNewResourcesPass : IMigrationPass {
    static readonly Dictionary<string, int> DeleteProtocols = new(StringComparer.Ordinal) {
        ["1.8"] = McProtocol.V1_8,
        ["1.9"] = McProtocol.V1_9,
        ["1.10"] = McProtocol.V1_10,
        ["1.11"] = McProtocol.V1_11,
        ["1.12"] = McProtocol.V1_12,
        ["1.13"] = McProtocol.V1_13,
        ["1.14"] = McProtocol.V1_14,
        ["1.15"] = McProtocol.V1_15,
        ["1.16"] = McProtocol.V1_16,
        ["1.17"] = McProtocol.V1_17,
        ["1.18"] = McProtocol.V1_18,
        ["1.19"] = McProtocol.V1_19
    };

    public string Name => "清理高版本新增资源";

    public bool ShouldRun(MigrationContext ctx) => !ctx.Forward;

    public void Execute(MigrationContext ctx) {
        foreach (string kind in new[] { "blocks", "items", "entities" }) {
            IReadOnlyDictionary<string, string[]> table = RuleStore.DeleteTable(kind);
            foreach ((string versionKey, string[] names) in table) {
                if (!DeleteProtocols.TryGetValue(versionKey, out int protocol) || !ctx.Crosses(protocol)) continue;
                foreach (string name in names) {
                    if (kind == "entities") {
                        ctx.Vfs.Delete(McResource.Root + "textures/entity/" + name + ".png");
                        ctx.Vfs.Delete(McResource.Root + "textures/entity/" + name + ".png.mcmeta");
                    } else {
                        string type = kind == "blocks" ? "block" : "item";
                        ctx.Vfs.Delete(McResource.Root + "models/" + type + "/" + name + ".json");
                        foreach (string folder in new[] { type, type + "s" }) {
                            ctx.Vfs.Delete(McResource.Root + "textures/" + folder + "/" + name + ".png");
                            ctx.Vfs.Delete(McResource.Root + "textures/" + folder + "/" + name + ".png.mcmeta");
                        }
                    }
                }
            }
        }

        if (ctx.Crosses(McProtocol.V1_19_3)) {
            ctx.Vfs.Delete(McResource.Root + "atlases");
        }
    }
}
