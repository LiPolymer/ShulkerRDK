using ShulkerRDK.Shared;
using TridentCore.Abstractions.FileModels;
using TridentCore.Abstractions.Utilities;
using TridentCore.Core.Services.Profiles;
using TridentCore.Pref;

namespace ShulkerRDK.Prismarine.Services;

public static class InstancePackageService {
    public static bool AddPackage(string? key, string pref, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return false;
        key = canonicalKey;
        if (!InstanceService.Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        if (!PackageHelper.TryParse(pref, out _)) {
            ct.WriteLine($"&c无效的包引用&8[&7{pref}&8]", Terminal.MessageType.Error);
            return false;
        }

        string identity = PackageHelper.ExtractProjectIdentityIfValid(pref);
        ProfileGuard guard = TridentServices.ProfileManager.GetMutable(key);
        try {
            Profile.Rice.Entry? existing = guard.Value.Setup.Packages.FirstOrDefault(
                e => string.Equals(PackageHelper.ExtractProjectIdentityIfValid(e.Pref), identity, StringComparison.OrdinalIgnoreCase));

            if (existing != null) {
                if (string.Equals(existing.Pref, pref, StringComparison.Ordinal) && existing.Enabled) {
                    ct.WriteLine($"&7包已存在 &8[&b{pref}&8]");
                    return true;
                }

                existing.Pref = pref;
                existing.Enabled = true;
                ct.WriteLine($"&a已更新包 &8[&b{pref}&8] &7→ &b{key}");
                return true;
            }

            guard.Value.Setup.Packages.Add(new Profile.Rice.Entry {
                Pref = pref,
                Enabled = true
            });
            ct.WriteLine($"&a已添加包 &8[&b{pref}&8] &7→ &b{key}");
            return true;
        } finally {
            guard.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public static bool RemovePackage(string? key, string prefOrId, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return false;
        key = canonicalKey;
        if (!InstanceService.Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return false;
        }

        ProfileGuard guard = TridentServices.ProfileManager.GetMutable(key);
        try {
            string targetIdentity = PackageHelper.ExtractProjectIdentityIfValid(prefOrId);

            List<Profile.Rice.Entry> matched = guard.Value.Setup.Packages.Where(e => {
                if (string.Equals(e.Pref, prefOrId, StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(PackageHelper.ExtractProjectIdentityIfValid(e.Pref), targetIdentity, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (PackageHelper.TryParse(e.Pref, out PackageIdentifier parsed) &&
                    string.Equals(parsed.Identity, prefOrId, StringComparison.OrdinalIgnoreCase))
                    return true;
                return false;
            }).ToList();

            if (matched.Count == 0) {
                ct.WriteLine($"&e未找到匹配的包&8[&7{prefOrId}&8]", Terminal.MessageType.Warn);
                return false;
            }

            foreach (Profile.Rice.Entry entry in matched) {
                guard.Value.Setup.Packages.Remove(entry);
            }

            ct.WriteLine($"&a已移除 &b{matched.Count}&a 个包 &8[&7{string.Join(", ", matched.Select(static x => x.Pref))}&8]");
            return true;
        } finally {
            guard.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public static void ListPackages(string? key, IChainedLikeTerminal ct) {
        if (!InstanceService.TryResolveKey(key, out string canonicalKey, ct)) return;
        key = canonicalKey;
        if (!InstanceService.Exists(key)) {
            ct.WriteLine($"&c实例不存在&8[&7{key}&8]", Terminal.MessageType.Error);
            return;
        }

        Profile profile = TridentServices.ProfileManager.GetImmutable(key);
        IList<Profile.Rice.Entry> packages = profile.Setup.Packages;
        if (packages.Count == 0) {
            ct.WriteLine($"&7实例 &8[&b{key}&8] &7暂无依赖包");
            return;
        }

        ct.WriteLine($"&7实例 &8[&b{key}&8] &7依赖包列表 &8(&b{packages.Count}&8):");
        foreach (Profile.Rice.Entry entry in packages) {
            string state = entry.Enabled ? "&a●" : "&8○";
            string src = string.IsNullOrWhiteSpace(entry.Source) ? "" : $" &8(来源: {entry.Source})";
            ct.WriteLine($"  {state} &7{entry.Pref}{src}");
        }
    }
}
