# Source Backport agent access

Use the CLI or MCP for backend work. Neither entry point opens a desktop window.
They share tool discovery, validation, jobs, settings, assets, and outputs with
the desktop. This is native C#/.NET access to V4; it does not invoke the older
Python applications or provide their unimplemented conversion pipelines.

## Build and start

From the repository root:

```powershell
& .\v4\Build.ps1 -AgentsOnly
& .\v4\Backport.cmd status
& .\v4\Backport.cmd list
& .\v4\Backport.cmd describe hotspot/generate
```

The wrappers build missing executables on first use. Rebuild after editing source;
an existing executable is reused for fast subsequent calls. For the lowest startup
overhead, call `v4/src/Kit.Cli/bin/Release/net10.0-windows/s2kit.exe` directly.
The desktop launcher builds both agent entry points as part of its normal build.
MCP alone uses the pinned official `ModelContextProtocol.Core` NuGet package;
the desktop, CLI, core, and included add-ons have no added NuGet dependencies.

## Shared backend and lifecycle

Agent calls connect to the backend serving the selected state directory. If the
updated desktop is open, they use its live queue and services. Otherwise, the
client automatically starts one hidden headless backend. Concurrent clients share
that owner; a state lock prevents duplicate writers. IPC uses a bounded Windows
named pipe restricted to the current Windows user, with no network listener.

The headless process remains available after a CLI command or MCP session ends.
Submitted jobs continue running. `run` waits for completion; Ctrl+C requests job
cancellation and returns exit code 130. For persistent work use `submit`, retain
the returned ID, and poll it. Cancel through `jobs cancel ID` when intended.
Cancelling an MCP wait request only cancels that wait, not the underlying job.

```powershell
& .\v4\Backport.cmd server status
& .\v4\Backport.cmd server stop
```

Stopping is allowed only for an idle headless owner. Active jobs and desktop
owners are refused. Opening the desktop takes over from an idle headless backend,
reloading saved settings and job history. If the headless backend has active work,
finish or cancel it before opening the desktop. The current workspace selection
is session state; recent workspace paths and project markers are persisted.

Backend binaries and add-ons remain loaded until the owner exits. Stop it before
rebuilding; restart the desktop if it owns the backend. An older desktop build
without an agent endpoint produces an actionable error rather than a second
writer. Agent requests are not automatically replayed after a connection failure,
because a submitted mutation may already have happened.

Global `--root V4_FOLDER` and `--state STATE_FOLDER` options precede the command.
Use a separate state directory for isolated experiments; the default is `v4/.state`.
Paths supplied to tools, assets, and workspaces should be absolute. Tool calls use
their declared defaults and supplied inputs, without inheriting saved GUI drafts.

## CLI workflow

```powershell
& .\v4\Backport.cmd validate hotspot/generate --width 1024 --height 512 --layout trim-124
& .\v4\Backport.cmd submit hotspot/generate --width 1024 --height 512 --layout trim-124
& .\v4\Backport.cmd jobs get JOB_UUID
& .\v4\Backport.cmd jobs wait JOB_UUID --wait-seconds 30
& .\v4\Backport.cmd logs --job-id JOB_UUID --count 50
& .\v4\Backport.cmd artifacts list JOB_UUID
& .\v4\Backport.cmd artifacts read JOB_UUID --path sheet.json --utf8 true
```

Replace `JOB_UUID` with the actual returned ID. `run TOOL` is a submit-and-wait
shortcut. A completed job includes
its summary, result data, artifact references, and any failure message.

Every successful response is JSON on stdout. Errors are `{ "error": { "code",
"message" } }` on stderr. Exit codes are 0 for success, 1 for a failed operation or
job, 2 for invalid input, 3 when `jobs wait` reaches its deadline with work still
active, and 130 for cancellation. `jobs get` reports a snapshot successfully even
when that snapshot describes a failed job; inspect `status` as well as the exit
code. Listings are paged. Log reads cover the bounded live tail, not all disk logs.

`operations` returns all operation names, descriptions, and input schemas. The
generic `call` command can invoke any operation. Use JSON files to avoid shell
quoting issues, especially for nested objects or settings:

```powershell
& .\v4\Backport.cmd call settings.set --json-file request.json
& .\v4\Backport.cmd run hotspot/generate --json-file inputs.json
Get-Content -Raw inputs.json | & .\v4\Backport.cmd validate hotspot/generate --json-file -
```

For example, a `settings.set` request can contain:

```json
{ "key": "runtime", "value": { "workers": 1, "diskCacheMegabytes": 512 } }
```

Use `runtime` and `appearance` for host settings. `tools.vrf` and `tools.studiomdl`
hold the Source2Viewer-CLI and StudioMDL paths the porting tools fall back to;
`tools.ffmpeg` is the ffmpeg the soundscape port decodes sounds with. Use `addon_id` to read or write a
loaded add-on's own settings.
These calls use the same in-memory store as that add-on. Add-on settings may be
read only when a page opens or at startup; the response conservatively marks them
as requiring a restart. Runtime concurrency/cache budgets also require restart.
Appearance changes update the open desktop. Partial appearance objects use the
same defaults as the desktop; supply the full record when preserving every choice.

