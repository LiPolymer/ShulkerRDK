using ImageMagick;
using ShulkerRDK.Shared;

namespace ShulkerRDK.ResourceMagick.Levitate;

public static class PsdConverter {
    public static string? Method(string[] args, LevitateExecutionContext ec) {
        ec.Logger.AddNode("&dMagick");
        if (!Tools.CheckParamLength(args, 1, ec)) return null;

        string psdPath = args[1];
        if (Directory.Exists(psdPath)) {
            string imagePath = args.Length > 2 ? args[2] : psdPath;
            ec.Logger.WriteLine($"&7正在转换&8[&7{psdPath}&8]>[&7{imagePath}&8]");
            string[] psdFiles = Directory.GetFiles(psdPath, "*.psd", SearchOption.AllDirectories);
            foreach (string file in psdFiles) {
                ec.Logger.WriteLine($"&7正在转换&8[&7{Path.GetFileName(file)}&8]", Terminal.MessageType.Debug);
                string relativePath = Path.GetRelativePath(psdPath, file);
                string pngRelativePath = Path.ChangeExtension(relativePath, ".png");
                string destPath = Path.Combine(imagePath, pngRelativePath);
                Shared.EnsureParentDirectory(destPath);
                try {
                    using MagickImage image = new(file);
                    image.Write(destPath, MagickFormat.Png);
                } catch (MagickException ex) {
                    ec.Logger.WriteLine($"&c转换失败&8[&7{file}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
                }
            }
        } else if (File.Exists(psdPath)) {
            string imagePath;
            string fileName = Path.GetFileNameWithoutExtension(psdPath) + ".png";
            if (args.Length > 2) {
                imagePath = Directory.Exists(args[2]) || args[2].EndsWith('/') || args[2].EndsWith('\\')
                    ? Path.Combine(args[2], fileName)
                    : args[2];
            } else {
                string? dir = Path.GetDirectoryName(psdPath);
                imagePath = string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
            }
            Shared.EnsureParentDirectory(imagePath);
            ec.Logger.WriteLine($"&7正在转换&8[&7{psdPath}&8]>[&7{imagePath}&8]");
            try {
                using MagickImage image = new(psdPath);
                image.Write(imagePath, MagickFormat.Png);
            } catch (MagickException ex) {
                ec.Logger.WriteLine($"&c转换失败&8[&7{psdPath}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
            }
        } else {
            ec.Logger.WriteLine("&c无效的路径", Terminal.MessageType.Error);
        }
        return null;
    }
}
