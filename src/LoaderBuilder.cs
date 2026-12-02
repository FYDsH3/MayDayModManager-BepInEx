using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace MaydayModManager;

internal sealed record LoaderFile(string Path, string Sha256, bool Seed = false);
internal sealed record LoaderManifest(string Version, string ArchiveSha256, string GameMonoSha256, LoaderFile[] Files);
internal sealed record LoaderStatus(string Label, string Detail, bool CanRepair, bool NeedsBuild = false);

internal sealed class LoaderBuilder(GameInstallation game)
{
    private static readonly Assembly assembly = typeof(LoaderBuilder).Assembly;
    private static readonly string[] Directories = [GameInstallation.PluginsPath, GameInstallation.ConfigPath, "BepInEx/patchers"];
    private const string Receipt = ".mayday-manager/loader_install.json";
    private const string GameMono = "MaydayAirways_Data/Managed/mscorlib.dll";

    private LoaderManifest? Manifest()
    {
        using var input = assembly.GetManifestResourceStream("loader_manifest.json");
        return input is null ? null : JsonSerializer.Deserialize<LoaderManifest>(input, JsonStore.Options);
    }

    public LoaderStatus Inspect()
    {
        var manifest = Manifest();
        var core = game.Member("BepInEx/core/BepInEx.dll");
        var exists = File.Exists(core) && File.Exists(game.Member("winhttp.dll"));
        var version = exists ? FileVersionInfo.GetVersionInfo(core).FileVersion : null;
        if (HasConflictingLoader()) return new("检测到加载器冲突", "发现 MelonLoader 或 IL2CPP 文件。请先确认正式版目录中的现有安装。", false);
        if (manifest is null) return exists
            ? new($"检测到 BepInEx {version}", "可以管理本地插件。请在 Steam 启动游戏后查看 BepInEx 日志确认运行状态。", false)
            : new("未检测到加载器", "此开发版尚未内嵌通过验证的加载器。可导入和整理本地模组。", false);

        if (!IsCompatible(manifest))
            return new("游戏版本待适配", "游戏的 Mono 文件与内置加载器验证版本不同。", false);

        if (manifest.Files.All(IsCurrent) && Directories.All(folder => Directory.Exists(game.Member(folder))))
            return new($"BepInEx {manifest.Version} 文件完整", "可从 Steam 启动游戏并检查加载日志。", true);
        return new("加载器待构建", $"可从内置 BepInEx {manifest.Version} 资源安装或修复。", true, true);
    }

    public LoaderStatus AutoBuild()
    {
        var status = Inspect();
        return status.NeedsBuild ? Repair() : status;
    }

    public LoaderStatus Repair()
    {
        var manifest = Manifest() ?? throw new InvalidOperationException("当前版本没有内嵌加载器资源。");
        GameInstallation.RequireStopped();
        if (HasConflictingLoader()) throw new InvalidOperationException("游戏目录存在冲突的加载器，请先确认来源。");
        if (!IsCompatible(manifest))
            throw new InvalidOperationException("游戏 Mono 文件与加载器验证版本不同。请等待适配该游戏版本的加载器。");

        var previous = JsonStore.Read<Dictionary<string, string>>(game.Member(Receipt)) ?? [];
        foreach (var file in manifest.Files)
        {
            ValidateTarget(file);
            var destination = game.Member(file.Path);
            if (File.Exists(destination) && !IsCurrent(file) && !previous.ContainsKey(file.Path))
                throw new IOException($"现有文件需要保留。请核对加载器来源后重试。\n{file.Path}");
        }

        using var input = assembly.GetManifestResourceStream("loader_bundle.zip") ?? throw new InvalidDataException("内嵌加载器压缩包缺失。");
        if (!Convert.ToHexString(SHA256.HashData(input)).Equals(manifest.ArchiveSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("内嵌加载器压缩包校验失败。");
        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var staging = Directory.CreateDirectory(game.Member($"{GameInstallation.StatePath}/loader-{Guid.NewGuid():N}")).FullName;
        var pending = new List<(LoaderFile File, string Staged)>();
        var moved = new List<(string Path, string? Backup)>();
        try
        {
            foreach (var file in manifest.Files.Where(file => !IsCurrent(file)))
            {
                var entry = zip.GetEntry(file.Path) ?? throw new InvalidDataException($"内嵌资源缺失：{file.Path}");
                var staged = Path.Combine(staging, $"new-{pending.Count}");
                entry.ExtractToFile(staged);
                if (!Hash(staged).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"载入资源校验失败：{file.Path}");
                pending.Add((file, staged));
            }

            foreach (var (file, staged) in pending)
            {
                var target = game.Member(file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var backup = File.Exists(target) ? Path.Combine(staging, $"old-{moved.Count}") : null;
                if (backup is null) File.Move(staged, target);
                else File.Replace(staged, target, backup);
                moved.Add((target, backup));
            }

            foreach (var directory in Directories) Directory.CreateDirectory(game.Member(directory));
            JsonStore.Write(game.Member(Receipt), manifest.Files.Where(file => !file.Seed).ToDictionary(file => file.Path, file => file.Sha256));
        }
        catch
        {
            foreach (var (path, backup) in moved.AsEnumerable().Reverse())
            {
                if (backup is null) File.Delete(path);
                else if (File.Exists(backup)) File.Move(backup, path, true);
            }
            throw;
        }
        finally { ModRegistry.TryDelete(staging); }
        return Inspect();
    }

    private bool HasConflictingLoader() =>
        Directory.Exists(game.Member("MelonLoader")) || Directory.Exists(game.Member("BepInEx/interop")) ||
        Directory.Exists(game.Member("BepInEx/Il2CppAssemblies"));

    private bool IsCompatible(LoaderManifest manifest)
    {
        var path = game.Member(GameMono);
        return File.Exists(path) && Hash(path).Equals(manifest.GameMonoSha256, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsCurrent(LoaderFile file)
    {
        var path = game.Member(file.Path);
        return File.Exists(path) && (file.Seed || Hash(path).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase));
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void ValidateTarget(LoaderFile file)
    {
        var path = ManagedPath.Normalize(file.Path);
        if (path is not ("winhttp.dll" or "doorstop_config.ini" or ".doorstop_version" or "BepInEx/config/BepInEx.cfg") &&
            !path.StartsWith("BepInEx/core/", StringComparison.Ordinal) &&
            !path.StartsWith("BepInEx/corlibs/", StringComparison.Ordinal))
            throw new InvalidDataException($"加载器安装清单包含无效目标：{path}");
    }
}
