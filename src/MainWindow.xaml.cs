using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MaydayModManager;

public partial class MainWindow : Window
{
    private static readonly string currentVersion = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
    private Preferences preferences = new();
    private GameInstallation? game;
    private ModRegistry? registry;
    private IReadOnlyList<InstalledMod> installed = [];
    private readonly Dictionary<string, RemoteFile> available = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FydshMod> availableFydsh = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool hasEmbeddedFonts;
    private bool initialBrowseTriggered;
    private bool busy;

    public MainWindow()
    {
        InitializeComponent();
        hasEmbeddedFonts = GameFontLoader.HasEmbeddedFonts();
        VersionDetail.Text = $"管理器 {currentVersion} · 更新源 GitHub ({NexusClient.ManagerRepository})";
        ModsNav.Checked += (_, _) => SetView(ModsView);
        DownloadsNav.Checked += async (_, _) =>
        {
            SetView(DownloadsView);
            if (!initialBrowseTriggered && !busy)
            {
                initialBrowseTriggered = true;
                await Run(() => BrowseOnline(0));
            }
        };
        SettingsNav.Checked += (_, _) => SetView(SettingsView);
        Loaded += async (_, _) => await Run(async () =>
        {
            preferences = Preferences.Load();
            UiSound.Enabled = preferences.UiSoundEnabled;
            SoundToggle.IsChecked = preferences.UiSoundEnabled;
            if (preferences.NexusSecret is not null) NexusAccount.Text = "已保存 API Key。可输入新的密钥并验证。";
            await SetGame(await Task.Run(() => GameInstallation.Locate(preferences.GamePath)));
        });
    }

    private async Task SetGame(GameInstallation? installation)
    {
        game = installation;
        available.Clear();
        availableFydsh.Clear();
        GamePath.Text = installation?.Root ?? "未找到 Mayday Airways 正式版。";
        LaunchButton.IsEnabled = installation is not null;
        registry = null;
        installed = [];
        if (installation is null)
        {
            LoaderLabel.Text = "未选择游戏";
            LoaderDetail.Text = "在设置中选择正式版 MaydayAirways.exe。";
            RepairButton.IsEnabled = false;
            SettingsNav.IsChecked = true;
            RenderMods();
            StatusText.Text = LoaderDetail.Text;
            return;
        }

        registry = new ModRegistry(installation);
        if (!hasEmbeddedFonts && await Task.Run(() => GameFontLoader.LoadFromGame(installation)) is { } gameFont)
            FontFamily = gameFont;
        await RefreshMods();
        var builder = new LoaderBuilder(installation);
        var status = await Task.Run(builder.Inspect);
        ApplyLoader(status);
        if (status.NeedsBuild)
        {
            StatusText.Text = "正在从内置资源构建加载器。";
            ApplyLoader(await Task.Run(builder.AutoBuild));
        }
        StatusText.Text = LoaderDetail.Text;
    }

    private void ApplyLoader(LoaderStatus status)
    {
        LoaderLabel.Text = status.Label;
        LoaderDetail.Text = status.Detail;
        RepairButton.IsEnabled = status.CanRepair;
    }

    private async Task RefreshMods()
    {
        if (registry is not null) installed = await Task.Run(registry.Scan);
        RenderMods();
    }

