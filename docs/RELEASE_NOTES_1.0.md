# GlassDesk 1.0.0 发布说明

发布日期：2026-11-30  
版本：1.0.0  
平台：Windows 11 x64  
构建：Release / 单文件自包含 / win-x64 / .NET 8

## 本版内容

- 桌面层 Dock：挂在桌面图标层之上、普通窗口之下，支持 `Win+D` 后自动回归。
- 设置中心使用 Acrylic / Mica 系统材质；Dock 本体使用模拟玻璃（色调、浓度、噪点、边缘高光、内外阴影、流动高光与图标反光可调）。
- 悬停距离放大、弹簧回弹、点击上跳；点击图标启动应用。
- 标签页 → 分组 → 应用三级结构；每个分组独立保存 Dock 参数与位置。
- 应用管理：拖入 `.lnk` / `.exe`、Shell 图标、去重、删除、拖拽排序。
- 设置中心五分区、深浅色跟随系统、保存/放弃/取消流程、schema 迁移与损坏备份。
- 单实例、托盘、开机启动；Normal / HighRefresh 两档性能模式。
- 单文件、自包含、无需 .NET 运行时、无需管理员权限。

## 产物

- `GlassDesk.exe`
  - 大小：71,290,294 字节
  - 文件版本：1.0.0.0
  - SHA-256：`FD7A950654C031B5E91E85743BEC78D5F486EED5916C82BAD2027A626A1DA5B8`
- `GlassDesk-v1.0-win11-x64.zip`
  - 包含 `GlassDesk.exe`、`使用说明.txt`、`SHA256.txt`
  - SHA-256：`CBB1D6A78CCC59FB284CE6F3F7971A54F5E91F1E3E3C3CC9C2D910D83693AAAC`
- `GlassDesk-v1.0-source.zip`
  - 源码快照（73 个文件）
  - SHA-256：以 `SHA256SUMS.txt` 为准

## 安装与升级

1. 退出正在运行的 GlassDesk。
2. 解压 `GlassDesk-v1.0-win11-x64.zip`，把 `GlassDesk.exe` 放到固定目录。
3. 双击运行；首次启动约 2–6 秒，之后复用 `%TEMP%\.net\GlassDesk` 缓存。
4. 升级时替换 exe 即可；设置保存在 `%APPDATA%\GlassDesk`，不会被覆盖。

## 验证范围

- 本轮只做源码、配置与构建级自检：`dotnet publish` 成功，产物哈希与既有发布包一致。
- 未在 Agent 侧启动应用、点击、截图或做安装/卸载验证；运行态验收由用户在实际 Windows 11 环境完成。

## 已知限制

- 仅支持 Windows 11 x64；Windows 10 1809+ 的桌面层挂载未验证。
- 同一时间只显示一个分组；多 Dock 同时显示尚未实现。
- 全屏游戏/视频可能覆盖 Dock。
- 未做代码签名，SmartScreen 可能提示未知发布者。
