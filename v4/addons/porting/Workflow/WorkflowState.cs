using System.Text;
using System.Text.Json;

namespace PortingKit.Addons.Porting;

/// <summary>Which of a model's separate outputs a stage builds.</summary>
public enum ModelVariant { Regular, Static, Skybox, Player, Door }

/// <summary>Which outputs one model is built as.</summary>
public sealed record ModelForms(bool Regular, bool Static, bool Skybox, bool Player, bool Door = false)
{
    /// <summary>The forms a run's settings ask for. Models forced to be props never become playermodels.</summary>
    public static ModelForms From(WorkflowOptions options) =>
        new(options.RegularVariant, options.StaticVariant, options.SkyboxVariant, options.CreatePlayermodels && options.ModelType != "prop", options.DoorVariant);

    public bool Any => Regular || Static || Skybox || Player || Door;
}

/// <summary>The settings recorded with a resumable project.</summary>
public sealed record WorkflowOptions
{
    public string Sources { get; init; } = "";
    public string Project { get; init; } = "";
    public string Namespace { get; init; } = "ports";
    public string ModelType { get; init; } = "auto";
    public string MaterialSource { get; init; } = "";
    public string VrfExecutable { get; init; } = "";
    public string Compiler { get; init; } = "";
    public string Game { get; init; } = "";
    public bool IncludeSourceAnimations { get; init; } = true;
    public bool EmitNormal { get; init; } = true;

    /// <summary>How model normal maps and Phong masks are stored. Full is the default, because compression shows as square blocks in highlights and reflections.</summary>
    public NormalStorage ModelNormals { get; init; } = NormalStorage.Full;

    /// <summary>Ports Source 2 foliage wind as $treesway. A swaying material bakes its normal detail instead of shipping a $bumpmap, which tree sway cannot move.</summary>
    public bool FoliageSway { get; init; } = true;

    /// <summary>Caps regular model textures; zero keeps native size.</summary>
    public int Resolution { get; init; }

    /// <summary>Builds the regular model. Turned off, only the other forms are compiled and packaged.</summary>
    /// <remarks>The run's input identity leaves this out: adding it would make every older checkpoint look like its
    /// inputs changed and start those projects over.</remarks>
    public bool RegularVariant { get; init; } = true;

    /// <summary>Adds a separate <c>_static</c> model for models with no physics or one rigid body.</summary>
    public bool StaticVariant { get; init; }

    /// <summary>Caps the static model's textures independently; zero keeps native size.</summary>
    public int StaticResolution { get; init; }

    /// <summary>Adds a separate <c>_skybox</c> model, a static prop shrunk to fit a 3D skybox, for the same models as <see cref="StaticVariant"/>.</summary>
    public bool SkyboxVariant { get; init; }

    /// <summary>Caps the skybox model's textures independently; zero keeps native size.</summary>
    public int SkyboxResolution { get; init; }

    /// <summary>The 3D skybox scale the skybox model is shrunk by, as set on the map's <c>sky_camera</c>.</summary>
    public int SkyboxScale { get; init; } = 16;

    /// <summary>Makes static and skybox props face as their source does, instead of a quarter turn from it.</summary>
    public bool SourceFacing { get; init; }

    /// <summary>Adds a separate <c>_door</c> model that <c>prop_door_rotating</c> can operate, for door slabs with a handle position.</summary>
    /// <remarks>Like <see cref="RegularVariant"/>, the run's input identity leaves this out.</remarks>
    public bool DoorVariant { get; init; }

    /// <summary>Put before the name of every sound event a door plays, to match the prefix its events were ported with.</summary>
    public string DoorSoundPrefix { get; init; } = "";

    /// <summary>Adds a separate <c>_pm</c> playermodel for humanoid characters.</summary>
    public bool CreatePlayermodels { get; init; }

    /// <summary>Where the published player animation sources are cached.</summary>
    public string AnimationCache { get; init; } = "";

