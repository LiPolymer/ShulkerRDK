using ImageMagick;
using ShulkerRDK.Shared;

namespace ShulkerRDK.ResourceMagick.Levitate;

public static class PbrExtractor {
    public static string? Method(string[] args, LevitateExecutionContext ec) {
        ec.Logger.AddNode("&dMagick");
        ec.Logger.AddNode("&dpE");
        if (!Tools.CheckParamLength(args, 1, ec)) return null;

        bool includeBasicTexture = false;
        if (args.Length > 3 && !bool.TryParse(args[3], out includeBasicTexture)) {
            ec.Logger.WriteLine($"&e未知的布尔参数&8[&7{args[3]}&8]&e, 将忽略基础贴图导出", Terminal.MessageType.Warn);
            includeBasicTexture = false;
        }

        string psdPath = args[1];
        if (Directory.Exists(psdPath)) {
            string imagePath = args.Length > 2 ? args[2] : psdPath;
            ec.Logger.WriteLine($"&7正在分离&8[&7{psdPath}&8]>[&7{imagePath}&8]");
            string[] psdFiles = Directory.GetFiles(psdPath, "*.psd", SearchOption.AllDirectories);
            foreach (string file in psdFiles) {
                ec.Logger.WriteLine($"&7正在分离&8[&7{Path.GetFileName(file)}&8]", Terminal.MessageType.Debug);
                string relativePath = Path.GetRelativePath(psdPath, file);
                string? relDir = Path.GetDirectoryName(relativePath);
                string stem = Path.GetFileNameWithoutExtension(relativePath);
                string pngRelativePath = string.IsNullOrEmpty(relDir) ? stem : Path.Combine(relDir, stem);
                string destPrefix = Path.Combine(imagePath, pngRelativePath);
                try {
                    Shared.ExtractPbrChannels(file, destPrefix, includeBasicTexture);
                } catch (MagickException ex) {
                    ec.Logger.WriteLine($"&c提取失败&8[&7{file}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
                }
            }
        } else if (File.Exists(psdPath)) {
            string imagePath;
            string stem = Path.GetFileNameWithoutExtension(psdPath);
            if (args.Length > 2) {
                imagePath = Directory.Exists(args[2]) || args[2].EndsWith('/') || args[2].EndsWith('\\')
                    ? Path.Combine(args[2], stem)
                    : args[2];
            } else {
                string? dir = Path.GetDirectoryName(psdPath);
                imagePath = string.IsNullOrEmpty(dir) ? stem : Path.Combine(dir, stem);
            }
            ec.Logger.WriteLine($"&7正在分离&8[&7{psdPath}&8]>[&7{imagePath}&8_*.png]");
            try {
                Shared.ExtractPbrChannels(psdPath, imagePath, includeBasicTexture);
            } catch (MagickException ex) {
                ec.Logger.WriteLine($"&c提取失败&8[&7{psdPath}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
            }
        } else {
            ec.Logger.WriteLine("&c无效的路径", Terminal.MessageType.Error);
        }
        return null;
    }
}
