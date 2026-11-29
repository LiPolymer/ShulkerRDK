namespace ShulkerRDK.ResourceMagick.VersionConverter;

internal sealed class MigrationContext(
    PackVfs vfs,
    VersionSpec source,
    VersionSpec target,
    Action<string> warning) {
    public PackVfs Vfs { get; } = vfs;
    public VersionSpec Source { get; } = source;
    public VersionSpec Target { get; } = target;
    public int MinimumSourceProtocol { get; } = source.MinProtocol;
    public int FromProtocol { get; } = source.MaxProtocol;
    public int ToProtocol { get; } = target.MaxProtocol;

    public bool Forward => FromProtocol < ToProtocol
        || (FromProtocol == ToProtocol && Source.Format.CompareTo(Target.Format) < 0);

    public bool Crosses(int boundaryProtocol) => Forward
        ? FromProtocol < boundaryProtocol && ToProtocol >= boundaryProtocol
        : FromProtocol >= boundaryProtocol && ToProtocol < boundaryProtocol;

    public bool Applies(int boundaryProtocol) =>
        Crosses(boundaryProtocol) || (Forward && AmbiguousSourceAt(boundaryProtocol) && ToProtocol >= boundaryProtocol);

    public bool AmbiguousSourceAt(int boundaryProtocol) =>
        MinimumSourceProtocol < boundaryProtocol && FromProtocol >= boundaryProtocol;

    public void Warn(string message) => warning(message);
}

internal interface IMigrationPass {
    string Name { get; }
    bool ShouldRun(MigrationContext ctx);
    void Execute(MigrationContext ctx);
}

internal sealed class DelegateMigrationPass(
    string name,
    Func<MigrationContext, bool> shouldRun,
    Action<MigrationContext> execute) : IMigrationPass {
    public string Name { get; } = name;
    public bool ShouldRun(MigrationContext ctx) => shouldRun(ctx);
    public void Execute(MigrationContext ctx) => execute(ctx);
}

internal static class MigrationPipeline {
    static readonly IMigrationPass[] ForwardPasses = [
        new ResourceRenamePass(),
        ForwardTexturePasses.CompassPass,
        ForwardTexturePasses.OffhandPass,
        new RemoveSpacesPass(),
        new ModelPass(),
        new AnimationMcmetaPass(),
        ForwardTexturePasses.MapIconsPass,
        new OptiFinePropertiesPass(),
        ForwardTexturePasses.WaterPass,
        new BlockStatePass(),
        new LanguagePass(),
        ForwardTexturePasses.ParticlesPass,
        ForwardTexturePasses.PaintingsPass,
        ForwardTexturePasses.MobEffectsPass,
        ForwardTexturePasses.ChestsPass,
        ForwardTexturePasses.GlintPass,
        ConduitParticlePass.ForwardPass,
        ForwardTexturePasses.InventoryPass,
        new BlocksAtlasPass(),
        ForwardTexturePasses.CreativeTabsPass,
        EnchantGlintPathPass.ForwardPass,
        ForwardTexturePasses.WidgetSlidersPass,
        ForwardTexturePasses.TitlePass,
        ForwardTexturePasses.GuiSpritesPass,
        ForwardTexturePasses.ImageFormatsPass,
        ForwardTexturePasses.MapSpritesPass,
        new ArmorEquipmentPass(),
        new PostEffectPass(),
        ForwardTexturePasses.CelestialPass
    ];

    static readonly IMigrationPass[] BackwardPasses = [
        new RejectUnsupportedBackwardsPass(),
        new ResourceRenamePass(),
        new DeleteNewResourcesPass(),
        EnchantGlintPathPass.BackwardPass,
        ConduitParticlePass.BackwardPass,
        BackwardTexturePasses.InventoryPass,
        BackwardTexturePasses.GlintPass,
        BackwardTexturePasses.ChestsPass,
        BackwardTexturePasses.PaintingsPass,
        BackwardTexturePasses.ParticlesPass,
        new LanguagePass(),
        BackwardTexturePasses.MapIconsPass,
        new OptiFinePropertiesPass(),
        BackwardTexturePasses.WaterPass,
        new BlockStatePass(),
        new ModelPass(),
        BackwardTexturePasses.CompassPass
    ];

    public static void Run(MigrationContext ctx) {
        if (ctx.FromProtocol == ctx.ToProtocol && ctx.Source.Format.CompareTo(ctx.Target.Format) == 0) return;
        IMigrationPass[] passes = ctx.Forward ? ForwardPasses : BackwardPasses;
        foreach (IMigrationPass pass in passes) {
            if (pass.ShouldRun(ctx)) {
                pass.Execute(ctx);
            }
        }
    }
}
