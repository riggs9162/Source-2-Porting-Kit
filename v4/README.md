# Source Backport (V4)

**Source 2 → Source 1 asset porting.**

Source Backport is the V4 Windows desktop application built with C# and .NET 10. It has its own
backend and directory-based add-ons. It does not load the Python applications.

V4 is a small set of tools for moving Half-Life: Alyx and other Source 2 assets
into Source 1 games such as Garry's Mod. **Home** shows every tool as a tile, what
still needs setting up, and the latest jobs. The sidebar groups the tools under
**Maps**, **Materials**, **Models**, and **Sounds**:

- **Maps > Map port** turns a compiled Source 2 map into one VMF and the addon it needs.
- **Models > Model port** turns Source 2 models into a compiled, verified addon.
- **Materials > Material port** ports brush materials on their own.
- **Materials > Texture set port** builds materials from loose PNG, TGA or JPEG textures.
- **Materials > Hotspot editor** edits trim-sheet regions.
- **Sounds > Soundscape port** ports soundscapes with their sound events and sounds.
- **Sounds > Sound port** ports sounds on their own: loops as looped WAV, the rest as Ogg Vorbis.

Particles have no tool of their own yet: the Map port converts the particle systems a
map uses.

## Run

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then
double-click `Start.cmd`. It builds the host and discovered add-on projects before
launching the desktop application. Every project builds in one parallel run, and
when no file under `src/` or `addons/` has changed since the last successful build,
the build is skipped entirely. Pass `-Force` to `Build.ps1` to build anyway.
An add-on build failure is shown in the add-on manager while independent add-ons
remain usable. Running `Build.ps1` directly stops at the first build error.

```powershell
.\Build.ps1
.\Start.ps1 -NoBuild
```

