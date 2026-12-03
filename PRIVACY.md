# 隐私说明

GlassDesk 是一个本地运行的 Windows 桌面工具。它不联网、不收集、不上传、不出售个人信息，也不包含账号系统、统计 SDK、广告 SDK 或远程日志。

## 1. 本地保存的数据

配置与日志只保存在当前用户的 `%APPDATA%\GlassDesk`：

- `settings.json`：标签页、分组、Dock 参数、全局设置
- `log.txt`：本地运行日志
- `launch.log`：应用启动日志
- `settings.premigrate-*.json`、`settings.bad-*.json`：配置迁移或损坏时的备份

删除整个 `%APPDATA%\GlassDesk` 目录即可清除这些数据。

## 2. 读取的内容

为了让 Dock 显示并启动应用，GlassDesk 会读取你主动拖入的快捷方式或程序：

- `.lnk` 的目标路径与显示名称
- `.exe` 的路径与 Shell 图标
- 当前分组中保存的路径

GlassDesk 不会读取文件内容、浏览器历史、聊天记录、通讯录或其他个人文件，也不会把路径发送到任何服务器。

## 3. 网络

GlassDesk 运行时不发起网络请求，不检查更新，不下载远程资源。所有界面、图标和主题都来自本地程序与 Windows Shell。

## 4. 开机启动

“开机启动”只会在当前用户的：

```text
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
```

写入一个名为 `GlassDesk` 的字符串值，指向当前 `exe` 的绝对路径。不会创建系统服务，也不会请求管理员权限。关闭开关或卸载时会删除该值。

## 5. 权限

GlassDesk 以当前用户权限运行，不需要管理员权限。桌面层挂载、Shell 图标读取、快捷方式解析都在当前用户会话内完成。

## 6. 联系方式

如发现隐私说明与实现不一致，请通过仓库 Issue 联系维护者。