    /// <summary>Where compiler calibrations are kept for every project, so a new project reuses one measured for the same StudioMDL build. Empty keeps them per project only.</summary>
    public string CalibrationCache { get; init; } = "";

    /// <summary>Where extractions, isolated material exports and the content store are shared by every project, so a
    /// model or texture another project already ported is reused instead of read and stored again. Empty keeps
    /// everything inside the project.</summary>
    public string SharedCache { get; init; } = "";

    /// <summary>Sequence names to loop whatever their source says, one per line; <c>*</c> loops all of them.</summary>
    public string LoopAnimations { get; init; } = "";

    /// <summary>Clip names to export, one per line; empty exports every clip.</summary>
    public string AnimationList { get; init; } = "";

    /// <summary>A program and its arguments, one per line, run on each model's sources before they compile.</summary>
    public string SourceScript { get; init; } = "";

    /// <summary>Skins to add to named props, one <c>model: skin, skin</c> line per model.</summary>
    public string ExtraSkins { get; init; } = "";

    /// <summary>Texture caps for named models, one <c>model: size</c> or <c>model: size, static size</c> line per model.</summary>
    public string TextureSizes { get; init; } = "";

    /// <summary>Models whose vertex normals are rebuilt with hard edges, one <c>model: angle</c> line per model.</summary>
    public string HardEdges { get; init; } = "";

    /// <summary>Output names for pack resources, one <c>resource=name</c> line each, such as
    /// <c>maps/startup/worldnodes/node000_lr0_b9_im1_cb1_vism1_mt_canal_grate01b.vmdl_c=maps/startup/b9_canal_grate01b</c>.
    /// A map's world meshes have names too long for the 127-character model paths a static prop may have.</summary>
    public string ModelNames { get; init; } = "";

    /// <summary>Pack resources that only ever ship as their <c>_static</c> model, one per line, written like the
    /// resources in <see cref="ModelNames"/>. A map's world meshes are all placed as static props, so building and
    /// compiling their regular model too doubled the work for files nothing used. A listed model that cannot have a
    /// static variant still gets its regular one.</summary>
    public string StaticOnly { get; init; } = "";

    /// <summary>The Model port's default for <see cref="CollisionSizeLimit"/>.</summary>
    public const int DefaultCollisionSizeLimit = 1024;

    /// <summary>The largest prop, in units along its longest side, that is given collision; zero gives every prop collision.</summary>
    public int CollisionSizeLimit { get; init; } = DefaultCollisionSizeLimit;

    public bool Install { get; init; }
    public string GmodAddons { get; init; } = "";

    /// <summary>An existing addon folder to install into as it is, in place of a new <c>s2kit_</c> addon under <see cref="GmodAddons"/>.</summary>
    public string AddonFolder { get; init; } = "";

    /// <summary>Lets an install into <see cref="AddonFolder"/> replace files this project did not install, such as an earlier port's.</summary>
    public bool ReplaceExisting { get; init; }
}

/// <summary>A selected model with an extraction and output identity independent of queue order.</summary>
public sealed record PortAsset(string Key, string Source, string Resource, string Relative, string MaterialRoot = "")
{
    public bool CompiledInput => Path.GetExtension(Source).ToLowerInvariant() is ".vpk" or ".vmdl_c";

    public static PortAsset Create(string source, string resource, string relative, string materialRoot = "")
    {
        var full = Path.GetFullPath(source);
        var key = Digest.Text(full.ToLowerInvariant() + ":" + resource.ToLowerInvariant())[..16];
        var path = Resources.Relative(relative);
        var extension = Path.GetExtension(path);
        if (extension.Length > 0) path = path[..^extension.Length];
        if (path.StartsWith("models/", StringComparison.Ordinal)) path = path["models/".Length..];
        return new(key, full, resource, path, materialRoot);
    }
}

/// <summary>A measured preflight result, with its scope and severity preserved in reports.</summary>
public sealed record Finding(string Severity, string Asset, string Message);

