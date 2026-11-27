using Avalonia.Controls;

namespace PortingKit.Desktop;

/// <summary>An add-on-owned workspace in the desktop navigation.</summary>
/// <remarks>The host creates the control the first time the page is opened and keeps it while the window is open,
/// so switching pages never loses work in progress. A control that implements <see cref="IDisposable"/> is disposed
/// when the window closes.</remarks>
public interface IDesktopPage
{
    string Name { get; }
    string Category { get; }
    string Description { get; }
    Control Create(DesktopContext context);
}

/// <param name="Host">The shared backend services.</param>
/// <param name="OpenTool">Opens a page by id: a tool id, an add-on page id, or <c>jobs</c>, <c>home</c>, <c>addons</c> or <c>settings</c>.</param>
public sealed record DesktopContext(IHostServices Host, Action<string> OpenTool);