The desktop is built with [Avalonia](https://avaloniaui.net/) 11, restored from
NuGet on the first build. The CLI, backend, and porting add-on use only the
libraries shipped with the .NET SDK. The optional MCP entry point uses the pinned
official C# MCP SDK.

Running a tool queues a job and keeps you on its page. The bar at the bottom of the
window follows the running job, or shows the last finished one; click it to open
the job's progress, outputs, and log under **Jobs**. **Edit and run again** there
loads an earlier job's settings back into its tool. Each tool form puts its
required inputs first and folds rarely changed options under **Advanced**; it
remembers what you typed between runs and restarts.

Source lists such as **Models** have **Add from a pack...**, which lists a game's
`_dir.vpk` and adds the picked models, materials, or folders as `vpk:` lines.
Installed Half-Life: Alyx, Counter-Strike 2, Deadlock, Dota 2, and SteamVR Home
packs are offered from your Steam libraries.

Porting also needs external programs: Source2Viewer-CLI to read Source 2 assets,
StudioMDL to compile models, and ffmpeg to decode sounds. Set their paths once under
**Settings**, or press **Find programs** there to fill them from PATH and your Steam
libraries. StudioMDL CE works; the game folder holding `gameinfo.txt` is found
beside it automatically.

## Included add-ons

| Folder | Contributions |
| --- | --- |
| `addons/hotspot/` | Native hotspot editor, bounded VTF/image previews, Source 2/Hammer++ rectangle conversion, detection, and VMT linking |
| `addons/porting/` | Native model and material porting: Source 2 Viewer export, SMD/QC sources, physics, VMT/VTF materials, compiling, audits, and addon packaging |
| `addons/soundscapes/` | Soundscape browser and player, Source 2 to Source 1 soundscape conversion, Lua sound event definitions, and looped WAV sounds |

## Port models

Open **Models > Model port** and paste one model per line:

```text
vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:models/creatures/headcrab_classic/headcrab_classic.vmdl_c
```

Exact `.vmdl_c` files, exported `.glb` files and exported folders work too. Choose
a project folder outside the game and a namespace such as `my_addon/props`. The
tool sorts each model into a prop or a ragdoll, then exports it, writes editable
sources, ports its materials, compiles it, audits the result and packages `addon/`
in the project folder. **Install as a new addon in Garry's Mod** then copies the
verified files into your addons folder without touching files the kit does not own.
**Install into an existing addon** writes the port straight into an addon you already
have, such as `S:\Garry's Mod Addons\Half-Life Alyx Mounts`, laid out as it is: no
`s2kit_` folder, no kit files and no new `addon.json` go in, only changed files are
written, and a file the project did not install or that you edited since stops the
install. A namespace ending in a model's own folder uses that folder once, for the
model and its materials: `my_addon/props_combine` with `models/props_combine/foo`
gives `models/my_addon/props_combine/foo.mdl`.

Textures, skins, bodygroups, LODs, animations, attachments, hitboxes and flexes all
come across, and physics stays exact: ragdolls keep the authored convex hulls,
joints, limits and masses, and the compiled `.phy` is rebuilt and checked against
them. What Source 1 cannot represent is listed in the port report. `port-report.md`
records every stage; in-game behaviour is the one thing it cannot check.

Stages are checkpointed. Running the same project again repeats only what failed,
changed or was interrupted, so one bad model never costs the others. Models you add
join the project's existing ones, and a changed setting reruns only the stages that
use it. The forms ticked for a run apply only to the models listed in that run.
Models the project already holds keep the forms they were built with, so
building one new model as a static prop alone does not remove earlier regular
models from the addon. To change an earlier model's forms, list it again. Other
settings still apply to the whole project. Removing a model needs a new project
folder.

Leaving the project folder empty keeps one project per namespace in the kit's own
folder. Namespaces that differ only in slashes and underscores, such as
`my_addon/props/street` and `my_addon/props_street`, get separate projects, so
porting one never moves or removes the other's models.

Projects share their work. A model or material another project already exported is
reused instead of being read from the game again, and identical files, such as the
same texture in several models and in the packaged addon, are stored once as hard
links. Explorer counts each link in full, so judge the space used by the free space
on the drive. **Storage cleanup** (under Models) frees what older projects still
hold: replaced packages, compiler scratch, exports no project uses, and duplicate
files.

The form is grouped into **Models**, **What to build**, **Where it goes**,
**Textures**, **Shape and animation**, and **Tools and performance**. Under **What
to build**, five ticks choose the forms to make: **Regular model**, **Static prop**,
**Skybox prop**, **Working door** and **Playermodel**. Tick any combination, but at least one. Each
form's texture size shows only while its tick is on, and **Skybox prop** also shows
the **Skybox scale**. The line beside **Run** says what the run will build, or what
is still missing.

Turn **Regular model** off to build only the other ticked forms, for example a static
prop alone. The regular model's sources are still converted, because the other forms
are made from them, but its own compile is skipped and its files are not packaged. A
playermodel or door still ships the regular materials, which it uses. With the regular model
off, a model that no ticked form fits produces nothing: the log warns and names each
one, and the job fails if no model produced anything.

**Static prop** adds a separate `<name>_static` model for anything with
no physics or a single rigid body; ragdolls and other articulated models are left
out. Setting the model type to prop takes jointed models too, such as a mattress or
pillow, and freezes them in their bind pose. It compiles with `$staticprop`, bakes normal detail into its base textures and
omits `$bumpmap`, `$normalmap` and `$phong` from every skin, because any one of them
makes the engine discard the vertex lighting VRAD baked. Cubemap reflections,
reflection masks, metal darkening, opacity, tint and emission stay. Its materials
live in their own `<namespace>_static` folder with their own texture size, and a
failed static build never affects the regular model.

**Skybox prop** adds a separate `<name>_skybox` model for the same
models, ready to place in a 3D skybox. It is the static prop shrunk with `$scale` by
the **Skybox scale**, which should match the `scale` on the map's `sky_camera` (16 by
default), so a skybox prop placed in the skybox looks the regular size from the
playable map. It has no collision, never sways in the wind (tree sway moves vertices
by world distances the shrink would exaggerate), and keeps its materials in their own
`<namespace>_skybox` folder at their own texture size, an eighth of native by default.
A failed skybox build never affects the regular or static model.

**Working door** adds a separate `<name>_door` model for Half-Life: Alyx door slabs, ready
for a `prop_door_rotating`. Alyx spawns its door handles from code, so the slab alone has
none; this form fits the same handle to both sides, as the bodygroup that `hardware` 1
shows, with its open and locked animations. The model runs along +Y from its hinge like a
stock door, so it takes the angles of the Alyx door it replaces, while the regular and
static models are turned a quarter from that. One-sided slabs, frames and everything else
are skipped. The door names its sounds with the **Door sound prefix** in front; port those
events with the Soundscape port, using the same prefix and with **Mix the sounds down to
mono** on and **Play loops once, for milliseconds** at `750`. The lever's press is Alyx's own, and its release is slowed down, because Alyx
lets it spring back faster than a Source 1 door can show.