    private void SetView(FrameworkElement view)
    {
        foreach (var page in new FrameworkElement[] { ModsView, DownloadsView, SettingsView })
            page.Visibility = page == view ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderMods()
    {
        if (ModList is null) return;
        ModList.Children.Clear();
        var filter = FilterBox.Text.Trim();
        var matches = installed.Where(mod => $"{mod.Record.Name} {mod.Record.Version} {SourceName(mod.Record.Origin.Source)}".Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
        {
            Empty(ModList, installed.Count == 0 ? "把 ZIP 压缩包或插件 DLL 拖到这里，或点击「导入」。" : "没有匹配的模组。");
            return;
        }

        foreach (var group in matches.GroupBy(mod => mod.Enabled))
        {
            ModList.Children.Add(new TextBlock { Text = group.Key ? "已启用" : "已禁用", Style = (Style)FindResource("Section") });
            foreach (var mod in group)
            {
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var toggle = new CheckBox { IsChecked = mod.Enabled, Style = (Style)FindResource("ModToggle"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(toggle, $"启用 {mod.Record.Name}");
                toggle.Click += async (_, _) => await Run(async () =>
                {
                    var animation = Task.Delay(UiJuice.ToggleSettleTime);
                    try
                    {
                        await Task.Run(() => RequireRegistry().Toggle(mod));
                        await animation;
                    }
                    finally { await RefreshMods(); }
                    StatusText.Text = mod.Enabled ? "模组已禁用。" : "模组已启用。";
                });
                buttons.Children.Add(toggle);
                if (availableFydsh.TryGetValue(mod.Key, out var fydshUpdate))
                {
                    var label = string.IsNullOrWhiteSpace(fydshUpdate.Version) ? "更新" : $"更新至 {fydshUpdate.Version}";
                    buttons.Children.Add(Action(label, async () => await InstallFydsh(fydshUpdate, mod), "Primary"));
                }
                else if (available.TryGetValue(mod.Key, out var update) && mod.Record.Origin.NexusModId is int id)
                {
                    buttons.Children.Add(Action($"更新至 {update.Version}", async () => await InstallRemote(id, update, mod), "Primary"));
                }
                buttons.Children.Add(Action("删除", () => Remove(mod), "Danger"));
                ModList.Children.Add(Card(mod.Record.Name, $"{mod.Record.Version}  ·  {SourceName(mod.Record.Origin.Source)}", buttons, mod.Path));
            }
        }
    }

    private Border Card(string title, string subtitle, UIElement actions, string? detail = null, string? imageUrl = null)
    {
        var row = new DockPanel();
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        if (Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host.Equals("ai.fydsh.top", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".nexusmods.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".nexus-cdn.com", StringComparison.OrdinalIgnoreCase)))
        {
            var cover = new Image { Width = 64, Height = 45, Margin = new Thickness(0, 0, 11, 0), Stretch = Stretch.UniformToFill, Source = new BitmapImage(uri) };
            DockPanel.SetDock(cover, Dock.Left);
            row.Children.Add(cover);
        }
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = title, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis });
        labels.Children.Add(new TextBlock { Text = subtitle.Trim(' ', '·'), Foreground = (Brush)FindResource("Soft"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(labels);
        return new Border { Background = new SolidColorBrush(Color.FromRgb(255, 252, 244)), CornerRadius = new CornerRadius(8),
            BorderBrush = (Brush)FindResource("Divider"), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 9, 10),
            Margin = new Thickness(0, 0, 0, 7), Child = row, ToolTip = string.IsNullOrWhiteSpace(detail) ? null : detail };
    }

    private Button Action(string label, Func<Task> action, string? style = null)
    {
        var button = new Button { Content = label, Margin = new Thickness(4, 0, 0, 0) };
        if (style is not null) button.Style = (Style)FindResource(style);
        button.Click += async (_, _) => await Run(action);
        return button;
    }

    private void Empty(Panel panel, string text) => panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 22, 0, 0), Foreground = (Brush)FindResource("Soft") });

    private async Task Import(string path)
    {
        var current = RequireGame();
        GameInstallation.RequireStopped();
        using var input = await Task.Run(() => ArchiveInstaller.Stage(current, path));
        var mods = RequireRegistry();
        var conflict = mods.FindConflict(input.Key);
        if (conflict is not null && !Confirm("替换模组", $"替换「{conflict.Record.Name}」的文件？已有配置会保留。", "替换", false).Accepted) return;
        await Task.Run(() => mods.Install(input, ModOrigin.Local, null, conflict));
        available.Remove(input.Key);
        availableFydsh.Remove(input.Key);
        await RefreshMods();
        StatusText.Text = $"已导入 {input.Metadata.Name}。";
    }

    private async Task Remove(InstalledMod mod)
    {
        var choice = Confirm("删除模组", $"从游戏目录删除「{mod.Record.Name}」？", "删除", mod.Record.Configs.Length > 0);
        if (!choice.Accepted) return;
        await Task.Run(() => RequireRegistry().Remove(mod, choice.Configs));
        available.Remove(mod.Key);
        availableFydsh.Remove(mod.Key);
        await RefreshMods();
        StatusText.Text = "模组已删除。";
    }

    private (bool Accepted, bool Configs) Confirm(string title, string text, string action, bool configs)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 13) });
        var options = new CheckBox { Content = "同时删除由管理器安装的配置文件", Visibility = configs ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 13) };
        panel.Children.Add(options);
        bool accepted = ShowCardDialog(title, panel, action, action == "删除");
        return (accepted, options.IsChecked == true);
    }

    private bool ShowCardDialog(string title, FrameworkElement body, string action, bool danger = false)
    {
        var dialog = new Window
        {
            Title = title, Owner = this, Width = 460, MaxHeight = Math.Min(600, ActualHeight - 36),
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = FontFamily,
            FontSize = FontSize, FontWeight = FontWeight, Foreground = Foreground, Language = Language, UseLayoutRounding = true
        };
        var frame = new DockPanel();
        var heading = new TextBlock { Text = title, FontSize = 22, Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(heading, Dock.Top);
        frame.Children.Add(heading);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 9, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        frame.Children.Add(buttons);
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, IsDefault = danger });
        var accept = new Button
        {
            Content = action, IsDefault = !danger, Style = (Style)FindResource(danger ? "Danger" : "Primary"),
            Margin = new Thickness(9, 0, 0, 0)
        };
        accept.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(accept);
        frame.Children.Add(new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        dialog.Content = new Border
        {
            Background = (Brush)FindResource("Paper"), BorderBrush = (Brush)FindResource("Divider"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(17),
            Padding = new Thickness(24), Child = frame
        };
        ModalShade.Visibility = Visibility.Visible;
        try { return dialog.ShowDialog() == true; }
        finally { ModalShade.Visibility = Visibility.Collapsed; }
    }

    private async Task BrowseOnline(int offset)
    {
        var term = NexusSearch.Text.Trim();
        StatusText.Text = "正在搜索 FYDSH.TOP 与 Nexus Mods。";

        IReadOnlyList<FydshMod> fydshMatches = [];
        IReadOnlyList<RemoteMod> nexusMatches = [];
        Exception? fydshError = null;
        Exception? nexusError = null;

        var fydshTask = offset == 0
            ? Task.Run(async () =>
            {
                try { fydshMatches = await NexusClient.SearchFydshMods(term); }
                catch (Exception ex) { fydshError = ex; }
            })
            : Task.CompletedTask;

        var nexusTask = Task.Run(async () =>
        {
            try { nexusMatches = await NexusClient.Search(term, offset); }
            catch (Exception ex) { nexusError = ex; }
        });

        await Task.WhenAll(fydshTask, nexusTask);
        if (fydshError is not null && nexusError is not null && offset == 0)
            throw fydshError;
        if (offset > 0 && nexusError is not null)
            throw nexusError;

        NexusResults.Children.Clear();
        if (offset == 0 && fydshError is null)
        {
            NexusResults.Children.Add(new TextBlock { Text = "FYDSH.TOP · MayDay Airways 模组", Style = (Style)FindResource("Section") });
            if (fydshMatches.Count == 0)
            {
                NexusResults.Children.Add(new TextBlock
                {
                    Text = term.Length == 0 ? "分享站 MayDay Airways 分组暂无模组。" : "分享站中没有匹配的模组。",
                    Foreground = (Brush)FindResource("Soft"),
                    Margin = new Thickness(0, 2, 0, 10)
                });
            }
            foreach (var item in fydshMatches)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                actions.Children.Add(Action("详情", () => { Open(item.PageUrl); return Task.CompletedTask; }));
                var existing = installed.FirstOrDefault(mod => mod.Record.Origin.Source == "fydsh" && mod.Record.Origin.FydshId == item.Id);
                if (!string.IsNullOrEmpty(item.DownloadUrl))
                {
                    var btnLabel = existing is null ? "下载"
                        : NexusClient.IsFydshUpdateAvailable(item, existing) ? "更新"
                        : "已安装 · 重装";
                    actions.Children.Add(Action(btnLabel, async () => await InstallFydsh(item, existing), existing is null ? "Primary" : null));
                }
                else
                {
                    actions.Children.Add(Action("前往页面", () => { Open(item.PageUrl); return Task.CompletedTask; }));
                }

                var parts = new List<string> { "FYDSH.TOP" };
                if (!string.IsNullOrWhiteSpace(item.Version)) parts.Add(item.Version);
                if (!string.IsNullOrWhiteSpace(item.Size)) parts.Add(item.Size);
                if (!string.IsNullOrWhiteSpace(item.Date)) parts.Add(item.Date);
                var detail = string.IsNullOrWhiteSpace(item.Description) ? null : item.Description;
                NexusResults.Children.Add(Card(item.Title, string.Join("  ·  ", parts), actions, detail, item.ThumbnailUrl));
            }
        }
        else if (fydshMatches.Count == 0 && nexusMatches.Count == 0)
        {
            Empty(NexusResults, "没有匹配的在线模组。");
        }

        if (nexusMatches.Count > 0)
        {
            NexusResults.Children.Add(new TextBlock { Text = "Nexus Mods", Style = (Style)FindResource("Section") });
            foreach (var item in nexusMatches)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                actions.Children.Add(Action("详情", () => { Open(NexusClient.Page(item.ModId)); return Task.CompletedTask; }));
                var isInstalled = installed.Any(mod => mod.Record.Origin.NexusModId == item.ModId);
                actions.Children.Add(Action(isInstalled ? "已安装 · 文件" : "下载", async () => await SelectRemoteFile(item)));
                var date = DateTimeOffset.TryParse(item.UpdatedAt, out var updated) ? updated.ToLocalTime().ToString("yyyy-MM-dd") : "";
                NexusResults.Children.Add(Card(item.Name, $"{item.Author}  ·  {item.Version}  ·  {date}", actions, item.Summary, item.ThumbnailUrl));
            }
        }

        if (offset > 0 || nexusMatches.Count == 24)
        {
            var pager = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
            if (offset > 0) pager.Children.Add(Action("上一页", () => BrowseOnline(offset - 24)));
            if (nexusMatches.Count == 24) pager.Children.Add(Action("下一页", () => BrowseOnline(offset + 24)));
            NexusResults.Children.Add(pager);
        }

        var statusParts = new List<string> { $"显示 {fydshMatches.Count + nexusMatches.Count} 个模组" };
        if (fydshError is not null) statusParts.Add("分享站暂不可用");
        if (nexusError is not null) statusParts.Add("Nexus Mods 暂不可用");
        StatusText.Text = string.Join(" · ", statusParts) + "。";
    }

    private async Task InstallFydsh(FydshMod item, InstalledMod? replace)
    {
        if (string.IsNullOrEmpty(item.DownloadUrl)) { Open(item.PageUrl); return; }
        var current = RequireGame();
        GameInstallation.RequireStopped();

        var scratch = Directory.CreateTempSubdirectory("MaydayFydsh-").FullName;
        try
        {
            var path = await NexusClient.DownloadFydsh(item, scratch, new Progress<string>(message => StatusText.Text = message));
            using var input = await Task.Run(() => ArchiveInstaller.Stage(current, path, $"fydsh-{NexusClient.SanitizeKey(item.Id)}"));
            var mods = RequireRegistry();
            var conflict = replace ?? mods.FindConflict(input.Key);
            if (conflict is not null && !Confirm("替换模组", $"安装「{item.Title}」并保留已有配置？", "安装", false).Accepted) return;
            var origin = new ModOrigin("fydsh", FydshId: item.Id, FydshDownload: item.DownloadPath, FydshDate: item.Date);
            await Task.Run(() => mods.Install(input, origin, item.Version, conflict, item.Title));
            available.Remove(input.Key);
            availableFydsh.Remove(input.Key);
            if (conflict is not null)
            {
                available.Remove(conflict.Key);
                availableFydsh.Remove(conflict.Key);
            }
            await RefreshMods();
            StatusText.Text = $"已安装「{item.Title}」。";
        }
        finally { ModRegistry.TryDelete(scratch); }
    }

    private async Task SelectRemoteFile(RemoteMod item)
    {
        var key = preferences.GetNexusKey();
        if (string.IsNullOrEmpty(key)) { Open(NexusClient.Page(item.ModId)); return; }
        var files = await NexusClient.Files(item.ModId, key);
        if (files.Length == 0) { Open(NexusClient.Page(item.ModId)); return; }
        var combo = new ComboBox { DisplayMemberPath = nameof(RemoteFile.Name), ItemsSource = files, SelectedIndex = 0, Margin = new Thickness(0, 8, 0, 12) };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = item.Name, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(combo);
        if (ShowCardDialog("选择下载文件", panel, "下载并安装") && combo.SelectedItem is RemoteFile selected)
            await InstallRemote(item.ModId, selected, installed.FirstOrDefault(mod => mod.Record.Origin.NexusModId == item.ModId));
    }

    private async Task InstallRemote(int id, RemoteFile file, InstalledMod? replace)
    {
        var key = preferences.GetNexusKey();
        if (string.IsNullOrEmpty(key)) { Open(NexusClient.Page(id, file.Id)); return; }
        var current = RequireGame();
        GameInstallation.RequireStopped();
        var account = await NexusClient.Validate(key);
        if (!account.Premium) { Open(NexusClient.Page(id, file.Id)); return; }

        var scratch = Directory.CreateTempSubdirectory("MaydayDownload-").FullName;
        try
        {
            var path = await NexusClient.Download(id, file, key, scratch, new Progress<string>(message => StatusText.Text = message));
            using var input = await Task.Run(() => ArchiveInstaller.Stage(current, path, $"nexus-{id}"));
            var mods = RequireRegistry();
            var conflict = replace ?? mods.FindConflict(input.Key);
            if (conflict is not null && !Confirm("替换模组", $"安装「{file.Name}」并保留已有配置？", "安装", false).Accepted) return;
            await Task.Run(() => mods.Install(input, new ModOrigin("nexus", id, file.Id), file.Version, conflict));
            available.Remove(input.Key);
            availableFydsh.Remove(input.Key);
            if (conflict is not null)
            {
                available.Remove(conflict.Key);
                availableFydsh.Remove(conflict.Key);
            }
            await RefreshMods();
            StatusText.Text = "在线模组已安装。";
        }
        finally { ModRegistry.TryDelete(scratch); }
    }

    private async Task UpdateVersions()
    {
        StatusText.Text = "正在从 GitHub 检查管理器更新并检测在线模组。";
        var summary = new List<string>();
        Exception? managerError = null;
        try
        {
            var remote = await NexusClient.LatestManagerRelease();
            if (remote is null)
            {
                VersionDetail.Text = $"管理器 {currentVersion} · GitHub 仓库暂无已发布的 Release";
                summary.Add("GitHub 暂无管理器 Release");
            }
            else if (NexusClient.IsNewer(remote.Version, currentVersion))
            {
                VersionDetail.Text = $"管理器 {currentVersion} · 可更新至 {remote.Version}";
                summary.Add($"管理器可更新至 {remote.Version}");
                var notes = remote.Notes.Length > 330 ? remote.Notes[..330] + "…" : remote.Notes;
                var message = string.IsNullOrWhiteSpace(notes)
                    ? $"发现新版本 {remote.Version}（GitHub Releases）"
                    : $"发现新版本 {remote.Version}\n\n{notes}";
                if (Confirm("管理器更新", message, "打开发布页", false).Accepted)
                    Open(remote.Page.AbsoluteUri);
            }
            else
            {
                VersionDetail.Text = $"管理器 {currentVersion} 已是当前版本（GitHub）";
                summary.Add($"管理器 {currentVersion} 已是当前版本");
            }
        }
        catch (Exception ex) when (ex is ServiceException or HttpRequestException or TaskCanceledException or JsonException)
        {
            managerError = ex;
            VersionDetail.Text = $"管理器 {currentVersion} · GitHub 更新检查失败";
            summary.Add("管理器更新检查失败");
        }

        available.Clear();
        availableFydsh.Clear();

        var fydshInstalled = installed.Where(mod => mod.Record.Origin.Source == "fydsh" && !string.IsNullOrEmpty(mod.Record.Origin.FydshId)).ToArray();
        if (fydshInstalled.Length > 0)
        {
            try
            {
                var catalog = await NexusClient.SearchFydshMods();
                var map = catalog.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var mod in fydshInstalled)
                {
                    if (map.TryGetValue(mod.Record.Origin.FydshId!, out var remoteMod) &&
                        NexusClient.IsFydshUpdateAvailable(remoteMod, mod))
                    {
                        availableFydsh[mod.Key] = remoteMod;
                    }
                }
                summary.Add($"分享站模组 {availableFydsh.Count} 个可更新");
            }
            catch
            {
                summary.Add("分享站模组更新检查失败");
            }
        }

        var nexusInstalled = installed.Where(mod => mod.Record.Origin.Source == "nexus" && mod.Record.Origin.NexusModId.HasValue).ToArray();
        if (nexusInstalled.Length > 0)
        {
            var key = preferences.GetNexusKey();
            if (string.IsNullOrEmpty(key)) summary.Add("Nexus 模组更新需要 API Key");
            else
            {
                int failed = 0;
                foreach (var mod in nexusInstalled)
                {
                    try
                    {
                        var files = await NexusClient.Files(mod.Record.Origin.NexusModId!.Value, key);
                        var update = files.FirstOrDefault(file => file.Id != mod.Record.Origin.NexusFileId && NexusClient.IsNewer(file.Version, mod.Record.Version));
                        if (update is not null) available[mod.Key] = update;
                    }
                    catch
                    {
                        failed++;
                    }
                }
                summary.Add(failed == 0
                    ? $"Nexus 模组 {available.Count} 个可更新"
                    : $"Nexus 模组 {available.Count} 个可更新（{failed} 个检查失败）");
            }
        }

        RenderMods();
        if (managerError is not null && fydshInstalled.Length == 0 && nexusInstalled.Length == 0)
            throw managerError;
        StatusText.Text = string.Join(" · ", summary) + "。";
    }

    private async Task Run(Func<Task> operation)
    {
        if (busy) return;
        busy = true;
        NavigationBar.IsEnabled = false;
        Workspace.IsEnabled = false;
        LaunchButton.IsEnabled = false;
        try { await operation(); }
        catch (Exception ex)
        {
            StatusText.Text = ex switch
            {
                UnauthorizedAccessException or System.Security.SecurityException => "当前 Windows 用户没有访问所需目录的权限。请检查游戏目录权限。",
                ServiceException => ex.Message,
                TaskCanceledException => "网络请求超时，请检查网络连接或代理设置。",
                HttpRequestException => "网络连接失败，请检查网络连接或代理设置。",
                _ => ex.Message
            };
        }
        finally
        {
            busy = false;
            NavigationBar.IsEnabled = true;
            Workspace.IsEnabled = true;
            LaunchButton.IsEnabled = game is not null;
        }
    }

    private GameInstallation RequireGame() => game ?? throw new InvalidOperationException("请先在设置中选择游戏目录。");
    private ModRegistry RequireRegistry() => registry ?? throw new InvalidOperationException("请先在设置中选择游戏目录。");
    private static string SourceName(string source) => source switch
    {
        "fydsh" => "FYDSH.TOP",
        "nexus" => "Nexus Mods",
        "github" => "GitHub",
        _ => "本地"
    };
    private static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private async void ChooseGame(object sender, RoutedEventArgs args) => await Run(async () =>
    {
        var picker = new OpenFileDialog { Title = "选择 Mayday Airways 正式版", Filter = "Mayday Airways|MaydayAirways.exe", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        var selected = new GameInstallation(Path.GetDirectoryName(picker.FileName)!);
        preferences.GamePath = selected.Root;
        preferences.Save();
        await SetGame(selected);
    });

    private async void RepairLoader(object sender, RoutedEventArgs args) => await Run(async () =>
    {
        var builder = new LoaderBuilder(RequireGame());
        ApplyLoader(await Task.Run(builder.Repair));
        StatusText.Text = LoaderDetail.Text;
    });

    private async void SaveNexusKey(object sender, RoutedEventArgs args) => await Run(async () =>
    {
        var key = NexusKey.Password.Trim();
        if (key.Length == 0)
        {
            NexusAccount.Text = "请输入 API Key。";
            UiJuice.Reject((Button)sender);
            return;
        }
        var account = await NexusClient.Validate(key);
        preferences.SetNexusKey(key);
        preferences.Save();
        NexusKey.Clear();
        NexusAccount.Text = $"已连接 {account.Name} · {(account.Premium ? "Premium" : "普通账户")}";
        StatusText.Text = "API Key 已保存。";
    });

    private void ChangeUiSound(object sender, RoutedEventArgs args)
    {
        var enabled = SoundToggle.IsChecked == true;
        var previous = preferences.UiSoundEnabled;
        preferences.UiSoundEnabled = enabled;
        try
        {
            preferences.Save();
            UiSound.Enabled = enabled;
            StatusText.Text = enabled ? "界面交互音效已开启。" : "界面交互音效已关闭。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            preferences.UiSoundEnabled = previous;
            SoundToggle.IsChecked = previous;
            StatusText.Text = "无法保存界面音效设置。";
        }
    }

    private async void ImportClick(object sender, RoutedEventArgs args) => await Run(async () =>
    {
        _ = RequireGame();
        var picker = new OpenFileDialog { Title = "添加模组", Filter = "模组文件 (*.zip, *.dll)|*.zip;*.dll", Multiselect = true };
        if (picker.ShowDialog(this) == true) foreach (var file in picker.FileNames) await Import(file);
    });

    private async void ImportDrop(object sender, DragEventArgs args) => await Run(async () =>
    {
        if (args.Data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var file in files) await Import(file);
    });

    private async void OpenPlugins(object sender, RoutedEventArgs args) => await Run(() =>
    {
        var folder = RequireGame().Member(GameInstallation.PluginsPath);
        Directory.CreateDirectory(folder);
        Open(folder);
        return Task.CompletedTask;
    });

    private async void SearchNexus(object sender, RoutedEventArgs args) => await Run(() => BrowseOnline(0));
    private async void SearchKeyDown(object sender, KeyEventArgs args) { if (args.Key == Key.Enter) await Run(() => BrowseOnline(0)); }
    private async void CheckUpdates(object sender, RoutedEventArgs args) => await Run(UpdateVersions);
    private async void OpenFydsh(object sender, RoutedEventArgs args) => await Run(() => { Open(NexusClient.FydshModsPageUrl); return Task.CompletedTask; });
    private async void OpenNexus(object sender, RoutedEventArgs args) => await Run(() => { Open(NexusClient.Page()); return Task.CompletedTask; });
    private async void OpenManagerGitHub(object sender, RoutedEventArgs args) => await Run(() => { Open(NexusClient.ManagerReleasesUrl); return Task.CompletedTask; });
    private async void LaunchGame(object sender, RoutedEventArgs args) => await Run(() => { GameInstallation.Launch(); return Task.CompletedTask; });
    private void FilterChanged(object sender, TextChangedEventArgs args) => RenderMods();
    private void MinimizeWindow(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
}
