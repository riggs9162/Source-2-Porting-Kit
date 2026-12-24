using System.Text.Json.Nodes;

namespace PortingKit.Addons.Porting;

/// <summary>Turns a converted door slab into a model Source 1's <c>prop_door_rotating</c> can operate.</summary>
/// <remarks>
/// <para>A Half-Life: Alyx door is a slab without a handle. The game spawns the two lever models itself, one per side, at the
/// slab's <c>handle</c> attachment, and plays their clips when the door is used. Source 1 instead expects all of it inside the door
/// model: the handle as the second bodypart, which the entity's <c>hardware</c> value selects, a sequence for
/// <c>ACT_DOOR_OPEN</c> whose event 1 starts the swing, one for <c>ACT_DOOR_LOCKED</c>, and the sounds in a <c>door_options</c>
/// block.</para>
/// <para>Both games hinge a door at its model origin, close it along +Y and judge which way to swing by its +X. studiomdl turns
/// every model a quarter to the left unless told otherwise, which the regular and static forms keep, so the door undoes that turn
/// and takes the same angles as the entity it replaces.</para>
/// </remarks>
public static class DoorPort
{
    /// <summary>The front and back handle models Alyx's server spawns on every door with hardware.</summary>
    public static readonly IReadOnlyList<string> HandleResources =
    [
        "models/interaction/anim_interact/doorhandle/doorhandle.vmdl_c",
        "models/interaction/anim_interact/doorhandle/doorhandle_flipped.vmdl_c"
    ];

    private const string HandleAttachment = "handle";
    private const string LeverBone = "handle";
    private const string OpenClip = "doorhandle_open_anim";
    private const string LockedClip = "doorhandle_locked_anim";
    private const string GlassSurface = "glass";

    /// <summary>Cancels the quarter turn studiomdl gives a model, in the mesh, the collision and the sequences alike.</summary>
    private const string UprightOrigin = "$origin 0 0 0 -90";

    /// <summary>The rate the handle clips are resampled at. The open clip is authored at over 200 frames a second.</summary>
    private const double Fps = 60.0;

    /// <summary>The Source 1 animation event that makes a door start to swing.</summary>
    private const int DoorOpenEvent = 1;

    /// <summary>The Source 1 animation event with which a client plays a sound. Doors ignore the server's own sound event.</summary>
    private const int ClientSoundEvent = 5004;

    /// <summary>How many frames the open clip holds the lever down for, and how many it takes to come back up.</summary>
    /// <remarks>Alyx's clip springs the lever back within 35 milliseconds, because a player's hand normally drives it. A Source 1
    /// door only updates its animation ten times a second, so that release reads as the lever jumping.</remarks>
    private const int HoldFrames = 5, ReleaseFrames = 21;

    /// <summary>How many frames before the lever is home its latch clicks.</summary>
    private const int LatchLead = 5;

    /// <summary>The least share of front-facing area the back must have for a slab to count as a whole door.</summary>
    private const double BackShare = 0.5;

    /// <summary>The sounds Alyx falls back to for a door that authors no <c>door_sounds</c>.</summary>
    private static readonly Dictionary<string, string> DefaultSounds = new(StringComparer.Ordinal)
    {
        ["opened"] = "DoorMetal.FullyOpened", ["closed"] = "DoorMetal.FullyClosed", ["move"] = "DoorMetal.PhysMovementLp",
        ["locked_anim"] = "DoorMetal.HandleAutoJiggle", ["unlatch"] = "DoorHandles.Unlocked1", ["latch"] = "DoorMetal.HandleLatch"
    };

    private sealed record Lever(string Name, GltfDocument Document, GltfSkin Skin, CoordinateMode Coordinates, int Joint, List<GltfClip> Clips);

    /// <summary>Whether a model is a door slab a player could use: it authors a handle position and has both of its sides.</summary>
    /// <remarks>Alyx also ships one-sided slabs, set dressing for doors that never open. They keep the handle position but
    /// would be see-through from behind once swung open.</remarks>
    /// <param name="reference">The slab's converted SMD, in Source axes.</param>
    public static bool Eligible(string glbPath, string reference)
    {
        if (PropPort.IsSkinned(glbPath) || HandlePosition(glbPath) is null || !File.Exists(reference)) return false;
        double front = 0, back = 0;
        var lines = PythonText.SplitLines(PythonText.Read(reference));
        for (var index = lines.IndexOf("triangles") + 1; index > 0 && index + 3 < lines.Count; index += 4)
        {
            var corners = Enumerable.Range(index + 1, 3).Select(line => Corner(lines[line])).ToArray();
            var area = (corners[1].Position - corners[0].Position).Cross(corners[2].Position - corners[0].Position).Length * 0.5;
            var facing = corners.Sum(corner => corner.Normal.X) / 3.0;
            if (facing > 0.7) front += area;
            else if (facing < -0.7) back += area;
        }
        return front > 0 && back > 0 && Math.Min(front, back) >= BackShare * Math.Max(front, back);
    }

