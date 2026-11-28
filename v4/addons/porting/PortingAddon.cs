namespace PortingKit.Addons.Porting;

/// <summary>Registers the Source 2 map, model and material porting tools.</summary>
public sealed class PortingAddon : IAddon
{
    public void Initialize(IAddonContext context)
    {
        context.Register<ITool>("materials", new MaterialPortTool());
        context.Register<ITool>("models", new ModelPortTool());
        context.Register<ITool>("maps", new MapPortTool());
        context.Register<ITool>("textures", new TextureSetPortTool());
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
