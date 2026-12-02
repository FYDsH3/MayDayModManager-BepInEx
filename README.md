# MayDayModManager+BepInEx

Mayday Airways 的 Windows 模组管理器。提供本地模组管理、Nexus Mods 搜索，以及 BepInEx 自动部署和修复。

## 构建

在 Windows 安装 .NET 8 SDK 和 Desktop Runtime：

winget install -e --id Microsoft.DotNet.DesktopRuntime.8

然后执行构建：

    .\scripts\build-exe.ps1 -Preview

要生成内置加载器的构建，从已有的兼容 BepInEx 安装目录与游戏副本生成资源：

    .\scripts\New-LoaderBundle.ps1 -LoaderRoot <BepInEx安装根目录> -GameRoot <游戏副本目录> -OutputPath .\embedded
    .\scripts\build-exe.ps1 -Preview

仓库提供管理器源码和打包脚本。上面的第二组命令使用你本机提供的加载器文件。

## 许可

管理器源码采用 MIT。Nunito 和 Noto Sans SC 的许可见 [OFL-LICENSES.txt](assets/fonts/OFL-LICENSES.txt)。BepInEx 由其上游项目按 LGPL-2.1 发布，Unity Mono 及其他依赖遵循各自的上游许可。

- [BepInEx 5.4.23.5](https://github.com/BepInEx/BepInEx/tree/v5.4.23.5)
- [Unity Mono](https://github.com/Unity-Technologies/mono)

## 更新

管理器默认检查 [GitHub Releases](https://github.com/FYDsH3/MayDayModManager-BepInEx/releases)。
