using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace MaydayModManager;

internal sealed record ModOrigin(
    string Source,
    int? NexusModId = null,
    int? NexusFileId = null,
    string? Repository = null,
    string? FydshId = null,
    string? FydshDownload = null,
    string? FydshDate = null)
{
    public static ModOrigin Local { get; } = new("local");
}

internal sealed record ModRecord(string Name, string Version, ModOrigin Origin, string[] Configs, Guid? InstallId = null);
internal sealed record InstalledMod(string Key, string Path, bool Enabled, ModRecord Record);

internal sealed class ModRegistry(GameInstallation game)
{
    private readonly string registryPath = game.Member($"{GameInstallation.StatePath}/mod_registry.json");
    private readonly Dictionary<string, ModRecord> records = Load(game.Member($"{GameInstallation.StatePath}/mod_registry.json"));

    public IReadOnlyList<InstalledMod> Scan()
    {
        var mods = new List<InstalledMod>();
        foreach (var (relative, enabled) in new[] { (GameInstallation.PluginsPath, true), (GameInstallation.DisabledPath, false) })
        {
            var folder = game.Member(relative);
            if (!Directory.Exists(folder)) continue;
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var dll = item is DirectoryInfo
                    ? Directory.EnumerateFiles(item.FullName, "*.dll", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).FirstOrDefault()
                    : item.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ? item.FullName : null;
                if (dll is null) continue;
                var key = item.Name;
                var record = records.GetValueOrDefault(key);
                if (record?.InstallId is not Guid id || item is not DirectoryInfo ||
                    !HasInstallMarker(item.FullName, id))
                    record = ReadMetadata(dll, Path.GetFileNameWithoutExtension(key));
                mods.Add(new InstalledMod(key, item.FullName, enabled, record));
            }
        }
        return mods.OrderByDescending(mod => mod.Enabled).ThenBy(mod => mod.Record.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public void Toggle(InstalledMod mod)
    {
        GameInstallation.RequireStopped();
        var source = PhysicalPath(mod.Key, mod.Enabled);
        var target = PhysicalPath(mod.Key, !mod.Enabled);
        if (Path.Exists(target)) throw new IOException("目标位置已有同名模组。");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Move(source, target);
    }

    public InstalledMod? FindConflict(string key) => Scan().SingleOrDefault(mod => mod.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public void Install(PreparedMod package, ModOrigin origin, string? version, InstalledMod? replace, string? displayName = null)
    {
        GameInstallation.RequireStopped();
        var key = replace?.Key ?? package.Key;
        var target = PhysicalPath(key, replace?.Enabled ?? true);
        if (replace is null && (Path.Exists(target) || Path.Exists(PhysicalPath(key, false))))
            throw new IOException("已有同名模组。请确认覆盖后再导入。");
        if (replace is not null && !Directory.Exists(target))
            throw new IOException("该模组是手动放入的独立 DLL。请先移除同名文件，再安装模组包。");

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var backup = game.Member($"{GameInstallation.StatePath}/replaced-{Guid.NewGuid():N}");
        var writtenConfigs = new List<string>();
        var previous = records.GetValueOrDefault(key);
        var installed = false;
        try
        {
            var installId = Guid.NewGuid();
            File.WriteAllText(Path.Combine(package.Plugins, ".mayday-install-id"), installId.ToString("N"));
            if (replace is not null) Move(target, backup);
            Directory.Move(package.Plugins, target);
            installed = true;
            foreach (var file in Directory.EnumerateFiles(package.Configs, "*.cfg"))
            {
                var name = Path.GetFileName(file);
                var destination = game.Member($"{GameInstallation.ConfigPath}/{name}");
                if (Path.Exists(destination)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(file, destination);
                writtenConfigs.Add(name);
            }

            var info = package.Metadata;
            var configs = (replace?.Record.Configs ?? []).Concat(writtenConfigs).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var resolvedName = !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : info.Name;
            var resolvedVersion = !string.IsNullOrWhiteSpace(version) ? version.Trim() : info.Version;
            records[key] = info with { Name = resolvedName, Origin = origin, Version = resolvedVersion, Configs = configs, InstallId = installId };
            Save();
        }
        catch
        {
            if (previous is null) records.Remove(key); else records[key] = previous;
            foreach (var config in writtenConfigs) File.Delete(game.Member($"{GameInstallation.ConfigPath}/{config}"));
            if (installed) Directory.Move(target, package.Plugins);
            if (Path.Exists(backup)) Move(backup, target);
            throw;
        }
        TryDelete(backup);
    }

    public void Remove(InstalledMod mod, bool removeConfigs)
    {
        GameInstallation.RequireStopped();
        var original = PhysicalPath(mod.Key, mod.Enabled);
        var trash = game.Member($"{GameInstallation.StatePath}/removed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(trash);
        var staged = Path.Combine(trash, "mod");
        var configs = new List<(string Original, string Staged)>();
        var previous = records.GetValueOrDefault(mod.Key);
        try
        {
            Move(original, staged);
            if (removeConfigs)
            {
                foreach (var name in mod.Record.Configs)
                {
                    var file = game.Member($"{GameInstallation.ConfigPath}/{ManagedPath.Normalize(name)}");
                    if (!File.Exists(file)) continue;
                    var pending = Path.Combine(trash, $"config-{configs.Count}.cfg");
                    File.Move(file, pending);
                    configs.Add((file, pending));
                }
            }
            records.Remove(mod.Key);
            Save();
        }
        catch
        {
            if (previous is not null) records[mod.Key] = previous;
            foreach (var config in configs) File.Move(config.Staged, config.Original);
            if (Path.Exists(staged)) Move(staged, original);
            throw;
        }
        TryDelete(trash);
    }

    private string PhysicalPath(string key, bool enabled) =>
        game.Member($"{(enabled ? GameInstallation.PluginsPath : GameInstallation.DisabledPath)}/{key}");

    private static bool HasInstallMarker(string folder, Guid id)
    {
        var file = ManagedPath.Within(folder, ".mayday-install-id");
        return File.Exists(file) && new FileInfo(file).Length == 32 && File.ReadAllText(file) == id.ToString("N");
    }

    private static void Move(string source, string destination)
    {
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
    }

    internal static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, ModRecord> Load(string path)
    {
        var stored = JsonStore.Read<Dictionary<string, ModRecord>>(path);
        return new Dictionary<string, ModRecord>(stored ?? [], StringComparer.OrdinalIgnoreCase);
    }

    private void Save() => JsonStore.Write(registryPath, records);

    internal static ModRecord ReadMetadata(string dll, string fallback)
    {
        try
        {
            using var stream = File.OpenRead(dll);
            using var pe = new PEReader(stream);
            var metadata = pe.GetMetadataReader();
            foreach (var typeHandle in metadata.TypeDefinitions)
            {
                foreach (var attributeHandle in metadata.GetTypeDefinition(typeHandle).GetCustomAttributes())
                {
                    var attribute = metadata.GetCustomAttribute(attributeHandle);
                    if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                    var owner = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                    if (owner.Kind != HandleKind.TypeReference) continue;
                    var type = metadata.GetTypeReference((TypeReferenceHandle)owner);
                    if (metadata.GetString(type.Namespace) != "BepInEx" || metadata.GetString(type.Name) != "BepInPlugin") continue;
                    var arguments = metadata.GetBlobReader(attribute.Value);
                    if (arguments.ReadUInt16() != 1) continue;
                    _ = arguments.ReadSerializedString();
                    var name = arguments.ReadSerializedString();
                    var version = arguments.ReadSerializedString();
                    return new ModRecord(name ?? fallback, version ?? "", ModOrigin.Local, []);
                }
            }
            if (TryReadPackageManifest(dll) is var (manifestName, manifestVersion))
                return new ModRecord(manifestName ?? fallback, manifestVersion ?? metadata.GetAssemblyDefinition().Version.ToString(), ModOrigin.Local, []);
            return new ModRecord(fallback, metadata.GetAssemblyDefinition().Version.ToString(), ModOrigin.Local, []);
        }
        catch (BadImageFormatException) { return new ModRecord(fallback, FileVersionInfo.GetVersionInfo(dll).FileVersion ?? "", ModOrigin.Local, []); }
    }

    private static (string? Name, string? Version)? TryReadPackageManifest(string dll)
    {
        try
        {
            var dir = Path.GetDirectoryName(dll);
            if (dir is null) return null;
            var manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath) || new FileInfo(manifestPath).Length > 65536) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var name = doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var version = doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(version)) return null;
            return (string.IsNullOrWhiteSpace(name) ? null : name.Trim(), string.IsNullOrWhiteSpace(version) ? null : version.Trim());
        }
        catch
        {
            return null;
        }
    }
}

internal static class JsonStore
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static T? Read<T>(string path) => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : default;

    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, Options));
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}