Other commands include `addons enable|disable ID`, `workspace create|open DIR`,
`workspace get`, `assets providers|list|read`, and `cache stats|clear`. Run `help`
for shortcuts, or inspect `operations` for precise fields and limits.
The Hotspot editor's five supporting operations remain available through CLI/MCP
but have no separate desktop sidebar forms. The host retains asset-provider
operations for future add-ons; `assets providers` is empty in the current
distribution.

## Porting

`porting/models` ports whole models with their materials, `porting/materials`
ports brush materials alone, and `porting/textures` builds materials from a folder of
loose PNG, TGA or JPEG textures grouped by filename (`scan_only` previews the grouping).
Both are long jobs, so use `submit` and poll. Put the inputs in a JSON file; `sources`
takes one entry per line:

```json
{
  "sources": "vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:models/creatures/headcrab_classic/headcrab_classic.vmdl_c",
  "project": "A:/ports/headcrab",
  "namespace": "my_ports/headcrab"
}
```

```powershell
& .\v4\Backport.cmd submit porting/models --json-file inputs.json
& .\v4\Backport.cmd jobs wait JOB_UUID --wait-seconds 300
```

Rerunning a project resumes it: new `sources` join the models it already holds, and
a changed setting reruns only the stages that use it. The forms a run asks for apply
only to the `sources` listed in that run; models the project already holds keep the
forms they were built with, so list one again to change its forms. `plan_only` writes
the stage plan without converting. `regular_variant` (true by default) builds the
regular model. Set it to false to build only the other forms that are on, such as a
static prop alone. The regular model's sources are still converted, because the other
forms are made from them, but its own compile is skipped and its files are not
packaged. A playermodel or door still ships the regular materials, which it uses.
`static_variant` adds a separate `<name>_static` model with its own
`static_resolution`. `skybox_variant` adds a `<name>_skybox` model for the same
models, a collision-free static prop shrunk by `skybox_scale` (the map's `sky_camera`
scale, 16 by default) with its own `skybox_resolution`. Props and static props keep the
source's collision, or get one built from the render mesh when the source has none, up to
`collision_size_limit` units on their longest side (1024 by default, 0 for no limit); longer
ones stay non-solid. `create_playermodels` adds a `<name>_pm` model for humanoid
characters, and skips anything else. `door_variant` adds a `<name>_door` model that
`prop_door_rotating` can operate: hinged at its origin and running along +Y like a stock
door, with Alyx's door handle as the bodygroup that `hardware` 1 shows, the open and locked
clips, and the sounds in its `door_options`. It takes only slabs from a pack that have a
`handle` attachment and two finished sides. `door_sound_prefix` (`hlvr.` by default) goes
before every sound event name in the model. The Model port does not port the sounds: give the
event names in the `door` block of the model's `prop-report.json`, without the prefix, to
`soundscapes/port` as `events`, with the same text as `event_prefix` and with `mono` on, because
Source 1 does not place stereo sounds in the world, and with `one_shot` at `750`, so the movement
loop ends with the swing. `loop_animations` takes sequence names to loop, one per
line or `*`. `source_facing` (off by default) makes static and skybox props face as their source
does; without it studiomdl leaves them a quarter turn from it. `extra_skins` takes `model: skin, skin` lines that add skins copied
from a prop's default materials. `texture_sizes` takes `model: size` or
`model: size, static size` or `model: size, static size, skybox size` lines that
override the texture caps for one model. `animation_list` limits the exported clips to the
names it lists, one per line. `source_script` takes a program on its first line and its
arguments on the lines after; it runs before each model compiles, on a copy of its written
sources in a `_scripted` folder beside them, with that folder added as the last argument,
so a script can add sequences built from the exported clips while the compile keeps its own
finishing passes (physics, LOD vertices). The converter's own files are never edited, so a
resume does not convert the model again. Files the script changed are copied back fresh
before each run, but files it only added stay, so it must cope with finding its own earlier
output. Changing the setting, or any file it names (the script itself), recompiles only. A job that
ends failed may still have produced a package: `project/port-report.md` lists each
stage, and `project/addon/` holds every model that passed. A failed stage for one
model never blocks the others, so read the report as well as the job status. Static
and skybox props exist only for models with no physics or one rigid body, or for jointed
models when `model_type` is `prop`, which freezes them in their bind pose, and
playermodels only for humanoids, and doors only for door slabs. So with `regular_variant` off, other models produce
nothing: the log warns and names each one, and the job fails if no model produced
anything.

