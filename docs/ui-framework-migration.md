# 桌面 UI 框架迁移

桌面入口使用 AwAUI 0.3.16；控件、主题、字体、Markdown 和高亮来自 AwA.Arc 0.3.7（NuGet `AwAUI.Arc.*`）。参考 [AwAUI 官方导航](https://awaui.com/llms.txt)的 Avalonia 迁移、C# 组件、布局和平台服务文档。

- `AssistantApp` 创建原生窗口并管理关闭、位置、缩放和截图。`AwaShell` 连接侧栏、页面和弹层，`AwaViews/` 内的强类型组件订阅现有 ViewModel，不重写 Agent、设置或会话存储。
- 保留原侧栏、首页、会话和结果区、工作台、设置、工具、MCP 和插件分区。控件尺寸、留白、焦点和弹层细节使用 AwAUI / Arc 的实现，不要求像素一致。
- 文件选择、剪贴板、拖放和文档预览通过当前原生窗口实现。聊天 Markdown 不自动拉取图片；明确点击时只允许打开 HTTP(S) 链接。
- `AvaloniaAssistant` 的产品名、程序集名、可执行文件名与用户数据目录仍保留，它们不是 Avalonia 依赖。`docs/research.md` 和早期交互评审是历史记录。

## 验证依赖和发布

在干净目录构建，并将 `project.assets.json`、`.deps.json` 和发布文件交给依赖门禁。脚本还检查项目直接引用；在 CI 中它会阻止带旧库的归档上传。

```bash
check_dir=$(mktemp -d)
dotnet build Avalonia.Assistant.slnx -c Release --artifacts-path "$check_dir/build"
dotnet publish src/AvaloniaAssistant.Desktop -c Release -r osx-arm64 -p:PublishAot=true \
  --artifacts-path "$check_dir/aot" -o "$check_dir/publish"
python3 eng/verify-ui-dependencies.py --artifacts "$check_dir/build" \
  --artifacts "$check_dir/aot/obj" --artifacts "$check_dir/publish"
```

在 Windows x64 上用 `win-x64` 和已安装的 MSVC/Windows SDK 发布；在 Apple Silicon Mac 上用 `osx-arm64` 和 Xcode Command Line Tools 或 Xcode 发布。正常开启应用和截图验收可使用 [`README.md`](../README.md) 中的隔离数据目录与 `--page` 参数。
