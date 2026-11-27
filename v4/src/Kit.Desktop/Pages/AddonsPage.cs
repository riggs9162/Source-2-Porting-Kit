using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PortingKit.Core;

namespace PortingKit.Desktop;

/// <summary>Lists the discovered add-ons with their state, and turns them on or off for the next start.</summary>
internal sealed class AddonsPage : UserControl
{
    private readonly KitHost host;

    public AddonsPage(KitHost host)
    {
        this.host = host;
        var stack = new StackPanel { Spacing = 14, Margin = new Thickness(36, 30, 36, 36), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Children.Add(Kit.Heading("Add-ons"));
        stack.Children.Add(Kit.Muted("Each add-on lives in its own folder under addons and is discovered when Source Backport starts. Turning one on or off takes effect at the next start."));
        var enabled = host.Settings.Get<Dictionary<string, bool>>("addons", []);
        foreach (var addon in host.Addons.Snapshot().OrderBy(addon => addon.Name))
            stack.Children.Add(Row(addon, enabled.GetValueOrDefault(addon.Id, true)));
        Content = new ScrollViewer { Content = stack };
    }

    private Control Row(AddonInfo addon, bool enabled)
    {
        var toggle = new ToggleSwitch { IsChecked = enabled, OnContent = "On", OffContent = "Off", VerticalAlignment = VerticalAlignment.Top };
        toggle.IsCheckedChanged += async (_, _) =>
        {
            toggle.IsEnabled = false;
            try
            {
                await host.SetAddonEnabledAsync(addon.Id, toggle.IsChecked == true);
            }
            catch (Exception exception)
            {
                await KitDialogs.ShowErrorAsync(this, exception);
            }
            finally
            {
                toggle.IsEnabled = true;
            }
        };
        var tone = addon.State switch
        {
            AddonState.Loaded => KitKeys.Success,
            AddonState.Failed => KitKeys.Error,
            _ => KitKeys.Muted
        };
        var title = Kit.Row(Kit.Subheading(addon.Name), Kit.Mono(addon.Version), Kit.Text(addon.State.ToString().ToUpperInvariant(), KitKeys.SizeSmall, tone, FontWeight.Bold));
        title.Spacing = 12;
        foreach (var child in title.Children)
            child.VerticalAlignment = VerticalAlignment.Center;
        var text = new StackPanel { Spacing = 6 };
        text.Children.Add(title);
        text.Children.Add(addon.Error is { Length: > 0 } error ? Kit.Text(error, brush: KitKeys.Error) : Kit.Muted(addon.Description));
        var contributions = host.Contributions.GetAll<ITool>().Where(tool => tool.AddonId == addon.Id).Select(tool => tool.Value.Definition.Name)
            .Concat(host.Contributions.GetAll<IDesktopPage>().Where(page => page.AddonId == addon.Id).Select(page => page.Value.Name))
            .Distinct().ToArray();
        if (contributions.Length > 0)
            text.Children.Add(Kit.Muted("Provides: " + string.Join(", ", contributions), KitKeys.SizeSmall));
        text.Children.Add(Kit.Mono(addon.Directory));
        var folder = Kit.Button("Open folder", () => Kit.Reveal(addon.Directory));
        folder.VerticalAlignment = VerticalAlignment.Top;
        var row = new DockPanel();
        DockPanel.SetDock(toggle, Dock.Left);
        toggle.Margin = new Thickness(0, 0, 18, 0);
        row.Children.Add(toggle);
        DockPanel.SetDock(folder, Dock.Right);
        row.Children.Add(folder);
        row.Children.Add(text);
        return Kit.Card(row);
    }
}
