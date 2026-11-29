using ShulkerRDK.Shared;

namespace ShulkerRDK.Aseprite;

public class Extension : ExtensionBase {
    public Extension() {
        Commands.Add("ase", AsepriteConverter.Command);
        LevitateMethods.Add("ase", AsepriteConverter.Method);
    }
    public override string Id { get => "shulker.ase"; }
    public override string Name { get => "AsepriteExtractor"; }
    public override string Description { get => "用于 Aseprite 格式的自动转化"; }
    public override string Author { get => "LiPolymer"; }
    public override string Version { get => "B0.30"; }
    public override string Link { get => "https://github.com/LiPolymer/ShulkerRDK"; }
    public override string Donating { get => "https://afdian.tv/a/lipolymer"; }
}