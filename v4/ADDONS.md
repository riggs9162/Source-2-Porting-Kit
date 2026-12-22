# Source Backport add-ons

An add-on owns one directory under `v4/addons/`. Keep its manifest, C# project,
UI, processing logic, parsers, assets, and documentation inside that directory.
Only code shared by unrelated add-ons belongs in the host or SDK.

`New-Addon.ps1 -Id my-converter -Name 'My converter' -Category Models` creates a
starter in the requested category. The default category is Materials.

The model follows Helix's directory discovery, metadata, local state, hooks,
registration, and lifecycle. It uses explicit C# contracts instead of Lua globals
or filename realms. Add-ons are trusted local code with the application's full
filesystem/process privileges; assembly isolation is not a security sandbox.

## Folder

```text
addons/my-converter/
  addon.json
  MyConverter.csproj
  Addon.cs
  Tools/
  UI/
  Assets/
  README.md
```

```json
{
  "id": "my-converter",
  "name": "My converter",
  "version": "1.0.0",
  "description": "Converts selected assets.",
  "author": "Your name",
  "apiVersion": 1,
  "assembly": "bin/{configuration}/net10.0/Kit.Addons.MyConverter.dll",
  "entryPoint": "PortingKit.Addons.MyConverter.Addon",
  "project": "MyConverter.csproj",
  "dependencies": []
}
```

IDs use lowercase letters, digits, and hyphens, beginning with a letter. Versions
are numeric .NET versions, for example `1.0.0`. API version 1 is the compatibility
boundary; dependency version ranges are not implemented. Dependencies name other
add-on IDs and load first. Their assemblies remain private; communicate through
host contracts, registered extensions, and typed hooks.

`Build.ps1` finds each immediate add-on directory's manifest and builds its project.
The launcher uses its continue-on-add-on-error mode so a broken add-on cannot
prevent the desktop from opening. A failed build records an ignored error marker
under that add-on's `obj/`; the loader reports the failure and avoids loading a
stale DLL. The next successful build clears the marker.
For a prebuilt distribution, omit `project` and set `assembly` to the DLL's relative
path inside the folder. Include the DLL, `.deps.json`, private dependencies, native
libraries, and runtime assets in that same folder. `{configuration}` resolves to
the host's Debug/Release configuration. Project and entry-assembly paths must stay
inside the owning folder.

## Registration and lifecycle

