# Porting add-on

Native C# porting of Source 2 maps, models and materials into Source 1 addons. It adds
**Maps > Map port**, **Models > Model port** and **Materials > Material port** to the
sidebar, and `porting/maps`, `porting/models` and `porting/materials` to the CLI and MCP,
plus **Materials > Texture set port** (`porting/textures`), which builds materials from
loose PBR textures, and **Particles > Particle port** (`porting/particles`), which ports
particle systems from a pack, one system or a whole folder, into one `.pcf` without a map.

| Folder | Holds |
| --- | --- |
| `Foundation/` | KV3 and JSON reading, double-precision maths, number formatting, resource paths |
| `Gltf/`, `Metadata/`, `Smd/` | Reading exported models and their authored data, writing skeletons |
| `Export/` | Source2Viewer-CLI, block dumps and the sidecars later stages read |
| `Models/` | Static and skinned sources, LODs, skins, bodygroups, DMX, props |
| `Physics/` | Collision repair and decomposition, kinematic and ragdoll physics, `.phy` audits |
| `Characters/` | Ragdoll appearance, flexes, morphs, procedural bones, runtime drivers |
| `Materials/`, `Textures/` | VMAT to VMT conversion for models and brushes, PNG, TGA, VTF and DXT; the Material port tool covers brushes only |
| `Playermodels/` | ValveBiped rigs, retargeted player animations, twist helpers and their audits |
| `Compile/` | studiomdl, the repairs it needs, and compiled-model audits |
| `Workflow/` | Resumable stages, addon packaging and safe installation |
| `Maps/` | The Map port: entity lumps, world nodes, entity conversion, VMF writing and particle systems; the Particle port |

Stages talk through files, in the same layout V3 used: `extracted/<key>/` from the
export, `modelsrc/<model>/` with a `build.json` describing the sources,
`staged/<key>/addon/` holding one model's verified payload, and `addon/` built from
those payloads. A static variant keeps its sources in `modelsrc/<model>/static/`, a skybox variant in
`modelsrc/<model>/skybox/`, and a door variant in `modelsrc/<model>/door/`.

The tools pass `.state/addons/porting/shared/` as `SharedCache`. Extractions then live in
`shared/extractions/<key>/`, keyed by the archive, resource, exporter and clip choice rather than the
project, and isolated material exports in `shared/semantic-materials/`, so a model or material any
project already exported is never read from the game again. Bump `NativeStages.ExtractionFormat` when an
export change makes earlier extractions wrong. Finished generated files (extractions, material exports,
payloads and the packaged addon) are hard-linked into `shared/store/<sha256>`, so identical bytes are kept
once on disk. A hard link shares its bytes with every other name, so code must call `SharedFiles.Unshare`
before writing a file in place; writing to a temporary file and moving it over the target is safe as it is.
`modelsrc/` is never linked, so editing a source cannot change another project. The **Storage cleanup**
tool removes replaced packages, compiler scratch and exports nothing uses, and links identical files in
projects made before the cache existed.

Particle ports write only functions and attributes listed in `Maps/Source1Particles.cs`, a catalogue read
from the unpack tables in Garry's Mod's 64-bit `client.dll`. Source 1 ignores an unknown name without an
error, so anything outside the catalogue is removed and named in the job's report.

A model ships only when its compile, repairs and audits all pass. Studiomdl drops
morphs and LOD material replacements and rebuilds collision hulls, so `Compile/`
restores them in the compiled files and then proves the result against the source.

StudioMDL CE also loses bone weights: a tab before a vertex's bone links leaves the vertex on
one bone, with no warning. Every SMD here is therefore separated by spaces only, and the audit
fails any mesh that blends bones in its source and nowhere in the compiled model.

Garry's Mod misreads the strip flags of v49 models and silently drops any strip group with six or
more strips, which a blended mesh on a large skeleton easily needs. `CompiledStripGroups` cuts such
a group into shorter ones inside the `.vtx`, and the audit repeats the game's own check on every group.

Number formats, single-precision steps and rounding here are deliberate: they match
what the Source tools read and what V3 produced. Change them only against a real
compiled comparison.

## Keeping the output small

These follow [gm_content_optimizer](https://github.com/wrefgtzweve/gm_content_optimizer),
applied while porting, so nothing has to be cleaned up afterwards.

- A texture whose pixels are all one value is stored at 4x4. It samples the same at
  any size. A flat normal map or Phong mask shrinks the same way, in its own format. A brush material's base texture keeps its size, because that size sets
  the texture's scale in the world and what its hotspot rectangles measure.
- A texture without alpha is stored as DXT1, and one with only on-or-off alpha as
  one-bit DXT1, when that reproduces every pixel.
- A model ships only its `.dx90.vtx` mesh strips, the ones Garry's Mod loads. The
  `.dx80.vtx` and `.sw.vtx` files studiomdl also writes stay in the compile folder.

Normal maps and Phong masks are the exception to small: a model's are stored uncompressed
at full size, because DXT compression breaks highlights and reflections into square
blocks. The Model port's **Model normal maps** option trades that back: `half` takes
a quarter of the space, and `compressed` is the smallest and brings the blocks back.

Mipmaps are always kept: removing them saves a quarter of a texture and makes it
shimmer at a distance.
