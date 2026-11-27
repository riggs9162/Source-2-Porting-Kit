using System.Text;

namespace PortingKit.Addons.Porting;

/// <summary>Lists the files inside a Valve pack from its directory file alone.</summary>
/// <remarks>Both pack versions are read: Half-Life: Alyx ships version 2 and Garry's Mod version 1. Only the
/// <c>_dir.vpk</c> file's tree is read, so listing a folder never touches the large numbered archives.</remarks>
public static class VpkListing
{
    private const uint Signature = 0x55AA1234;

    /// <summary>Every file path in the pack, with forward slashes and no leading slash.</summary>
    public static IReadOnlyList<string> Files(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        if (reader.ReadUInt32() != Signature) throw new InvalidDataException($"Not a Valve pack directory: {path}");
        var version = reader.ReadUInt32();
        reader.ReadUInt32();
        if (version == 2) reader.ReadBytes(16);
        else if (version != 1) throw new InvalidDataException($"Pack version {version} is not supported: {path}");
        var files = new List<string>();
        while (ReadText(reader) is { Length: > 0 } extension)
            while (ReadText(reader) is { Length: > 0 } folder)
                while (ReadText(reader) is { Length: > 0 } name)
                {
                    reader.ReadBytes(4);
                    var preload = reader.ReadUInt16();
                    reader.ReadBytes(12);
                    if (preload > 0) reader.ReadBytes(preload);
                    var file = extension == " " ? name : $"{name}.{extension}";
                    files.Add(folder == " " ? file : $"{folder}/{file}");
                }
        return files;
    }

    /// <summary>The files under a folder prefix that end in an extension, in name order.</summary>
    public static IReadOnlyList<string> Under(string path, string folder, string extension)
    {
        var prefix = folder.Replace('\\', '/').Trim('/') + "/";
        return [.. Files(path).Where(file => file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && file.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    private static string ReadText(BinaryReader reader)
    {
        var bytes = new List<byte>(32);
        for (var value = reader.ReadByte(); value != 0; value = reader.ReadByte()) bytes.Add(value);
        return Encoding.UTF8.GetString([.. bytes]);
    }
}
