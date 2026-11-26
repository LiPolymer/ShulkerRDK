using System.IO.Compression;
using System.Text.Json.Nodes;
using ImageMagick;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal readonly record struct PackMigrationResult(
    VersionSpec SourceSpec,
    VersionSpec TargetSpec,
    int CopiedFiles,
    int RenamedFiles,
    int ConvertedImages,
    int SkippedFiles);

internal static class PackMigrator {
    const int MaximumFiles = 25000;
    const long MaximumBytes = 2L * 1024 * 1024 * 1024;

    sealed record InputFile(string Path, string? DiskPath, ZipArchiveEntry? ArchiveEntry, long Length);

    public static PackMigrationResult Run(
        string sourcePath,
        string destinationPath,
        VersionSpec? explicitSource,
        VersionSpec targetSpec,
        Action<string> warning) {
        ArgumentNullException.ThrowIfNull(warning);
        sourcePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath));
        destinationPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationPath));

        if (string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase)
            || IsWithin(sourcePath, destinationPath)
            || IsWithin(destinationPath, sourcePath)) {
            throw new IOException("源包和目标包路径不能相同，也不能互相嵌套包含。");
        }

        EnsureChainNoReparsePoints(sourcePath);
        EnsureChainNoReparsePoints(destinationPath);
        if (Path.Exists(destinationPath)) {
            throw new IOException("目标路径已存在，不能直接覆盖。");
        }

        bool sourceDirectory = Directory.Exists(sourcePath);
        if (!sourceDirectory && (!File.Exists(sourcePath)
            || !Path.GetExtension(sourcePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))) {
            throw new IOException("源包必须是现有目录或 .zip 压缩包。");
        }

        bool destinationZip = Path.GetExtension(destinationPath).Equals(".zip", StringComparison.OrdinalIgnoreCase);

        using FileStream? archiveStream = sourceDirectory
            ? null
            : new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using ZipArchive? archive = archiveStream is null ? null : new ZipArchive(archiveStream, ZipArchiveMode.Read);

        List<InputFile> files = [];
        HashSet<string> assetRoots = new(StringComparer.OrdinalIgnoreCase);
        long totalInputBytes = 0;
        if (sourceDirectory) {
            ScanDirectory(sourcePath, files, assetRoots, ref totalInputBytes);
        } else {
            ScanArchive(archive!, files, assetRoots, ref totalInputBytes);
        }

        (InputFile? metadata, string root, bool assetsDirectory, JsonObject? metadataRoot) =
            ResolvePackRoot(sourcePath, sourceDirectory, files, assetRoots, explicitSource, warning);

        PackFormat? detectedFormat = null;
        try {
            detectedFormat = metadataRoot is null ? null : PackMetadata.Detect(metadataRoot);
        } catch (InvalidDataException) when (explicitSource is not null) {
            warning("元数据中的版本号无效或范围不唯一；已采用显式指定的原版本。");
        }

        if (explicitSource is not null && detectedFormat is not null
            && explicitSource.Value.Format.CompareTo(detectedFormat.Value) != 0) {
            warning($"显式指定的原版本（{explicitSource.Value.DisplayLabel}）与元数据（{detectedFormat.Value}）不一致；已采用显式指定的原版本。");
        }

        VersionSpec effectiveSource = explicitSource
            ?? (detectedFormat is not null
                ? VersionCatalog.FromPackFormat(detectedFormat.Value)
                : throw new InvalidDataException("无法从元数据确定原版本；请显式提供原版本。"));

        if (HasData(metadataRoot?["overlays"])) {
            warning("资源包包含 overlays：相关目录将原样保留，不执行现代 overlay 语义转换。");
        }

        byte[] rewrittenMetadata = metadataRoot is null ? [] : PackMetadata.Rewrite(metadataRoot, targetSpec.Format);

        PackVfs vfs = new();
        int copied = 0;
        int converted = 0;
        int skipped = 0;
        bool generateMetadata = metadata is null && !assetsDirectory;

        if (generateMetadata) {
            vfs.WriteBytes("pack.mcmeta", rewrittenMetadata);
        }

        foreach (InputFile file in files) {
            if (root.Length != 0 && !file.Path.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase)) {
                skipped++;
                continue;
            }

            string relative = root.Length == 0 ? file.Path : file.Path[(root.Length + 1)..];
            if (assetsDirectory) {
                relative = "assets/" + relative;
            }

            bool isMetadata = ReferenceEquals(file, metadata);
            string vfsPath = isMetadata ? "pack.mcmeta" : relative;
            bool convertTga = !isMetadata && Path.GetExtension(vfsPath).Equals(".tga", StringComparison.OrdinalIgnoreCase);
            if (convertTga) {
                vfsPath = Path.ChangeExtension(vfsPath, ".png");
            }

            PackVfs.ValidatePath(vfsPath);

            ReadOnlySpan<char> publishedPath = assetsDirectory ? vfsPath.AsSpan("assets/".Length) : vfsPath.AsSpan();
            if (!file.Path.AsSpan().SequenceEqual(publishedPath)) {
                vfs.RecordRename();
            }

            if (isMetadata) {
                vfs.WriteBytes(vfsPath, rewrittenMetadata, overwrite: false);
                copied++;
            } else if (convertTga) {
                if (vfs.Exists(vfsPath)) {
                    throw new InvalidDataException($"输出路径冲突：{vfsPath}");
                }
                byte[] pngBytes = ConvertTgaToPng(file);
                vfs.WriteBytes(vfsPath, pngBytes, overwrite: false);
                converted++;
            } else {
                vfs.AddSourceFile(vfsPath, file.DiskPath, file.ArchiveEntry, file.Length);
                copied++;
            }
        }

        if (skipped != 0) {
            warning($"已跳过资源包根目录外的 {skipped} 个文件。");
        }

        if (effectiveSource.Format.CompareTo(targetSpec.Format) != 0 || effectiveSource.MaxProtocol != targetSpec.MaxProtocol) {
            MigrationContext context = new(vfs, effectiveSource, targetSpec, warning);
            MigrationPipeline.Run(context);
        }

        if (assetsDirectory) {
            vfs.StripPrefix("assets");
        }

        Publish(vfs, destinationPath, destinationZip);

        return new PackMigrationResult(
            effectiveSource,
            targetSpec,
            copied,
            vfs.RenamedFiles,
            converted + vfs.ConvertedImages,
            skipped);
    }

    static (InputFile? Metadata, string Root, bool AssetsDirectory, JsonObject? MetadataRoot) ResolvePackRoot(
        string sourcePath,
        bool sourceDirectory,
        List<InputFile> files,
        HashSet<string> assetRoots,
        VersionSpec? explicitSource,
        Action<string> warning) {
        InputFile? metadata = null;
        int metadataDepth = int.MaxValue;
        bool metadataAmbiguous = false;

        foreach (InputFile file in files) {
            if (!GetName(file.Path).Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase)) continue;
            int depth = Depth(file.Path);
            if (depth < metadataDepth) {
                metadata = file;
                metadataDepth = depth;
                metadataAmbiguous = false;
            } else if (depth == metadataDepth) {
                metadataAmbiguous = true;
            }
        }

        if (metadataAmbiguous) {
            throw new InvalidDataException("发现多个同样浅的 pack.mcmeta，无法确定资源包根目录。");
        }

        if (metadata is not null) {
            string root = GetParent(metadata.Path);
            using Stream input = OpenInputDirect(metadata);
            return (metadata, root, false, PackMetadata.Read(input));
        }

        bool assetsDirectory = sourceDirectory && assetRoots.Count == 0;
        string resolvedRoot;
        if (assetsDirectory) {
            resolvedRoot = "";
        } else {
            if (assetRoots.Count == 0) {
                throw new InvalidDataException("未找到 pack.mcmeta 或 assets 目录，无法确定资源包根目录。");
            }
            int shallowest = assetRoots.Min(Depth);
            string[] roots = [.. assetRoots.Where(path => Depth(path) == shallowest)];
            if (roots.Length != 1) {
                throw new InvalidDataException("发现多个同样浅的 assets 根目录，无法确定资源包根目录。");
            }
            resolvedRoot = roots[0];
        }

        if (explicitSource is null) {
            throw new InvalidDataException("资源包缺少 pack.mcmeta；请显式提供原版本。");
        }

        JsonObject? generatedMetadata = assetsDirectory
            ? null
            : new JsonObject {
                ["pack"] = new JsonObject {
                    ["description"] = Path.GetFileNameWithoutExtension(sourcePath)
                }
            };

        warning(assetsDirectory
            ? "源目录不含 pack.mcmeta 且无 assets 子目录，已按纯 assets 内容处理。"
            : "源包缺少 pack.mcmeta，已根据显式原版本自动生成元数据。");

        return (null, resolvedRoot, assetsDirectory, generatedMetadata);
    }

    static void Publish(PackVfs vfs, string destinationPath, bool destinationZip) {
        string parent = Path.GetDirectoryName(destinationPath) ?? throw new IOException("目标路径没有父目录。");
        EnsureChainNoReparsePoints(parent);
        Directory.CreateDirectory(parent);
        EnsureChainNoReparsePoints(parent);

        string[] outputPaths = [.. vfs.AllPaths.Order(StringComparer.Ordinal)];
        HashSet<string> filesCase = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> dirsCase = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in outputPaths) {
            PackVfs.ValidatePath(path);
            if (!filesCase.Add(path) || dirsCase.Contains(path)) {
                throw new InvalidDataException($"转换产物存在仅大小写不同的路径冲突，无法安全输出：{path}");
            }
            int slash = path.IndexOf('/');
            while (slash >= 0) {
                string dir = path[..slash];
                if (filesCase.Contains(dir)) {
                    throw new InvalidDataException($"转换产物存在忽略大小写的文件与目录冲突，无法安全输出：{path}");
                }
                dirsCase.Add(dir);
                slash = path.IndexOf('/', slash + 1);
            }
        }

        if (outputPaths.Length > MaximumFiles) {
            throw new InvalidDataException($"转换产物超过 {MaximumFiles} 个文件限制。");
        }

        string tempId = Guid.NewGuid().ToString("N");
        string tempPath = Path.Combine(parent, $".mrvc-{tempId}.tmp");
        bool ownsTemp = false;

        try {
            if (destinationZip) {
                string archivePath = tempPath + ".zip";
                tempPath = archivePath;
                using (FileStream zipStream = new(archivePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) {
                    ownsTemp = true;
                    using ZipArchive outputArchive = new(zipStream, ZipArchiveMode.Create, leaveOpen: true);
                    long totalBytes = 0;
                    foreach (string path in outputPaths) {
                        using Stream input = vfs.OpenRead(path);
                        using Stream entryStream = outputArchive.CreateEntry(path, CompressionLevel.Optimal).Open();
                        totalBytes += CopyBounded(input, entryStream, totalBytes);
                    }
                }
                EnsureChainNoReparsePoints(parent);
                if (Path.Exists(destinationPath)) throw new IOException("目标路径已存在，不能覆盖。");
                File.Move(archivePath, destinationPath, overwrite: false);
                ownsTemp = false;
            } else {
                if (Path.Exists(tempPath)) throw new IOException($"临时目录碰撞：{tempPath}");
                Directory.CreateDirectory(tempPath);
                ownsTemp = true;
                long totalBytes = 0;
                foreach (string path in outputPaths) {
                    string fullPath = Path.Combine(tempPath, path.Replace('/', Path.DirectorySeparatorChar));
                    string? dir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    using Stream input = vfs.OpenRead(path);
                    using FileStream output = new(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    totalBytes += CopyBounded(input, output, totalBytes);
                }
                EnsureChainNoReparsePoints(parent);
                if (Path.Exists(destinationPath)) throw new IOException("目标路径已存在，不能覆盖。");
                Directory.Move(tempPath, destinationPath);
                ownsTemp = false;
            }
        } finally {
            if (ownsTemp) {
                if (destinationZip && File.Exists(tempPath)) File.Delete(tempPath);
                else if (!destinationZip && Directory.Exists(tempPath)) Directory.Delete(tempPath, recursive: true);
            }
        }
    }

    static long CopyBounded(Stream input, Stream output, long currentTotalBytes) {
        byte[] buffer = new byte[81920];
        long written = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0) {
            if (read > MaximumBytes - currentTotalBytes - written) {
                throw new InvalidDataException("转换产物总大小超过 2 GiB 限制。");
            }
            output.Write(buffer, 0, read);
            written += read;
        }
        return written;
    }

    static byte[] ConvertTgaToPng(InputFile file) {
        using Stream input = OpenInputDirect(file);
        using MagickImage image = new(input, new MagickReadSettings { Format = MagickFormat.Tga });
        using MemoryStream ms = new();
        image.Write(ms, MagickFormat.Png);
        return ms.ToArray();
    }

    static Stream OpenInputDirect(InputFile file) {
        if (file.ArchiveEntry is not null) {
            return file.ArchiveEntry.Open();
        }
        return new FileStream(file.DiskPath!, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
    }

    static void ScanDirectory(string sourcePath, List<InputFile> files, HashSet<string> assetRoots, ref long bytes) {
        Stack<DirectoryInfo> directories = new();
        directories.Push(new DirectoryInfo(sourcePath));
        while (directories.TryPop(out DirectoryInfo? directory)) {
            if (directory.LinkTarget is not null || (directory.Attributes & FileAttributes.ReparsePoint) != 0) {
                throw new InvalidDataException($"源目录含符号链接或重解析点：{directory.FullName}");
            }
            foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos()) {
                if (entry.LinkTarget is not null || (entry.Attributes & FileAttributes.ReparsePoint) != 0) {
                    throw new InvalidDataException($"源目录含符号链接或重解析点：{entry.FullName}");
                }
                string relative = Path.GetRelativePath(sourcePath, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                PackVfs.ValidatePath(relative);
                bool isDirectory = entry is DirectoryInfo;
                FindAssetRoots(relative, isDirectory, assetRoots);
                if (isDirectory) {
                    directories.Push((DirectoryInfo)entry);
                } else if (entry is FileInfo fileInfo) {
                    AddInput(new InputFile(relative, fileInfo.FullName, null, fileInfo.Length), files, ref bytes);
                }
            }
        }
    }

    static void ScanArchive(ZipArchive archive, List<InputFile> files, HashSet<string> assetRoots, ref long bytes) {
        foreach (ZipArchiveEntry entry in archive.Entries) {
            int unixType = (entry.ExternalAttributes >> 16) & 0xf000;
            if (unixType == 0xa000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0) {
                throw new InvalidDataException("ZIP 压缩包包含符号链接或重解析点条目。");
            }
            if (unixType != 0 && unixType != 0x8000 && unixType != 0x4000) {
                throw new InvalidDataException("ZIP 压缩包包含非普通文件条目。");
            }
            bool directory = entry.FullName.EndsWith('/');
            string path = directory ? entry.FullName[..^1] : entry.FullName;
            PackVfs.ValidatePath(path);
            if ((unixType == 0x4000 || (entry.ExternalAttributes & (int)FileAttributes.Directory) != 0) && !directory) {
                throw new InvalidDataException("ZIP 目录条目的路径表示不一致。");
            }
            FindAssetRoots(path, directory, assetRoots);
            if (!directory) {
                AddInput(new InputFile(path, null, entry, entry.Length), files, ref bytes);
            } else if (entry.Length != 0) {
                throw new InvalidDataException("ZIP 目录条目包含非法文件数据。");
            }
        }
    }

    static void AddInput(InputFile file, List<InputFile> files, ref long bytes) {
        if (files.Count >= MaximumFiles) {
            throw new InvalidDataException($"资源包文件数超过 {MaximumFiles} 上限。");
        }
        if (file.Length < 0 || file.Length > MaximumBytes - bytes) {
            throw new InvalidDataException("资源包未压缩总大小超过 2 GiB 上限。");
        }
        bytes += file.Length;
        files.Add(file);
    }

    static void FindAssetRoots(string path, bool isDirectory, HashSet<string> roots) {
        int start = 0;
        while (start < path.Length) {
            int separator = path.IndexOf('/', start);
            int end = separator < 0 ? path.Length : separator;
            if ((separator >= 0 || isDirectory) && path.AsSpan(start, end - start).Equals("assets", StringComparison.OrdinalIgnoreCase)) {
                roots.Add(start == 0 ? "" : path[..(start - 1)]);
            }
            if (separator < 0) break;
            start = separator + 1;
        }
    }

    static bool HasData(JsonNode? node) => node switch {
        null => false,
        JsonObject obj => obj.Count != 0,
        JsonArray arr => arr.Count != 0,
        _ => true
    };

    static string GetName(string path) => path[(path.LastIndexOf('/') + 1)..];
    static string GetParent(string path) => path.LastIndexOf('/') is int separator && separator >= 0 ? path[..separator] : "";
    static int Depth(string path) => path.Length == 0 ? 0 : path.Count(static c => c == '/') + 1;

    static bool IsWithin(string path, string directory) =>
        path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    static void EnsureChainNoReparsePoints(string path) {
        string? current = Path.GetFullPath(path);
        while (current is not null) {
            try {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) {
                    throw new IOException($"路径包含符号链接或重解析点：{current}");
                }
            } catch (FileNotFoundException) {
            } catch (DirectoryNotFoundException) {
            }
            current = Path.GetDirectoryName(current);
        }
    }
}
