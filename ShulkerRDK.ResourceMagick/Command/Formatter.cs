using System.ComponentModel;
using ImageMagick;
using ShulkerRDK.Shared;

namespace ShulkerRDK.ResourceMagick.Command;

public static class Formatter {
    [Description("(批量)转化png文件为psd")]
    public static void Command(string[] args, ShulkerContext sc) {
        ChainedTerminal ct = new("&dMagick");
        if (!Tools.CheckParamLength(args, 1, ct)) return;

        string pngPath = args[1];
        if (Directory.Exists(pngPath)) {
            string imagePath = args.Length > 2 ? args[2] : (sc.ProjectConfig?.RootPath ?? pngPath);
            ct.WriteLine($"&7正在转换&8[&7{pngPath}&8]>[&7{imagePath}&8]");
            string[] pngFiles = Directory.GetFiles(pngPath, "*.png", SearchOption.AllDirectories);
            foreach (string file in pngFiles) {
                if (file.EndsWith("_s.png", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith("_n.png", StringComparison.OrdinalIgnoreCase)) continue;
                ct.WriteLine($"&7正在转换&8[&7{Path.GetFileName(file)}&8]", Terminal.MessageType.Debug);
                string relativePath = Path.GetRelativePath(pngPath, file);
                string psdRelativePath = Path.ChangeExtension(relativePath, ".psd");
                string destPath = Path.Combine(imagePath, psdRelativePath);
                Shared.EnsureParentDirectory(destPath);
                try {
                    using MagickImage image = new(file);
                    image.Write(destPath, MagickFormat.Psd);
                } catch (MagickException ex) {
                    ct.WriteLine($"&c转换失败&8[&7{file}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
                }
            }
            ct.WriteLine("&a完成!");
        } else if (File.Exists(pngPath)) {
            string imagePath;
            string fileName = Path.GetFileNameWithoutExtension(pngPath) + ".psd";
            if (args.Length > 2) {
                imagePath = Directory.Exists(args[2]) || args[2].EndsWith('/') || args[2].EndsWith('\\')
                    ? Path.Combine(args[2], fileName)
                    : args[2];
            } else {
                string? dir = Path.GetDirectoryName(pngPath);
                imagePath = string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
            }
            Shared.EnsureParentDirectory(imagePath);
            ct.WriteLine($"&7正在转换&8[&7{pngPath}&8]>[&7{imagePath}&8]");
            try {
                using MagickImage image = new(pngPath);
                image.Write(imagePath, MagickFormat.Psd);
                ct.WriteLine("&a完成!");
            } catch (MagickException ex) {
                ct.WriteLine($"&c转换失败&8[&7{pngPath}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
            }
        } else {
            ct.WriteLine("&c无效的路径", Terminal.MessageType.Error);
        }
    }
}
