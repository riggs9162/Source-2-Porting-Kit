using System.Reflection;
using System.Runtime.Loader;

namespace PortingKit.Core;

/// <summary>Shares host contracts while resolving each add-on's private managed and native dependencies.</summary>
/// <remarks>The desktop SDK and its UI framework are always the host's copies: an add-on page is a control in the
/// host's window, so its Avalonia types must be the ones the window was built with.</remarks>
internal sealed class AddonLoadContext(string path) : AssemblyLoadContext(isCollectible: true)
{
    private static readonly string[] SharedPrefixes = ["Avalonia", "SkiaSharp", "HarfBuzzSharp", "MicroCom."];
    private readonly AssemblyDependencyResolver resolver = new(path);

    private static bool IsShared(string? name) => name is "Kit.Contracts" or "Kit.DesktopSdk" ||
        name is not null && SharedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));

    protected override Assembly? Load(AssemblyName name)
    {
        if (IsShared(name.Name))
            return Default.LoadFromAssemblyName(name);
        var resolved = resolver.ResolveAssemblyToPath(name);
        return resolved is null ? null : LoadFromAssemblyPath(resolved);
    }

    protected override nint LoadUnmanagedDll(string name)
    {
        var resolved = resolver.ResolveUnmanagedDllToPath(name);
        return resolved is null ? 0 : LoadUnmanagedDllFromPath(resolved);
    }
}
