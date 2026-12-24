using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AppUltimator.Core.Models;
using Microsoft.Win32;

namespace AppUltimator.Core.Leftovers;

/// <summary>The real places, the list of installed programs, and the bin of this computer.</summary>
public static class SystemLeftovers
{
    public static ILeftovers Create(IAppLog log)
    {
        static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);
        if (OperatingSystem.IsWindows())
        {
            var local = Folder(Environment.SpecialFolder.LocalApplicationData);
            string[] data =
            [
                Folder(Environment.SpecialFolder.ApplicationData), local, Path.Combine(local, "Programs"), Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow"),
                Folder(Environment.SpecialFolder.CommonApplicationData), Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86),
            ];
            return new LeftoverFinder(
                new LeftoverPlaces(Real(data), Real([Folder(Environment.SpecialFolder.Programs), Folder(Environment.SpecialFolder.CommonPrograms)]),
                    Real([Folder(Environment.SpecialFolder.DesktopDirectory), Folder(Environment.SpecialFolder.CommonDesktopDirectory)]), null),
                ReadInstalled, RecycleAsync, log);
        }

        var home = Folder(Environment.SpecialFolder.UserProfile);
        string Xdg(string variable, string fallback) => Environment.GetEnvironmentVariable(variable) is { } v && v.StartsWith('/') ? v : Path.Combine(home, fallback);
        return new LeftoverFinder(
            new LeftoverPlaces(home.Length < 2 ? [] : [Xdg("XDG_CONFIG_HOME", ".config"), Xdg("XDG_CACHE_HOME", ".cache"), Xdg("XDG_DATA_HOME", ".local/share"), Xdg("XDG_STATE_HOME", ".local/state")],
                [], [], home.Length < 2 ? null : home),
            () => [], paths => Task.Run(() => MoveToTrash(paths, Path.Combine(Xdg("XDG_DATA_HOME", ".local/share"), "Trash"), log)), log);
    }

    private static IReadOnlyList<string> Real(IEnumerable<string> folders) => [.. folders.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase)];

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<InstalledRecord> ReadInstalled()
    {
        var records = new List<InstalledRecord>();
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var key in list?.GetSubKeyNames() ?? [])
            {
                using var entry = list!.OpenSubKey(key);
                if (entry?.GetValue("DisplayName") is string name)
                {
                    records.Add(new InstalledRecord(key, name.Trim(), entry.GetValue("Publisher") as string, entry.GetValue("InstallLocation") as string));
                }
            }
        }

        return records;
    }

    /// <summary>
    /// Windows moves them itself, as Explorer does: it asks for permission where that is needed, and warns before
    /// deleting anything that is too big for the Recycle Bin.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static Task RecycleAsync(IReadOnlyList<string> paths)
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                const uint Delete = 3;
                const ushort AllowUndo = 0x40, NoConfirmation = 0x10, WarnBeforeDeleting = 0x4000;
                var operation = new FileOperation { Function = Delete, From = string.Join('\0', paths) + "\0\0", Flags = AllowUndo | NoConfirmation | WarnBeforeDeleting };
                _ = SHFileOperation(ref operation);
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>The freedesktop.org Trash: the entry in files/, and where it came from in info/.</summary>
    internal static void MoveToTrash(IReadOnlyList<string> paths, string trash, IAppLog log)
    {
        var (files, info) = (Path.Combine(trash, "files"), Path.Combine(trash, "info"));
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        foreach (var path in paths)
        {
            try
            {
                var name = Path.GetFileName(path);
                for (var i = 2; File.Exists(Path.Combine(info, name + ".trashinfo")) || Directory.Exists(Path.Combine(files, name)) || File.Exists(Path.Combine(files, name)); i++)
                {
                    name = $"{Path.GetFileName(path)}.{i}";
                }

                var note = Path.Combine(info, name + ".trashinfo");
                File.WriteAllText(note, $"[Trash Info]\nPath={string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}\nDeletionDate={DateTime.Now:yyyy-MM-ddTHH:mm:ss}\n");
                try
                {
                    Directory.Move(path, Path.Combine(files, name));
                }
                catch
                {
                    File.Delete(note);
                    throw;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn($"{path} could not be moved to the Trash: {ex.Message}");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string From;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? To;
        public ushort Flags;
        public int AnyAborted;
        public nint NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHFileOperation(ref FileOperation operation);
}

/// <summary>Sample leftovers. Touches nothing.</summary>
internal sealed class DemoLeftovers : ILeftovers
{
    public IReadOnlyList<ProgramTrace> Trace(IReadOnlyList<AppItem> items) => [.. items.Select(i => new ProgramTrace(i, [i.Name], [], null))];

    public IReadOnlyList<Leftover> Find(IReadOnlyList<ProgramTrace> gone, IReadOnlyList<AppItem> remaining) =>
        [.. gone.Take(2).SelectMany(g => new[]
        {
            new Leftover($@"C:\Users\Sam\AppData\Roaming\{g.Item.Name}", 48_200_000 / g.Item.Name.Length, g.Item.Name),
            new Leftover($@"C:\ProgramData\{g.Item.Name}", 1_900_000 / g.Item.Name.Length, g.Item.Name),
        })];

    public Task<IReadOnlyList<Leftover>> RemoveAsync(IReadOnlyList<Leftover> leftovers) => Task.FromResult<IReadOnlyList<Leftover>>([]);
}
