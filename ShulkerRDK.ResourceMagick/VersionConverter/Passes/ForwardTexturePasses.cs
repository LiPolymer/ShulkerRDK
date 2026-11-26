// Based on ResourcePackConverter (MIT, agentdid127 and Hypixel).
using ImageMagick;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class ForwardTexturePasses {
    const string Textures = McResource.Root + "textures/";

    public static readonly IMigrationPass CompassPass = new DelegateMigrationPass(
        "正向拆分 1.9 指南针贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_8 && ctx.ToProtocol >= McProtocol.V1_9,
        Compass);

    public static readonly IMigrationPass OffhandPass = new DelegateMigrationPass(
        "正向迁移 1.9 副手快捷栏贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_8 && ctx.ToProtocol >= McProtocol.V1_9,
        static ctx => Edit(ctx, "gui/widgets.png", 256, 256, static image => {
            image.FillEmpty(24, 22, 29, 24);
            image.FillEmpty(60, 22, 29, 24);
            image.SubImage(0, 0, 11, 22, 24, 23);
            image.SubImage(171, 0, 182, 22, 35, 23);
            image.SubImage(0, 0, 11, 22, 60, 23);
            image.SubImage(171, 0, 182, 22, 71, 23);
        }));

    public static readonly IMigrationPass MapIconsPass = new DelegateMigrationPass(
        "正向迁移 1.13 地图图标图集",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_12_2 && ctx.ToProtocol >= McProtocol.V1_13,
        LegacyMapIcons);

    public static readonly IMigrationPass WaterPass = new DelegateMigrationPass(
        "正向去色 1.13 水体贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_12_2 && ctx.ToProtocol >= McProtocol.V1_13,
        static ctx => {
            Edit(ctx, "block/water_flow.png", 16, 1024, static image => image.Grayscale(), powerOfTwo: true);
            Edit(ctx, "block/water_still.png", 16, 512, static image => image.Grayscale(), powerOfTwo: true);
            Edit(ctx, "block/water_overlay.png", 16, 16, static image => image.Grayscale(), powerOfTwo: true);
        });

    public static readonly IMigrationPass ParticlesPass = new DelegateMigrationPass(
        "正向迁移粒子图集",
        static ctx => ctx.Forward,
        Particles);

    public static readonly IMigrationPass PaintingsPass = new DelegateMigrationPass(
        "正向拆分 1.14 画作图集",
        static ctx => ctx.Forward && ctx.ToProtocol >= McProtocol.V1_14 && ctx.MinimumSourceProtocol < McProtocol.V1_14,
        static ctx => {
            WarnLegacyAlias(ctx, McProtocol.V1_14, Textures + "painting/paintings_kristoffer_zetterstrand.png");
            SliceHelper.Run(ctx, "paintings_kristoffer_zetterstrand.json", Textures + "painting", ignorePredicates: true);
        });

    public static readonly IMigrationPass MobEffectsPass = new DelegateMigrationPass(
        "正向拆分 1.14 状态效果图标",
        static ctx => ctx.Forward && ctx.ToProtocol >= McProtocol.V1_14 && ctx.MinimumSourceProtocol <= McProtocol.V1_13_2
            && ctx.Vfs.FileExists(Textures + "gui/container/inventory.png"),
        static ctx => {
            if (ctx.AmbiguousSourceAt(McProtocol.V1_14)) {
                throw new InvalidDataException("源包格式 4 跨越 1.13 与 1.14，无法安全判断 inventory.png 是否包含旧版状态效果槽位，请显式指定原游戏版本。");
            }
            SliceHelper.Run(ctx, "mob_effect.json", Textures.TrimEnd('/'));
        });

    public static readonly IMigrationPass ChestsPass = new DelegateMigrationPass(
        "正向迁移 1.15 箱子贴图 UV",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_14_4 && ctx.ToProtocol >= McProtocol.V1_15,
        Chests);

    public static readonly IMigrationPass GlintPass = new DelegateMigrationPass(
        "正向着色 1.15 附魔闪烁贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_14_4 && ctx.ToProtocol >= McProtocol.V1_15,
        static ctx => Edit(ctx, "misc/enchanted_item_glint.png", 64, 64, static image => image.ColorizeGrayscale(128, 64, 204), powerOfTwo: true));

    public static readonly IMigrationPass InventoryPass = new DelegateMigrationPass(
        "正向迁移 1.18 物品栏贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_17_1 && ctx.ToProtocol >= McProtocol.V1_18,
        Inventory);

    public static readonly IMigrationPass CreativeTabsPass = new DelegateMigrationPass(
        "正向迁移 1.19.3 创造模式标签页贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_19_1 && ctx.ToProtocol >= McProtocol.V1_19_3,
        CreativeTabs);

    public static readonly IMigrationPass WidgetSlidersPass = new DelegateMigrationPass(
        "正向提取 1.19.4 滑块贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_19_3 && ctx.ToProtocol >= McProtocol.V1_19_4,
        WidgetSliders);

    public static readonly IMigrationPass TitlePass = new DelegateMigrationPass(
        "正向裁剪 1.20 标题贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_19_4 && ctx.ToProtocol >= McProtocol.V1_20,
        static ctx => Edit(ctx, "gui/title/minecraft.png", 256, 256, static image => {
            image.NewImage(274, 64);
            image.SubImage(0, 0, 156, 44);
            image.SubImage(0, 45, 119, 90, 155, 0);
        }, powerOfTwo: true, square: true));

    public static readonly IMigrationPass GuiSpritesPass = new DelegateMigrationPass(
        "正向拆分 1.20.2 GUI 精灵图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_20 && ctx.ToProtocol >= McProtocol.V1_20_2,
        static ctx => SliceHelper.Run(ctx, "gui.json", Textures + "gui", metadata: true));

    public static readonly IMigrationPass ImageFormatsPass = new DelegateMigrationPass(
        "正向转换非 PNG 贴图格式为 PNG",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_20_2 && ctx.ToProtocol >= McProtocol.V1_20_3,
        ImageFormats);

    public static readonly IMigrationPass MapSpritesPass = new DelegateMigrationPass(
        "正向拆分 1.20.5 地图图标精灵图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_20_3 && ctx.ToProtocol >= McProtocol.V1_20_5,
        static ctx => SliceHelper.Run(ctx, "map_icons.json", Textures + "map"));

    public static readonly IMigrationPass CelestialPass = new DelegateMigrationPass(
        "正向拆分 1.21.11 天体与月相贴图",
        static ctx => ctx.Forward && ctx.FromProtocol <= McProtocol.V1_21_10 && ctx.ToProtocol >= McProtocol.V1_21_11,
        static ctx => {
            foreach (string name in new[] { "sun.png", "sun.png.mcmeta", "end_flash.png", "end_flash.png.mcmeta" }) {
                string old = Textures + "environment/" + name;
                if (ctx.Vfs.FileExists(old)) ctx.Vfs.Move(old, Textures + "environment/celestial/" + name);
            }
            SliceHelper.Run(ctx, "moon_phases.json", Textures + "environment", ignorePredicates: true);
        });

    static void Edit(
        MigrationContext ctx,
        string relative,
        int width,
        int height,
        Action<TextureCanvas> transform,
        bool powerOfTwo = false,
        bool square = false) {
        string path = Textures + relative;
        if (!ctx.Vfs.FileExists(path)) return;
        using TextureCanvas image = new(width, height, ctx.Vfs, path);
        if ((powerOfTwo && !image.IsPowerOfTwo) || (square && !image.IsSquare)) return;
        transform(image);
        image.Store(ctx.Vfs);
    }

    static void Compass(MigrationContext ctx) {
        string folder = Textures + (ctx.ToProtocol >= McProtocol.V1_13 ? "item" : "items");
        string path = folder + "/compass.png";
        if (!ctx.Vfs.FileExists(path)) return;
        using TextureCanvas image = new(16, 512, ctx.Vfs, path);
        if (!image.IsPowerOfTwo) return;
        for (int frame = 0; frame < 32; frame++) {
            image.SaveSlice(ctx.Vfs, 0, frame * 16, 16, 16, folder + $"/compass_{frame:00}.png");
        }
        ctx.Vfs.Delete(path);
        ctx.Vfs.Delete(path + ".mcmeta");
    }

    static void LegacyMapIcons(MigrationContext ctx) {
        string path = Textures + "map/map_icons.png";
        if (!ctx.Vfs.FileExists(path)) return;
        using Stream oldStream = ctx.Vfs.OpenRead(path);
        using MagickImage old = new(oldStream);
        TextureCanvas.Normalize(old);

        using MagickImage image = new(RuleStore.Bytes("forwards/map_icons.png"));
        TextureCanvas.Normalize(image);

        double sx = old.Width / 32.0;
        double sy = old.Height / 32.0;
        int width = (int)(128 * sx);
        int height = (int)(128 * sy);
        if ((int)(8 * sx) <= 0 || (int)(8 * sy) <= 0) {
            throw new InvalidDataException($"旧版地图图标图集 \"{path}\" 尺寸过小，无法切片。");
        }

        image.FilterType = FilterType.Point;
        image.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true });
        for (int index = 0; index < 10; index++) {
            int x = index % 4 * 8;
            int y = index / 4 * 8;
            using IMagickImage<ushort> part = old.CloneArea((int)(x * sx), (int)(y * sy), (uint)(8 * sx), (uint)(8 * sy));
            part.ResetPage();
            image.Composite(part, (int)(index * 8 * sx), 0, CompositeOperator.Over);
        }

        using MemoryStream ms = new();
        image.Write(ms, MagickFormat.Png);
        ctx.Vfs.WriteBytes(path, ms.ToArray(), isConvertedImage: true);
    }

    static void Particles(MigrationContext ctx) {
        string atlas = Textures + "particle/particles.png";
        if (!ctx.Vfs.FileExists(atlas)) return;
        if (ctx.ToProtocol >= McProtocol.V1_13 && ctx.FromProtocol <= McProtocol.V1_12_2) {
            Edit(ctx, "particle/particles.png", 128, 128, static image => {
                image.NewImage(256, 256);
                image.SubImage(0, 0, 128, 128);
            });
        }
        if (ctx.MinimumSourceProtocol <= McProtocol.V1_13_2 && ctx.ToProtocol >= McProtocol.V1_14) {
            WarnLegacyAlias(ctx, McProtocol.V1_14, atlas);
            int size = ctx.ToProtocol >= McProtocol.V1_13 ? 256 : 128;
            SliceHelper.Run(ctx, "particles.json", Textures + "particle", width: size, height: size);
            string hook = Textures + "particle/fishing_hook.png";
            if (ctx.Vfs.FileExists(hook)) {
                ctx.Vfs.Move(hook, Textures + "entity/fishing_hook.png", overwrite: true);
            }
        }
    }

    static void Inventory(MigrationContext ctx) {
        const string path = Textures + "gui/container/inventory.png";
        if (!ctx.Vfs.FileExists(path)) return;
        if (ctx.AmbiguousSourceAt(McProtocol.V1_18)) {
            throw new InvalidDataException("源包跨越 1.18 物品栏贴图布局变更边界，无法安全判断 inventory.png 布局，请显式指定原游戏版本。");
        }
        Edit(ctx, "gui/container/inventory.png", 256, 256, static image => {
            image.NewImage(256, 256);
            image.SubImage(0, 0, 256, 256);
            image.SubImage(0, 166, 16, 198, 0, 198);
            image.SubImage(104, 166, 120, 198, 16, 198);
        });
    }

    static void CreativeTabs(MigrationContext ctx) {
        Edit(ctx, "gui/container/creative_inventory/tabs.png", 256, 256, static image => {
            image.NewImage(256, 256);
            int[] originals = [0, 1, 2, 3, 4, 4, 5, 6];
            for (int index = 0; index < originals.Length; index++) {
                int start = originals[index] * 28;
                image.SubImage(start, 0, start + 14, 160, index * 26, 0);
                image.SubImage(start + 14, 0, start + 28, 160, index * 26 + 12, 0);
            }
            image.SubImage(232, 0, 256, 15, 232, 0);
        });
    }

    static void WidgetSliders(MigrationContext ctx) {
        string source = Textures + "gui/widgets.png";
        if (!ctx.Vfs.FileExists(source)) return;
        using TextureCanvas image = new(256, 256, ctx.Vfs, source);
        image.NewImage(256, 256);
        image.SubImageSized(0, 46, 200, 20, 0, 0);
        image.SubImageSized(0, 46, 200, 20, 0, 20);
        image.SubImageSized(0, 66, 200, 20, 0, 40);
        image.SubImageSized(0, 86, 200, 20, 0, 60);
        image.Store(ctx.Vfs, Textures + "gui/slider.png");
    }

    static void ImageFormats(MigrationContext ctx) {
        string[] extensions = [".jpg", ".jpeg", ".raw", ".ico", ".bmp"];
        foreach (string file in ctx.Vfs.Files(Textures.TrimEnd('/'))) {
            string ext = Path.GetExtension(file);
            if (!extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
            string destination = file[..file.LastIndexOf('.')] + ".png";
            if (ctx.Vfs.FileExists(destination)) {
                throw new IOException($"图片格式转换为 PNG 时会覆盖已存在文件 \"{destination}\"。");
            }
            MagickFormat format = ext.ToLowerInvariant() switch {
                ".jpg" or ".jpeg" => MagickFormat.Jpeg,
                ".ico" => MagickFormat.Ico,
                ".bmp" => MagickFormat.Bmp,
                _ => MagickFormat.Unknown
            };
            using Stream input = ctx.Vfs.OpenRead(file);
            using MagickImage image = format != MagickFormat.Unknown
                ? new MagickImage(input, new MagickReadSettings { Format = format })
                : new MagickImage(input);
            using MemoryStream ms = new();
            image.Write(ms, MagickFormat.Png);
            ctx.Vfs.WriteBytes(destination, ms.ToArray(), isConvertedImage: true);
            ctx.Vfs.Delete(file);
        }
    }

    static void Chests(MigrationContext ctx) {
        foreach (string name in new[] { "normal", "trapped", "christmas" }) {
            DoubleChest(ctx, name);
        }
        foreach (string name in new[] { "normal", "trapped", "christmas", "ender" }) {
            Edit(ctx, "entity/chest/" + name + ".png", 64, 64, static image => {
                image.NewImage(64, 64);
                image.SubImage(14, 0, 28, 14, 28, 0, true);
                image.SubImage(28, 0, 42, 14, 14, 0, true);
                image.SubImage(28, 19, 42, 33, 14, 19, true);
                image.SubImage(14, 19, 28, 33, 28, 19, true);
                image.SubImage(28, 14, 42, 19, 28, 14, 1);
                image.SubImage(42, 14, 56, 19, 14, 14, 1);
                image.SubImage(14, 14, 28, 19, 42, 14, 1);
                image.SubImage(0, 14, 14, 19, 0, 14, 1);
                image.SubImage(0, 33, 14, 43, 0, 33, 1);
                image.SubImage(42, 33, 56, 43, 14, 33, 1);
                image.SubImage(28, 33, 42, 43, 28, 33, 1);
                image.SubImage(14, 33, 28, 43, 42, 33, 1);
                image.SubImage(0, 1, 1, 5, 0, 1, true);
                image.SubImage(3, 0, 5, 1, 1, 0);
                image.SubImage(1, 0, 3, 1, 3, 0);
                image.SubImage(1, 1, 3, 5, 4, 1, 1);
                image.SubImage(3, 1, 6, 5, 1, 1, 1);
            }, powerOfTwo: true);
        }
    }

    static void DoubleChest(MigrationContext ctx, string name) {
        string root = Textures + "entity/chest/";
        string path = root + name + "_double.png";
        if (!ctx.Vfs.FileExists(path)) return;
        using TextureCanvas image = new(128, 64, ctx.Vfs, path);
        if (!image.IsPowerOfTwo) return;

        image.NewImage(64, 64);
        image.SubImage(59, 19, 74, 33, 14, 19, true);
        image.SubImage(59, 0, 74, 14, 14, 0, true);
        image.SubImage(29, 19, 44, 33, 29, 19, true);
        image.SubImage(29, 14, 44, 19, 43, 14, 1);
        image.SubImage(29, 0, 44, 14, 29, 0, true);
        image.SubImage(44, 33, 58, 43, 29, 33, 1);
        image.SubImage(29, 33, 44, 43, 43, 33, 1);
        image.SubImage(58, 33, 73, 43, 14, 33, 1);
        image.SubImage(44, 14, 58, 19, 29, 14, 1);
        image.SubImage(58, 14, 73, 19, 14, 14, 1);
        image.SubImage(4, 0, 5, 1, 1, 0);
        image.SubImage(2, 0, 3, 1, 2, 0);
        image.SubImage(2, 1, 5, 5, 1, 1, 1);
        image.Store(ctx.Vfs, root + name + "_left.png");

        image.NewImage(64, 64);
        image.SubImage(44, 0, 59, 14, 14, 0, true);
        image.SubImage(14, 0, 29, 14, 29, 0, true);
        image.SubImage(14, 19, 29, 33, 29, 19, true);
        image.SubImage(0, 14, 14, 19, 0, 14, 1);
        image.SubImage(73, 14, 88, 19, 14, 14, 1);
        image.SubImage(14, 14, 29, 19, 43, 14, 1);
        image.SubImage(44, 19, 59, 33, 14, 19, true);
        image.SubImage(14, 33, 29, 43, 43, 33, 1);
        image.SubImage(0, 33, 14, 43, 0, 33, 1);
        image.SubImage(73, 33, 88, 43, 14, 33, 1);
        image.SubImage(3, 0, 4, 1, 1, 0);
        image.SubImage(1, 0, 2, 1, 2, 0);
        image.SubImage(0, 1, 1, 5, 0, 1, true);
        image.SubImage(5, 1, 6, 5, 1, 1, true);
        image.SubImage(1, 1, 2, 5, 3, 1, true);
        image.Store(ctx.Vfs, root + name + "_right.png");

        ctx.Vfs.Delete(path);
    }

    static void WarnLegacyAlias(MigrationContext ctx, int boundary, string path) {
        if (ctx.AmbiguousSourceAt(boundary) && ctx.Vfs.FileExists(path)) {
            ctx.Warn($"原包格式覆盖了多个游戏版本，将按存在的旧图集 \"{path}\" 执行转换。");
        }
    }
}
