# Soundscape port

Ports soundscapes from a Source 2 game into a Garry's Mod addon folder. It adds
**Sounds > Soundscape port** to the sidebar, and `soundscapes/list` and
`soundscapes/port` to the CLI and MCP. It also adds **Sounds > Sound port**
(`soundscapes/sounds`), which ports or optimises sounds without a soundscape; see
[Sound port](#sound-port).

One port writes three things:

| Output | Holds |
| --- | --- |
| `scripts/<script name>.txt` | The soundscapes as Source 1 rules |
| `lua/autorun/<lua name>.lua` | A `sound.Add` definition for every sound event they use |
| `sound/<sound folder>/...` | The sounds, as WAV files with their loop points |

## Use it

Paste a source into the **Source** field:

```text
vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:scripts/
```

A pack's `_dir.vpk` path alone, an extracted game folder, and a single soundscape
script work too. The list fills as soon as the text is in. Soundscape scripts are
plain text even inside a pack, so listing them needs no other program. The sound
events load right after; the first time, Source 2 Viewer decompiles them, and the
result is kept until the pack changes.

Select a soundscape to see what it becomes: the sounds it plays, the ported script,
and anything that had to be left out. **Play soundscape** plays the loops at their
volumes and fires the random sounds on their timers. **Play sound**, or a double
click, plays one sound.

Tick the soundscapes to port, choose an output folder and a sound folder such as
`my_name/hlvr`, and press **Port**. The job appears under **Jobs & outputs**.
Soundscapes that a ticked one plays through `playsoundscape` are ported with it.

For sound events that entities play, such as doors, name them under **Extra sound
events** and tick **Mix the sounds down to mono**. Source 1 plays a stereo sound without
placing it in the world. Leave it off for soundscape beds.

A door's movement sound is a loop in Alyx, and it can keep playing after the door has
closed. Set **Play loops once, for milliseconds** to `750`, the time a door takes for a
quarter turn at speed 120, and it is written as a short sound that fades out by itself.

Sounds need ffmpeg, because Half-Life: Alyx stores most of them as MP3. Set its path
under **Settings**, or put it on PATH.

## What a soundscape becomes

Source 2 soundscapes use the same file format as Source 1 but name *sound events*
where Source 1 names files. Valve mix both kinds of rule in one script.

| Source 2 | Source 1 |
| --- | --- |
| An event that plays continuously | One `playlooping` per layer, because Source 1 cannot layer inside a rule |
| An event on a timer, or a burst | One `playrandom` with its takes in `rndwave` |
| A four-channel bed | Its front pair, unless folding is turned off |
| `playsoundscape` | Kept, with the nested soundscape ported too |
| A Source 1 rule | Kept as written |

Volumes multiply down the event graph and by the rule's own volume. Values a rule
sets on its event, such as `random_soundevent_01_timer_min`, replace the event's own.
Pitch and random ranges carry over: Source 2's `pitch = 1.0` with
`pitch_rand_min = -0.1` becomes `"pitch" "90,..."`.

A wave in a Source 1 rule is pointed at its ported copy when the game ships that
sound. A wave the game does not ship is a stock Half-Life 2 sound, so it keeps its
stock path. Sound events do the same: a few still name Half-Life 2 files the game no
longer ships, such as `ambient/wind/wind_snippet1`, and those play from the stock path.

A rule with an `origin` or a `position` always gets a `soundlevel`. Garry's Mod
plays a placed random sound everywhere when it has none.

Source 1 plays a sound file once per soundscape. Alyx often places one humming event
at several lights, so a repeat takes the event's next unused loop, and when none is
left it gets a copy of the file named `<name>_copy2.wav`. Soundscapes that play each
other share the limit while they run together, and the port does not look across them.

## Sound events

Every event a ported soundscape uses, and every child of it, is registered under its
own name with `sound.Add`, so anything that plays the event by name in Source 2 can
play it by name in Garry's Mod. Each definition carries the event's volume, pitch and
random ranges, its files, and a sound level.

An event that plays one sound or picks between takes is defined exactly. An event
that plays several layers at once cannot be one Source 1 sound: its definition plays
the first layer, and the report marks it `combined`. When the layers are the event's
own files, each also gets an exact `<event>.Layer1`, `.Layer2` definition, so Lua can
start them together.

The sound level comes from the event's falloff distances. Source 2 holds full volume
to `volume_falloff_min` and reaches silence at `volume_falloff_max`; Source 1 halves
the volume each time the distance doubles. The level puts Source 1's half volume
midway between the two distances. Beds that are heard everywhere get level 0.

## Sounds

`sounds/ambient/wind.vsnd` becomes `sound/<sound folder>/ambient/wind.wav`: the
`sounds/` folder is replaced by your folder and the rest of the path is kept.

Every sound is written as 16-bit PCM. MP3 audio is cut to the exact sample count the
sound's header gives, and loop points come from the header too, as a cue point and a
sampler chunk. Source 1 only loops a WAV that has them. A looping sound that only
random rules use is written without loop points, because a looping sound in a
`playrandom` never stops.

## Loading the script

Name the script `soundscapes_<map name>` and that map loads it by itself. For any
other name, **Merge into Garry's Mod's soundscape manifest** writes the game's own
manifest with the script added. Only one addon can replace the manifest at a time.

Running a port again replaces the script and the Lua file of the same names, so use
a different name for each set you want to keep.

## What does not carry over

Source 2 mixes sound at run time: volume curves driven by game state, filtering,
occlusion, moving sources and doppler. Source 1 soundscapes have none of that. The
port gives the bed and the placement, so expect to set some levels by ear.

Whether Garry's Mod reads `origin` in a soundscape rule has not been checked in the
game. The Valve wiki lists it for Left 4 Dead and later.

## Sound port

**Sounds > Sound port** writes sounds into an addon's `sound` folder in the smallest
form Source 1 still plays correctly.

| Sound | Written as |
| --- | --- |
| Loops | 16-bit PCM WAV with a cue point and a sampler chunk |
| Plays once | Ogg Vorbis, quality 3, without tags |
| Rate other than 11025, 22050 or 44100 Hz | Resampled to 44100 Hz, with the loop moved to match |
| More than two channels | Its front pair |

A sound loops when its source says so: the loop points in a compiled sound's header,
or the cue point and sampler chunk of a WAV file. Header loops are exact, and MP3 audio
is cut to the header's sample count as in the soundscape port. A loose MP3 or OGG
carries no loop, so **Loop names** marks one by its file name, `*_lp*` by default, and
it loops over the whole file. The report marks those loops `approximated`, because MP3
padding can leave a small gap where the loop wraps. Port from the game's pack when you
can.

**Format** set to `wav` writes everything as WAV, and `ogg` writes everything as Ogg
Vorbis. Source 1 cannot loop an Ogg Vorbis file, so `ogg` plays loops once and says so.
Garry's Mod plays Ogg Vorbis through its sound engine, but `SoundDuration` reads the
length of an Ogg Vorbis file wrongly, so Lua that times something by it should use a
WAV.

**Trim silent endings** cuts the silence a sound ends on when it is quieter than
-55 dB and lasts longer than 50 ms, the figures gm_content_optimizer uses. A 20 ms
stretch of that silence is kept and faded to zero, so nothing audible changes and the
cut cannot click. Looping sounds keep their length, because it is the loop, and a
sound that is already Ogg Vorbis is copied as it is, not encoded a second time.

### Sources

| Source | Paths |
| --- | --- |
| `vpk:<pack>_dir.vpk:sounds/` or a folder in it | `sounds/ambient/wind.vsnd` becomes `sound/<sound folder>/ambient/wind` |
| `vpk:<pack>_dir.vpk:sounds/ambient/wind.vsnd` | One sound |
| A pack's `_dir.vpk` | Its `sounds/` folder |
| A folder of `.vsnd_c`, `.wav`, `.flac`, `.ogg` or `.mp3` files | Relative to the folder, with a leading `sounds/` or `sound/` dropped |

**Sounds** narrows the port to paths without their extension, one per line, with `*`
as a wildcard: `ambient/wind/*`.

### Optimising an addon in place

Give the addon's `sound` folder as the source, the addon as the output, and leave
**Sound folder** empty, so every sound keeps its path.

- A WAV that is already right, and an Ogg Vorbis file Source 1 plays, are left as
  they are, so running the port again changes nothing.
- Files that share a path but not an extension are duplicates. The lossless one is
  ported, in the order `.vsnd_c`, `.wav`, `.flac`, `.ogg`, `.mp3`.
- **Move replaced originals to the job folder** moves every file a new one replaces,
  and every duplicate, into the job's `originals` folder. Nothing is deleted.
- **Scripts to update** takes soundscape scripts, sound scripts and Lua files. Every
  path in them to a sound the port wrote is pointed at its new extension. Paths match
  without their extension, so one that named the wrong extension is mended too. Paths
  to other sounds, such as stock Half-Life 2 ones, are left alone. Each file is
  rewritten byte for byte, and its old copy goes to the job's `scripts-before` folder.

The Soundscape port writes `.wav` paths for every sound. Run the Sound port over its
output with that script and Lua file under **Scripts to update** to shrink the
one-shot sounds without breaking them.

### Agents

```json
{
  "source": "S:/Garry's Mod Addons/My Addon/sound",
  "output": "S:/Garry's Mod Addons/My Addon",
  "sound_prefix": "",
  "references": "S:/Garry's Mod Addons/My Addon/scripts/soundscapes_my_map.txt\nS:/Garry's Mod Addons/My Addon/lua/autorun/my_sound_events.lua",
  "move_originals": "true"
}
```

```powershell
& .\v4\Backport.cmd submit soundscapes/sounds --json-file inputs.json
```

The job's `sound-report.json` lists every sound with its format, where its loop came
from (`header`, `file`, `name` or `none`), the duplicates it replaced, and every
script path that matched no ported sound.

## Agents

```json
{
  "source": "vpk:S:/SteamLibrary/steamapps/common/Half-Life Alyx/game/hlvr/pak01_dir.vpk:scripts/",
  "soundscapes": "a2_hideout_*",
  "output": "A:/ports/hideout",
  "sound_prefix": "my_name/hlvr",
  "script_name": "soundscapes_my_map"
}
```

```powershell
& .\v4\Backport.cmd run soundscapes/list --source "vpk:...pak01_dir.vpk:scripts/"
& .\v4\Backport.cmd submit soundscapes/port --json-file inputs.json
```

`soundscapes` takes one name per line and `*` as a wildcard. `events` adds sound
events no picked soundscape uses. The job's `soundscape-report.json` lists every
soundscape, definition, sound and note.

## Layout

| Folder | Holds |
| --- | --- |
| `Formats/` | KeyValues, KV3 text and pack reading |
| `Source/` | Opening a pack or folder, and finding ffmpeg and Source 2 Viewer |
| `Events/` | Sound events, their `base` chains, and resolving one to the files it plays |
| `Port/` | Soundscape conversion and the Lua writer |
| `Audio/` | Reading compiled sounds, decoding loose ones, writing looped WAV and Ogg Vorbis files |
| `Tools/`, `UI/` | The three operations, the Soundscape port page and its player |
