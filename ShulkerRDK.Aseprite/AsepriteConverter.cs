using System.ComponentModel;
using AsepriteDotNet;
using AsepriteDotNet.Aseprite;
using AsepriteDotNet.Aseprite.Types;
using AsepriteDotNet.IO;
using AsepriteDotNet.Processors;
using ShulkerRDK.Shared;

namespace ShulkerRDK.Aseprite;

public static class AsepriteConverter {
    public static string? Method(string[] args, LevitateExecutionContext ec) {
        ec.Logger.AddNode("&bAseprite");
        Convert(args, ec.Logger);
        return null;
    }

    [Description("转换 Aseprite 文件")]
    public static void Command(string[] args, ShulkerContext shulkerContext) {
        Convert(args, new ChainedTerminal("&bAseprite"));
    }

    static void Convert(string[] args, IChainedLikeTerminal? ct = null) {
        if (!Tools.CheckParamLength(args, 1, ct)) return;
        string asePath = args[1];
        if (Directory.Exists(asePath)) {
            string imagePath = args.Length > 2 ? args[2] : asePath;
            ct?.WriteLine($"&7正在转换&8[&7{asePath}&8]>[&7{imagePath}&8]");
            IEnumerable<string> aseFiles = Directory.EnumerateFiles(asePath, "*.*", SearchOption.AllDirectories)
                .Where(static f => f.EndsWith(".aseprite", StringComparison.OrdinalIgnoreCase)
                                || f.EndsWith(".ase", StringComparison.OrdinalIgnoreCase));

            foreach (string file in aseFiles) {
                ct?.WriteLine($"&7正在转换&8[&7{Path.GetFileName(file)}&8]", Terminal.MessageType.Debug);
                string relativePath = Path.GetRelativePath(asePath, file);
                string? relDir = Path.GetDirectoryName(relativePath);
                string destDirectory = string.IsNullOrEmpty(relDir) ? imagePath : Path.Combine(imagePath, relDir);
                if (!Directory.Exists(destDirectory)) {
                    Directory.CreateDirectory(destDirectory);
                }
                try {
                    AsepriteFile ase = AsepriteFileLoader.FromFile(file);
                    Exporter(ase, destDirectory);
                } catch (Exception ex) {
                    ct?.WriteLine($"&c转换失败&8[&7{file}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
                }
            }
        } else if (File.Exists(asePath)) {
            string imagePath = args.Length > 2
                ? args[2]
                : (Path.GetDirectoryName(asePath) is { Length: > 0 } d ? d : ".");
            if (!Directory.Exists(imagePath)) {
                Directory.CreateDirectory(imagePath);
            }
            ct?.WriteLine($"&7正在转换&8[&7{asePath}&8]>[&7{imagePath}&8]");
            try {
                AsepriteFile ase = AsepriteFileLoader.FromFile(asePath);
                Exporter(ase, imagePath);
            } catch (Exception ex) {
                ct?.WriteLine($"&c转换失败&8[&7{asePath}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
            }
        } else {
            ct?.WriteLine("&c无效的路径", Terminal.MessageType.Error);
        }
    }

    static string FileNameDecorator(string basic, string tag) {
        string prefix = "";
        string suffix;
        if (!tag.Contains('*')) {
            suffix = tag;
        } else {
            int starIndex = tag.IndexOf('*');
            prefix = tag[..starIndex];
            suffix = tag[(starIndex + 1)..];
        }
        return $"{prefix}{basic}{suffix}";
    }

    static void Exporter(AsepriteFile aseFile, string dest) {
        Dictionary<string, Sprite> spd = TaggedProcessor(aseFile);
        foreach (KeyValuePair<string, Sprite> spi in spd) {
            Texture texture = spi.Value.Texture;
            PngWriter.SaveTo(
                Path.Combine(dest, $"{FileNameDecorator(aseFile.Name, spi.Key)}.png"),
                texture.Size.Width,
                texture.Size.Height,
                texture.Pixels.ToArray());
        }
    }

    static Dictionary<string, Sprite> TaggedProcessor(AsepriteFile aseFile) {
        Dictionary<string, Dictionary<int, string>> layerMatrix = [];
        Dictionary<string, Sprite> sprites = [];

        int index = 0;
        bool isBaseDisabled = false;
        foreach (AsepriteLayer layer in aseFile.Layers) {
            if (!layer.IsVisible && !layer.Name.Contains('#')) continue;
            if (layer is AsepriteTilemapLayer) continue;
            if (layer.Name == "#disableBase") {
                isBaseDisabled = true;
                continue;
            }
            if (!layer.Name.Contains('#')) {
                Includer("#noTag", index, layer.Name, layerMatrix);
            } else {
                foreach (string tag in layer.Name.Split('#')[1..]) {
                    Includer(tag, index, layer.Name, layerMatrix);
                }
            }
            index++;
        }

        if (!isBaseDisabled) {
            sprites.Add("", Mixer(layerMatrix, aseFile, "#noTag", ""));
        }

        foreach (KeyValuePair<string, Dictionary<int, string>> table in layerMatrix) {
            if (table.Key is "#noTag" or "") continue;
            sprites.Add(table.Key, Mixer(layerMatrix, aseFile, "#noTag", table.Key));
        }

        return sprites;
    }

    static Sprite Mixer(Dictionary<string, Dictionary<int, string>> layerMatrix, AsepriteFile aseFile, string keyBase, string keyAttributes) {
        Dictionary<int, string> baseOut = [];
        if (layerMatrix.TryGetValue(keyBase, out Dictionary<int, string>? baseLayers)) {
            baseOut = baseLayers;
        }
        if (layerMatrix.TryGetValue(keyAttributes, out Dictionary<int, string>? baseAttributes)) {
            baseOut = baseOut
                .Concat(baseAttributes)
                .GroupBy(static kvp => kvp.Key)
                .ToDictionary(static group => group.Key, static group => group.Last().Value);
        }
        return SpriteProcessor.Process(aseFile, 0, baseOut
            .OrderBy(static kvp => kvp.Key)
            .Select(static kvp => kvp.Value)
            .ToList());
    }

    static void Includer(string tag, int index, string content, Dictionary<string, Dictionary<int, string>> matrix) {
        if (!matrix.TryGetValue(tag, out Dictionary<int, string>? table)) {
            table = [];
            matrix.Add(tag, table);
        }
        table[index] = content;
    }
}
