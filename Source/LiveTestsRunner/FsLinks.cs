using System.Diagnostics;

namespace Multiplayer.LiveTestsRunner;

/// <summary>Directory links that need no elevation: symlinks on Unix, junctions on Windows.</summary>
internal static class FsLinks
{
    public static StringComparison PathComparison =>
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), PathComparison);

    /// <summary>The folder a path finally resolves to, following a link at the path itself.</summary>
    public static string Resolve(string path)
    {
        var target = new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true);
        return Normalize(target?.FullName ?? path);
    }

    public static bool IsLink(string path) => new FileInfo(path).LinkTarget != null;

    public static void CreateDirectoryLink(string link, string target)
    {
        target = Normalize(target);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        // Symbolic links need developer mode or elevation on Windows; junctions need neither.
        var info = new ProcessStartInfo("cmd.exe") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", link, target }) info.ArgumentList.Add(arg);
        using var p = Process.Start(info)!;
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 || !IsLink(link))
            throw new IOException($"Could not create junction {link}: {error.Trim()}");
    }

    /// <summary>
    /// Removes the link at <paramref name="link"/> if it points at <paramref name="expectedTarget"/>. Never deletes
    /// a real folder or follows the link. Returns false when the path is something else and was left alone.
    /// </summary>
    public static bool RemoveLinkIfTarget(string link, string expectedTarget)
    {
        var info = new FileInfo(link);
        if (info.LinkTarget == null)
            return !Directory.Exists(link) && !File.Exists(link);
        var target = Path.IsPathRooted(info.LinkTarget)
            ? info.LinkTarget
            : Path.Combine(Path.GetDirectoryName(link)!, info.LinkTarget);
        if (!SamePath(StripDevicePrefix(target), expectedTarget))
            return false;
        RemoveLink(link);
        return true;
    }

    public static void RemoveLink(string link)
    {
        if (!IsLink(link)) throw new IOException("Not a link: " + link);
        // Non-recursive: on Windows this removes the junction itself, on Unix unlink removes the symlink.
        if (OperatingSystem.IsWindows()) Directory.Delete(link, recursive: false);
        else File.Delete(link);
    }

    // Junction targets read back as \??\C:\...
    private static string StripDevicePrefix(string path) => path.StartsWith(@"\??\") ? path[4..] : path;
}
