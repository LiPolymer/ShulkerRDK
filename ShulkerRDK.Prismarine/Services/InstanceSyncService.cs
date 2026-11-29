using System.Text.Json;
using ShulkerRDK.Shared;
using TridentCore.Abstractions;
using TridentCore.Abstractions.FileModels;
using TridentCore.Abstractions.Utilities;
using TridentCore.Core.Engines.Deploying;
using TridentCore.Core.Services.Profiles;
using TridentCore.Core.Utilities;

namespace ShulkerRDK.Prismarine.Services;

public static class InstanceSyncService {
    readonly record struct MirrorStats(
        int Copied,
        int Skipped,
        int Deleted,
        IReadOnlyList<string> ChangedRelativePaths,
        IReadOnlyList<string> DeletedRelativePaths);

    public static string? SyncPack(string packDir, string? key, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) {
            return null;
        }

        if (InstanceService.Exists(canonicalKey) && InstanceService.IsRunning(canonicalKey)) {
            ct.WriteLine($"&c实例正在运行或部署中, 无法同步整合包&8[&7{canonicalKey}&8]", Terminal.MessageType.Error);
            return null;
        }

        string profilePath = Path.Combine(packDir, "profile.json");
        if (!File.Exists(profilePath)) {
            ct.WriteLine($"&c档案文件不存在&8[&7{profilePath}&8]", Terminal.MessageType.Error);
            return null;
        }

