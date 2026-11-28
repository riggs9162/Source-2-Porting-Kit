using System.Text;

namespace PortingKit.Addons.Porting;

/// <summary>An axis-aligned box brush with one material on every face.</summary>
public sealed record VmfBox(V3 Min, V3 Max, string Material);

/// <summary>One entity to write: ordered keyvalues, outputs in Source 1's comma form, and optional box brushes.</summary>
public sealed class VmfEntity(string className)
{
    public List<KeyValuePair<string, string>> Keys { get; } = [new("classname", className)];
    public List<KeyValuePair<string, string>> Outputs { get; } = [];
    public List<VmfBox> Brushes { get; } = [];
    public string ClassName => Keys[0].Value;

    public VmfEntity Set(string key, string value)
    {
        var at = Keys.FindIndex(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) Keys[at] = new(key, value);
        else Keys.Add(new(key, value));
        return this;
    }

    public VmfEntity Set(string key, double value) => Set(key, Vmf.Number(value));

    public VmfEntity Set(string key, V3 value) => Set(key, Vmf.Vector(value));

    public string Get(string key) => Keys.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value ?? "";
}

/// <summary>Writes a Hammer VMF: world brushes and entities, nothing else.</summary>
public static class Vmf
{
    public static string Vector(V3 value) => $"{Number(value.X)} {Number(value.Y)} {Number(value.Z)}";

    public static string Number(double value)
    {
        var rounded = Math.Round(value, 3);
        return (Math.Abs(rounded) < 0.0005 ? 0 : rounded).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static void Write(string path, VmfEntity world, IReadOnlyList<VmfEntity> entities)
    {
        var text = new StringBuilder();
        var ids = new Ids();
        text.Append("versioninfo\n{\n\t\"editorversion\" \"400\"\n\t\"editorbuild\" \"8864\"\n\t\"mapversion\" \"1\"\n\t\"formatversion\" \"100\"\n\t\"prefab\" \"0\"\n}\n");
        text.Append("visgroups\n{\n}\nviewsettings\n{\n\t\"bSnapToGrid\" \"1\"\n\t\"bShowGrid\" \"1\"\n\t\"bShowLogicalGrid\" \"0\"\n\t\"nGridSpacing\" \"64\"\n\t\"bShow3DGrid\" \"0\"\n}\n");
        Block(text, "world", world, ids);
        foreach (var entity in entities) Block(text, "entity", entity, ids);
        text.Append("cameras\n{\n\t\"activecamera\" \"-1\"\n}\ncordons\n{\n\t\"active\" \"0\"\n}\n");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Fmt.WriteText(path, text.ToString());
    }

    private sealed class Ids
    {
        private int next = 1;
        public int Next() => next++;
    }

    private static void Block(StringBuilder text, string name, VmfEntity entity, Ids ids)
    {
        text.Append(name).Append("\n{\n");
        text.Append($"\t\"id\" \"{ids.Next()}\"\n");
        foreach (var (key, value) in entity.Keys) text.Append($"\t\"{Escape(key)}\" \"{Escape(value)}\"\n");
        foreach (var box in entity.Brushes) Solid(text, box, ids);
        if (entity.Outputs.Count > 0)
        {
            text.Append("\tconnections\n\t{\n");
            foreach (var (output, value) in entity.Outputs) text.Append($"\t\t\"{Escape(output)}\" \"{Escape(value)}\"\n");
            text.Append("\t}\n");
        }
        text.Append("}\n");
    }

    private static string Escape(string value) => value.Replace('"', '\'').Replace('\n', ' ').Replace('\r', ' ');

    /// <summary>Writes a box as Hammer does: six planes wound so their normals face outwards.</summary>
    private static void Solid(StringBuilder text, VmfBox box, Ids ids)
    {
        var (a, b) = (box.Min, box.Max);
        string P(double x, double y, double z) => $"({Number(x)} {Number(y)} {Number(z)})";
        var faces = new (string Plane, string U, string V)[]
        {
            ($"{P(a.X, b.Y, b.Z)} {P(b.X, b.Y, b.Z)} {P(b.X, a.Y, b.Z)}", "[1 0 0 0] 0.25", "[0 -1 0 0] 0.25"),
            ($"{P(a.X, a.Y, a.Z)} {P(b.X, a.Y, a.Z)} {P(b.X, b.Y, a.Z)}", "[1 0 0 0] 0.25", "[0 -1 0 0] 0.25"),
            ($"{P(a.X, b.Y, b.Z)} {P(a.X, a.Y, b.Z)} {P(a.X, a.Y, a.Z)}", "[0 1 0 0] 0.25", "[0 0 -1 0] 0.25"),
            ($"{P(b.X, b.Y, a.Z)} {P(b.X, a.Y, a.Z)} {P(b.X, a.Y, b.Z)}", "[0 1 0 0] 0.25", "[0 0 -1 0] 0.25"),
            ($"{P(b.X, b.Y, b.Z)} {P(a.X, b.Y, b.Z)} {P(a.X, b.Y, a.Z)}", "[1 0 0 0] 0.25", "[0 0 -1 0] 0.25"),
            ($"{P(b.X, a.Y, a.Z)} {P(a.X, a.Y, a.Z)} {P(a.X, a.Y, b.Z)}", "[1 0 0 0] 0.25", "[0 0 -1 0] 0.25")
        };
        text.Append($"\tsolid\n\t{{\n\t\t\"id\" \"{ids.Next()}\"\n");
        foreach (var (plane, u, v) in faces)
            text.Append($"\t\tside\n\t\t{{\n\t\t\t\"id\" \"{ids.Next()}\"\n\t\t\t\"plane\" \"{plane}\"\n\t\t\t\"material\" \"{box.Material}\"\n\t\t\t\"uaxis\" \"{u}\"\n\t\t\t\"vaxis\" \"{v}\"\n\t\t\t\"rotation\" \"0\"\n\t\t\t\"lightmapscale\" \"16\"\n\t\t\t\"smoothing_groups\" \"0\"\n\t\t}}\n");
        text.Append("\t\teditor\n\t\t{\n\t\t\t\"color\" \"0 180 220\"\n\t\t\t\"visgroupshown\" \"1\"\n\t\t\t\"visgroupautoshown\" \"1\"\n\t\t}\n\t}\n");
    }

    /// <summary>Six walls of the given thickness enclosing a box, the usual way to seal a map inside a sky.</summary>
    public static IEnumerable<VmfBox> Shell(V3 min, V3 max, double thickness, string material)
    {
        var t = thickness;
        yield return new(new(min.X - t, min.Y - t, max.Z), new(max.X + t, max.Y + t, max.Z + t), material);
        yield return new(new(min.X - t, min.Y - t, min.Z - t), new(max.X + t, max.Y + t, min.Z), material);
        yield return new(new(min.X - t, min.Y - t, min.Z), new(min.X, max.Y + t, max.Z), material);
        yield return new(new(max.X, min.Y - t, min.Z), new(max.X + t, max.Y + t, max.Z), material);
        yield return new(new(min.X, min.Y - t, min.Z), new(max.X, min.Y, max.Z), material);
        yield return new(new(min.X, max.Y, min.Z), new(max.X, max.Y + t, max.Z), material);
    }
}
