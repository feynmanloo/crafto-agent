using AwA.Arc;
using AwAUI.UI;
using AvaloniaAssistant.UI.Services;
using StreamMark.AwAUI.Extensions;
using StreamMark.AwAUI.Images;
using ArcButton = AwA.Arc.Button;

namespace AvaloniaAssistant.UI.AwaViews;

internal sealed class AwaDocumentPage(string path, string text, Window window) : Component
{
    private readonly ImagePipeline _images = new(new ImagePipelineOptions
    {
        // A local preview may not fetch remote images or load unrelated files.
        Policy = new ImagePolicy { AutoLoad = false, AllowedHosts = [] },
    });

    protected override void OnUnmount() => _images.Dispose();

    private readonly bool _supportsMarkdown = Path.GetExtension(path).ToLowerInvariant()
        is ".md" or ".markdown" or ".docx" or ".xlsx" or ".pptx" or ".pdf";
    private readonly State<bool> _showSource = new(false);
    private readonly State<bool> _openFailed = new(false);

    protected override Node Build() => new Div
    {
        Style = "display:flex;flex-direction:column;height:100%;background:var(--arc-surface);color:var(--arc-foreground);font-family:var(--arc-font-body);",
        OnKeyDown = key =>
        {
            if (key.Key == "Escape")
            {
                key.PreventDefault();
                window.Close();
            }
        },
        Children =
        {
            new Div
            {
                Style = "padding:18px 22px 12px;",
                Children =
                {
                    new TextBlock(Path.GetFileName(path))
                    {
                        Style = "font-size:16px;font-weight:500;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;",
                    },
                    new TextBlock("文字预览 · 版式和排版请打开原文件") { Style = MutedText },
                },
            },
            new Div
            {
                Key = _showSource.Value ? "source" : "preview",
                Style = "flex:1 1 0;min-height:0;overflow:auto;padding:0 22px 18px;",
                TabIndex = 0,
                Children = { BuildDocument() },
            },
            new Div
            {
                Style = "display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:8px;padding:10px 22px 12px;border-top:1px solid var(--arc-border);",
                Children =
                {
                    new TextBlock(FooterText()) { Style = MutedText },
                    new Div
                    {
                        Style = "display:flex;gap:8px;",
                        Children =
                        {
                            _supportsMarkdown ? new ArcButton
                            {
                                Children = [new Text(_showSource.Value ? "渲染预览" : "原始文本")],
                                Variant = ButtonVariant.Secondary,
                                OnClick = _ => _showSource.Value = !_showSource.Value,
                            } : null,
                            new ArcButton
                            {
                                Children = [new Text("关闭")],
                                Variant = ButtonVariant.Secondary,
                                OnClick = _ => window.Close(),
                            },
                            new ArcButton
                            {
                                Children = [new Text("打开原文件")],
                                OnClick = async _ => await OpenOriginalAsync(),
                            },
                        },
                    },
                },
            },
        },
    };

    private const string MutedText = "font-size:12px;color:var(--arc-text-muted);";

    private Node BuildDocument() => _supportsMarkdown && !_showSource.Value
        ? new Markdown
        {
            Text = text,
            OpensLinks = false,
            FontSize = 13,
            Services = new MarkdownServices
            {
                Images = _images,
                Plugins = [new MarkdownHighlightPlugin()],
                CodeBlocks = new CodeBlockOptions { CollapseAfterLines = 0, ShowDownload = false },
            },
        }
        : new SelectableTextBlock(text)
        {
            Style = "white-space:pre-wrap;overflow-wrap:break-word;font-size:13px;line-height:21px;",
        };

    private string FooterText() => _openFailed.Value
        ? "无法打开原文件。"
        : text.Length >= Ui.PreviewMaxChars
            ? "内容较长，只显示了前面一部分；完整内容请打开原文件。"
            : "内容已完整显示。";

    private async Task OpenOriginalAsync()
    {
        var platform = window.Platform;
        try
        {
            if (platform is not null && await platform.Files.TryGetFileFromPathAsync(path) is { } file
                && await platform.Launcher.LaunchFileAsync(file))
            {
                _openFailed.Value = false;
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Preserve the existing shell-launch fallback on incomplete native backends.
        }

        _openFailed.Value = !File.Exists(path) || !Ui.OpenExternal(path);
    }
}
