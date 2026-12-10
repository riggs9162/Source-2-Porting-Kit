namespace PortingKit.Addons.Porting;

/// <summary>Registers the Source 2 map, model, material and particle porting tools.</summary>
public sealed class PortingAddon : IAddon
{
    public void Initialize(IAddonContext context)
    {
        context.Register<ITool>("materials", new MaterialPortTool());
        context.Register<ITool>("models", new ModelPortTool());
        context.Register<ITool>("storage", new StorageCleanupTool());
        context.Register<ITool>("maps", new MapPortTool());
        context.Register<ITool>("textures", new TextureSetPortTool());
        context.Register<ITool>("particles", new ParticlePortTool());
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
