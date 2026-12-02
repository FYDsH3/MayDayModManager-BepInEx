using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MaydayModManager;

internal sealed class ServiceException(string message) : Exception(message);

internal sealed record RemoteMod(int ModId, string Name, string Author, string Version, string Summary, string UpdatedAt, string? ThumbnailUrl);
internal sealed record RemoteFile(int Id, string Name, string FileName, string Version, long Uploaded);
internal sealed record NexusAccountInfo(string Name, bool Premium);
internal sealed record ReleaseInfo(string Version, string Notes, Uri Page);

internal sealed class Preferences
{
    private static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MaydayModManager", "settings.json");
    public string? GamePath { get; set; }
    public string? NexusSecret { get; set; }
    public string? GitHubRepository { get; set; }
    public bool UiSoundEnabled { get; set; } = true;
    public static Preferences Load() => JsonStore.Read<Preferences>(file) ?? new Preferences();
    public void Save() => JsonStore.Write(file, this);

    public string? GetNexusKey() => NexusSecret is null ? null : Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(NexusSecret), null, DataProtectionScope.CurrentUser));

    public void SetNexusKey(string value) => NexusSecret = Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
}

internal static class NexusClient
{
    private const string Domain = "maydayairways";
    private const string Rest = "https://api.nexusmods.com/v1/";
    private static readonly HttpClient api = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly HttpClient downloads = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static string Page(int? mod = null, int? file = null) => "https://www.nexusmods.com/" + Domain +
        (mod is null ? "/mods" : $"/mods/{mod}" + (file is null ? "?tab=files" : $"?tab=files&file_id={file}"));

    public static async Task<IReadOnlyList<RemoteMod>> Search(string keyword, int offset = 0)
    {
        const string query = """
            query MaydayMods($filter: ModsFilter, $offset: Int) {
              mods(filter: $filter, sort: [{updatedAt: {direction: DESC}}], count: 24, offset: $offset) {
                nodes { modId name author version summary updatedAt thumbnailUrl }
              }
            }
            """;
        var filter = new Dictionary<string, object>
        {
            ["gameDomainName"] = new[] { new { value = Domain, op = "EQUALS" } },
            ["adultContent"] = new[] { new { value = false, op = "EQUALS" } }
        };
        if (keyword.Length != 0) filter["nameStemmed"] = new[] { new { value = keyword, op = "MATCHES" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.nexusmods.com/v2/graphql")
        {
            Content = JsonContent.Create(new { query, variables = new { filter, offset } })
        };
        using var json = await Request(request);
        if (json.RootElement.TryGetProperty("errors", out _)) throw new InvalidDataException("Nexus Mods 搜索暂不可用。");
        return json.RootElement.GetProperty("data").GetProperty("mods").GetProperty("nodes").Deserialize<RemoteMod[]>(JsonStore.Options) ?? [];
    }

    public static async Task<NexusAccountInfo> Validate(string key)
    {
        using var result = await GetNexus("users/validate.json", key);
        return new NexusAccountInfo(Value(result.RootElement, "name"), result.RootElement.GetProperty("is_premium").GetBoolean());
    }

    public static async Task<RemoteFile[]> Files(int id, string key)
    {
        using var result = await GetNexus($"games/{Domain}/mods/{id}/files.json", key);
        return result.RootElement.GetProperty("files").EnumerateArray()
            .Where(item => Value(item, "category_name") is "MAIN" or "UPDATE" or "OPTIONAL")
            .Select(item => new RemoteFile(item.GetProperty("file_id").GetInt32(), Value(item, "name"), Value(item, "file_name"),
                Value(item, "version"), item.GetProperty("uploaded_timestamp").GetInt64()))
            .OrderByDescending(file => file.Uploaded).ToArray();
    }

    public static async Task<string> Download(int modId, RemoteFile file, string key, string folder, IProgress<string> progress)
    {
        using var result = await GetNexus($"games/{Domain}/mods/{modId}/files/{file.Id}/download_link.json", key);
        var address = Value(result.RootElement.EnumerateArray().First(), "URI");
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length != 0)
            throw new InvalidDataException("Nexus 返回的下载地址无效。");
        var target = ManagedPath.Within(folder, Path.GetFileName(file.FileName));
        if (Path.GetExtension(target).ToLowerInvariant() is not (".zip" or ".dll"))
            throw new InvalidDataException("此版本支持 ZIP 和 DLL。请在 Nexus Mods 页面查看其他格式的安装说明。");

        using var response = await downloads.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync();
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true);
        var expected = response.Content.Headers.ContentLength;
        var buffer = new byte[131072];
        long total = 0;
        int count, last = -1;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        while ((count = await input.ReadAsync(buffer, timeout.Token)) != 0)
        {
            total += count;
            if (total > 512L * 1024 * 1024) throw new InvalidDataException("下载超过 512 MB。");
            await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            var percent = expected > 0 ? (int)(total * 100 / expected.Value) : (int)(total / (1024 * 1024));
            if (percent == last) continue;
            last = percent;
            progress.Report(expected > 0 ? $"正在下载 {percent}%" : $"已下载 {percent} MB");
        }
        if (expected is not null && total != expected || total == 0) throw new IOException("下载文件不完整。");
        return target;
    }