internal sealed class PreparedMod(string staging, string key, ModRecord metadata) : IDisposable
{
    public string Key { get; } = key;
    public string Plugins { get; } = Path.Combine(staging, "plugins");
    public string Configs { get; } = Path.Combine(staging, "config");
    public ModRecord Metadata { get; } = metadata;
    public void Dispose() => ModRegistry.TryDelete(staging);
}

internal static class ArchiveInstaller
{
    private static readonly HashSet<string> LoaderFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "winhttp.dll", "version.dll", "doorstop_config.ini", ".doorstop_version", "BepInEx.dll", "BepInEx.Preloader.dll",
        "doorstop.dll", "BepInEx.Unity.Mono.Preloader.dll", "BepInEx.Core.dll", "BepInEx.Unity.IL2CPP.dll",
        "BepInEx.cfg", ".mayday-install-id"
    };

    public static PreparedMod Stage(GameInstallation game, string archivePath, string? keyOverride = null)
    {
        var slug = ManagedPath.Normalize(keyOverride ?? Path.GetFileNameWithoutExtension(archivePath));
        var root = game.Member($"{GameInstallation.StatePath}/import-{Guid.NewGuid():N}");
        var plugins = Directory.CreateDirectory(Path.Combine(root, "plugins")).FullName;
        var configs = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
        try
        {
            if (Path.GetExtension(archivePath).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(archivePath);
                if (LoaderFiles.Contains(name)) throw new InvalidDataException("请选择模组 DLL。");
                File.Copy(archivePath, ManagedPath.Within(plugins, name));
            }
            else if (Path.GetExtension(archivePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                Extract(archivePath, plugins, configs);
            else throw new InvalidDataException("请选择 ZIP 压缩包或 DLL 文件。");

            var dlls = Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories).ToArray();
            if (dlls.Length == 0) throw new InvalidDataException("压缩包中没有可安装的插件 DLL。");
            var metadata = ModRegistry.ReadMetadata(dlls[0], slug);
            return new PreparedMod(root, slug, metadata);
        }
        catch
        {
            ModRegistry.TryDelete(root);
            throw;
        }
    }

    private static void Extract(string archivePath, string plugins, string configs)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        if (zip.Entries.Count > 12_000 || zip.Entries.Sum(entry => entry.Length) > 2L * 1024 * 1024 * 1024)
            throw new InvalidDataException("压缩包超过 12000 项或 2 GB 解压限制。");

        var entries = zip.Entries.Where(entry => entry.Name.Length > 0)
            .Select(entry => (Entry: entry, Parts: ManagedPath.Normalize(entry.FullName).Split('/'))).ToArray();
        var explicitPlugins = entries.Any(item => Array.FindIndex(item.Parts, part => part.Equals("BepInEx", StringComparison.OrdinalIgnoreCase)) >= 0);
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in entries)
        {
            var parts = item.Parts;
            var file = parts[^1];
            var framework = Array.FindIndex(parts, part => part.Equals("BepInEx", StringComparison.OrdinalIgnoreCase));
            if (LoaderFiles.Contains(file) || parts.Contains("__MACOSX", StringComparer.OrdinalIgnoreCase)) continue;
            string target;
            if (framework >= 0)
            {
                if (parts.Length <= framework + 2) continue;
                var group = parts[framework + 1];
                if (group.Equals("plugins", StringComparison.OrdinalIgnoreCase))
                    target = ManagedPath.Within(plugins, string.Join('/', parts[(framework + 2)..]));
                else if (group.Equals("config", StringComparison.OrdinalIgnoreCase) && parts.Length == framework + 3 && file.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
                    target = ManagedPath.Within(configs, file);
                else continue;
            }
            else
            {
                if (explicitPlugins) continue;
                target = ManagedPath.Within(plugins, string.Join('/', parts));
            }

            if (((item.Entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 || !written.Add(target))
                throw new InvalidDataException("压缩包含有链接或重复文件路径。");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            item.Entry.ExtractToFile(target);
        }
    }
}
