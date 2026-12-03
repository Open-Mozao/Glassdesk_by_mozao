# 贡献指南

感谢你愿意为 GlassDesk 提交 Issue 或 Pull Request。请在参与前阅读 [LICENSE](LICENSE)、[CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) 与 [PRIVACY.md](PRIVACY.md)。

## 提交 Issue

- Bug 请使用 Bug report 模板，写清 Windows 版本、显示缩放、显示器配置、GlassDesk 版本与复现步骤。
- 请先搜索已有 Issue，避免重复。
- 请勿在公开 Issue 中上传个人路径、用户名、聊天记录、未授权素材或安全漏洞细节。

## 提交 Pull Request

1. 从 `main` 创建分支，保持改动聚焦。
2. 不提交 `bin/`、`obj/`、`publish/`、`release-*/`、`*.exe`、日志或本地截图。
3. 不提交来源不明或未获授权的图标、字体、图片与音频。
4. 提交前至少运行：

```powershell
dotnet restore .\GlassDesk.sln
dotnet build .\GlassDesk.sln -c Release
```

5. 在 PR 描述中说明改动、影响范围与验证方式。涉及界面的改动请附截图（注意遮挡个人信息）。

## 代码风格

- C# 使用 4 空格缩进，遵循现有命名与文件组织。
- XAML 使用 4 空格缩进，资源键与现有主题保持一致。
- 不引入新的第三方 NuGet 包或 UI 框架，除非在 PR 中说明必要性。
- 文档使用简体中文，命令与路径保持可复制。

## 版权

提交 PR 即表示你确认自己有权提交相应代码或素材，并同意按本仓库的 [MIT License](LICENSE) 分发你的贡献。请勿提交你无权授权的第三方内容。