        Profile? incoming;
        try {
            incoming = JsonSerializer.Deserialize<Profile>(File.ReadAllText(profilePath), FileHelper.SerializerOptions);
        } catch (Exception ex) {
            ct.WriteLine($"&c档案文件解析失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return null;
        }

        if (incoming == null || incoming.Setup == null || string.IsNullOrWhiteSpace(incoming.Setup.Version)) {
            ct.WriteLine($"&c档案文件内容无效&8[&7{profilePath}&8]", Terminal.MessageType.Error);
            return null;
        }

        try {
            incoming.Setup.Loader = LoaderResolver
                .ResolveToLurlAsync(incoming.Setup.Loader, incoming.Setup.Version)
                .GetAwaiter().GetResult();
        } catch (Exception ex) {
            ct.WriteLine($"&c加载器解析失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return null;
        }

        incoming.Overrides ??= new Dictionary<string, object>();

        string srcImport = Path.Combine(packDir, "import");
        bool hasImport = Directory.Exists(srcImport);
        bool alreadyExists = InstanceService.Exists(canonicalKey);

        if (hasImport) {
            try {
                EnsureNoNestedReparsePoints(srcImport, "源");
                if (alreadyExists) {
                    EnsureNoNestedReparsePoints(PathDef.Default.DirectoryOfImport(canonicalKey), "目标");
                }
            } catch (Exception ex) {
                ct.WriteLine($"&c导入目录预检失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
                return null;
            }
        }

        using ReservedKey? reserved = alreadyExists ? null : TridentServices.ProfileManager.RequestKey(canonicalKey);
        string actualKey = reserved?.Key ?? canonicalKey;

        MirrorStats? mirrorStats = null;
        string destImport = PathDef.Default.DirectoryOfImport(actualKey);
        List<string> changedRelFiles = [];
        List<string> deletedRelFiles = [];
        try {
            if (hasImport) {
                try {
                    mirrorStats = MirrorDirectory(
                        srcImport,
                        destImport,
                        deleteStale: true,
                        changedSink: changedRelFiles,
                        deletedSink: deletedRelFiles);
                } catch (Exception ex) {
                    ct.WriteLine($"&c同步导入目录失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
                    return null;
                }
            }

            if (reserved is not null) {
                TridentServices.ProfileManager.Add(reserved, incoming);
                if (key != null && !string.Equals(actualKey, key.Trim(), StringComparison.Ordinal)) {
                    ct.WriteLine($"&e实例标识已规范化&8[&7{key.Trim()} &8→ &b{actualKey}&8]", Terminal.MessageType.Warn);
                }
            } else {
                ProfileGuard guard = TridentServices.ProfileManager.GetMutable(actualKey);
                try {
                    guard.Value.Name = incoming.Name;
                    guard.Value.Setup = incoming.Setup;
                    guard.Value.Overrides = new Dictionary<string, object>(incoming.Overrides);
                } finally {
                    guard.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }

            if (mirrorStats is { } stats) {
                int propagated = PropagateImportChangesToBuild(actualKey, destImport, changedRelFiles, deletedRelFiles);
                changedRelFiles.Clear();
                deletedRelFiles.Clear();
                string buildNote = propagated > 0 ? $"&7 / 更新构建 &b{propagated}" : "";
                ct.WriteLine(
                    $"&a已同步整合包 &8[&b{actualKey}&8] &7MC &b{incoming.Setup.Version} &8/ &b{LoaderResolver.FormatDisplay(incoming.Setup.Loader)} &8(&7复制 &b{stats.Copied}&7 / 跳过 &7{stats.Skipped}&7 / 清理 &7{stats.Deleted}{buildNote}&8)");
            } else {
                ct.WriteLine(
                    $"&a已同步档案 &8[&b{actualKey}&8] &7MC &b{incoming.Setup.Version} &8/ &b{LoaderResolver.FormatDisplay(incoming.Setup.Loader)}");
            }
        } finally {
            if (changedRelFiles.Count > 0 || deletedRelFiles.Count > 0) {
                try {
                    PropagateImportChangesToBuild(actualKey, destImport, changedRelFiles, deletedRelFiles);
                } catch {
                    // 尽力将已写入或删除的 import 变更同步到 build，避免重试时遗漏
                }
            }
        }

        return actualKey;
    }

    public static bool SyncImport(string srcDir, string? key, bool clean, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) {
            return false;
        }

        if (!InstanceService.Exists(canonicalKey)) {
            ct.WriteLine($"&c实例不存在&8[&7{canonicalKey}&8]", Terminal.MessageType.Error);
            return false;
        }

        if (InstanceService.IsRunning(canonicalKey)) {
            ct.WriteLine($"&c实例正在运行或部署中, 无法同步导入目录&8[&7{canonicalKey}&8]", Terminal.MessageType.Error);
            return false;
        }

        if (!Directory.Exists(srcDir)) {
            ct.WriteLine($"&c源目录不存在&8[&7{srcDir}&8]", Terminal.MessageType.Error);
            return false;
        }

        string destImport = PathDef.Default.DirectoryOfImport(canonicalKey);
        List<string> changedRelFiles = [];
        List<string> deletedRelFiles = [];
        try {
            MirrorStats stats = MirrorDirectory(
                srcDir,
                destImport,
                deleteStale: clean,
                changedSink: changedRelFiles,
                deletedSink: deletedRelFiles);
            int propagated = PropagateImportChangesToBuild(canonicalKey, destImport, changedRelFiles, deletedRelFiles);
            changedRelFiles.Clear();
            deletedRelFiles.Clear();
            string buildNote = propagated > 0 ? $"&7 / 更新构建 &b{propagated}" : "";
            ct.WriteLine(
                $"&a已同步导入目录 &8[&b{canonicalKey}&8] &8(&7复制 &b{stats.Copied}&7 / 跳过 &7{stats.Skipped}" +
                (clean ? $"&7 / 清理 &7{stats.Deleted}" : "") + $"{buildNote}&8)");
            return true;
        } catch (Exception ex) {
            ct.WriteLine($"&c同步导入目录失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return false;
        } finally {
            if (changedRelFiles.Count > 0 || deletedRelFiles.Count > 0) {
                try {
                    PropagateImportChangesToBuild(canonicalKey, destImport, changedRelFiles, deletedRelFiles);
                } catch {
                    // 尽力将已写入或删除的 import 变更同步到 build，避免重试时遗漏
                }
            }
        }
    }

    public static string? SyncResourcePack(string src, string? packName, string? key, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) {
            return null;
        }

        if (!InstanceService.Exists(canonicalKey)) {
            ct.WriteLine($"&c实例不存在&8[&7{canonicalKey}&8]", Terminal.MessageType.Error);
            return null;
        }

        string buildDir = Path.GetFullPath(PathDef.Default.DirectoryOfBuild(canonicalKey));
        string rpRoot = Path.GetFullPath(Path.Combine(buildDir, "resourcepacks"));
        if (HasLinkOrReparsePointAtOrAbove(rpRoot, buildDir)) {
            ct.WriteLine($"&c资源包目标目录或其上级不允许为符号链接或重解析点&8[&7{rpRoot}&8]", Terminal.MessageType.Error);
            return null;
        }
        Directory.CreateDirectory(rpRoot);

        try {
            if (File.Exists(src)) {
                string rawName = !string.IsNullOrWhiteSpace(packName) ? packName : Path.GetFileName(src);
                if (!TryResolveSafeChildPath(rpRoot, rawName, out string destFile, out string targetName)) {
                    ct.WriteLine($"&c非法的资源包名称(必须为 resourcepacks 内的安全单段文件名)&8[&c{InstanceService.SanitizeForTerminal(rawName)}&8]", Terminal.MessageType.Error);
                    return null;
                }

                bool copied = CopyFileIfChanged(src, destFile);
                ct.WriteLine(copied
                    ? $"&a已同步资源包 &8[&b{targetName}&8 → &7{destFile}&8]"
                    : $"&7资源包无变更 &8[&b{targetName}&8]");
                return destFile;
            }

            if (Directory.Exists(src)) {
                string trimmedSrc = Path.TrimEndingDirectorySeparator(Path.GetFullPath(src));
                string rawName = !string.IsNullOrWhiteSpace(packName) ? packName : Path.GetFileName(trimmedSrc);
                if (!TryResolveSafeChildPath(rpRoot, rawName, out string destDir, out string targetName)) {
                    ct.WriteLine($"&c非法的资源包名称(必须为 resourcepacks 内的安全单段目录名)&8[&c{InstanceService.SanitizeForTerminal(rawName)}&8]", Terminal.MessageType.Error);
                    return null;
                }

                MirrorStats stats = MirrorDirectory(
                    trimmedSrc,
                    destDir,
                    deleteStale: true,
                    preserveFileNames: ["reload.flag"]);

                ct.WriteLine(
                    $"&a已同步资源包 &8[&b{targetName}&8] &8(&7复制 &b{stats.Copied}&7 / 跳过 &7{stats.Skipped}&7 / 清理 &7{stats.Deleted}&8)");
                return destDir;
            }
        } catch (Exception ex) {
            ct.WriteLine($"&c同步资源包失败&8[&c{InstanceService.SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return null;
        }

        ct.WriteLine($"&c资源包源路径不存在&8[&7{src}&8]", Terminal.MessageType.Error);
        return null;
    }

    static bool TryResolveSafeChildPath(string rootDir, string rawName, out string fullPath, out string safeName) {
        fullPath = string.Empty;
        safeName = rawName.Trim();

        if (string.IsNullOrWhiteSpace(safeName) ||
            safeName is "." or ".." ||
            Path.IsPathRooted(safeName) ||
            safeName.Contains('/') ||
            safeName.Contains('\\') ||
            safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            safeName.EndsWith('.') ||
            safeName.EndsWith(' ')) {
            return false;
        }

        string fullRoot = Path.GetFullPath(rootDir);
        if (IsReparsePointOrLink(fullRoot)) return false;

        string candidate = Path.GetFullPath(Path.Combine(fullRoot, safeName));
        if (!FileHelper.IsInDirectory(candidate, fullRoot) || FileHelper.IsPathEquivalent(candidate, fullRoot)) {
            return false;
        }

        if (IsReparsePointOrLink(candidate)) return false;

        fullPath = candidate;
        return true;
    }

    static bool IsReparsePointOrLink(FileSystemInfo info) =>
        info.LinkTarget is not null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0);

    static bool IsReparsePointOrLink(string path) {
        if (DeploymentFileHelper.LinkTarget(path) is not null) return true;
        if (Directory.Exists(path)) return (new DirectoryInfo(path).Attributes & FileAttributes.ReparsePoint) != 0;
        if (File.Exists(path)) return (new FileInfo(path).Attributes & FileAttributes.ReparsePoint) != 0;
        return false;
    }

    static bool HasLinkOrReparsePointAtOrAbove(string path, string rootDir) {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        string? current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

        while (current is not null) {
            if (IsReparsePointOrLink(current)) return true;
            if (FileHelper.IsPathEquivalent(current, fullRoot)) return false;
            if (!FileHelper.IsInDirectory(current, fullRoot)) return true;
            current = Path.GetDirectoryName(current);
        }

        return true;
    }

    static void EnsureRealDirectoryChain(string rootDir, string targetDir) {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDir));
        string fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDir));

