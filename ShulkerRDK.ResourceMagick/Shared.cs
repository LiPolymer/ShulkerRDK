using ImageMagick;
using ImageMagick.Formats;

namespace ShulkerRDK.ResourceMagick;

public static class Shared {
    public static void EnsureParentDirectory(string filePath) {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) {
            Directory.CreateDirectory(dir);
        }
    }

    public static void ExtractPbrChannels(string inputPsdPath, string destPrefix, bool includeBasicTexture) {
        using MagickImageCollection images = new();
        MagickReadSettings settings = new() {
            Defines = new PsdReadDefines {
                PreserveOpacityMask = true
            }
        };
        images.Read(inputPsdPath, settings);
        if (images.Count == 0) return;

        uint canvasWidth = images[0].Width;
        uint canvasHeight = images[0].Height;

        // PSD 读取结果索引 0 为全图预合成预览，仅在单层 PSD 时才作为唯一图层读取
        IEnumerable<IMagickImage<ushort>> layers = images.Count > 1 ? images.Skip(1) : images;

        List<IMagickImage<ushort>> baseLayers = [];
        List<IMagickImage<ushort>> normalLayers = [];
        List<IMagickImage<ushort>> specularLayers = [];

        foreach (IMagickImage<ushort> layer in layers) {
            if (layer.Label is null) {
                if (images.Count == 1 && includeBasicTexture) {
                    baseLayers.Add(layer);
                }
                continue;
            }
            if (layer.Label.StartsWith("n_", StringComparison.Ordinal)) {
                normalLayers.Add(layer);
            } else if (layer.Label.StartsWith("s_", StringComparison.Ordinal)) {
                specularLayers.Add(layer);
            } else if (includeBasicTexture) {
                baseLayers.Add(layer);
            }
        }

        if (includeBasicTexture) {
            WriteComposite(baseLayers, destPrefix + ".png");
        }
        WriteComposite(normalLayers, destPrefix + "_n.png");
        WriteComposite(specularLayers, destPrefix + "_s.png");

        void WriteComposite(List<IMagickImage<ushort>> group, string outPath) {
            if (group.Count == 0) return;
            using MagickImage canvas = new(MagickColors.Transparent, canvasWidth, canvasHeight);
            foreach (IMagickImage<ushort> layer in group) {
                CompositeOperator op = layer.Compose is CompositeOperator.Undefined or CompositeOperator.No
                    ? CompositeOperator.Over
                    : layer.Compose;
                canvas.Composite(layer, layer.Page.X, layer.Page.Y, op);
            }
            EnsureParentDirectory(outPath);
            canvas.Write(outPath, MagickFormat.Png);
        }
    }
}