/// <summary>One checkpointed stage and the verified files it produced.</summary>
public sealed class StageRecord
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Source { get; set; } = "";
    public List<string> Dependencies { get; set; } = [];
    public string Status { get; set; } = "pending";
    public Dictionary<string, string> Outputs { get; set; } = [];
    public List<string[]> Messages { get; set; } = [];
    public string Error { get; set; } = "";
    public bool Rerun { get; set; }
    public string ConverterSignature { get; set; } = "";
    public string DependencySignature { get; set; } = "";
}

/// <summary>The durable state of one project, replaced atomically after every stage.</summary>
public sealed class WorkflowState
{
    public const int CurrentVersion = 3;

    public static readonly JsonSerializerOptions Serializer = new(Json.Options)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public int Version { get; set; } = CurrentVersion;
    public WorkflowOptions Options { get; set; } = new();
    public string Signature { get; set; } = "";
    public List<PortAsset> Assets { get; set; } = [];

    /// <summary>The forms each model was last asked for, by asset key. Checkpoints older than this have none and
    /// fall back to the settings they were saved with.</summary>
    public Dictionary<string, ModelForms> Forms { get; set; } = [];

    public ModelForms FormsOf(PortAsset asset) => Forms.GetValueOrDefault(asset.Key) ?? ModelForms.From(Options);

    public Dictionary<string, StageRecord> Tasks { get; set; } = [];
    public List<Finding> Findings { get; set; } = [];
    public string Status { get; set; } = "planned";
    public DateTimeOffset UpdatedAt { get; set; }

    public void Save(string path)
    {
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, this, Serializer);
            stream.Flush(true);
        }
        File.Move(temporary, path, true);
    }

    public static WorkflowState Load(string path) =>
        JsonSerializer.Deserialize<WorkflowState>(File.ReadAllBytes(path), Serializer) ?? throw new InvalidDataException("The workflow checkpoint is empty.");

    /// <summary>Writes factual outcomes, remaining failures and what was not validated.</summary>
    public string WriteReport(string project)
    {
        var report = Path.Combine(project, "port-report.md");
        Save(Path.Combine(project, "port-report.json"));
        var text = new StringBuilder("# Port report\n\n").Append($"Status: {Status}\n\n## Preflight\n\n");
        foreach (var finding in Findings) text.Append($"- {finding.Severity.ToUpperInvariant()}: {finding.Asset} - {finding.Message}\n");
        text.Append("\n## Queue\n\n");
        foreach (var (key, record) in Tasks)
        {
            text.Append($"- {key}: {record.Status}").Append(record.Error.Length > 0 ? $" - {record.Error}" : "").Append('\n');
            foreach (var message in record.Messages.Where(item => item[0] is "Warning" or "Error")) text.Append($"  - {message[0].ToUpperInvariant()}: {message[1]}\n");
            foreach (var output in record.Outputs.Keys) text.Append($"  - Output: {output}\n");
        }
        text.Append("\n## Conversion audits\n\n");
        foreach (var record in Tasks.Values)
            foreach (var output in record.Outputs.Keys.Where(name => Path.GetFileName(name) is "ragdoll-report.json" or "prop-report.json" or "playermodel-report.json" or "compiled-report.json" or "material-report.json"))
                text.Append($"- [{Path.GetFileName(output)}](<{output.Replace('\\', '/')}>)\n");
        text.Append("\n## Validation\n\n")
            .Append("- Compiled outputs are packaged only after file-consistency checks and available physics audits.\n")
            .Append("- Source primitives, joint envelopes, shader conversion and generated physics retain their individual adaptation reports.\n")
            .Append("- In-game appearance, movement and physical behavior require an explicit engine validation record.\n")
            .Append("- Editable sources and reports remain outside the addon; installation is optional.\n");
        Fmt.WriteText(report, text.ToString());
        return report;
    }
}