```csharp
public sealed class Addon : IAddon
{
    public void Initialize(IAddonContext context)
    {
        context.Register<ITool>("convert", new ConversionTool());
        context.Subscribe<WorkspaceChanged>((message, token) =>
        {
            context.Host.Log.Write(LogLevel.Info, context.Manifest.Id,
                $"Workspace: {message.Workspace.Name}");
            return ValueTask.CompletedTask;
        });
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

Registration prefixes every local ID with the add-on ID. The tool above becomes
`my-converter/convert`. Contributions are keyed by interface and full ID; duplicate
registrations fail. Register against the intended contract explicitly, such as
`Register<ITool>` or `Register<IAssetProvider>`.

`context.Settings` stores add-on-local options in `.state/addons/<id>/settings.json`.
`context.DataDirectory` provides persistent local data. `context.Directory` points
to the add-on's read-only source/assets location; initialization must not write
runtime state there. Global settings, cache, jobs, processes, workspaces, and the
extension catalog are available through `context.Host`.

Initialization exceptions roll back that add-on's contributions and hook
subscriptions, dispose the instance, and report Failed in the add-on manager.
Missing, disabled, failed, duplicate, incompatible, and cyclic dependencies do not
prevent independent add-ons from loading. Hooks registered through the context are
automatically removed during cleanup. A handler failure is logged and dispatch
continues to the next handler.

Desktop shutdown disposes the active page, cancels/drains jobs, then releases
add-ons in reverse load order. Each add-on has a collectible AssemblyLoadContext
with private dependency resolution; host contract assemblies are shared to
preserve interface identity. Unloading is cooperative, and references retained
by add-on static state or background threads can delay collection. Enable/disable
and code changes currently apply on restart. There is no live code reload.

## Tools

Implement `ITool` and register a `ToolDefinition` with parameter schemas. The host
generates a native form and exposes the same operation to the CLI. A `Lines`
parameter gives a multi-line text box for pasted lists. Inputs validate before
entering the queue. Unknown keys are rejected. Integer ranges, booleans,
required values, and choices are enforced centrally. Filesystem and format-specific
validation belongs to the tool.

Use **Materials**, **Models**, or **Sounds** as the tool or desktop-page category.
These groups remain visible even when empty. Add Particles when particle tools
are implemented. For operations already covered by a custom editor, set
`ToolDefinition.ShowInDesktop` to `false` to omit their generated sidebar forms.
They remain discoverable and runnable through CLI and MCP. The Hotspot editor
uses this setting for its five supporting operations.

`RunAsync` receives `ToolContext`, normalized `ToolArguments`, and a cancellation
token. Use `context.Report` for progress and `context.Log` for job output. Write
durable results to `context.OutputDirectory` or a user-selected project output,
then return a summary and artifact paths. Large data belongs in files, not in
`ToolResult.Data`, hook messages, or logs.

Check cancellation during loops. Use `context.Host.Processes.RunAsync` for native
programs and inspect their exit codes and produced files. Never construct a shell
command from user inputs. Bound your own internal parallelism; one queued job
must not silently launch dozens of converters.

## Custom desktop pages

Use `Kit.DesktopSdk` only when the tool needs a custom workspace; every `ITool`
already gets a generated form. Set the project target to `net10.0-windows`,
reference the contracts and desktop SDK with `Private="false"`, add
`<PackageReference Include="Avalonia" Version="11.3.9" ExcludeAssets="runtime" />`,
and set `EnableDynamicLoading` to true. The host always supplies its own Avalonia
assemblies, so an add-on page runs on the window's UI framework. The included
Hotspot editor and Soundscape port pages are complete examples.

Implement `IDesktopPage` and register it through the same context:

```csharp
context.Register<IDesktopPage>("editor", new SoundscapePage());
```

The host calls `Create(DesktopContext)` on the UI thread the first time the page
is opened and keeps the returned `Avalonia.Controls.Control` while the window is
open, so switching pages never loses work in progress. A control that implements
`IDisposable` is disposed when the window closes; cancel pending loads and release
subscriptions, cache leases, audio players, and preview resources there. An edit
session that should survive a restart belongs in add-on-owned state.
`DesktopContext.OpenTool` opens another page by id, such as `jobs`.

Keep processing in UI-independent classes inside the same add-on folder. Opening
a page must not decode an entire archive. Use providers, small asset references,
paged metadata, asynchronous loading, and explicit resource ownership.

Build pages from the shared pieces in `Kit`: `Heading`, `Subheading`, `Text`,
`Muted`, `Caption`, `Mono`, `Button`, `Primary`, `Field`, `Section`, `Card`,
`Row`, and `PathBox`. `Kit.Button` also takes an asynchronous action, disables
itself while it runs, and reports a failure in a dialog. `KitDialogs` opens native
file and folder pickers and small confirmation, message, and error dialogs.

Colors and type sizes are shared resources named by `KitKeys`. Bind to them with
`control.Bind(property, KitKeys.Surface)` and an open page follows theme changes
on its own. Custom drawing reads `Kit.Palette` while rendering; subscribe to
`Kit.AppearanceChanged` while attached to the visual tree and invalidate there.
Stock Avalonia controls already follow the palette, accent, font, and text size.

Tool parameters can steer the generated form: `Group` names the section a
parameter appears in, and `Advanced` folds it under **Advanced**. An advanced
parameter with a `Group` folds inside its own section instead. Left unset,
required parameters are **Inputs**, the rest **Options**, and optional lists and
paths whose description starts with "Optional" or "Leave empty" are advanced. A
`Lines` parameter whose description mentions `vpk:` gets buttons to add files,
folders, and entries picked from a game's pack.

`Summary` is a short line shown under the field, and the full `Description` sits
behind a **More** link. `Requires` takes the keys of other parameters, and the field
shows only while at least one of them is on or filled in. An `Integer` or `Choice`
that requires a `Boolean` in the same group is drawn inside that tickbox's tile.

A tool may implement `IToolPreview`, whose
`ToolPreview Preview(ToolArguments arguments)` returns `Text` and `Ready`. `Text` is
the live line beside **Run**, and **Run** stays disabled until `Ready` is true.
Preview runs on every edit, so it must not touch the disk.

## Validation

Every registered `ITool` is automatically available through the CLI and as a
typed MCP tool. Keep computation independent of desktop controls and declare
accurate parameter kinds, ranges, choices, and required fields. Agents call the
same executor through the shared queue; no separate agent registration is needed.
Asset providers are also exposed through paged list and bounded stream reads.
See [AGENT_ACCESS.md](AGENT_ACCESS.md) for discovery, job polling, and configuration.

Build with `Build.ps1`, verify discovery through `s2kit addons`, inspect the schema
with `s2kit describe <addon>/<tool>`, and run a real small input through both the
CLI and desktop. Verify failures and cancellation as well as success. Local test
projects belong in ignored `v4/tests/` and must not be committed.
