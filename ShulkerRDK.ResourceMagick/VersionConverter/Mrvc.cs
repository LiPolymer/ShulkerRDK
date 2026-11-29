using System.ComponentModel;
using ImageMagick;
using ShulkerRDK.Shared;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal static class Mrvc {
    const string Usage = "mrvc <源包> <目标包> [原版本] <目标版本>";

    [Description("迁移 Java 资源包版本")]
    public static void Command(string[] args, ShulkerContext context) {
        ChainedTerminal logger = new("&dMagick");
        try {
            Execute(args, logger);
        } catch (Exception error) when (error is ArgumentException or FormatException or IOException
            or InvalidDataException or UnauthorizedAccessException or NotSupportedException or MagickException) {
            string message = error.InnerException is { Message.Length: > 0 } inner && inner.Message != error.Message
                ? $"{error.Message} ({inner.Message})"
                : error.Message;
            logger.WriteLine($"&c{message}", Terminal.MessageType.Error);
        }
    }

    public static string? Method(string[] args, LevitateExecutionContext context) {
        context.Logger.AddNode("&dMagick");
        Execute(args, context.Logger);
        return null;
    }

    static void Execute(string[] args, IChainedLikeTerminal logger) {
        logger.AddNode("&dmrvc");
        if (args.Length is not (4 or 5)) {
            throw new ArgumentException($"用法：{Usage}");
        }

        VersionSpec? original = args.Length == 5 ? VersionCatalog.ParseUserSpec(args[3]) : null;
        VersionSpec target = VersionCatalog.ParseUserSpec(args[^1]);

        string baseDirectory = Environment.CurrentDirectory;
        string sourcePath = Path.GetFullPath(args[1], baseDirectory);
        string targetPath = Path.GetFullPath(args[2], baseDirectory);

        logger.WriteLine($"&7正在迁移&8[&7{sourcePath}&8]>&8[&7{targetPath}&8]");
        PackMigrationResult result = PackMigrator.Run(
            sourcePath,
            targetPath,
            original,
            target,
            message => logger.WriteLine($"&e{message}", Terminal.MessageType.Warn));

        logger.WriteLine(
            $"&a完成&8[&7{result.SourceSpec.DisplayLabel} -> {result.TargetSpec.DisplayLabel}&8] " +
            $"&7文件 {result.CopiedFiles}，改名 {result.RenamedFiles}，图像转换 {result.ConvertedImages}，跳过 {result.SkippedFiles}");
    }
}
