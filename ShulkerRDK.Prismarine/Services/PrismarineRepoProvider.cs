using ShulkerRDK.Prismarine.Shared;
using TridentCore.Core.Services;

namespace ShulkerRDK.Prismarine.Services;

public class PrismarineRepoProvider(string? explicitCurseForgeApiKey = null) : IRepositoryProviderAccessor {
    public IReadOnlyList<IRepositoryProviderAccessor.ProviderProfile> Build() {
        string? apiKey = !string.IsNullOrWhiteSpace(explicitCurseForgeApiKey)
            ? explicitCurseForgeApiKey
            : PrismarineConfig.Instance.CurseForgeApiKey;

        List<IRepositoryProviderAccessor.ProviderProfile> profiles = [
            new IRepositoryProviderAccessor.ProviderProfile(
                "modrinth",
                IRepositoryProviderAccessor.ProviderProfile.DriverType.Modrinth,
                "https://api.modrinth.com",
                null,
                "ShulkerRDK.Prismarine/Trident.Net")
        ];

        if (!string.IsNullOrWhiteSpace(apiKey)) {
            profiles.Add(new IRepositoryProviderAccessor.ProviderProfile(
                "curseforge",
                IRepositoryProviderAccessor.ProviderProfile.DriverType.CurseForge,
                "https://api.curseforge.com",
                ("x-api-key", apiKey.Trim()),
                "ShulkerRDK.Prismarine/Trident.Net"));
        }

        return profiles;
    }

    public IReadOnlyList<IRepositoryProviderAccessor.ProviderCustom> BuildCustom() => [];
}
