# 构建与发布

本文说明如何从源码构建 GlassDesk 1.0.0 的单文件 Windows x64 版本。

## 1. 环境

本次发布使用：

- Windows 11 x64
- .NET SDK 8.0.428
- WPF / `net8.0-windows`
- PowerShell 7 或 Windows PowerShell 5.1

构建 WPF 项目需要 .NET 8 SDK（Windows 版）；如果使用 Visual Studio，请勾选 **.NET 桌面开发 / WPF** 工作负载。项目不引用第三方 NuGet 包。

## 2. 还原与编译

```powershell
dotnet restore .\GlassDesk.sln
dotnet build .\GlassDesk.sln -c Release
```

当前源码编译结果为 0 警告、0 错误。

## 3. 发布单文件

`GlassDesk.csproj` 的 Release 配置已经启用单文件、自包含、压缩、ReadyToRun 与启动解压。仍建议显式传入参数，避免不同 SDK 默认值差异：

```powershell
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

发布时把 `app\GlassDesk.exe` 复制到 `release-v1.0\` 根目录，再与使用说明一起压缩；整个 `release-v1.0/` 只作为本地产物和 Release 附件，不提交进仓库。

## 4. 校验

```powershell
Get-Item .\release-v1.0\app\GlassDesk.exe | Select-Object Name, Length
Get-FileHash .\release-v1.0\app\GlassDesk.exe -Algorithm SHA256
```

文件版本应为 `1.0.0.0`，产品版本为 `1.0.0`。

## 5. 发布包结构

GitHub Release 建议上传：

```text
GlassDesk.exe                   # 单文件主程序
GlassDesk-v1.0-win11-x64.zip    # exe + 使用说明 + SHA256
GlassDesk-v1.0-source.zip       # 源码快照
SHA256SUMS.txt                  # 三个产物的校验值
```

仓库本身只提交源码；`release-v1.0/`、`*.exe`、`*.zip` 被 `.gitignore` 排除，避免把二进制塞进 Git 历史。

## 6. 注意

- 不要用 `Debug` 配置发布；Debug 产物不是单文件，且包含调试符号。
- 发布前确认当前目录没有正在运行的 `GlassDesk.exe`，否则输出文件可能被占用。
- 单文件首次启动会解压到 `%TEMP%\.net\GlassDesk`，冷启动约 2–6 秒。
- 当前发布未做代码签名，SmartScreen 可能提示未知发布者。
