using System.Text;
using System.Text.RegularExpressions;

namespace PortingKit.Addons.Porting;

/// <summary>Several resource blocks of the same models, read by one viewer run and split into what separate runs would print.</summary>
/// <remarks>Starting the viewer and opening the archive costs far more than printing a block, and a model needs eight of
/// them. The viewer prints a resource's header once and then each requested block, so every block's own dump is that header
/// followed by its sections.</remarks>
public static partial class BlockDumps
{
    [GeneratedRegex(@"^\[\d+/\d+\]\s+\S+\s*$")]
    private static partial Regex FileHeader();

    [GeneratedRegex(@"^--- Data for block ""(\w+)"" ---")]
    private static partial Regex BlockHeader();

    /// <summary>Splits a combined dump into one dump per block.</summary>
    public static Dictionary<string, string> Split(string text, IReadOnlyList<string> blocks)
    {
        var dumps = blocks.ToDictionary(block => block, _ => new StringBuilder(), StringComparer.Ordinal);
        string? current = null;
        foreach (var line in text.Split('\n'))
        {
            if (FileHeader().IsMatch(line)) current = null;
            else if (BlockHeader().Match(line) is { Success: true } header) current = header.Groups[1].Value;
            foreach (var (block, dump) in dumps)
                if (current is null || current == block) dump.Append(line).Append('\n');
        }
        return dumps.ToDictionary(pair => pair.Key, pair => pair.Value.ToString(0, Math.Max(0, pair.Value.Length - 1)), StringComparer.Ordinal);
    }
}
