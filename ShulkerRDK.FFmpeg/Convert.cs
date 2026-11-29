using System.Text.RegularExpressions;
using FFMpegCore;
using ShulkerRDK.Shared;

namespace ShulkerRDK.FFmpeg;

public static partial class Convert {
    public static string? Method(string[] args, LevitateExecutionContext ec) {
        ec.Logger.AddNode("&2FFmpeg");
        if (!Tools.CheckParamLength(args, 1, ec)) return null;

        string inputPath = args[1];
        bool isMono = args.Length > 3 && args[3] == "mono";
        Action<FFMpegArgumentOptions>? fao = isMono ? static o => o.WithCustomArgument("-ac 1") : null;

        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (Directory.Exists(inputPath)) {
            string outputPath = inputPath;
            bool destroySource = true;
            if (args.Length > 2) {
                outputPath = args[2];
                destroySource = string.Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1])),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[2])),
                    pathComparison);
            }

            ec.Logger.WriteLine($"&7正在转换&8[&7{inputPath}&8]>[&7{outputPath}&8]");
            Regex audioFileRegex = FileTypeRegex();
            string[] audioFiles = Directory.GetFiles(inputPath, "*.*", SearchOption.AllDirectories)
                .Where(path => audioFileRegex.IsMatch(path))
                .ToArray();

            List<(string From, string To)> tasks = [];
            HashSet<string> seenOutputs = new(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
            foreach (string file in audioFiles) {
                string relativePath = Path.GetRelativePath(inputPath, file);
                string oggRelativePath = Path.ChangeExtension(relativePath, ".ogg");
                string destPath = Path.Combine(outputPath, oggRelativePath);
                if (!seenOutputs.Add(Path.GetFullPath(destPath))) {
                    ec.Logger.WriteLine($"&e跳过同名冲突输出&8[&7{file} &8-> &7{destPath}&8]", Terminal.MessageType.Warn);
                    continue;
                }
                string? destDirectory = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDirectory) && !Directory.Exists(destDirectory)) {
                    Directory.CreateDirectory(destDirectory);
                }
                tasks.Add((file, destPath));
            }

            Parallel.ForEach(tasks, task => {
                ec.Logger.WriteLine($"&7正在转换&8[&7{Path.GetFileName(task.From)}&8]", Terminal.MessageType.Debug);
                try {
                    bool success = FFMpegArguments.FromFileInput(task.From)
                        .OutputToFile(task.To, true, fao)
                        .ProcessSynchronously();
                    if (!success || !File.Exists(task.To)) {
                        ec.Logger.WriteLine($"&c转换失败&8[&7{task.From}&8]", Terminal.MessageType.Error);
                        return;
                    }
                    if (destroySource) File.Delete(task.From);
                    ec.Logger.WriteLine($"&7转换完成&8[&7{Path.GetFileName(task.To)}&8]", Terminal.MessageType.Debug);
                } catch (Exception ex) {
                    ec.Logger.WriteLine($"&c转换异常&8[&7{task.From}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
                }
            });
        } else if (File.Exists(inputPath)) {
            string outputPath;
            if (args.Length > 2) {
                outputPath = args[2];
            } else {
                string? dir = Path.GetDirectoryName(inputPath);
                string fileName = Path.GetFileNameWithoutExtension(inputPath) + ".ogg";
                outputPath = string.IsNullOrEmpty(dir) ? fileName : Path.Combine(dir, fileName);
            }
            string? outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir)) {
                Directory.CreateDirectory(outDir);
            }

            bool samePath = string.Equals(
                Path.GetFullPath(inputPath),
                Path.GetFullPath(outputPath),
                pathComparison);
            string targetPath = samePath
                ? $"{outputPath}.tmp.{Guid.NewGuid():N}.ogg"
                : outputPath;

            ec.Logger.WriteLine($"&7正在转换&8[&7{inputPath}&8]>[&7{outputPath}&8]");
            try {
                bool success = FFMpegArguments.FromFileInput(inputPath)
                    .OutputToFile(targetPath, true, fao)
                    .ProcessSynchronously();
                if (!success || !File.Exists(targetPath)) {
                    if (samePath && File.Exists(targetPath)) File.Delete(targetPath);
                    ec.Logger.WriteLine($"&c转换失败&8[&7{inputPath}&8]", Terminal.MessageType.Error);
                } else if (samePath) {
                    File.Move(targetPath, outputPath, true);
                }
            } catch (Exception ex) {
                if (samePath && File.Exists(targetPath)) {
                    try { File.Delete(targetPath); } catch { /* ignored */ }
                }
                ec.Logger.WriteLine($"&c转换异常&8[&7{inputPath}&8: &c{ex.Message}&8]", Terminal.MessageType.Error);
            }
        } else {
            ec.Logger.WriteLine("&c无效的路径", Terminal.MessageType.Error);
        }
        return null;
    }

    [GeneratedRegex(@"\.(?:mp3|wav|flac)$", RegexOptions.IgnoreCase)]
    private static partial Regex FileTypeRegex();
}