        if (!FileHelper.IsPathEquivalent(fullTarget, fullRoot) && !FileHelper.IsInDirectory(fullTarget, fullRoot)) {
            throw new InvalidDataException($"目标路径超出允许范围: {fullTarget}");
        }

        if (IsReparsePointOrLink(fullRoot)) {
            throw new InvalidDataException($"目标根目录不允许为符号链接或重解析点: {fullRoot}");
        }

        if (!Directory.Exists(fullRoot)) {
            Directory.CreateDirectory(fullRoot);
        }

        if (FileHelper.IsPathEquivalent(fullTarget, fullRoot)) return;

        string relative = Path.GetRelativePath(fullRoot, fullTarget);
        string current = fullRoot;
        foreach (string segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)) {
            current = Path.Combine(current, segment);
            if (!FileHelper.IsInDirectory(current, fullRoot)) {
                throw new InvalidDataException($"目标路径超出允许范围: {current}");
            }
            if (IsReparsePointOrLink(current)) {
                throw new InvalidDataException($"目标祖先目录不允许为符号链接或重解析点: {current}");
            }
            if (File.Exists(current)) {
                throw new InvalidDataException($"目标目录路径被文件占用: {current}");
            }
            if (!Directory.Exists(current)) {
                Directory.CreateDirectory(current);
            }
        }
    }

    static int PropagateImportChangesToBuild(
        string key,
        string importDir,
        IReadOnlyList<string> changedRelativePaths,
        IReadOnlyList<string> deletedRelativePaths) {
        if (changedRelativePaths.Count == 0 && deletedRelativePaths.Count == 0) return 0;

        string buildDir = PathDef.Default.DirectoryOfBuild(key);
        if (!Directory.Exists(buildDir) || IsReparsePointOrLink(buildDir)) return 0;
        if (!ProjectionManifestHelper.HasImportManifest(key)) return 0;

        HashSet<string> oldImportPaths = new(FileHelper.PathComparer);
        try {
            ImportProjectionManifest importManifest = ProjectionManifestHelper.ReadImport(key);
            foreach (string entry in importManifest.Files) {
                oldImportPaths.Add(ProjectionManifestHelper.ResolveStoredPath(buildDir, entry));
            }
        } catch {
            return 0;
        }
        if (oldImportPaths.Count == 0) return 0;

        string persistDir = PathDef.Default.DirectoryOfPersist(key);
        HashSet<string> oldPersistPaths = new(FileHelper.PathComparer);
        try {
            PersistProjectionManifest persistManifest = ProjectionManifestHelper.ReadPersist(key);
            foreach (PersistProjectionManifest.FileEntry entry in persistManifest.Files) {
                oldPersistPaths.Add(ProjectionManifestHelper.ResolveStoredPath(buildDir, entry.Path));
            }
        } catch {
            // 若 persist 清单不存在或不可读，下方仍通过符号链接和 persist 源目录检查保护
        }

        int updated = 0;
        foreach (string rel in changedRelativePaths) {
            if (!TryResolveSafeBuildTarget(buildDir, persistDir, oldPersistPaths, rel, out string live)) continue;
            if (!oldImportPaths.Contains(live) || !File.Exists(live)) continue;
            string importFile = Path.Combine(importDir, rel);
            if (!File.Exists(importFile)) continue;

            File.Copy(importFile, live, true);
            try {
                File.SetLastWriteTimeUtc(live, File.GetLastWriteTimeUtc(importFile));
            } catch {
                // 部分文件系统不支持修改时间戳时忽略
            }
            updated++;
        }

        foreach (string rel in deletedRelativePaths) {
            if (!TryResolveSafeBuildTarget(buildDir, persistDir, oldPersistPaths, rel, out string live)) continue;
            if (!oldImportPaths.Contains(live) || !File.Exists(live)) continue;

            File.Delete(live);
            DeploymentFileHelper.TrimEmptyParents(buildDir, Path.GetDirectoryName(live));
            updated++;
        }

        return updated;
    }

    static bool TryResolveSafeBuildTarget(
        string buildDir,
        string persistDir,
        HashSet<string> oldPersistPaths,
        string relativePath,
        out string livePath) {
        livePath = string.Empty;
        if (DeploymentFileHelper.IsOsMetadataFile(Path.GetFileName(relativePath))) return false;

        string stored = relativePath.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');
        try {
            livePath = ProjectionManifestHelper.ResolveStoredPath(buildDir, stored);
        } catch {
            return false;
        }

        if (ProjectionManifestHelper.IsReservedProjectionPath(buildDir, livePath)) return false;
        if (HasLinkOrReparsePointAtOrAbove(livePath, buildDir)) return false;
        if (oldPersistPaths.Contains(livePath)) return false;
        if (IsCoveredByPersistSource(persistDir, relativePath)) return false;
        return true;
    }

    static bool IsCoveredByPersistSource(string persistDir, string relativePath) {
        if (!Directory.Exists(persistDir)) return false;

        string candidate = Path.Combine(persistDir, relativePath);
        if (File.Exists(candidate)) return true;

        string fullPersist = Path.GetFullPath(persistDir);
        string? current = Path.GetDirectoryName(Path.GetFullPath(candidate));
        while (current is not null && FileHelper.IsInDirectory(current, fullPersist)) {
            if (File.Exists(Path.Combine(current, ".keep"))) return true;
            current = Path.GetDirectoryName(current);
        }

        return false;
    }

    static void EnsureNoNestedReparsePoints(string rootDir, string roleLabel = "目标") {
        string fullRoot = Path.GetFullPath(rootDir);
        if (IsReparsePointOrLink(fullRoot)) {
            throw new InvalidDataException($"{roleLabel}根目录不允许为符号链接或重解析点: {fullRoot}");
        }

        if (!Directory.Exists(fullRoot)) return;

        Stack<DirectoryInfo> pending = new();
        pending.Push(new DirectoryInfo(fullRoot));
        while (pending.TryPop(out DirectoryInfo? dir)) {
            foreach (FileSystemInfo entry in dir.EnumerateFileSystemInfos()) {
                if (IsReparsePointOrLink(entry)) {
                    throw new InvalidDataException($"{roleLabel}目录内不允许存在符号链接或重解析点: {entry.FullName}");
                }

                if (entry is DirectoryInfo subDir) {
                    pending.Push(subDir);
                }
            }
        }
    }

    static MirrorStats MirrorDirectory(
        string srcDir,
        string destDir,
        bool deleteStale,
        IReadOnlyCollection<string>? preserveFileNames = null,
        List<string>? changedSink = null,
        List<string>? deletedSink = null) {
        string fullSrcRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(srcDir));
        string fullDestRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destDir));

        if (File.Exists(fullDestRoot)) {
            throw new InvalidDataException($"目标目录路径被文件占用: {fullDestRoot}");
        }

        // 先对源子树和目标子树做完整非跟随预检，存在任何符号链接/junction 时直接拒绝，不产生任何半写状态。
        EnsureNoNestedReparsePoints(fullSrcRoot, "源");
        EnsureNoNestedReparsePoints(fullDestRoot, "目标");
        EnsureRealDirectoryChain(fullDestRoot, fullDestRoot);

        int copied = 0, skipped = 0, deleted = 0;
        HashSet<string> sourceRelFiles = new(FileHelper.PathComparer);
        List<string> changedRelFiles = changedSink ?? [];
        List<string> deletedRelFiles = deletedSink ?? [];
        HashSet<string>? preserveSet = preserveFileNames != null
            ? new HashSet<string>(preserveFileNames, StringComparer.OrdinalIgnoreCase)
            : null;

        Stack<DirectoryInfo> srcPending = new();
        srcPending.Push(new DirectoryInfo(fullSrcRoot));
        while (srcPending.TryPop(out DirectoryInfo? curSrcDir)) {
            foreach (FileSystemInfo entry in curSrcDir.EnumerateFileSystemInfos()) {
                if (IsReparsePointOrLink(entry)) {
                    throw new InvalidDataException($"源目录内不允许包含符号链接或重解析点: {entry.FullName}");
                }

                if (entry is DirectoryInfo subSrcDir) {
                    srcPending.Push(subSrcDir);
                    continue;
                }

                if (entry is not FileInfo srcFileInfo) continue;

                string rel = Path.GetRelativePath(fullSrcRoot, srcFileInfo.FullName);
                sourceRelFiles.Add(rel);

                string destFile = Path.GetFullPath(Path.Combine(fullDestRoot, rel));
                if (!FileHelper.IsInDirectory(destFile, fullDestRoot)) {
                    throw new InvalidDataException($"目标文件路径超出允许范围: {destFile}");
                }

                string? parent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrEmpty(parent)) {
                    EnsureRealDirectoryChain(fullDestRoot, parent);
                }

                if (CopyFileIfChanged(srcFileInfo.FullName, destFile)) {
                    copied++;
                    changedRelFiles.Add(rel);
                } else {
                    skipped++;
                }
            }
        }

        if (deleteStale) {
            List<(FileInfo Info, string Rel)> filesToDelete = [];
            List<DirectoryInfo> visitedSubDirs = [];
            Stack<DirectoryInfo> destPending = new();
            destPending.Push(new DirectoryInfo(fullDestRoot));

            while (destPending.TryPop(out DirectoryInfo? curDestDir)) {
                foreach (FileSystemInfo entry in curDestDir.EnumerateFileSystemInfos()) {
                    if (IsReparsePointOrLink(entry)) {
                        throw new InvalidDataException($"目标目录内不允许存在符号链接或重解析点: {entry.FullName}");
                    }

                    if (entry is DirectoryInfo subDestDir) {
                        visitedSubDirs.Add(subDestDir);
                        destPending.Push(subDestDir);
                        continue;
                    }

                    if (entry is not FileInfo destFileInfo) continue;

                    string rel = Path.GetRelativePath(fullDestRoot, destFileInfo.FullName);
                    if (sourceRelFiles.Contains(rel)) continue;
                    if (preserveSet != null && preserveSet.Contains(destFileInfo.Name)) continue;

                    filesToDelete.Add((destFileInfo, rel));
                }
            }

            foreach ((FileInfo destFileInfo, string rel) in filesToDelete) {
                File.Delete(destFileInfo.FullName);
                deletedRelFiles.Add(rel);
                deleted++;
            }

            foreach (DirectoryInfo dir in visitedSubDirs.OrderByDescending(static d => d.FullName.Length)) {
                if (Directory.Exists(dir.FullName) && !dir.EnumerateFileSystemInfos().Any()) {
                    Directory.Delete(dir.FullName, false);
                }
            }
        }

        return new MirrorStats(copied, skipped, deleted, changedRelFiles, deletedRelFiles);
    }

    static bool CopyFileIfChanged(string srcFile, string destFile) {
        if (IsReparsePointOrLink(srcFile)) {
            throw new InvalidDataException($"源文件不允许为符号链接或重解析点: {srcFile}");
        }
        if (IsReparsePointOrLink(destFile)) {
            throw new InvalidDataException($"目标文件不允许为符号链接或重解析点: {destFile}");
        }

        FileInfo srcInfo = new(srcFile);
        if (File.Exists(destFile)) {
            FileInfo destInfo = new(destFile);
            if (srcInfo.Length == destInfo.Length && FilesHaveEqualContent(srcFile, destFile)) {
                return false;
            }
        }

        File.Copy(srcFile, destFile, true);
        try {
            File.SetLastWriteTimeUtc(destFile, srcInfo.LastWriteTimeUtc);
        } catch {
            // 部分文件系统不支持修改时间戳时忽略
        }

        return true;
    }

    static bool FilesHaveEqualContent(string leftPath, string rightPath) {
        const int bufferSize = 64 * 1024;
        using FileStream left = new(leftPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan);
        using FileStream right = new(rightPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan);

        if (left.Length != right.Length) return false;

        byte[] leftBuffer = new byte[bufferSize];
        byte[] rightBuffer = new byte[bufferSize];
        long remaining = left.Length;

        while (remaining > 0) {
            int toRead = (int)Math.Min(bufferSize, remaining);
            left.ReadExactly(leftBuffer.AsSpan(0, toRead));
            right.ReadExactly(rightBuffer.AsSpan(0, toRead));
            if (!leftBuffer.AsSpan(0, toRead).SequenceEqual(rightBuffer.AsSpan(0, toRead))) {
                return false;
            }
            remaining -= toRead;
        }

        return true;
    }
}
