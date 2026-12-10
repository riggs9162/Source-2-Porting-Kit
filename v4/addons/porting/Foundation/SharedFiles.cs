using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PortingKit.Addons.Porting;

/// <summary>Keeps one copy of every generated file the projects share, as NTFS hard links into a content store.</summary>
/// <remarks>
/// Projects repeat the same bytes many times over: every model that uses a material carries its own copy of the same
/// textures, and the packaged addon copies every payload again. Interning a finished file moves its bytes into
/// <c>store/&lt;2 hex&gt;/&lt;sha256&gt;</c> once and leaves a hard link at the original path, so each path still reads
/// exactly as before and every stage check that hashes it still passes.
/// <para>A hard link shares its bytes with every other link, so a file must never be rewritten in place while it is
/// shared. Code that rewrites a file in place calls <see cref="Unshare"/> first, which removes the
/// link so the write lands in a new private file. Linking needs the store and the file on one NTFS volume and allows
/// 1023 links per file; when linking is refused the file simply stays a private copy.</para>
/// </remarks>
public static class SharedFiles
{
    private const int MaxLinks = 1023;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public uint Attributes;
        public long Created;
        public long Accessed;
        public long Written;
        public uint VolumeSerial;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    private static readonly object Gate = new();

    /// <summary>Stored files whose bytes this process has checked against their name. A file written through a link by
    /// mistake changes every name it has, so a stored file is never trusted on its name alone.</summary>
    private static readonly HashSet<string> Trusted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The number of names a file has; 1 for a private file, 0 when it cannot be read.</summary>
    public static int Links(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var information) ? (int)information.Links : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Makes <paramref name="link"/> a new name for <paramref name="existing"/>, replacing whatever is there.</summary>
    /// <param name="existing">The file whose bytes the link shares.</param>
    /// <param name="link">The name to create or replace.</param>
    /// <param name="scratch">Where the new name is made before it replaces <paramref name="link"/>, on the same volume.
    /// Null makes it beside <paramref name="link"/>, which suits a folder nothing else is reading.</param>
    /// <returns>False when the volume or the link count refuses it; nothing at <paramref name="link"/> has changed then.</returns>
    public static bool TryLink(string existing, string link, string? scratch = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(link));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        if (scratch is not null) Directory.CreateDirectory(scratch);
        var temporary = scratch is null ? link + ".s2kit-link" : Path.Combine(scratch, Guid.NewGuid().ToString("N") + ".link");
        if (File.Exists(temporary)) File.Delete(temporary);
        if (!CreateHardLink(temporary, existing, IntPtr.Zero)) return false;
        try
        {
            File.Move(temporary, link, true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            File.Delete(temporary);
            return false;
        }
    }

    /// <summary>Puts a copy of <paramref name="source"/> at <paramref name="target"/>, as a hard link when the volume allows.</summary>
    public static void LinkOrCopy(string source, string target)
    {
        if (TryLink(source, target)) return;
        Unshare(target);
        File.Copy(source, target, true);
    }

    /// <summary>Removes <paramref name="path"/> when it shares its bytes with another name, so the next write creates a private file.</summary>
    /// <param name="path">The file about to be written.</param>
    /// <param name="keep">Leaves a private copy of the current bytes instead, for a write that appends.</param>
    public static void Unshare(string path, bool keep = false)
    {
        if (!File.Exists(path) || Links(path) <= 1) return;
        if (!keep)
        {
            File.Delete(path);
            return;
        }
        var temporary = path + ".s2kit-private";
        File.Copy(path, temporary, true);
        File.Move(temporary, path, true);
    }

    private static string Blob(string store, string digest) => Path.Combine(store, digest[..2], digest);

    /// <summary>Replaces a finished file with a link to the store's single copy of its bytes.</summary>
    /// <param name="store">The content store folder. Empty turns sharing off.</param>
    /// <param name="path">The file, which must not change again without being unshared first.</param>
    /// <param name="digest">The file's SHA-256 as <see cref="Digest.File"/> gives it, when the caller already has it.</param>
    /// <returns>Whether the file is now shared through the store.</returns>
    public static bool Intern(string store, string path, string? digest = null)
    {
        if (store.Length == 0 || !File.Exists(path)) return false;
        if (Links(path) > 1) return true;
        try
        {
            digest ??= Digest.File(path);
            var blob = Blob(store, digest);
            lock (Gate)
            {
                if (File.Exists(blob) && !Trusted.Contains(blob))
                {
                    if (Digest.File(blob) == digest) Trusted.Add(blob);
                    else File.Delete(blob);
                }
                if (File.Exists(blob))
                {
                    if (SameFile(blob, path)) return true;
                    return Links(blob) < MaxLinks && TryLink(blob, path, Path.Combine(store, ".links"));
                }
                Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
                if (!CreateHardLink(blob, path, IntPtr.Zero)) return false;
                Trusted.Add(blob);
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Interns every file beneath a folder, returning how many bytes stopped being stored twice.</summary>
    public static long InternTree(string store, string directory, Func<string, bool>? include = null, CancellationToken token = default)
    {
        if (store.Length == 0 || !Directory.Exists(directory)) return 0;
        long saved = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            if (include is not null && !include(path)) continue;
            var before = Links(path);
            if (before > 1) continue;
            var length = new FileInfo(path).Length;
            if (Intern(store, path) && Links(path) > 2) saved += length;
        }
        return saved;
    }

    /// <summary>Deletes stored bytes no project links to any more, returning how many bytes that freed.</summary>
    public static long Collect(string store, bool dryRun = false, CancellationToken token = default)
    {
        if (store.Length == 0 || !Directory.Exists(store)) return 0;
        lock (Gate) Trusted.Clear();
        long freed = 0;
        foreach (var path in Directory.EnumerateFiles(store, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            if (Links(path) != 1) continue;
            freed += new FileInfo(path).Length;
            if (dryRun) continue;
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                freed -= new FileInfo(path).Length;
            }
        }
        return freed;
    }

    private static bool SameFile(string first, string second)
    {
        static (uint, uint, uint)? Identity(string path)
        {
            try
            {
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return GetFileInformationByHandle(handle, out var information) ? (information.VolumeSerial, information.IndexHigh, information.IndexLow) : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return Identity(first) is { } a && a == Identity(second);
    }
}
