using System.Runtime.InteropServices;
using Avalonia;
using PortingKit.Core;
using PortingKit.Core.Automation;

namespace PortingKit.Desktop;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var root = Argument(args, "--root") ?? FindRoot();
        var state = Argument(args, "--state");
        using var instance = new Mutex(true, "Local\\S2KitV4-" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(state ?? Path.Combine(root, ".state")).ToUpperInvariant())))[..20],
            out var first);
        if (!first)
        {
            Alert("Source Backport is already running with this settings directory.", AppIdentity.Name);
            return 1;
        }
        KitHost? host = null;
        try
        {
            host = Task.Run(async () =>
            {
                await AgentClient.ReleaseIdleHeadlessAsync(root, state);
                return await KitHost.OpenAsync(root, state, hostKind: "desktop");
            }).GetAwaiter().GetResult();
            var opened = host;
            AppBuilder.Configure(() => new App(opened)).UseWin32().UseSkia().LogToTrace()
                .StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception exception)
        {
            host?.Log.Write(LogLevel.Error, "desktop", exception.ToString());
            Alert(exception.Message, AppIdentity.Name + " could not start");
            return 1;
        }
        finally
        {
            if (host is not null)
                Task.Run(async () => await host.DisposeAsync()).GetAwaiter().GetResult();
        }
    }

    private static string? Argument(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "addons")))
                return directory.FullName;
        return Environment.CurrentDirectory;
    }

    /// <summary>Reports a failure before the UI framework is running, or after it has stopped.</summary>
    private static void Alert(string message, string title) => MessageBoxW(0, message, title, 0x10);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string caption, uint type);
}
