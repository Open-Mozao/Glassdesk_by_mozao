# GlassDesk

> Windows 11 桌面 Dock 与桌面美化工具。把常用应用收进一条悬浮在桌面底部的玻璃 Dock，保持桌面干净，也保留顺手。

![platform](https://img.shields.io/badge/platform-Windows%2011%20x64-0078D4)
![.NET](https://img.shields.io/badge/.NET-8-512BD4)
![WPF](https://img.shields.io/badge/WPF-Windows-68217A)
[![version](https://img.shields.io/badge/version-1.0.0-blue)](docs/RELEASE_NOTES_1.0.md)
[![license](https://img.shields.io/badge/license-MIT-green)](LICENSE)

<p align="center">
  <img src="docs/images/dock.png" width="640" alt="GlassDesk Dock">
</p>

## 简介

GlassDesk 是一个基于 **WPF / .NET 8** 的 Windows 11 桌面 Dock。设置中心使用 DWM 的 Acrylic / Mica 材质；Dock 本体挂在桌面层，用半透明纯色、噪点、高光与阴影模拟玻璃，避免系统材质在桌面层失效。

它不替代任务栏，也不接管系统开始菜单；它更像是给桌面加了一条可自定义的玻璃应用栏。应用以单文件、自包含的 `exe` 发布，不需要单独安装 .NET 运行时，也不需要管理员权限。

## 功能

- **桌面层 Dock**：挂在桌面图标之上、普通窗口之下，按 `Win+D` 或“显示桌面”后自动回到桌面层。
- **玻璃外观**：设置中心优先 Acrylic / Mica；Dock 本体使用半透明纯色、噪点、边缘高光、内外阴影与流动高光模拟玻璃，支持色调、浓度与图标反光调节。
- **悬停与点击**：图标随鼠标距离放大，弹簧回弹；点击时轻轻上跳并启动应用，弹跳高度可调。
- **分组与标签页**：每个标签页包含多个分组，每个分组保存独立的 Dock 参数；切换分组即切换整套外观与位置。
- **应用管理**：拖入 `.lnk` / `.exe` 即可添加，自动解析目标与 Shell 图标，重复路径去重；支持删除、拖拽排序与原生拖放。
- **设置中心**：左侧五分区导航（Dock 形态 / 玻璃外观 / 交互与动画 / 应用管理 / 高级与性能），右侧卡片式控件，支持深浅色跟随系统。
- **保存与恢复**：设置写入 `%APPDATA%\GlassDesk\settings.json`，带 schema 迁移、防抖保存与损坏备份；关闭设置时可选择保存、放弃或取消。
- **性能模式**：Normal 省电模式空闲停渲染；HighRefresh 高性能模式解除省电节流，帧率上限跟随显示器刷新率。
- **单实例与托盘**：重复启动会直接退出第二个进程，避免多 Dock 冲突；托盘菜单可打开设置、锁定位置、重置位置或退出。
- **开机启动**：写入当前用户的 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，不需要管理员权限。
- **自包含发布**：单文件 `GlassDesk.exe`，首次启动解压到 `%TEMP%\.net\GlassDesk`，之后复用缓存。

## 下载与运行

发布包在本仓库的 **Releases** 页面。当前版本：

- `GlassDesk-v1.0-win11-x64.zip`：包含 `GlassDesk.exe`、使用说明与 SHA-256
- `GlassDesk.exe`：单文件自包含主程序
- `GlassDesk-v1.0-source.zip`：对应版本的源码快照

系统要求：

- Windows 11 x64（推荐 22H2 及以上）
- 不需要安装 .NET 运行时
- 不需要管理员权限
- 需要 `explorer.exe` 正常运行，Dock 才能挂到桌面层

`exe` 未做代码签名，Windows SmartScreen 可能提示“未知发布者”；请确认来源后选择“更多信息 → 仍要运行”。

## 快速开始

1. 把 `GlassDesk.exe` 放到一个固定目录，例如 `D:\Tools\GlassDesk\`；移动后请在设置里重新勾选“开机启动”。
2. 双击运行。首次启动会把运行时解压到 `%TEMP%\.net\GlassDesk`，约 2–6 秒；之后启动会复用缓存。
3. 桌面底部出现 Dock，托盘区出现 GlassDesk 图标；右键托盘可打开设置中心或退出。
4. 在“应用管理”里把桌面、开始菜单或资源管理器中的 `.lnk` / `.exe` 拖进分组。
5. 在“Dock 形态”“玻璃外观”“交互与动画”中调整外观；每个分组独立保存。

完整操作说明见 [docs/USAGE.md](docs/USAGE.md)。

## 构建

准备环境：

- Windows 11 x64
- .NET 8 SDK（Windows 版；本项目使用 8.0.428 验证）
- 如使用 Visual Studio，请勾选 .NET 桌面开发 / WPF 工作负载
- PowerShell 7 或 Windows PowerShell 5.1

```powershell
dotnet restore .\GlassDesk.sln
dotnet build .\GlassDesk.sln -c Release
dotnet publish .\GlassDesk.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:PublishReadyToRun=true `
  -p:IncludeAllContentForSelfExtract=true `
  -o .\release-v1.0\app
```

产物：

```text
release-v1.0/app/GlassDesk.exe
```

更完整的工具链、发布参数与校验说明见 [docs/BUILD.md](docs/BUILD.md)。

## 项目结构

```text
App.xaml / App.xaml.cs          应用启动、主题、单实例与主窗口
MainWindow.xaml(.cs)            设置中心：分组、Dock 参数、应用管理、保存流程
DockWindow.xaml(.cs)            桌面 Dock：布局、玻璃、悬停放大、点击弹跳
Controls/                       图标控件、插入指示器
Converters/                     枚举与值转换器
Dialogs/                        未保存更改确认
Interop/                        DWM、Win32、Shell 图标、窗口材质
Models/                         Dock 设置、全局设置、分组与工作区
Services/                       设置存储、图标队列、自启、桌面层挂载、日志
Styles/ Themes/                 设置中心样式与深浅色资源
Assets/                         应用图标与设计源图
tools/                          图标生成脚本（仅构建期）
docs/                           构建、使用与发布说明
```

## 数据与隐私

GlassDesk 不联网、不收集、不上传个人信息，也不包含账号、统计或广告 SDK。

本地数据位于 `%APPDATA%\GlassDesk`：

- `settings.json`：分组、Dock 参数、全局设置
- `log.txt` / `launch.log`：本地运行日志
- `settings.premigrate-*.json` / `settings.bad-*.json`：迁移与损坏备份

应用会读取你拖入的 `.lnk` / `.exe` 路径与 Shell 图标，用于显示和启动；不会读取文件内容，也不会把路径发送到网络。完整说明见 [PRIVACY.md](PRIVACY.md)。

## 已知限制

- 仅支持 Windows 11 x64；Windows 10 1809+ 可能可运行，但桌面层挂载未验证。
- 同一时间只运行一个实例；重复双击会退出第二个进程。
- 同一时间只显示一个分组；多 Dock 同时显示尚未实现。
- 全屏游戏 / 视频可能覆盖 Dock，这是桌面层窗口的正常行为。
- 多显示器、缩放比例变化后位置可能偏移，可在设置里“重置 Dock 位置”。
- 单文件首次启动需要解压，冷启动约 2–6 秒。
- 未做代码签名，SmartScreen 提示属于预期行为。

## 文档

- [使用说明](docs/USAGE.md)
- [构建与发布](docs/BUILD.md)
- [1.0.0 发布说明](docs/RELEASE_NOTES_1.0.md)
- [更新日志](CHANGELOG.md)
- [隐私说明](PRIVACY.md)
- [贡献指南](CONTRIBUTING.md)
- [行为准则](CODE_OF_CONDUCT.md)
- [安全策略](SECURITY.md)

## 致谢

感谢 WPF、.NET 与 Windows Shell / DWM 提供的桌面能力。截图中的第三方应用图标仅用于展示 Dock 的收纳效果，相关商标归各自权利人所有。

## License

[MIT](LICENSE)
