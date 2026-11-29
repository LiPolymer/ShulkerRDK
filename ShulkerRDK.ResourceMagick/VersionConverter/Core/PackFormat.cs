using System.Globalization;

namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal readonly record struct PackFormat(int Major, int Minor = 0) : IComparable<PackFormat> {
    public static PackFormat ParseStrictFormat(ReadOnlySpan<char> text) {
        int separator = text.IndexOf('.');
        ReadOnlySpan<char> majorText = separator < 0 ? text : text[..separator];
        ReadOnlySpan<char> minorText = separator < 0 ? "0" : text[(separator + 1)..];
        if (majorText.IsEmpty || minorText.IsEmpty
            || majorText.IndexOfAnyExceptInRange('0', '9') >= 0
            || minorText.IndexOfAnyExceptInRange('0', '9') >= 0
            || !int.TryParse(majorText, NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(minorText, NumberStyles.None, CultureInfo.InvariantCulture, out int minor)) {
            throw new FormatException($"无效的资源包格式 \"{text}\"。请填写 pack_format（如 15 或 69.0）或支持的 Minecraft 游戏版本（如 1.20.1）。");
        }
        return new PackFormat(major, minor);
    }

    public int CompareTo(PackFormat other) {
        int majorComparison = Major.CompareTo(other.Major);
        return majorComparison != 0 ? majorComparison : Minor.CompareTo(other.Minor);
    }

    public override string ToString() {
        return Minor == 0
            ? Major.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");
    }
}

internal readonly record struct VersionSpec(PackFormat Format, int MinProtocol, int MaxProtocol, string? GameVersion = null) {
    public string DisplayLabel => GameVersion is null ? Format.ToString() : $"{GameVersion} ({Format})";
}