**Playermodel** adds a separate `<name>_pm` model for humanoid characters
and lists it in the player model menu. It sits on the ValveBiped skeleton, with a
`<name>_pm_animations` library retargeted from Garry's Mod's own player animations.
The first run downloads the published animation sources once, and later runs reuse
them. Anything that is not humanoid is skipped, and a failed playermodel never affects
the regular model. **Include source animations** also copies the model's own clips
into it, which is why the same character can compile at 77 KB or 30 MB.

**Loop animations** lists sequences that should play on a loop, one name per line,
whatever their source says; `*` loops every sequence. It applies to every model in
the project that has a sequence of that name.

**Extra skins** adds skins to props, one `model: skin, skin` line per model, for
example `citadel_static: damaged`. A model is named by its file name, or by its path
under `models/` when two share a name. Each new skin starts as copies of the default
skin's materials, named `<material>_<skin>.vmt` beside the originals and drawing the
same textures, so it looks unchanged until you retexture it. The static form gets the
same skins in its own folder. Installing again stops rather than overwrite a copy you
have edited in the addons folder.

**Texture sizes** gives named models their own maximum texture size in place of the
project's, one `model: size` line per model, for example `citadel_static: original`.
A size is 512, 1024, 2048, 4096, `original`, or `half`, `quarter` or `eighth`, which
shrink every texture to that fraction of its own size. One size covers both the model and its static prop; `model: original, 1024` sets them
apart, and a third size, as in `model: original, 1024, 256`, sets its skybox prop. Without
a third size the skybox prop keeps the project's skybox size. Models that share a material need the same size, or packaging stops on the
conflicting files.

## Port maps

Open **Maps > Map port** and paste the map's link, for example
`vpk:steam:546560/game/hlvr/maps/startup.vpk:maps/startup.vmap_c`. The result is one VMF
in `<project>/addon/mapsrc/` and an addon holding everything it uses:

- **World and props.** Source 2 bakes a map's world into triangle meshes, which brushes
  cannot hold, so every world mesh and placed prop becomes a static prop. They go through
  the Model port with static variants at the chosen texture size (1024 by default), so they
  keep VRAD's static prop lighting and reflect the map's cubemaps. Each world mesh gets an
  `info_lighting` at the middle of its geometry so it lights and reflects from where it
  really is. Props Source 2 scales become `prop_dynamic` with `modelscale`, because Garry's
  Mod's static props cannot scale. Light-blocker meshes are left out.
- **Materials.** Every material the map's meshes and props use is exported from the map's
  pack or the game's shared pack into `<project>/map-source/materialsrc`, the Model port's
  material folder for this project.
- **Entities.** Lights keep their colour, brightness (times 255, as the hlvr_skies backport
  worked out), falloff, range and cones. VRAD measures an attenuated light's brightness 100
  units away and Source 2 does not, so linear lights are divided by 100 and quadratic ones by
  10000. `light_ortho` becomes a spot light as wide as its box. Ortho, ambient and fog
  strengths are calibrated against Half-Life: Alyx's own render of its menu scene. Each light
  probe volume becomes an `env_cubemap`, cubemap fog an `env_fog_controller`, sound events
  `ambient_generic`, particle ropes `move_rope` chains, and props, relays, fades, teleports
  and triggers carry over with their connections. Alyx's `point_entity_fader` becomes a
  ramp of Alpha inputs.
- **Particles.** Systems placed with `info_particle_system` are converted into
  `particles/<map>.pcf`, with SpriteCard materials, the map's `maps/<map>_particles.txt`
  manifest and a Lua file that registers and precaches them. Sprite sheets draw one frame,
  and operators Source 1 lacks (curl noise, wind, VR control points) are left out.
- **Sky and sound.** `sky_folder` copies the chosen sky's faces from an addon such as
  hlvr_skies. Soundscapes come from **Sounds > Soundscape port**; give its output folder in
  **Extra content** to merge it in.

A sky shell seals the map around everything placed. A small hidden brush sits under the scene so VRAD
writes lightmaps; without one the map has none, Source keeps it in LDR even with HDR on, and
dynamic props get no world lights. `map-report.md` in the project lists
everything dropped or approximated. Set **Garry's Mod addons folder** to install the addon,
which the compilers need to find the models. Turn on **Scene only** to keep just the scene and its lighting, without logic, sounds,
triggers or scripted props. Turn off **Port the models** to rewrite only the
VMF, particles and addon from the models the project already holds.