    private static (V3 Position, V3 Normal) Corner(string line)
    {
        var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(6).Select(field => double.Parse(field, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return (new(fields[0], fields[1], fields[2]), new(fields[3], fields[4], fields[5]));
    }

    private static V3? HandlePosition(string glbPath) =>
        ModelMetadata.Load(glbPath).Attachments.FirstOrDefault(item => item.Name.Equals(HandleAttachment, StringComparison.OrdinalIgnoreCase))?.Position;

    private static Lever Load(string glbPath, string name)
    {
        var document = GltfDocument.Read(glbPath);
        var skin = GltfSkin.Parse(document) ?? throw new InvalidDataException($"The door handle has no skeleton: {glbPath}");
        var joint = skin.Joints.FindIndex(item => item.Name == LeverBone);
        return joint >= 0
            ? new(name, document, skin, CoordinateMode.For(document), joint, GltfClip.ParseAll(document, skin))
            : throw new InvalidDataException($"The door handle has no {LeverBone} bone: {glbPath}");
    }

    /// <summary>Moves a handle from its own model space onto the slab.</summary>
    /// <remarks>The lever is modelled pointing along +Y, which on a door is out past the latch edge. Half a turn about the vertical
    /// points it back at the hinge and keeps its downward motion. The two models mirror each other, so turning both
    /// still leaves one on each side.</remarks>
    private static V3 Place(V3 position, V3 handle) => new V3(-position.X, -position.Y, position.Z) + handle;

    private static readonly Q4 HalfTurn = new(0, 0, 1, 0);

    /// <summary>The lever bone's pose on the slab, for one frame of a clip or at rest.</summary>
    /// <remarks>Only the lever's rotation is read from a clip. Its position is the bind's, because the clips store it rounded.</remarks>
    private static (V3 Position, Q4 Rotation) Pose(Lever lever, V3 handle, JointPose[]? frame)
    {
        var chain = new List<int>();
        for (int? at = lever.Joint; at is { } joint; at = lever.Skin.Joints[joint].Parent) chain.Insert(0, joint);
        var position = V3.Zero;
        var rotation = Q4.Identity;
        foreach (var joint in chain)
        {
            var bind = lever.Skin.Joints[joint];
            var local = joint == lever.Joint && frame is not null ? frame[joint].Rotation : bind.RestRotation;
            if (bind.Parent is null) (position, rotation) = lever.Coordinates.ApplyToRoot(bind.RestTranslation, local);
            else
            {
                position += rotation.Rotate(lever.Coordinates.ApplyToChild(bind.RestTranslation));
                rotation *= local;
            }
        }
        return (Place(position, handle), (HalfTurn * rotation).Normalized());
    }

    private static void WriteSkeleton(TextWriter output, string root, IReadOnlyList<Lever> levers, V3 handle, IReadOnlyList<List<JointPose[]>>? clips)
    {
        output.Write($"version 1\nnodes\n0 \"{root}\" -1\n");
        for (var index = 0; index < levers.Count; index++) output.Write($"{index + 1} \"{levers[index].Name}\" 0\n");
        output.Write("end\nskeleton\n");
        for (var time = 0; time < (clips?.Max(clip => clip.Count) ?? 1); time++)
        {
            output.Write($"time {time}\n0 0.000000 0.000000 0.000000  0.000000 0.000000 0.000000\n");
            for (var index = 0; index < levers.Count; index++)
            {
                var (position, rotation) = Pose(levers[index], handle, clips?[index][Math.Min(time, clips[index].Count - 1)]);
                var (pitch, yaw, roll) = rotation.ToQAngle();
                output.Write($"{index + 1} {Fmt.F6(position.X)} {Fmt.F6(position.Y)} {Fmt.F6(position.Z)}  " +
                    $"{Fmt.F6(Fmt.Radians(Fmt.WrapDegrees(roll)))} {Fmt.F6(Fmt.Radians(Fmt.WrapDegrees(pitch)))} {Fmt.F6(Fmt.Radians(Fmt.WrapDegrees(yaw)))}\n");
            }
        }
        output.Write("end\n");
    }

    /// <summary>Writes both handles as one mesh: the levers on their own bones and the backplates on the door.</summary>
    private static void WriteHandles(string path, string root, IReadOnlyList<Lever> levers, V3 handle, HashSet<string> materials)
    {
        using var output = Fmt.OpenText(path);
        WriteSkeleton(output, root, levers, handle, null);
        output.Write("triangles\n");
        for (var side = 0; side < levers.Count; side++)
        {
            var lever = levers[side];
            foreach (var primitive in SkinnedPrimitive.CollectRaw(lever.Document).All)
            {
                if (primitive.Normals is not { } normals || primitive.Texcoords is not { } texcoords) throw new InvalidDataException("The door handle has no normals or texture coordinates");
                materials.Add(primitive.Material);
                for (var index = 0; index < primitive.Indices.Length; index++)
                {
                    if (index % 3 == 0) output.Write(primitive.Material + "\n");
                    var vertex = primitive.Indices[index];
                    var position = primitive.Vertices[vertex] * lever.Coordinates.Scale;
                    var normal = normals[vertex];
                    if (lever.Coordinates.SwapAxes) (position, normal) = (GltfDocument.Source2Basis.Direction(position), GltfDocument.Source2Basis.Direction(normal));
                    var turning = Enumerable.Range(0, primitive.Slots).Where(slot => Turns(lever, primitive.Joint(vertex, slot))).Sum(slot => primitive.Weight(vertex, slot));
                    var links = new List<(int, double)>();
                    if (turning > 0) links.Add((side + 1, turning));
                    if (turning < 1.0 - 1e-6) links.Add((0, 1.0 - turning));
                    output.Write(SmdSkeleton.VertexLine(Place(position, handle), new(-normal.X, -normal.Y, normal.Z), new(texcoords[vertex].X, 1.0 - texcoords[vertex].Y), links));
                }
            }
        }
        output.Write("end\n");
    }

    /// <summary>Whether a handle joint is the lever or something fixed to it.</summary>
    private static bool Turns(Lever lever, int joint)
    {
        for (int? at = joint; at is { } index; at = lever.Skin.Joints[index].Parent)
            if (index == lever.Joint) return true;
        return false;
    }

    private static List<JointPose[]> Sample(Lever lever, string clip) => (lever.Clips.FirstOrDefault(item => item.Name == clip)
        ?? throw new InvalidDataException($"The door handle has no {clip} animation")).Sample(lever.Skin, Fps).Frames.ToList();

    /// <summary>Writes the open clip for both levers and returns the frames the door starts to swing and the latch clicks on.</summary>
    /// <remarks>The press is Alyx's. From its lowest point the lever is held, then eased back to rest.</remarks>
    private static (int Swing, int Latch) WriteOpen(string path, string root, IReadOnlyList<Lever> levers, V3 handle)
    {
        var sampled = levers.Select(lever => Sample(lever, OpenClip)).ToList();
        Q4 Rest(int side) => levers[side].Skin.Joints[levers[side].Joint].RestRotation;
        var lowest = Enumerable.Range(0, sampled[0].Count).MinBy(frame => Math.Abs(sampled[0][frame][levers[0].Joint].Rotation.Dot(Rest(0))));
        var clips = sampled.Select((frames, side) =>
        {
            var down = frames[lowest];
            JointPose[] Turned(double released)
            {
                var pose = (JointPose[])down.Clone();
                pose[levers[side].Joint] = pose[levers[side].Joint] with { Rotation = Blend(down[levers[side].Joint].Rotation, Rest(side), released) };
                return pose;
            }
            return frames.Take(lowest + 1).Concat(Enumerable.Repeat(down, HoldFrames))
                .Concat(Enumerable.Range(1, ReleaseFrames).Select(frame => Turned(Ease((double)frame / ReleaseFrames)))).ToList();
        }).ToList();
        using (var output = Fmt.OpenText(path)) WriteSkeleton(output, root, levers, handle, clips);
        return (lowest, clips[0].Count - 1 - LatchLead);
    }

    /// <summary>Starts and stops gently between 0 and 1.</summary>
    private static double Ease(double t) => t * t * (3.0 - 2.0 * t);

    /// <summary>Turns from one rotation to another along the shorter way.</summary>
    private static Q4 Blend(Q4 from, Q4 to, double t)
    {
        var near = from.Dot(to) < 0 ? -1.0 : 1.0;
        return new Q4(from.X + (to.X * near - from.X) * t, from.Y + (to.Y * near - from.Y) * t, from.Z + (to.Z * near - from.Z) * t, from.W + (to.W * near - from.W) * t).Normalized();
    }

    /// <summary>The <c>$keyvalues</c> block with the door's sounds under every key the entity looks them up by.</summary>
    /// <remarks>Open, close and move sounds are found by skin, and lock sounds by hardware. The move sound is Alyx's loop, which
    /// Source 1 starts with the swing. Its stop at the end is not reliable, so the sound is best ported as a one-shot.</remarks>
    /// <param name="surface">The door's surface property. A skin that names none would make the engine fall back to wood.</param>
    private static List<string> KeyValueLines(IReadOnlyDictionary<string, string> sounds, string prefix, int skins, bool blocksSight, string surface)
    {
        string Sound(string key) => $"\"{prefix}{sounds[key]}\"";
        var swing = $"\"open\" {Sound("opened")} \"close\" {Sound("closed")} \"move\" {Sound("move")}";
        var latch = $"\"locked\" {Sound("locked_anim")} \"unlocked\" {Sound("unlatch")}";
        var material = surface.Length > 0 ? $" \"surfaceprop\" \"{surface}\"" : "";
        return
        [
            "$keyvalues", "{", $"    prop_data {{ \"allowstatic\" \"1\" \"blocklos\" \"{(blocksSight ? 1 : 0)}\" }}", "    door_options", "    {",
            $"        \"defaults\" {{ {swing} {latch} }}",
            .. Enumerable.Range(0, Math.Max(1, skins)).Select(skin => $"        \"skin{skin}\" {{ {swing}{material} }}"),
            $"        \"hardware1\" {{ {latch} }}", "    }", "}"
        ];
    }

    private static Dictionary<string, string> Sounds(string glbPath)
    {
        var keys = Kv3.ParseDocuments(ModelFidelity.Load(glbPath).Get("source_data").Get("m_modelInfo").Get("m_keyValueText").Str());
        var authored = keys.Count > 0 ? keys[0].Get("door_sounds") : null;
        return DefaultSounds.ToDictionary(pair => pair.Key, pair => authored.Get(pair.Key).Str() is { Length: > 0 } sound ? sound : pair.Value, StringComparer.Ordinal);
    }

    /// <summary>Rewrites a converted slab's QC as a working door and adds the handle's sources and materials to its report.</summary>
    /// <param name="slab">The slab, already converted as a prop into the folder the door is built in.</param>
    /// <param name="handles">The exported front and back handle models, in <see cref="HandleResources"/> order.</param>
    /// <param name="soundPrefix">Put before every sound event name, to match how the events were ported.</param>
    /// <param name="cdmaterials">The folder the slab's materials ship in; the handle's go beneath it too.</param>
    public static void Build(PropPortResult slab, string glbPath, IReadOnlyList<string> handles, string soundPrefix, string cdmaterials, PortContext? context = null)
    {
        var handle = HandlePosition(glbPath) ?? throw new InvalidDataException($"The model has no {HandleAttachment} attachment: {glbPath}");
        var directory = Path.GetDirectoryName(slab.Qc)!;
        var reference = PythonText.SplitLines(PythonText.Read(Path.Combine(directory, Path.GetFileNameWithoutExtension(slab.Qc) + ".smd")));
        var root = reference.First(line => line.EndsWith(" -1", StringComparison.Ordinal)).Split('"')[1];
        var lines = PythonText.SplitLines(PythonText.Read(slab.Qc)).Where(line => line != "$staticprop" && !line.StartsWith("$sequence ", StringComparison.Ordinal)).ToList();
        if (lines.Count(line => line.StartsWith("$body ", StringComparison.Ordinal)) != 1 || lines.Any(line => line.StartsWith("$bodygroup ", StringComparison.Ordinal)))
            throw new InvalidDataException("A door's handle must be its second bodypart, so the slab has to be a single body");

        var levers = handles.Select((path, side) => Load(path, side == 0 ? "handle" : "handle02")).ToList();
        string Source(string name) => Path.Combine(directory, name);
        var materials = new HashSet<string>(StringComparer.Ordinal);
        WriteHandles(Source("door_handle.smd"), root, levers, handle, materials);
        using (var output = Fmt.OpenText(Source("door_idle.smd"))) WriteSkeleton(output, root, levers, handle, null);
        var (swing, latch) = WriteOpen(Source("door_open.smd"), root, levers, handle);
        using (var output = Fmt.OpenText(Source("door_locked.smd"))) WriteSkeleton(output, root, levers, handle, levers.Select(lever => Sample(lever, LockedClip)).ToList());
        slab.Files.AddRange(new[] { "door_handle.smd", "door_idle.smd", "door_open.smd", "door_locked.smd" }.Select(Source));

        var targets = slab.Report.Get("material_map").Obj();
        var roots = new JsonObject();
        var searches = new List<string>();
        foreach (var path in handles)
            foreach (var material in GltfDocument.Read(path).Root.Get("materials").Arr())
            {
                var token = Resources.Token(material.Get("extras").Get("vmat").Get("Name").Str());
                if (!materials.Contains(PythonText.PosixName(token)) || roots.ContainsKey(token)) continue;
                var target = Resources.AddonMaterial(token);
                targets[token] = target;
                roots[token] = handles.ToList().IndexOf(path);
                searches.Add($"\"{cdmaterials.TrimEnd('/')}/{PythonText.PosixParent(Resources.UnderRoot(cdmaterials, target))}/\"");
            }
        if (roots.Count != materials.Count) throw new InvalidDataException("The door handle uses materials without an exported VMAT resource: " + string.Join(", ", materials));

        var search = lines.FindIndex(line => line.StartsWith("$cdmaterials ", StringComparison.Ordinal));
        lines[search] += " " + string.Join(' ', searches.Distinct(StringComparer.Ordinal));
        lines.Insert(search, UprightOrigin);
        var sounds = Sounds(glbPath);
        var glass = lines.Any(line => line.StartsWith("$mostlyopaque", StringComparison.Ordinal)) ||
            Surfaceprops.GltfSurfaceprops(Path.Combine(Path.GetDirectoryName(glbPath)!, Path.GetFileNameWithoutExtension(glbPath) + "_physics.glb")).Keys.Any(item => item.Contains(GlassSurface, StringComparison.OrdinalIgnoreCase));
        var surface = lines.FirstOrDefault(line => line.StartsWith("$surfaceprop ", StringComparison.Ordinal))?.Split('"')[1] ?? "";
        var rate = $"fps {Fmt.G(Fps)} fadein 0 fadeout 0";
        lines.AddRange(
        [
            "$bodygroup \"handle01\"", "{", "    blank", "    studio \"door_handle.smd\"", "}",
            "$sequence \"idle\" \"door_idle.smd\" fps 30 activity \"ACT_IDLE\" 1",
            $"$sequence \"locked\" {{ \"door_locked.smd\" {rate} activity \"ACT_DOOR_LOCKED\" 1 }}",
            $"$sequence \"open\" {{ \"door_open.smd\" {rate} activity \"ACT_DOOR_OPEN\" 1 {{ event {DoorOpenEvent} {swing} \"\" }} {{ event {ClientSoundEvent} {latch} \"{soundPrefix}{sounds["latch"]}\" }} }}",
            .. KeyValueLines(sounds, soundPrefix, slab.Report.Get("skins").Arr().Count, !glass, surface)
        ]);
        PythonText.Write(slab.Qc, string.Join('\n', lines) + "\n");

        slab.Report["variant"] = "door";
        slab.Report["door"] = new JsonObject
        {
            ["handle_position"] = new JsonArray(handle.X, handle.Y, handle.Z), ["handle_materials"] = roots, ["swing_starts_at_frame"] = swing,
            ["sounds"] = new JsonArray(sounds.Values.Select(sound => (JsonNode?)(soundPrefix + sound)).ToArray())
        };
        Json.Save(slab.Files.First(path => Path.GetFileName(path) == "prop-report.json"), slab.Report);
        context?.Log($"Built the door around {Path.GetFileName(slab.Qc)}: handle at {Fmt.G(Math.Round(handle.Y, 2))}, {Fmt.G(Math.Round(handle.Z, 2))}, swing starts on frame {swing}", LogLevel.Success);
    }
}
