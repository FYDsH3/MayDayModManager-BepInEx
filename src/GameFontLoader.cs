using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace MaydayModManager;

internal static class GameFontLoader
{
    private static readonly GameFont[] Fonts =
    [
        new("Nunito-Bold", 132268, "1420E12C1B03BF590DBAEA5AEF28BAC088D618A7BD2ADA7B42C5610C08081AB1"),
        new("NotoSansSC-Bold", 10585456, "F542DA93C1E4015D73FACB3965DCBEDC126C006A4AB939E9F646F83B6873D86B")
    ];
    private const string FamilyNames = "./#Nunito, ./#Noto Sans SC, Global User Interface";

    internal static bool HasEmbeddedFonts() => Fonts.All(font =>
    {
        try
        {
            var location = new Uri($"pack://application:,,,/MaydayModManager;component/Fonts/{font.Name}.ttf");
            using var stream = Application.GetResourceStream(location)?.Stream;
            return stream is not null;
        }
        catch (IOException) { return false; }
    });

    internal static FontFamily? LoadFromGame(GameInstallation? game)
    {
        if (game is null) return null;
        try
        {
            var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MaydayModManager", "Fonts");
            return PrepareCache(game.Member("MaydayAirways_Data/resources.assets"), cache)
                ? new FontFamily(new Uri(cache + Path.DirectorySeparatorChar), FamilyNames) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    internal static bool PrepareCache(string assetsPath, string cache)
    {
        var missing = Fonts.Where(font => !MatchesCache(Path.Combine(cache, font.Name + ".ttf"), font)).ToArray();
        if (missing.Length == 0) return true;
        if (!File.Exists(assetsPath) || new FileInfo(assetsPath).Length > 512L * 1024 * 1024) return false;

        var asset = File.ReadAllBytes(assetsPath);
        foreach (var font in missing)
        {
            var data = FindFont(asset, font);
            if (data.IsEmpty) return false;

            Directory.CreateDirectory(cache);
            var path = Path.Combine(cache, font.Name + ".ttf");
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Open(temporary, FileMode.CreateNew)) stream.Write(data);
                File.Move(temporary, path, true);
            }
            finally { File.Delete(temporary); }
        }
        return true;
    }

    private static bool MatchesCache(string path, GameFont font)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length != font.Size) return false;
        using var stream = file.OpenRead();
        return Convert.ToHexString(SHA256.HashData(stream)) == font.Sha256;
    }

    private static ReadOnlySpan<byte> FindFont(ReadOnlySpan<byte> assets, GameFont font)
    {
        var tag = new byte[4 + font.Name.Length];
        BinaryPrimitives.WriteInt32LittleEndian(tag, font.Name.Length);
        Encoding.ASCII.GetBytes(font.Name, tag.AsSpan(4));
        for (int index; (index = assets.IndexOf(tag)) >= 0; assets = assets[(index + tag.Length)..])
        {
            int first = index + tag.Length + 4;
            int last = Math.Min(first + 128, assets.Length - font.Size);
            for (int offset = first; offset <= last; offset++)
            {
                if (BinaryPrimitives.ReadUInt32BigEndian(assets[offset..]) != 0x00010000 ||
                    BinaryPrimitives.ReadInt32LittleEndian(assets[(offset - 4)..]) != font.Size) continue;

                var data = assets.Slice(offset, font.Size);
                if (Convert.ToHexString(SHA256.HashData(data)) == font.Sha256) return data;
            }
        }
        return [];
    }

    private sealed record GameFont(string Name, int Size, string Sha256);
}
