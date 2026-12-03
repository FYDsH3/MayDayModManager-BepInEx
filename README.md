# MayDayModManager+BepInEx

Mayday Airways 的 Windows 模组管理器。提供 BepInEx 自动部署与修复、本地模组管理，以及 [FYDSH.TOP 模组分享站](https://ai.fydsh.top/mods/)（`MayDay Airways` 模组分组）与 [Nexus Mods](https://www.nexusmods.com/maydayairways/mods) 在线模组搜索、下载与更新检查。

## 下载与使用

1. 确保系统已安装 Windows x64 版 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)。
2. 前往 [GitHub Releases](https://github.com/FYDsH3/MayDayModManager-BepInEx/releases/latest) 下载最新的 `MayDayModManager-BepInEx-x.x.x.zip` 压缩包并解压。
3. 运行 `MayDayModManager+BepInEx.exe`（发布包内的可执行文件已内置 BepInEx 5.4.23.5 x64 Mono 加载器资源，检测到游戏目录后即可一键部署或修复）。

## 主要功能

- **加载器部署与修复**：自动识别 Steam 游戏安装路径，一键部署、校验修复或卸载恢复 BepInEx 加载器。
- **本地模组管理**：支持手动导入 `.zip` / `.dll` 模组包、解析包内 `manifest.json` 元数据、一键启用/禁用模组，并在替换升级时保留已有配置文件。
- **双源在线下载**：在「下载」页并行检索 [FYDSH.TOP](https://ai.fydsh.top/mods/)（`MayDay Airways` 分组，支持直接下载安装）与 Nexus Mods（配置个人 API Key 后支持在线检索及会员直连下载）。
- **版本与模组更新**：管理器版本更新固定通过 [GitHub Releases](https://github.com/FYDsH3/MayDayModManager-BepInEx/releases) 检查（API 匿名限流时自动回退至网页端重定向与 Atom 订阅源解析）。在「设置 → 版本与更新」点击「检查更新」可同时检查管理器新版本，以及已安装的 FYDSH.TOP 和 Nexus Mods 在线模组更新（本地手动导入的模组不检查在线更新）。

## 从源码构建

Git 主分支仅跟踪管理器源码、字体与打包脚本（不含编译产物与 `embedded/` 第三方加载器二进制，预编译完整包请在 [Releases](https://github.com/FYDsH3/MayDayModManager-BepInEx/releases) 下载）。

在 Windows 安装 .NET 8 SDK 和 Desktop Runtime 后可执行构建：

```powershell
.\scripts\build-exe.ps1 -Preview
```

要生成内置加载器的单文件构建，可先从已有的兼容 BepInEx 安装目录与游戏副本生成 `embedded` 资源再打包：

```powershell
.\scripts\New-LoaderBundle.ps1 -LoaderRoot <BepInEx安装根目录> -GameRoot <游戏副本目录> -OutputPath .\embedded
.\scripts\build-exe.ps1 -Preview -LoaderResources .\embedded
```

## 许可

管理器源码采用 [MIT](LICENSE) 许可。Nunito 和 Noto Sans SC 字体的许可见 [OFL-LICENSES.txt](assets/fonts/OFL-LICENSES.txt)。BepInEx 由其上游项目按 LGPL-2.1 发布，Unity Mono 及其他运行时依赖遵循各自的上游许可。

- [BepInEx 5.4.23.5](https://github.com/BepInEx/BepInEx/tree/v5.4.23.5)
- [Unity Mono](https://github.com/Unity-Technologies/mono)
