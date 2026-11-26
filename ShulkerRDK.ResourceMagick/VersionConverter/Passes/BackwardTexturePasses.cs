// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
using System.Globalization;
using System.Text.Json.Nodes;
using ImageMagick;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class BackwardTexturePasses {
    const string Textures = McResource.Root + "textures/";

    public static readonly IMigrationPass InventoryPass = new DelegateMigrationPass(
        "反向迁移 1.18 物品栏贴图",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_18),
        Inventory);

    public static readonly IMigrationPass GlintPass = new DelegateMigrationPass(
        "反向去色 1.15 附魔闪烁贴图",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_15),
        Glint);

    public static readonly IMigrationPass ChestsPass = new DelegateMigrationPass(
        "反向迁移 1.15 箱子贴图 UV",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_15),
        Chests);

    public static readonly IMigrationPass PaintingsPass = new DelegateMigrationPass(
        "反向重建 1.14 画作图集",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_14),
        static ctx => RebuildAtlas(ctx, painting: true));

    public static readonly IMigrationPass ParticlesPass = new DelegateMigrationPass(
        "反向重建粒子图集",
        static ctx => !ctx.Forward,
        Particles);

    public static readonly IMigrationPass MapIconsPass = new DelegateMigrationPass(
        "反向迁移 1.13 地图图标图集",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_13),
        MapIcons);

    public static readonly IMigrationPass WaterPass = new DelegateMigrationPass(
        "反向着色 1.13 水体贴图",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_13),
        Water);

    public static readonly IMigrationPass CompassPass = new DelegateMigrationPass(
        "反向合并 1.9 指南针帧贴图",
        static ctx => !ctx.Forward && ctx.Crosses(McProtocol.V1_9),
        Compass);

    static void Inventory(MigrationContext ctx) {
        const string path = Textures + "gui/container/inventory.png";
        if (!ctx.Vfs.FileExists(path)) return;
        if (ctx.AmbiguousSourceAt(McProtocol.V1_18)) {
            throw new InvalidDataException("源包格式跨 1.18 物品栏布局边界，无法安全判断 inventory.png，请显式指定原游戏版本。");
        }
        using TextureCanvas image = new(256, 256, ctx.Vfs, path);
        image.NewImage(256, 256);
        image.SubImage(0, 0, 256, 256);
        image.SubImage(0, 198, 16, 230, 0, 166);
        image.SubImage(16, 198, 32, 230, 104, 166);
        image.Store(ctx.Vfs);
    }

    static void Glint(MigrationContext ctx) {
        const string path = Textures + "misc/enchanted_item_glint.png";
        if (!ctx.Vfs.FileExists(path)) return;
        using TextureCanvas image = new(64, 64, ctx.Vfs, path);
        if (!image.IsPowerOfTwo) return;
        image.Grayscale();
        image.Store(ctx.Vfs);
    }

    static void Chests(MigrationContext ctx) {
        foreach (string name in new[] { "normal", "trapped", "christmas" }) {
            DoubleChest(ctx, name);
        }
        foreach (string name in new[] { "normal", "trapped", "christmas", "ender" }) {
            Chest(ctx, name);
        }
    }

    static void Chest(MigrationContext ctx, string name) {
        string path = Textures + "entity/chest/" + name + ".png";
        if (!ctx.Vfs.FileExists(path)) return;
        using TextureCanvas normal = new(64, 64, ctx.Vfs, path);
        if (!normal.IsPowerOfTwo) return;

        normal.NewImage(64, 64);
        normal.SubImage(28, 0, 42, 14, 14, 0, true);
        normal.SubImage(14, 0, 28, 14, 28, 0, true);
        normal.SubImage(14, 19, 28, 33, 28, 19, true);
        normal.SubImage(28, 19, 42, 33, 14, 19, true);
        normal.SubImage(28, 14, 42, 19, 28, 14, 1);
        normal.SubImage(42, 14, 56, 19, 14, 14, 1);
        normal.SubImage(14, 14, 28, 19, 42, 14, 1);
        normal.SubImage(0, 14, 14, 19, 0, 14, 1);
        normal.SubImage(0, 33, 14, 43, 0, 33, 1);
        normal.SubImage(42, 33, 56, 43, 14, 33, 1);
        normal.SubImage(28, 33, 42, 43, 28, 33, 1);
        normal.SubImage(14, 33, 28, 43, 42, 33, 1);
        normal.SubImage(0, 1, 1, 5, 0, 1, true);
        normal.SubImage(1, 0, 3, 1, 3, 0);
        normal.SubImage(3, 0, 5, 1, 1, 0);
        normal.SubImage(4, 1, 6, 5, 1, 1, 1);
        normal.SubImage(1, 1, 4, 4, 3, 1, 1);
        normal.Store(ctx.Vfs);
    }

    static void DoubleChest(MigrationContext ctx, string name) {
        string prefix = Textures + "entity/chest/" + name;
        string left = prefix + "_left.png";
        string right = prefix + "_right.png";
        string combined = prefix + "_double.png";

        bool hasLeft = ctx.Vfs.FileExists(left);
        bool hasRight = ctx.Vfs.FileExists(right);
        if (hasLeft != hasRight) {
            throw new InvalidDataException($"重建 \"{name}\" 双箱贴图需要同时存在 _left 与 _right 贴图。");
        }

        TextureCanvas? normal = null;
        try {
            if (hasLeft && hasRight) {
                using TextureCanvas leftCanvas = new(64, 64, ctx.Vfs, left);
                using TextureCanvas rightCanvas = new(64, 64, ctx.Vfs, right);
                if (leftCanvas.Width != rightCanvas.Width || leftCanvas.Height != rightCanvas.Height || !leftCanvas.IsSquare) {
                    throw new InvalidDataException($"\"{name}\" 箱子左右两半贴图必须为正方形且尺寸一致。");
                }
                if (!leftCanvas.IsPowerOfTwo) return;

                leftCanvas.NewImage(128, 64);
                leftCanvas.SubImage(0, 0, 64, 64);
                leftCanvas.AddImage(rightCanvas, 64, 0);
                leftCanvas.CommitCanvas(128, 64);
                normal = leftCanvas;

                // Keep leftCanvas alive past the using block by transferring ownership before Remap.
                RemapDoubleChest(normal);
                normal.Store(ctx.Vfs, combined);
                ctx.Vfs.Delete(left);
                ctx.Vfs.Delete(right);
                return;
            }

            if (!ctx.Vfs.FileExists(combined)) return;
            normal = new TextureCanvas(128, 64, ctx.Vfs, combined);
            if (!normal.IsPowerOfTwo) return;

            RemapDoubleChest(normal);
            normal.Store(ctx.Vfs, combined);
        } finally {
            normal?.Dispose();
        }

        static void RemapDoubleChest(TextureCanvas canvas) {
            canvas.NewImage(128, 64);
            canvas.SubImage(14, 19, 29, 33, 59, 19, true);
            canvas.SubImage(14, 0, 29, 14, 59, 0, true);
            canvas.SubImage(29, 19, 44, 33, 29, 19, true);
            canvas.SubImage(43, 14, 58, 19, 29, 14, 1);
            canvas.SubImage(29, 0, 44, 14, 29, 0, true);
            canvas.SubImage(29, 33, 43, 43, 44, 33, 1);
            canvas.SubImage(43, 33, 58, 43, 29, 33, 1);
            canvas.SubImage(14, 33, 29, 43, 58, 33, 1);
            canvas.SubImage(29, 14, 43, 19, 44, 14, 1);
            canvas.SubImage(14, 14, 29, 19, 58, 14, 1);
            canvas.SubImage(1, 0, 2, 1, 4, 0);
            canvas.SubImage(2, 0, 3, 1, 2, 0);
            canvas.SubImage(1, 1, 4, 5, 2, 1, 1);
            canvas.SubImage(78, 0, 93, 14, 44, 0, true);
            canvas.SubImage(93, 0, 108, 14, 14, 0, true);
            canvas.SubImage(43, 19, 58, 33, 14, 19, true);
            canvas.SubImage(64, 14, 78, 19, 0, 14, 1);
            canvas.SubImage(78, 14, 93, 19, 73, 14, 1);
            canvas.SubImage(107, 14, 122, 19, 14, 14, 1);
            canvas.SubImage(78, 19, 93, 33, 44, 19, true);
            canvas.SubImage(107, 33, 122, 43, 14, 33, 1);
            canvas.SubImage(64, 33, 78, 43, 0, 33, 1);
            canvas.SubImage(78, 33, 93, 43, 73, 33, 1);
            canvas.SubImage(65, 0, 66, 1, 3, 0);
            canvas.SubImage(67, 0, 68, 1, 1, 0);
            canvas.SubImage(64, 1, 65, 5, 0, 1, true);
            canvas.SubImage(65, 1, 66, 5, 5, 1, true);
            canvas.SubImage(68, 1, 69, 5, 1, 1, true);
        }
    }

    static void RebuildAtlas(MigrationContext ctx, bool painting) {
        string folder = Textures + (painting ? "painting/" : "particle/");
        string output = folder + (painting ? "paintings_kristoffer_zetterstrand.png" : "particles.png");
        JsonArray entries = RuleStore.Json(painting ? "forwards/paintings_kristoffer_zetterstrand.json" : "forwards/particles.json")["textures"]!.AsArray();

        var sprites = entries.Select(node => {
            JsonObject entry = node!.AsObject();
            string name = entry["path"]!.GetValue<string>();
            JsonObject box = entry["box"]!.AsObject();
            string path = !painting && name == "fishing_hook.png" ? Textures + "entity/" + name : folder + name;
            return (
                Path: path,
                X: painting && name == "back.png" ? 192 : box["x"]!.GetValue<int>(),
                Y: box["y"]!.GetValue<int>(),
                Width: box["width"]!.GetValue<int>(),
                Height: box["height"]!.GetValue<int>());
        }).Where(sprite => ctx.Vfs.FileExists(sprite.Path)).ToArray();

        if (sprites.Length == 0) return;
        if (ctx.AmbiguousSourceAt(McProtocol.V1_14)) {
            ctx.Warn("原包格式同时覆盖 1.13 与 1.14，将仅基于当前存在的散装精灵图重建图集。");
        }

        var first = sprites[0];
        using TextureCanvas image = new(first.Width, first.Height, ctx.Vfs, first.Path);
        image.NewImage(256, 256);
        foreach (var sprite in sprites) {
            image.AddImage(ctx.Vfs, sprite.Path, sprite.X, sprite.Y);
        }
        image.Store(ctx.Vfs, output);

        if (painting) {
            foreach (var sprite in sprites) ctx.Vfs.Delete(sprite.Path);
        }
    }

    static void Particles(MigrationContext ctx) {
        if (ctx.Crosses(McProtocol.V1_14)) {
            RebuildAtlas(ctx, painting: false);
        }
        const string path = Textures + "particle/particles.png";
        if (ctx.FromProtocol < McProtocol.V1_12_2 || ctx.ToProtocol >= McProtocol.V1_13 || !ctx.Vfs.FileExists(path)) return;
        int reference = ctx.FromProtocol >= McProtocol.V1_13 ? 256 : 128;
        using TextureCanvas image = new(reference, reference, ctx.Vfs, path);
        if (!image.IsPowerOfTwo) return;
        image.NewImage(128, 128);
        image.SubImage(0, 0, 128, 128);
        image.Store(ctx.Vfs);
    }

    static void MapIcons(MigrationContext ctx) {
        const string path = Textures + "map/map_icons.png";
        if (!ctx.Vfs.FileExists(path)) return;

        using Stream inputStream = ctx.Vfs.OpenRead(path);
        using MagickImage image = new(inputStream);
        TextureCanvas.Normalize(image);
        if (image.Width < 128 || image.Width % 128 != 0 || image.Height != image.Width) {
            throw new InvalidDataException("新版地图图标图集必须是正方形且边长为 128 的整数倍。");
        }

        int scale = checked((int)image.Width) / 128;
        using MagickImage target = new(RuleStore.Bytes("backwards/map_icons.png"));
        TextureCanvas.Normalize(target);
        target.FilterType = FilterType.Point;
        target.Resize((uint)(32 * scale), (uint)(32 * scale));

        for (int i = 0; i < 10; i++) {
            using IMagickImage<ushort> tile = image.CloneArea(new MagickGeometry(i * 8 * scale, 0, (uint)(8 * scale), (uint)(8 * scale)));
            tile.ResetPage();
            target.Composite(tile, i % 4 * 8 * scale, i / 4 * 8 * scale, CompositeOperator.Over);
        }

        using MemoryStream ms = new();
        target.Write(ms, MagickFormat.Png);
        ctx.Vfs.WriteBytes(path, ms.ToArray(), isConvertedImage: true);
    }

    static void Water(MigrationContext ctx) {
        Colorize("water_flow.png", 32, 1024);
        Colorize("water_still.png", 16, 512);
        Colorize("water_overlay.png", 16, 16);

        void Colorize(string name, int width, int height) {
            string path = Textures + "blocks/" + name;
            if (!ctx.Vfs.FileExists(path)) return;
            using TextureCanvas image = new(width, height, ctx.Vfs, path);
            if (!image.IsPowerOfTwo) return;
            image.ColorizeGrayscale(45, 63, 244);
            image.Store(ctx.Vfs);
        }
    }

    static void Compass(MigrationContext ctx) {
        const string folder = Textures + "items/";
        string[] frames = Enumerable.Range(0, 32)
            .Select(static i => folder + "compass_" + i.ToString("D2", CultureInfo.InvariantCulture) + ".png")
            .ToArray();

        int present = frames.Count(ctx.Vfs.FileExists);
        if (present == 0) return;
        if (present != 32) {
            throw new InvalidDataException("重建旧版指南针长条贴图需要全部 32 帧（compass_00.png 至 compass_31.png）。");
        }

        if (!TextureCanvas.TryGetDimensions(ctx.Vfs, frames[0], out int frameWidth, out int frameHeight) || frameWidth != frameHeight) {
            throw new InvalidDataException("指南针各帧贴图必须为正方形。");
        }

        foreach (string frame in frames.Skip(1)) {
            if (!TextureCanvas.TryGetDimensions(ctx.Vfs, frame, out int w, out int h) || w != frameWidth || h != frameHeight) {
                throw new InvalidDataException("指南针全部 32 帧贴图尺寸必须一致。");
            }
        }

        using TextureCanvas image = new(16, 16, ctx.Vfs, frames[0]);
        image.NewImage(16, 512);
        for (int i = 0; i < frames.Length; i++) {
            image.AddImage(ctx.Vfs, frames[i], 0, i * 16);
        }

        string output = folder + "compass.png";
        image.Store(ctx.Vfs, output);

        JsonArray indices = [];
        for (int i = 0; i < 32; i++) indices.Add(i);
        ctx.Vfs.WriteJson(output + ".mcmeta", new JsonObject {
            ["animation"] = new JsonObject {
                ["frametime"] = 1,
                ["frames"] = indices
            }
        });

        foreach (string frame in frames) {
            ctx.Vfs.Delete(frame);
            ctx.Vfs.Delete(frame + ".mcmeta");
        }
    }
}
