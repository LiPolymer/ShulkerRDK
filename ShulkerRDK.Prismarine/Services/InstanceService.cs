using ShulkerRDK.Prismarine.Shared;
using ShulkerRDK.Shared;
using TridentCore.Abstractions;
using TridentCore.Abstractions.Extensions;
using TridentCore.Abstractions.FileModels;
using TridentCore.Abstractions.Importers;
using TridentCore.Core.Services.Profiles;
using TridentCore.Core.Utilities;

namespace ShulkerRDK.Prismarine.Services;

public static class InstanceService {
    public static bool TryCanonicalizeKey(string? rawKey, out string canonicalKey) {
        canonicalKey = string.Empty;
        if (string.IsNullOrWhiteSpace(rawKey)) return false;

        string trimmed = rawKey.Trim();
        if (trimmed is "." or "..") return false;

        string sanitized = FileHelper.Sanitize(trimmed).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(sanitized)) return false;
        if (sanitized == "_" && !trimmed.Contains('_')) return false;

        canonicalKey = sanitized;
        return true;
    }

    public static bool TryResolveKey(string? key, out string canonicalKey, IChainedLikeTerminal? ct = null) {
        if (key is null) {
            string defaultKey = PrismarineConfig.Instance.DefaultInstance;
            if (TryCanonicalizeKey(defaultKey, out canonicalKey)) return true;
            canonicalKey = "dev";
            return true;
        }

        if (TryCanonicalizeKey(key, out canonicalKey)) return true;

        ct?.WriteLine($"&c无效的实例标识&8[&c{SanitizeForTerminal(key)}&8]", Terminal.MessageType.Error);
        return false;
    }

    public static bool Exists(string? key) =>
        TryResolveKey(key, out string canonical) && TridentServices.ProfileManager.TryGetImmutable(canonical, out _);

    public static bool IsRunning(string? key) =>
        TryResolveKey(key, out string canonical) && TridentServices.InstanceManager.IsInUse(canonical);

    public static string? GetDirectory(string kind, string? key) {
        if (!TryResolveKey(key, out string canonical)) return null;
        string? path = kind.ToLowerInvariant() switch {
            "home" => PathDef.Default.DirectoryOfHome(canonical),
            "build" => PathDef.Default.DirectoryOfBuild(canonical),
            "import" => PathDef.Default.DirectoryOfImport(canonical),
            "persist" => PathDef.Default.DirectoryOfPersist(canonical),
            "rp" or "resourcepacks" => Path.Combine(PathDef.Default.DirectoryOfBuild(canonical), "resourcepacks"),
            "mods" => Path.Combine(PathDef.Default.DirectoryOfBuild(canonical), "mods"),
            _ => null
        };
        return path != null ? Path.GetFullPath(path) : null;
    }

    public static string? Create(
        string key,
        string? mcVersion,
        string? loaderInput,
        string? displayName,
        IChainedLikeTerminal ct) {
        if (!TryCanonicalizeKey(key, out string canonicalKey)) {
            ct.WriteLine($"&c无效的实例标识&8[&c{SanitizeForTerminal(key)}&8]", Terminal.MessageType.Error);
            return null;
        }

        if (Exists(canonicalKey)) {
            ct.WriteLine($"&c实例已存在&8[&7{canonicalKey}&8]", Terminal.MessageType.Error);
            return null;
        }

        Profile.Rice setup;
        string name;
        string? effectiveLoader;

        if (string.IsNullOrWhiteSpace(mcVersion)) {
            Profile template;
            try {
                template = PrismarineContext.LoadProfile();
            } catch (Exception ex) {
                ct.WriteLine($"&c加载模板档案失败&8[&c{SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
                return null;
            }

            setup = template.Setup.Clone();
            effectiveLoader = loaderInput ?? template.Setup.Loader;
            name = !string.IsNullOrWhiteSpace(displayName)
                ? displayName
                : (!string.IsNullOrWhiteSpace(template.Name) ? template.Name : canonicalKey);
        } else {
            setup = new Profile.Rice { Version = mcVersion.Trim() };
            effectiveLoader = loaderInput;
            name = !string.IsNullOrWhiteSpace(displayName) ? displayName : canonicalKey;
        }

        string? resolvedLoader;
        try {
            resolvedLoader = LoaderResolver.ResolveToLurlAsync(effectiveLoader, setup.Version).GetAwaiter().GetResult();
        } catch (Exception ex) {
            ct.WriteLine($"&c加载器解析失败&8[&c{SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return null;
        }

        setup.Loader = resolvedLoader;

        Profile profile = new() {
            Name = name,
            Setup = setup
        };

        using ReservedKey reserved = TridentServices.ProfileManager.RequestKey(canonicalKey);
        string actualKey = reserved.Key;
        TridentServices.ProfileManager.Add(reserved, profile);

        if (!string.Equals(actualKey, key.Trim(), StringComparison.Ordinal)) {
            ct.WriteLine($"&e实例标识已规范化&8[&7{key.Trim()} &8→ &b{actualKey}&8]", Terminal.MessageType.Warn);
        }

        ct.WriteLine(
            $"&a已创建实例 &8[&b{actualKey}&8] &7MC &b{profile.Setup.Version} &8/ &b{LoaderResolver.FormatDisplay(profile.Setup.Loader)}");
        return actualKey;
    }

    public static string? Ensure(
        string? key,
        string? mcVersion,
        string? loaderInput,
        IChainedLikeTerminal ct) {
        if (!TryResolveKey(key, out string canonicalKey, ct)) {
            return null;
        }

        if (Exists(canonicalKey)) {
            ct.WriteLine($"&7实例已就绪 &8[&b{canonicalKey}&8]");
            return canonicalKey;
        }

        return Create(canonicalKey, mcVersion, loaderInput, null, ct);
    }

    public static string? ImportPack(string packFile, string? key, IChainedLikeTerminal ct) {
        string? explicitCanonicalKey = null;
        if (key is not null) {
            if (!TryCanonicalizeKey(key, out string parsedKey)) {
                ct.WriteLine($"&c无效的实例标识&8[&c{SanitizeForTerminal(key)}&8]", Terminal.MessageType.Error);
                return null;
            }
            explicitCanonicalKey = parsedKey;
        }

        string sourcePath = Path.GetFullPath(packFile);
        if (!File.Exists(sourcePath)) {
            ct.WriteLine($"&c整合包文件不存在&8[&7{sourcePath}&8]", Terminal.MessageType.Error);
            return null;
        }

        ct.WriteLine($"&7正在导入整合包 &8[&b{Path.GetFileName(sourcePath)}&8]...");

        try {
            using FileStream fileStream = new(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using CompressedProfilePack pack = new(fileStream);
            ImportedProfileContainer container = TridentServices.ImporterAgent.ImportAsync(pack).GetAwaiter().GetResult();

            string requestedKey = explicitCanonicalKey
                ?? (!string.IsNullOrWhiteSpace(container.Profile.Name)
                    ? container.Profile.Name
                    : Path.GetFileNameWithoutExtension(sourcePath));

            using ReservedKey reserved = TridentServices.ProfileManager.RequestKey(requestedKey);
            string actualKey = reserved.Key;

            TridentServices.ImporterAgent.ExtractFilesAsync(actualKey, container, pack).GetAwaiter().GetResult();
            TridentServices.ProfileManager.Add(reserved, container.Profile);

            if (key is not null && !string.Equals(actualKey, key.Trim(), StringComparison.Ordinal)) {
                ct.WriteLine($"&e实例标识已规范化&8[&7{key.Trim()} &8→ &b{actualKey}&8]", Terminal.MessageType.Warn);
            }

            ct.WriteLine(
                $"&a导入完成 &8[&b{actualKey}&8] &7{container.Profile.Name} &8(&b{container.Profile.Setup.Version} &8/ &b{LoaderResolver.FormatDisplay(container.Profile.Setup.Loader)}&8)");
            return actualKey;
        } catch (Exception ex) {
            ct.WriteLine($"&c导入失败&8[&c{SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return null;
        }
    }

    public static bool Reset(string? key, IChainedLikeTerminal ct) {
        if (!TryResolveKey(key, out string canonicalKey, ct)) return false;
        key = canonicalKey;
        if (!Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        if (IsRunning(key)) {
            ct.WriteLine($"&c实例正在运行或部署中, 无法重置&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        string buildDir = PathDef.Default.DirectoryOfBuild(key);
        string lockFile = PathDef.Default.FileOfLockData(key);
        int cleaned = 0;

        try {
            if (Directory.Exists(buildDir)) {
                Directory.Delete(buildDir, true);
                cleaned++;
            }

            if (File.Exists(lockFile)) {
                File.Delete(lockFile);
                cleaned++;
            }
        } catch (Exception ex) {
            ct.WriteLine($"&c重置失败&8[&c{SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return false;
        }

        ct.WriteLine(cleaned > 0
            ? $"&a已重置实例构建与锁定数据 &8[&b{key}&8]"
            : $"&7实例无需要清理的构建文件 &8[&b{key}&8]");
        return true;
    }

    public static bool Delete(string key, IChainedLikeTerminal ct) {
        if (!TryCanonicalizeKey(key, out string canonicalKey)) {
            ct.WriteLine($"&c无效的实例标识&8[&c{SanitizeForTerminal(key)}&8]", Terminal.MessageType.Error);
            return false;
        }
        key = canonicalKey;
        if (!Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        if (IsRunning(key)) {
            ct.WriteLine($"&c实例正在运行或部署中, 无法删除&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        try {
            string bomb = PathDef.Default.FileOfBomb(key);
            string? bombDir = Path.GetDirectoryName(bomb);
            if (!string.IsNullOrEmpty(bombDir)) Directory.CreateDirectory(bombDir);
            File.WriteAllText(bomb, "delete requested by ShulkerRDK.Prismarine");

            TridentServices.ProfileManager.Remove(key);

            string homeDir = PathDef.Default.DirectoryOfHome(key);
            if (Directory.Exists(homeDir)) {
                try {
                    Directory.Delete(homeDir, true);
                } catch {
                    // 文件被占用时保留 bomb 标记，Trident 下次初始化会自动清理
                }
            }

            ct.WriteLine($"&a已删除实例 &8[&b{key}&8]");
            return true;
        } catch (Exception ex) {
            ct.WriteLine($"&c删除失败&8[&c{SanitizeForTerminal(ex.Message)}&8]", Terminal.MessageType.Error);
            return false;
        }
    }

    public static void ListInstances(IChainedLikeTerminal ct) {
        List<(string Key, Profile Profile)> profiles = TridentServices.ProfileManager.Profiles
            .OrderBy(static x => x.Item1, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (profiles.Count == 0) {
            ct.WriteLine($"&7暂无实例 &8(数据目录: &7{TridentServices.TridentHomePath}&8)");
            return;
        }

        string defaultKey = PrismarineConfig.Instance.DefaultInstance;
        ct.WriteLine($"&7实例列表 &8(&b{profiles.Count}&8) &8[&7默认: &b{defaultKey}&8]:");
        foreach ((string key, Profile profile) in profiles) {
            string marker = string.Equals(key, defaultKey, StringComparison.OrdinalIgnoreCase) ? "&b*" : " ";
            string status = IsRunning(key) ? " &a[运行中]" : "";
            string loader = LoaderResolver.FormatDisplay(profile.Setup.Loader);
            ct.WriteLine(
                $"  {marker} &b{key} &8- &7{SanitizeForTerminal(profile.Name)} &8[&7MC &b{profile.Setup.Version} &8/ &b{loader} &8/ &7{profile.Setup.Packages.Count} pkgs&8]{status}");
        }
    }

    public static void ShowInfo(string? key, IChainedLikeTerminal ct) {
        if (!TryResolveKey(key, out string canonicalKey, ct)) return;
        key = canonicalKey;
        if (!Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return;
        }

        Profile profile = TridentServices.ProfileManager.GetImmutable(key);
        bool deployed = File.Exists(PathDef.Default.FileOfLockData(key));
        string state = IsRunning(key)
            ? $"&a运行中 ({TridentServices.InstanceManager.ActivityOf(key)?.Kind})"
            : (deployed ? "&7已部署" : "&e未部署");

        ct.WriteLine($"&7实例详情 &8[&b{key}&8]:");
        ct.WriteLine($"  &8名称:   &7{SanitizeForTerminal(profile.Name)}");
        ct.WriteLine($"  &8版本:   &b{profile.Setup.Version}");
        ct.WriteLine($"  &8加载器: &b{LoaderResolver.FormatDisplay(profile.Setup.Loader)} &8({profile.Setup.Loader ?? "vanilla"})");
        ct.WriteLine($"  &8状态:   {state}");
        ct.WriteLine($"  &8依赖包: &b{profile.Setup.Packages.Count}");
        ct.WriteLine($"  &8主目录: &7{Path.GetFullPath(PathDef.Default.DirectoryOfHome(key))}");
        ct.WriteLine($"  &8构建层: &7{Path.GetFullPath(PathDef.Default.DirectoryOfBuild(key))}");
        ct.WriteLine($"  &8导入层: &7{Path.GetFullPath(PathDef.Default.DirectoryOfImport(key))}");
        ct.WriteLine($"  &8持久层: &7{Path.GetFullPath(PathDef.Default.DirectoryOfPersist(key))}");
    }

    internal static string SanitizeForTerminal(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace('&', '＆');
}
