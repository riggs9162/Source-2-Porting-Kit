# Agent access

Read [AGENT_ACCESS.md](AGENT_ACCESS.md) before operating Source Backport.
Prefer its MCP tools or `Backport.cmd` over desktop automation. Both use the same
backend, settings, add-ons, job queue, and outputs as the desktop application.

Discover capabilities with `Backport.cmd operations` and `Backport.cmd list`.
Describe and validate a tool before submitting unfamiliar inputs. Long jobs should
use `submit`, followed by `jobs get` or `jobs wait`; inspect artifacts and logs to
verify the result. A queued job is not proof of a successful conversion.

Build source changes with `Build.ps1` before running them. `Build.ps1 -AgentsOnly`
builds the headless entry points and add-ons without rebuilding the desktop.
Restart a running backend to load changed binaries; `server stop` refuses to stop
active jobs or close a desktop-owned backend. Do not bypass that check.

Only implemented V4 operations are exposed. Older Python versions are separate
applications. Do not claim their pipelines exist in V4 or silently invoke them.
Add processing features as add-on-owned `ITool` contributions with parameter
schemas; discovery automatically exposes them through both agent interfaces.

Keep validation harnesses and fixtures in ignored `tests/`. Do not commit them.

## Port authentically

Every port must look and behave as close to the Source 2 original as Source 1
allows. This is the standing default, not something to be asked for each time.

- Read the source material's real values. Decompile the `.vmat` and carry over
  every authored flag and parameter that has a Source 1 equivalent, using the
  authored number, never a generic default (alpha-test thresholds, two-sided
  rendering, tint, self-illumination, wrap lighting, wind sway and so on).
- When Source 1 has no exact equivalent, approximate from the authored values
  and say so in the material report. Never drop a parameter silently.
- When the kit cannot translate something yet, fix the kit rather than
  hand-editing its output, so the next port gets it for free.
- Check engine support before relying on a parameter: grep the game's shader
  DLL for the parameter name, and read the Valve Developer Community page.
- Verify in game, not only in files: spawn the result and look at it.

## Default port settings

Use these unless the user says otherwise.

- Half-Life: Alyx assets go to `S:\Garry's Mod Addons\Half-Life Alyx Mounts`
  under the `riggs9162/hlvr` namespace. S: is a failing drive: keep the project
  on A:, and copy only finished `models/` and `materials/` there, serially and
  without overwriting existing files. The Model port's `addon_folder` setting does
  this: set it to that folder instead of `install` with `gmod_addons`.
- Model ports: `regular_variant` on, `resolution` half, `static_variant` on,
  `static_resolution` quarter. The static variant keeps baked normal detail and
  ships no `$bumpmap`, which would break a prop_static's baked lighting.
- Doors: turn `door_variant` on only for the slabs players should open, listed one by one in
  a second run of the same project. The maps' `prop_door_rotating_physics` entities show which
  ones those are. Keep the `hlvr.` sound prefix, because stock Half-Life 2 already owns
  `DoorHandles.Unlocked1`. Their sounds are in the Alyx mounts
  folder and their Lua is in the `hlvr_doors` addon of Garry's Mod.
- The Alyx mounts folder is mounted through `mount.cfg`, and Garry's Mod never runs Lua from a
  mounted folder. Put `lua/` files, such as ported sound events, into an addon under
  `garrysmod/addons` as well, or nothing registers them.