`porting/maps` ports a compiled Source 2 map into one VMF and its addon. It runs the Model
port on the map's world meshes and props into `<project>/models`, so rerunning resumes it the
same way. `map` takes the map's pack link, `project` is required, and `gmod_addons` with
`addon_name` installs the result. `skyname`, `sky_folder`, `merge` (addon-shaped folders to
merge in, such as a soundscape port's output) and `particles` (`effect.vpcf=s1_name` overrides)
are optional:

```json
{
  "map": "vpk:steam:546560/game/hlvr/maps/startup.vpk:maps/startup.vmap_c",
  "project": "A:/ports/hla_startup",
  "namespace": "my_ports/hlvr",
  "map_name": "hla_startup"
}
```

`scene_only` keeps only the scene and its lighting (props, lights, cubemaps, fog, ropes and
particles). `solid` (on by default) makes every prop that compiled with collision solid, and
`collision_size_limit` works as in the Model port. Rebuilding the porting add-on makes the Model port redo every model, so set `port_models`
to false to rewrite only the VMF, particles and addon from the models the project already
holds. Read `project/map-report.md` for what was dropped or approximated, and the model project's
`port-report.md` for any model that did not finish; the VMF leaves those out.

## Soundscapes

`soundscapes/list` lists the soundscapes in a pack or folder, and `soundscapes/port`
ports them with their sound events and sounds. Neither has a sidebar form; the
desktop uses **Sounds > Soundscape port**.

```json
{
  "source": "vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:scripts/",
  "soundscapes": "a2_hideout_*",
  "output": "A:/ports/hideout",
  "sound_prefix": "my_ports/hlvr",
  "script_name": "soundscapes_my_map"
}
```

`soundscapes` takes one name per line, with `*` as a wildcard, and soundscapes those
play are ported too. `events` adds sound events no picked soundscape uses.
`port_sounds` set to false writes only the script and the Lua definitions, which
takes seconds and needs no ffmpeg. The job's `soundscape-report.json` lists every
soundscape, sound event, sound and note; read it as well as the job status, because
a sound that could not be decoded is a note, not a failure. See the
[soundscape guide](addons/soundscapes/README.md) for what is translated and how.

## Sounds

`soundscapes/sounds` ports sounds without a soundscape, and has a sidebar form,
**Sounds > Sound port**. Loops become WAV files with loop points and the rest Ogg
Vorbis. With an addon's `sound` folder as the source, the addon as the output and an
empty `sound_prefix`, it optimises the addon in place.

```json
{
  "source": "vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:sounds/",
  "sounds": "ambient/wind/*",
  "output": "A:/ports/wind",
  "sound_prefix": "my_ports/hlvr"
}
```

`format` is `auto`, `wav` or `ogg`. `loop_names` marks loops by file name for sources
without loop points. `references` lists scripts and Lua files whose sound paths are
moved to the new extensions. `move_originals` moves replaced files and duplicates into
the job folder. Read `sound-report.json`: a sound that could not be decoded is a note,
not a failure. See the [sound port guide](addons/soundscapes/README.md#sound-port).

## MCP connection

Build first, then run this to print a ready-to-use stdio server entry with absolute
paths for the current checkout:

```powershell
& .\v4\Get-AgentConfig.ps1
```

Merge its `source-backport` entry into your MCP client's server configuration.
The generated entry uses `dotnet` with the absolute server DLL as an argument,
avoiding Windows client quoting differences for executable paths containing spaces.
`Get-AgentConfig.ps1 -State C:\Scratch\BackportState` selects an isolated backend.
It prints configuration and does not alter other agent settings. The executable
is `v4/src/Kit.Mcp/bin/Release/net10.0-windows/sourcebackport-mcp.exe`, with optional
`--root` and `--state` argument pairs. `Mcp.cmd` is also a stdio launcher; first-use
build output is sent to stderr so stdout contains only protocol messages.

MCP helper names replace operation dots with underscores: `jobs.get` becomes
`jobs_get`, `assets.list` becomes `assets_list`. Each loaded `ITool` also appears
as a typed `run_*` tool. Its stable name includes a short hash of the contribution
ID to prevent collisions. Inspect `tools_list` or `tools_describe` rather than
guessing that name. Adding a tool to an add-on requires no MCP or CLI registration.
Restart the backend after building the add-on, then reconnect or refresh tool
discovery in the MCP client. MCP result data is returned both as structured content
and JSON text for client compatibility.

## Bounds and validation

Inputs reject unknown fields, duplicates, invalid types, and out-of-range values.
Tool values also pass the shared desktop/CLI normalization and choice validation.
Jobs use the existing bounded queue, cancellation, process-tree cleanup, durable
history, and output folders. Backend requests have a 45-second execution deadline;
use jobs for longer work. Up to eight local requests execute concurrently.

Asset-provider lists hold at most 200 entries per page. Reads return at most 64 KiB,
with `nextOffset` and `hasMore` for subsequent chunks. Base64 is authoritative;
optional UTF-8 text can split a multibyte character at a chunk boundary.
Artifact paths are relative to that job's output folder and reject traversal,
links, and alternate stream names. File reads do not open editors or decode assets.
Responses larger than 4 MB return `response_too_large`; request a smaller page or
read an output artifact in chunks. This is a local trusted-user interface, with
the same file and tool access as the desktop, not a sandbox for untrusted add-ons.
