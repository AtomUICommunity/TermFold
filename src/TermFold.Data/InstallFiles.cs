using System.Security.Cryptography;

namespace TermFold.Data;

public sealed class InstallFileConflictException(string path) : IOException(path)
{
    public string Path { get; } = path;
}

/// <summary>Shared by setup and the updater. Only the payload may add entries to the ownership list.</summary>
public static class InstallFiles
{
    public const string Marker = ".termfold-files";
    private const string Header = "TermFold files v1";
    private static readonly StringComparer Names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string Digest(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// Refuses a link at the path or between it and the root, where it would lead writes out of the installation.
    /// Links above the root are the system's or the user's own (/var on macOS, /home on some Linux systems, a moved
    /// Programs folder) and stay allowed.
    /// </summary>
    public static void RequireUnlinked(string path, string? root = null)
    {
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root ?? path));
        for (string? current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidDataException("install-path-linked");
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (Names.Equals(current, top))
            {
                return;
            }
        }
    }

    /// <summary>The path with every linked folder replaced by its target; parts that do not exist yet stay as they are.</summary>
    private static string RealPath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetDirectoryName(full) is not { } parent)
        {
            return full;
        }
        var real = Path.Combine(RealPath(parent), Path.GetFileName(full));
        return Directory.Exists(real) && Directory.ResolveLinkTarget(real, returnFinalTarget: true) is { } target
            ? RealPath(target.FullName) : real;
    }

    public static void RequireSeparate(params string[] directories)
    {
        foreach (var directory in directories)
        {
            RequireUnlinked(directory);
        }
        var roots = directories.Select(RealPath).ToArray();
        foreach (var root in roots)
        {
            foreach (var other in roots)
            {
                var relative = Path.GetRelativePath(root, other);
                if (relative == "." && roots.Count(value => Names.Equals(value, root)) == 1)
                {
                    continue;
                }
                if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("install-path-overlap");
                }
            }
        }
    }

    private static string Resolve(string directory, string name)
    {
        if (name.Replace('\\', '/').Split('/').Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' '))
            || name.IndexOfAny([':', '\t', '\n', '\r', '\0']) >= 0 || Names.Equals(name, Marker))
        {
            throw new InvalidDataException("Invalid installation file name.");
        }
        var path = Path.Combine(directory, name);
        RequireUnlinked(path, directory);
        return path;
    }

    private static Dictionary<string, string> Read(string directory)
    {
        var marker = Path.Combine(directory, Marker);
        RequireUnlinked(marker, Path.GetDirectoryName(marker));
        var lines = File.ReadAllLines(marker);
        if (lines.FirstOrDefault() != Header)
        {
            throw new InvalidDataException(marker);
        }
        var entries = new Dictionary<string, string>(Names);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length < 66 || line[64] != '\t' || !line[..64].All(Uri.IsHexDigit))
            {
                throw new InvalidDataException(marker);
            }
            var name = line[65..];
            Resolve(directory, name);
            entries.Add(name, line[..64]);
        }
        return entries;
    }

    private static void Write(string directory, Dictionary<string, string> files)
    {
        var marker = Path.Combine(directory, Marker);
        RequireUnlinked(marker, Path.GetDirectoryName(marker));
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        using (var writer = new StreamWriter(new FileStream(temp, FileMode.CreateNew)))
        {
            writer.WriteLine(Header);
            foreach (var (name, hash) in files)
            {
                writer.WriteLine($"{hash}\t{name}");
            }
        }
        File.Move(temp, marker, overwrite: true);
    }

    // Only called on a newly extracted private staging tree, never on the installation.
    public static string Seal(string staging)
    {
        RequireUnlinked(staging);
        var files = new Dictionary<string, string>(Names);
        void Scan(string folder)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var name = Path.GetRelativePath(staging, entry).Replace('\\', '/');
                Resolve(staging, name);
                if (Directory.Exists(entry))
                {
                    Scan(entry);
                }
                else
                {
                    files.Add(name, Digest(entry));
                }
            }
        }
        Scan(staging);
        Write(staging, files);
        return Digest(Path.Combine(staging, Marker));
    }

    public static void ValidateSetupDirectory(string install, string? registered)
    {
        RequireUnlinked(install);
        if (!Directory.Exists(install) || !Directory.EnumerateFileSystemEntries(install).Any())
        {
            return;
        }
        if (!IsRegistered(install, registered) || !File.Exists(Path.Combine(install, "TermFold.exe")) ||
            !File.Exists(Path.Combine(install, "uninstall.exe")))
        {
            throw new InvalidDataException(install);
        }
    }

    private static bool IsRegistered(string install, string? registered) =>
        !string.IsNullOrWhiteSpace(registered) && Path.IsPathFullyQualified(registered) &&
        Names.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(install)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(registered)));

    public static void ValidateUninstall(string install, string? registered, string self)
    {
        RequireUnlinked(install);
        if (!IsRegistered(install, registered) || !Names.Equals(Path.GetFullPath(self), Path.GetFullPath(Path.Combine(install, "uninstall.exe"))) ||
            !File.Exists(Path.Combine(install, Marker)))
        {
            throw new InvalidDataException(install);
        }
        var files = Read(install);
        if (!files.ContainsKey("TermFold.exe") || !files.ContainsKey("uninstall.exe"))
        {
            throw new InvalidDataException(self);
        }
    }

    // Before the first manifest, never infer ownership by walking an existing user directory.
    private static readonly HashSet<string> LegacyFiles = new(Names)
    {
        "TermFold.exe", "uninstall.exe", "THIRD-PARTY-NOTICES.md", "LICENSE", "COPYING", "licenses/AtomUI-LICENSE.txt",
        "Assets/app.ico", "Assets/app.png", "Assets/Fonts/SymbolsNerdFont-LICENSE.txt",
        "av_libglesv2.dll", "libHarfBuzzSharp.dll", "libSkiaSharp.dll", "e_sqlite3.dll", "conpty.dll",
        "x64/OpenConsole.exe", "arm64/OpenConsole.exe",
        "cli/termfold.exe", "cli/e_sqlite3.dll", "cli/conpty.dll", "cli/x64/OpenConsole.exe", "cli/arm64/OpenConsole.exe",
        "host/TermFold.SessionHost.exe", "host/shutdown-supported", "host/conpty.dll", "host/winpty.dll",
        "host/winpty-agent.exe", "host/x64/OpenConsole.exe", "host/arm64/OpenConsole.exe"
    };

    /// <summary>
    /// The product files present in an installation, with their current digests. A listed path belongs to the
    /// product whatever it now contains, so an altered copy is backed up and replaced instead of blocking updates.
    /// </summary>
    private static Dictionary<string, string> Owned(string install)
    {
        var marker = Path.Combine(install, Marker);
        RequireUnlinked(marker, Path.GetDirectoryName(marker));
        IEnumerable<string> names = File.Exists(marker) ? Read(install).Keys
            : File.Exists(Path.Combine(install, "TermFold.exe")) ? LegacyFiles : [];
        var owned = new Dictionary<string, string>(Names);
        foreach (var name in names)
        {
            var path = Resolve(install, name);
            if (File.Exists(path))
            {
                owned.Add(name, Digest(path));
            }
        }
        return owned;
    }

    /// <summary>Copies only the product's own files, so a shared folder never leaks unrelated files into the copy.</summary>
    public static void CopyOwned(string install, string destination)
    {
        RequireSeparate(install, destination);
        foreach (var (name, hash) in Owned(install))
        {
            Copy(Resolve(install, name), Resolve(destination, name), hash, false);
        }
        Seal(destination);
    }

    private static Dictionary<string, string> Existing(string install, Dictionary<string, string> incoming)
    {
        var existing = Owned(install);
        foreach (var name in incoming.Keys)
        {
            var path = Resolve(install, name);
            if (Directory.Exists(path) || (File.Exists(path) && !existing.ContainsKey(name)))
            {
                throw new InstallFileConflictException(path);
            }
        }
        return existing;
    }

    public static void Preflight(string install, string staging)
    {
        var incoming = Read(staging);
        if (!incoming.ContainsKey("TermFold.exe") && !incoming.ContainsKey("TermFold"))
        {
            throw new InvalidDataException("Missing TermFold executable.");
        }
        Existing(install, incoming);
    }

    public static void Replace(string install, string staging, string backup, string stagedDigest)
    {
        RequireSeparate(install, staging, backup);
        if (Directory.Exists(backup) || Digest(Path.Combine(staging, Marker)) != stagedDigest)
        {
            throw new InvalidDataException(backup);
        }
        var incoming = Read(staging);
        var previous = Existing(install, incoming);
        var saved = new Dictionary<string, string>(Names);
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(backup);
        RemoveSetAside(install, previous.Keys);
        foreach (var (name, hash) in previous)
        {
            var path = Resolve(install, name);
            if (name == "uninstall.exe" && !incoming.ContainsKey(name))
            {
                incoming.Add(name, hash);
            }
            Copy(path, Resolve(backup, name), hash, false);
            saved.Add(name, hash);
        }
        Write(backup, saved);
        var changed = new Dictionary<string, string>(Names);
        try
        {
            foreach (var (name, hash) in incoming)
            {
                var source = Resolve(staging, name);
                if (name == "uninstall.exe" && !File.Exists(source) && saved.ContainsKey(name))
                {
                    continue;
                }
                Copy(source, Resolve(install, name), hash, saved.ContainsKey(name));
                changed.Add(name, hash);
            }
            foreach (var name in saved.Keys.Except(incoming.Keys, Names))
            {
                Retry(() => SetAside(Resolve(install, name)));
            }
            Write(install, incoming);
        }
        catch
        {
            Restore(install, backup, changed);
            throw;
        }
    }

    private static void Copy(string source, string destination, string expected, bool overwrite)
    {
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, Path.GetRandomFileName());
        File.Copy(source, temp);
        try
        {
            if (Digest(temp) != expected)
            {
                throw new InvalidDataException(source);
            }
            Retry(() =>
            {
                try
                {
                    File.Move(temp, destination, overwrite);
                }
                catch (UnauthorizedAccessException) when (overwrite && File.Exists(destination))
                {
                    // Windows refuses to overwrite a running program but lets it be renamed.
                    SetAside(destination);
                    File.Move(temp, destination);
                }
            });
        }
        finally
        {
            File.Delete(temp);
        }
    }

    // Virus scanners and exiting processes hold files for a moment after they are released.
    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < 25 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(200);
            }
        }
    }

    private const string AsideSuffix = ".termfold-old";

    private static void SetAside(string path)
    {
        var aside = path + "." + Path.GetRandomFileName() + AsideSuffix;
        File.Move(path, aside);
        try
        {
            File.Delete(aside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still running. The next update or the uninstaller removes it.
        }
    }

    private static void RemoveSetAside(string directory, IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            var path = Resolve(directory, name);
            if (!Directory.Exists(Path.GetDirectoryName(path)))
            {
                continue;
            }
            foreach (var aside in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(name) + ".*" + AsideSuffix))
            {
                try
                {
                    File.Delete(aside);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public static void Rollback(string install, string backup)
    {
        RequireSeparate(install, backup);
        Restore(install, backup, Read(install));
    }

    private static void Restore(string install, string backup, Dictionary<string, string> changed)
    {
        var previous = Read(backup);
        foreach (var (name, hash) in changed)
        {
            var path = Resolve(install, name);
            if (!previous.ContainsKey(name) && File.Exists(path))
            {
                if (Digest(path) != hash)
                {
                    continue; // Edited since the update wrote it.
                }
                Retry(() => SetAside(path));
            }
        }
        foreach (var (name, hash) in previous)
        {
            var path = Resolve(install, name);
            if (!changed.ContainsKey(name) && File.Exists(path))
            {
                continue;
            }
            Copy(Resolve(backup, name), path, hash, true);
        }
        if (previous.Count == 0)
        {
            File.Delete(Path.Combine(install, Marker));
        }
        else
        {
            Write(install, previous);
        }
        RemoveOwned(backup);
    }

    public static void RemoveOwned(string directory, string? keep = null)
    {
        var failures = new List<string>();
        var files = Read(directory);
        RemoveSetAside(directory, files.Keys);
        foreach (var (name, hash) in files)
        {
            var path = Resolve(directory, name);
            if (Names.Equals(name, keep))
            {
                continue;
            }
            try
            {
                // A file someone edited since is theirs now: it stays, and does not fail the removal.
                if (File.Exists(path) && Digest(path) == hash)
                {
                    Retry(() => File.Delete(path));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(path);
            }
        }
        if (failures.Count > 0)
        {
            throw new IOException(string.Join(Environment.NewLine, failures));
        }
        File.Delete(Path.Combine(directory, Marker));
        foreach (var dir in files.Keys.Select(name => Path.GetDirectoryName(Path.Combine(directory, name))!).Distinct(Names).OrderByDescending(name => name.Length))
        {
            for (string? current = dir; current != null && !Names.Equals(current, Path.GetDirectoryName(directory)); current = Path.GetDirectoryName(current))
            {
                if (!Directory.Exists(current) || Directory.EnumerateFileSystemEntries(current).Any())
                {
                    break;
                }
                Directory.Delete(current);
            }
        }
    }
}