## Port materials

Open **Materials > Material port** for materials that belong to brushes and faces,
using `vpk:<vpk path>:<resource>.vmat_c`, a loose material, or an exported folder.
A pack line that names a folder, such as `vpk:<vpk path>:materials/tiles/`, ports
every material under it.
Every material becomes `LightmappedGeneric` with stock surface properties, every
blend layer as its own material, and decals and glass kept. A material with an
authored normal map ships its `$bumpmap`, except on a decal. Brushes get no Phong, because the
brush shader cannot read a Phong exponent texture. Model materials are not ported
here: the Model port builds them with their models. A namespace ending in
the resource's own folder uses that folder once: `my_addon/tiles` with
`materials/tiles/foo` gives `materials/my_addon/tiles/foo`.

Decals and overlays are recognised by their shader, by `F_OVERLAY`, or by their name
when they are see-through, and are blended the way Alyx blends them. Ordinary ones stay
`LightmappedGeneric` with `$translucent`. Mod2x and multiply decals, such as graffiti,
old blood and drips, become `DecalModulate`, with their opacity baked into an
uncompressed colour so no rectangle shows around them. Emissive ones become
`UnlitGeneric` with `$additive`. `$decalscale` gives each decal the world size its
material names, whatever resolution it is ported at. A decal that names none gets a
quarter of a unit for each pixel of the original texture, and the report says so. Decals
ship no `$bumpmap`; their relief is baked lightly into the colour. One whose opacity map
is missing from the pack fails instead of becoming a solid rectangle.

A material Alyx blends by paint, such as `vr_simple_2way_blend` or a blend to a
triplanar layer, also gets `<name>_blend.vmt`, a `WorldVertexTransition` holding both
layers. Put it on a displacement and paint alpha: 0 shows the first layer and 255 the
second, and the Alyx blend mask decides where the edge falls exactly as it does there.
A plain brush cannot be painted, so vbsp shows the first layer on one. `<name>` and
`<name>_layer_b` stay plain materials for the brushes around a blend. Source 1 gives
both layers one set of UVs, so a second layer that tiles faster is repeated inside its
own texture, and one that tiles slower keeps the first layer's scale. Source 2 paints
softness per vertex, while a displacement has only one painted value, so every blend
uses the sharpest softness Alyx allows. With a **Hammer and compile size** the first
layer's colour on a blend stops at that size, because a blend cannot layer a full-size
texture over a small one; its normal map and the second layer keep their resolution.

A layered parallax material, such as `vr_simple_2layer_parallax` or
`vr_simple_3layer_parallax`, ports as one material that combines its layers the way
Alyx's shader does when the surface is seen straight on: the front layer, and the
deeper layers through its holes, with the glow of the deepest layer kept. The depth
between the layers is not reproduced, and a flickering glow uses its average level.

A glowing brush uses `$selfillum` with its glow mask in the base texture's alpha.
LightmappedGeneric ignores `$selfillummask` and has no unlit detail blend in Garry's
Mod, so this is the only way a brush glows in the dark. An additive glow, such as a
light bridge, also gets `$additive`. A transparent brush needs its alpha for opacity,
so its glow is an additive detail layer instead, which only shows where it is lit.

A brush face stores its scale and shifts in texture pixels, so porting at a higher
resolution stretches everything in Hammer and in any new compile. **Hammer and compile
size** fixes that: set it to the size your maps were built with. `$basetexture` stays
the full-resolution colour, and `$basetexturetransform` repeats it as many times as it
is larger than that size (four times for 2048 against 512), so every face keeps its
scale and shifts in Hammer's 3D view and in the game. `$bumptransform` and
`$envmapmasktransform` repeat the other maps to match. Hotspot rectangles drawn by
hand belong at the smaller size. Materials with a ported hotspot sheet ignore this
setting, because map editors fit faces to the sheet without applying the transform.
Decals ignore it too, because their `$decalscale` already gives them their real size.

A material whose `.vmat` names a hotspot sheet (`SubrectDefinition` under
`ToolAttributes`) also gets `<name>.rect` beside its VMT, linked with `%rectanglemap`,
in Hammer++ pixels of the colour texture's own size. Such a material ignores the
Hammer and compile size, so the editor's Fit and the game agree. Game packs leave `.rect` files
out, so the sheet is read from the Workshop Tools content tree, `content\<mod>` beside
the `game\<mod>` folder the material came from. A workshop pack has no such tree; its
materials port without a sheet and the report says so. Every blend layer sampled at the
first layer's scale, and the `_blend` material, get the same sheet. Hammer++ has no
tiling or inset, so those are reported rather than written.