    private static async Task<JsonDocument> GetNexus(string endpoint, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Rest + endpoint);
        request.Headers.Add("apikey", key);
        return await Request(request);
    }

    public static string NormalizeGitHubRepo(string input)
    {
        var text = input.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2)
                text = $"{segments[0]}/{(segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1])}";
        }
        else if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        text = text.Trim('/');
        if (!Regex.IsMatch(text, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") || text.Split('/').Any(part => part is "." or ".."))
            throw new FormatException("GitHub 仓库应使用 owner/repo 格式。");
        return text;
    }

    public static async Task<ReleaseInfo?> LatestRelease(string repo)
    {
        repo = NormalizeGitHubRepo(repo);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.UserAgent.ParseAdd("MaydayModManager/0.2.1");
            using var response = await api.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                var item = json.RootElement;
                var tag = Value(item, "tag_name");
                if (tag.Length == 0) return null;
                var htmlUrl = Value(item, "html_url");
                var page = Uri.TryCreate(htmlUrl, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps
                    ? parsed : new Uri($"https://github.com/{repo}/releases/latest");
                return new ReleaseInfo(tag, Value(item, "body"), page);
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.NotFound ||
                (int)response.StatusCode >= 500)
            {
                return await LatestReleaseFromWeb(repo);
            }

            response.EnsureSuccessStatusCode();
            return null;
        }
        catch (HttpRequestException)
        {
            return await LatestReleaseFromWeb(repo);
        }
    }

    private static async Task<ReleaseInfo?> LatestReleaseFromWeb(string repo)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{repo}/releases/latest");
        request.Headers.UserAgent.ParseAdd("MaydayModManager/0.2.1");
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
        using var response = await api.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ServiceException($"未找到 GitHub 仓库 {repo}，请确认仓库存在且已公开。");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new ServiceException("GitHub 访问暂时受限（403/429），请稍后重试。");

        if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
        {
            var redirect = location.IsAbsoluteUri ? location : new Uri(new Uri("https://github.com"), location);
            const string marker = "/releases/tag/";
            var idx = redirect.AbsolutePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;

            var tag = Uri.UnescapeDataString(redirect.AbsolutePath[(idx + marker.Length)..].Trim('/'));
            if (tag.Length == 0) return null;
            var notes = await TryFetchAtomNotes(repo, tag);
            return new ReleaseInfo(tag, notes, redirect);
        }

        response.EnsureSuccessStatusCode();
        return null;
    }

    private static async Task<string> TryFetchAtomNotes(string repo, string tag)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{repo}/releases.atom");
            request.Headers.UserAgent.ParseAdd("MaydayModManager/0.2.1");
            request.Headers.Accept.ParseAdd("application/atom+xml,application/xml,text/xml");
            using var response = await downloads.SendAsync(request);
            if (!response.IsSuccessStatusCode) return "";

            var xml = await response.Content.ReadAsStringAsync();
            var doc = XDocument.Parse(xml);
            XNamespace atom = "http://www.w3.org/2005/Atom";
            var expectedSuffix = $"/releases/tag/{tag}";
            foreach (var entry in doc.Descendants(atom + "entry"))
            {
                var href = entry.Elements(atom + "link")
                    .Select(el => el.Attribute("href")?.Value)
                    .FirstOrDefault(v => !string.IsNullOrEmpty(v));
                if (href is null || !Uri.TryCreate(href, UriKind.Absolute, out var linkUri)) continue;
                var unescapedPath = Uri.UnescapeDataString(linkUri.AbsolutePath);
                if (!unescapedPath.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase)) continue;

                var rawHtml = entry.Element(atom + "content")?.Value ?? "";
                if (rawHtml.Length == 0) return "";
                var withBreaks = Regex.Replace(rawHtml, @"<\s*(br|/p|/li|/h[1-6])\b[^>]*>", "\n", RegexOptions.IgnoreCase);
                var stripped = Regex.Replace(withBreaks, @"<[^>]+>", "");
                var decoded = WebUtility.HtmlDecode(stripped).Replace("\r\n", "\n").Trim();
                return Regex.Replace(decoded, @"\n{3,}", "\n\n");
            }
        }
        catch
        {
            // Ignore Atom feed errors; version check already succeeded via redirect.
        }
        return "";
    }

    public static bool IsNewer(string candidate, string installed)
    {
        var remote = candidate.TrimStart('v', 'V').Split('+', 2)[0].Split('-', 2);
        var local = installed.TrimStart('v', 'V').Split('+', 2)[0].Split('-', 2);
        if (!Version.TryParse(remote[0], out var a) || !Version.TryParse(local[0], out var b)) return false;
        a = new Version(a.Major, a.Minor, Math.Max(0, a.Build), Math.Max(0, a.Revision));
        b = new Version(b.Major, b.Minor, Math.Max(0, b.Build), Math.Max(0, b.Revision));
        if (a != b) return a > b;
        if (remote.Length != local.Length) return remote.Length < local.Length;
        if (remote.Length == 1) return false;
        var x = remote[1].Split('.');
        var y = local[1].Split('.');
        for (var index = 0; index < Math.Min(x.Length, y.Length); index++)
        {
            var leftNumber = int.TryParse(x[index], out var left);
            var rightNumber = int.TryParse(y[index], out var right);
            var comparison = leftNumber && rightNumber ? left.CompareTo(right) : leftNumber != rightNumber
                ? leftNumber ? -1 : 1 : string.CompareOrdinal(x[index], y[index]);
            if (comparison != 0) return comparison > 0;
        }
        return x.Length > y.Length;
    }

    private static async Task<JsonDocument> Request(HttpRequestMessage request)
    {
        request.Headers.UserAgent.ParseAdd("MaydayModManager/0.2.1");
        using var response = await api.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ServiceException("Nexus API Key 无效或已失效。");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ServiceException("未找到请求的在线资源（404）。");
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
            throw new ServiceException("在线服务拒绝了请求或触发限流（403/429），请检查账号权限或稍后重试。");
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }

    private static string Value(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
