# MayDayModManager+BepInEx

Mayday Airways 的 Windows 模组管理器。提供本地模组管理、FYDSH.TOP（`MayDay Airways` 模组分组）与 Nexus Mods 在线模组搜索下载，以及 BepInEx 自动部署和修复。

## 构建

在 Windows 安装 .NET 8 SDK 和 Desktop Runtime，然后执行构建：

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

管理器版本更新固定通过 [GitHub Releases](https://github.com/FYDsH3/MayDayModManager-BepInEx/releases) 检查与发布（不再使用 Nexus Mods 作为管理器自身更新源）。在「设置 → 版本与更新」点击「检查更新」可同时检查管理器新版本，以及已安装的 [FYDSH.TOP 模组分享站](https://ai.fydsh.top/mods/) 和 Nexus Mods 在线模组更新（本地手动导入的模组不检查更新）。