## Build materials from loose textures

Open **Materials > Texture set port** for textures that have no `.vmat` any more,
such as Source 2 textures repainted and exported from Substance Painter. Point it at
the folder; files are grouped by name, so `body_color.png`, `body_normal_directx.png`,
`body_roughness.png`, `body_metal.png`, `body_ao.png` and `body_emissive.png` become
`body.vmt` and its VTFs, built exactly as the Model port builds model materials.
**Material folder** is the folder inside `materials` the VMTs go to and point at, so
set it to the folder the model's `$cdmaterials` names. Subfolders are mirrored below
it. A packed `_orm` map is split into its three channels. When two files claim one
role, such as `_metal` beside `_metallic` after a change of export preset, the newest
one wins and the report names the other. A normal named `_directx` or `_dx` keeps its
green channel; any other normal is flipped from Source 2's convention. Filenames say
nothing about transparency, so it is set once for the whole run. **Scan only** lists
how the files grouped without writing anything.

Reflections on a bumped brush are masked by the normal map's alpha, because the
engine discards `$envmapmask` whenever `$bumpmap` is set. The port bakes the
reflection mask there, and writes a separate `_envmask` file only for materials
without a normal map, which can read it. The mask carries the reflection's strength,
so brush VMTs need no `$envmaptint` or the other envmap controls. Brushes carry no
Phong either: Garry's Mod's brush shader has no exponent texture, so a brush material
ships only its colour, normal map and whatever else it really uses.

Compression moves a nearly flat normal in coarse steps, which breaks reflections on a
smooth surface into square blocks. **Brush normal maps** therefore stay uncompressed.
The default, `half`, stores them at half size down to 512, which takes the same space
as compressed at full size and still bumps well. `full` keeps every pixel at four
times the space, and `compressed` brings the blocks back. Reflections are otherwise as
sharp as the map's cubemaps, because Source 1 has no roughness to blur them.

Open **Materials > Hotspot editor** to edit trim-sheet regions. It supports drawing,
resizing, multi-selection, exact coordinates, undo/redo, grid personalization,
layout presets, region detection, fit previews, and recovery drafts. Its processing
operations are available through the CLI and MCP without separate sidebar forms.
See the [hotspot guide](addons/hotspot/README.md) for formats, shortcuts, and agent examples.

## Port soundscapes

Open **Sounds > Soundscape port** and paste a game's pack into **Source**:

```text
vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:scripts/
```

Every soundscape in the pack is listed at once. Select one to see the sounds it
plays and the script it becomes, and press **Play soundscape** to hear it. Tick the
ones you want, choose an output folder and a sound folder such as `my_name/hlvr`,
and press **Port**.

The output is laid out as a Garry's Mod addon. `scripts/` holds the soundscapes as
Source 1 rules, `lua/autorun/` registers every sound event they use under its
original name, and `sound/<sound folder>/` holds the sounds at the paths the game
keeps them under, as WAV files with their loop points. Name the script
`soundscapes_<map name>` and that map loads it by itself.

Source 1 soundscapes that the game ships are ported too, and rules that are already
Source 1 are kept as written. See the [soundscape guide](addons/soundscapes/README.md)
for how events, volumes, placement and loops are translated, and what Source 1
cannot play.

## Port sounds

**Sounds > Sound port** ports sounds without a soundscape. Paste a pack folder such as
`vpk:...pak01_dir.vpk:sounds/ambient/`, or a folder of loose sounds, and choose the
addon folder to write into. Looping sounds become WAV files with their loop points,
because Source 1 only loops a WAV with a cue point. Everything else becomes Ogg Vorbis
at a tenth of the size. Rates Source 1 cannot play are resampled to 44100 Hz, with the
loop moved to match.

