using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MaydayModManager;

internal sealed class GameInstallation
{
    internal const string SteamAppId = "5460910";
    internal const string Executable = "MaydayAirways.exe";
    internal const string AssemblyPath = "MaydayAirways_Data/Managed/Assembly-CSharp.dll";
    internal const string MonoPath = "MonoBleedingEdge/EmbedRuntime/mono-2.0-bdwgc.dll";
    internal const string PluginsPath = "BepInEx/plugins";
    internal const string DisabledPath = "BepInEx/plugins_disabled";
    internal const string ConfigPath = "BepInEx/config";
    internal const string StatePath = ".mayday-manager";

    public string Root { get; }

    public GameInstallation(string path)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!File.Exists(Member(Executable)) || !File.Exists(Member(AssemblyPath)) ||
            !File.Exists(Member(MonoPath)) || File.Exists(Member("GameAssembly.dll")))
        {
            throw new InvalidDataException("请选择 Mayday Airways 正式版（Mono）的安装目录。");
        }

        using var executable = File.OpenRead(Member(Executable));
        using var reader = new PEReader(executable);
        if (reader.PEHeaders.CoffHeader.Machine != Machine.Amd64)
            throw new InvalidDataException("游戏安装需要为 Windows x64 版本。");
    }

    public static GameInstallation? Locate(string? savedPath)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(savedPath)) roots.Add(savedPath);

        var defaultSteam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        var steamRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { defaultSteam };
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
                steamRoots.Add(steam);
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) is string machineSteam)
                steamRoots.Add(machineSteam);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }

        foreach (var steam in steamRoots)
        {
            roots.Add(Path.Combine(steam, "steamapps", "common", "Mayday Airways"));
            var libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(libraries)) continue;
            try
            {
                foreach (Match match in Regex.Matches(File.ReadAllText(libraries), "\"path\"\\s+\"([^\"]+)\""))
                {
                    var library = match.Groups[1].Value.Replace("\\\\", "\\");
                    roots.Add(Path.Combine(library, "steamapps", "common", "Mayday Airways"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        foreach (var root in roots)
        {
            try { return new GameInstallation(root); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or BadImageFormatException) { }
        }
        return null;
    }

    public string Member(string relative) => ManagedPath.Within(Root, relative);

    public static void RequireStopped()
    {
        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Executable));
        try
        {
            if (running.Length != 0) throw new InvalidOperationException("请退出游戏后再修改模组或加载器。");
        }
        finally
        {
            foreach (var process in running) process.Dispose();
        }
    }

    public static void Launch() => Process.Start(new ProcessStartInfo($"steam://run/{SteamAppId}") { UseShellExecute = true });
}

internal static class ManagedPath
{
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    public static string Normalize(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part) || part is "." or ".." ||
                part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(InvalidNameChars) >= 0 ||
                Regex.IsMatch(part.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$", RegexOptions.IgnoreCase))
                throw new InvalidDataException($"无效文件路径：{path}");
        }
        return string.Join('/', parts);
    }

    public static string Within(string root, string relative)
    {
        var path = root;
        foreach (var part in Normalize(relative).Split('/'))
        {
            path = Path.Combine(path, part);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"检测到目录链接：{path}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }
}