Point it at an addon's own `sound` folder with an empty **Sound folder** to optimise
the addon where it is. Duplicate files keep the lossless copy, **Scripts to update**
points soundscape scripts and Lua files at the new extensions, and **Move replaced
originals** keeps the old files in the job folder. See the
[sound port guide](addons/soundscapes/README.md#sound-port).

## Personalize your workshop

Open **Settings** and use its **Appearance** section. Choose Graphite, Blueprint,
or Paper, then set an accent color, interface font, text size, spacing, and the
workshop name shown on **Home**. The memory readout under the navigation can also
be hidden. Every change applies at once, to the shell and to open add-on pages,
and is saved for the next launch.

Very low-contrast custom accents are adjusted to keep controls readable. The
build/output filenames and add-on IDs retain their V4 names for compatibility with
existing scripts.

The [visual rules](DESIGN.md) describe the identity; the [add-on guide](ADDONS.md)
documents the shared styling API.

## Architecture

```text
v4/
  addons/                   # Independently built, automatically discovered folders
    hotspot/                # Editor, formats, texture previews, and agent operations
    porting/                # Model and material porting
    soundscapes/            # Soundscape browser, conversion, sound events, and the Sound port
  src/
    Kit.Contracts/          # UI-independent add-on, tool, asset, and service APIs
    Kit.Core/               # Loader, jobs, hooks, settings, workspaces, cache, processes
    Kit.DesktopSdk/         # Avalonia page interface, theme resources, controls, and dialogs
    Kit.Desktop/            # Avalonia shell, schema-driven tool forms, jobs, and settings
    Kit.Cli/                # Headless access to the same tools and job queue
    Kit.Mcp/                # Official MCP stdio transport over the shared agent API
  .state/                   # Ignored local settings, cache, logs, job history, outputs
```

The desktop creates an add-on page only when selected and disposes the old page
on navigation. Add-on constructors and initialization should register lightweight
factories; they must not load game libraries or decode assets at startup.

Tools run on a bounded queue away from the UI thread. The default is one worker;
Settings permits up to four. Running executables uses separate argument tokens,
concurrent stdout/stderr drainage, a bounded output tail, optional timeouts, and
process-tree cancellation. Output lines reach a tool whole, because some of them are
data rather than logs. A nonzero exit code is returned to the tool so it
can apply its own tool-specific success criteria.

Settings use serialized, atomic JSON writes. An exclusive state-directory lock
prevents two hosts from overwriting each other's settings and job records. Each
add-on receives its own settings store and data directory.

The job list retains the latest 100 finished records. Jobs left queued/running
after an unclean exit become Interrupted when reopened. Cancellation is
cooperative for C# tools; tools must check their token. External processes are
terminated as a process tree. No automatic retries or silent job resumption occur.
Job output folders are durable and are not deleted when old history records are
pruned. Remove unneeded outputs yourself after reviewing them.

The live log tail holds 500 records; the asynchronous disk log rotates at 4 MB
with three archives. Pending disk log writes are bounded and may drop old entries
under extreme logging pressure. The disk preview cache has a configurable budget
and lease-based eviction: active files remain pinned until their consumers
dispose the lease. This disk budget is not a cap on total application RAM/VRAM.

The host retains asset-provider and preview-session contracts for future add-ons.
No asset browser, asset providers, or utility tools are included.

## Agent access: MCP and CLI

Use [AGENT_ACCESS.md](AGENT_ACCESS.md) for agent workflows, the full operation
catalog, backend lifecycle, and MCP configuration. `Get-AgentConfig.ps1` prints
a ready-to-use stdio server entry for this checkout. New add-on tools appear
automatically in both interfaces.

```powershell
$cli = '.\src\Kit.Cli\bin\Release\net10.0-windows\s2kit.exe'
& $cli list
& $cli addons
& $cli describe hotspot/generate
& $cli run hotspot/generate --width 1024 --height 512 --layout trim-124
& $cli describe porting/models
& $cli jobs
& $cli operations
```

The CLI and MCP share the running desktop's backend. When it is closed, they
automatically start a hidden headless backend that keeps submitted jobs alive
after clients disconnect. The CLI prints JSON; `run` waits and `submit` returns
a job ID immediately. Ctrl+C cancels a job awaited by `run`. Use a separate
`--state` directory before the command for isolated work. The Windows Desktop
runtime is required to resolve add-ons with native UI extensions; their pages
are not created by headless access. `Backport.cmd` and `Mcp.cmd` are launchers.

## Add a tool

```powershell
.\New-Addon.ps1 -Id my-converter -Name 'My converter'
.\Build.ps1
```

Edit the generated folder and restart V4. No central project or sidebar registry
needs editing. Use Materials, Models, or Sounds for its tool category. See
[ADDONS.md](ADDONS.md) for the contract, lifecycle, hooks,
dependency rules, native workspaces, and deployment layout.
