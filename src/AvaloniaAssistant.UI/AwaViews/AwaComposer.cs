using System.Collections.Specialized;
using PropertyChangedEventArgs = System.ComponentModel.PropertyChangedEventArgs;
using System.Windows.Input;
using AvaloniaAssistant.Abstractions;
using AvaloniaAssistant.UI.Services;
using AvaloniaAssistant.UI.ViewModels;
using AwA.Arc;
using AwAUI.Controls.Primitives;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using Button = AwAUI.UI.Button;
using Input = AwAUI.UI.Input;
using TextArea = AwAUI.UI.TextArea;
using DialogHost = AwAUI.Controls.DialogHost;
using Popup = AwAUI.Controls.Popup;
using ScrollViewer = AwAUI.Controls.ScrollViewer;
using ToolTip = AwAUI.Controls.ToolTip;
using static AvaloniaAssistant.UI.AwaViews.AwaComposerControls;

namespace AvaloniaAssistant.UI.AwaViews;

public sealed class AwaComposer(ComposerViewModel vm, MainWindowViewModel main) : Component
{
    private enum Menu { None, Model, Permission, WorkStyle, Workspace }

    private sealed record Confirmation(string Title, string Message, string Confirm, string Cancel, bool Acknowledge);

    private readonly Ref<Element> _input = new();
    private readonly Ref<Element> _modelButton = new();
    private readonly Ref<Element> _permissionButton = new();
    private readonly Ref<Element> _workStyleButton = new();
    private readonly Ref<Element> _workspaceButton = new();
    private readonly HashSet<MentionItemViewModel> _references = [];
    private Menu _menu;
    private Confirmation? _confirmation;
    private TaskCompletionSource<bool>? _confirmationResult;
    private bool _acknowledged;
    private (string Title, string Hint)? _dropHint;
    private IDisposable? _dropLeaveTimer;

    // Managers in Build can construct another carrier without changing the mounted VM.
    // A different VM must remount so commands, drop handlers, and subscriptions stay in sync.
    private ComposerViewModel ViewModel => vm;
    private MainWindowViewModel Main => main;
    protected override bool PropsEqual(Component other) => other is AwaComposer composer
        && ReferenceEquals(vm, composer.ViewModel) && ReferenceEquals(main, composer.Main);

    protected override void OnMount()
    {
        vm.PropertyChanged += OnViewModelChanged;
        vm.Models.CollectionChanged += OnCollectionChanged;
        vm.Images.CollectionChanged += OnCollectionChanged;
        vm.MentionItems.CollectionChanged += OnCollectionChanged;
        vm.References.CollectionChanged += OnReferencesChanged;
        vm.SendCommand.CanExecuteChanged += OnCanExecuteChanged;
        vm.ToggleVoiceCommand.CanExecuteChanged += OnCanExecuteChanged;
        vm.FocusRequested += OnFocusRequested;
        vm.ConfirmAsync = ConfirmMissingAsync;
        UpdateReferenceSubscriptions();
        FocusInput();
    }

    protected override void OnUnmount()
    {
        vm.PropertyChanged -= OnViewModelChanged;
        vm.Models.CollectionChanged -= OnCollectionChanged;
        vm.Images.CollectionChanged -= OnCollectionChanged;
        vm.MentionItems.CollectionChanged -= OnCollectionChanged;
        vm.References.CollectionChanged -= OnReferencesChanged;
        vm.SendCommand.CanExecuteChanged -= OnCanExecuteChanged;
        vm.ToggleVoiceCommand.CanExecuteChanged -= OnCanExecuteChanged;
        vm.FocusRequested -= OnFocusRequested;
        if (vm.ConfirmAsync == ConfirmMissingAsync)
        {
            vm.ConfirmAsync = null;
        }

        foreach (var item in _references)
        {
            item.PropertyChanged -= OnViewModelChanged;
        }

        _references.Clear();
        ClearDropLeaveTimer();
        _dropHint = null;
        _menu = Menu.None;
        CompleteConfirmation(false);
        vm.CancelRecording();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e) => Invalidate();
    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Invalidate();
    private void OnCanExecuteChanged(object? sender, EventArgs e) => Invalidate();
    private void OnFocusRequested(object? sender, EventArgs e) => FocusInput(moveToEnd: true);

    private void OnReferencesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateReferenceSubscriptions();
        Invalidate();
    }

    private void UpdateReferenceSubscriptions()
    {
        foreach (var item in _references.Where(item => !vm.References.Contains(item)).ToArray())
        {
            item.PropertyChanged -= OnViewModelChanged;
            _references.Remove(item);
        }

        foreach (var item in vm.References)
        {
            if (_references.Add(item))
            {
                item.PropertyChanged += OnViewModelChanged;
            }
        }
    }

    private void FocusInput(bool moveToEnd = false) => Root?.RequestAfterLayout(() =>
    {
        if (IsMounted && _input.Current is InputElement input)
        {
            input.Focus();
            if (moveToEnd)
            {
                input.SetSelectionRange(input.Value.Length, input.Value.Length);
            }
        }
    });

    protected override string? GlobalStyleSheet => ComposerStyles;

    protected override Node Build() => new Div
    {
        Class = "craft-composer",
        OnKeyDownCapture = OnComposerKeyDown,
        Children =
        [
            vm.HasQueued ? Banner(ArcIcons.Clock, vm.QueuedHint, CommandButton(vm.QueuedCancelLabel, vm.CancelQueueCommand)) : null,
            new Div
            {
                Class = "craft-composer-frame",
                Children =
                [
                    vm.HasImages || vm.HasReferences ? BuildAttachments() : null,
                    vm.ShowMention ? BuildMention() : null,
                    new TextArea
                    {
                        Ref = _input,
                        Class = "craft-composer-input",
                        AriaLabel = vm.Placeholder,
                        Value = vm.Text ?? string.Empty,
                        Placeholder = vm.EffectivePlaceholder,
                        OnInput = e => vm.Text = e.Value,
                        OnKeyDown = OnInputKeyDown,
                        Attributes = { ["rows"] = "3" },
                    },
                    BuildToolbar(),
                    _dropHint is { } hint ? BuildDropHint(hint.Title, hint.Hint) : null,
                ],
            },
            vm.HasActivity ? new Div
            {
                Class = "craft-composer-notice craft-composer-row",
                Role = Role.Status,
                Children = [new ArcSpinner { Class = "craft-composer-spinner" }, Label(vm.ActivityText, 11, Secondary)],
            } : null,
            vm.HasSetupHint ? Banner(ArcIcons.CircleAlert, vm.SetupHint, CommandButton("去设置", vm.OpenSettingsCommand), warning: true) : null,
            vm.HasVoiceError ? Notice(vm.VoiceError, Danger) : null,
            vm.HasImageError ? Notice(vm.ImageError, Warning) : null,
            vm.HasDropNotice ? Notice(vm.DropNotice, Warning) : null,
            BuildFooter(),
            _menu == Menu.Model ? MenuPopup(_modelButton, "模型", PopperAlign.End, BuildModelMenu()) : null,
            _menu == Menu.Permission ? MenuPopup(_permissionButton, "工具权限", PopperAlign.End, BuildPermissionMenu()) : null,
            _menu == Menu.WorkStyle ? MenuPopup(_workStyleButton, "工作模式", PopperAlign.Start, BuildWorkStyleMenu()) : null,
            _menu == Menu.Workspace ? new AwaWorkspacePicker(main, _workspaceButton, CloseMenu) : null,
            _confirmation is { } confirmation ? BuildConfirmation(confirmation) : null,
        ],
    };

    private Node BuildAttachments() => new Div
    {
        Class = "craft-composer-attachments",
        Children =
        [
            vm.HasImages ? new Div { Class = "craft-composer-wrap", Children = [.. vm.Images.Select(BuildImage)] } : null,
            vm.ShowManyImagesHint ? Label(vm.ManyImagesHint, 10.5, Warning) : null,
            vm.HasReferences ? new Div { Class = "craft-composer-wrap", Children = [.. vm.References.Select(BuildReference)] } : null,
        ],
    };

    private static Node BuildImage(PendingImageViewModel item) => Tip(item.Caption, new Div
    {
        Class = "craft-composer-image",
        Children =
        [
            new Image { Source = ImageSource.FromBitmap(item.Thumbnail), Alt = item.Caption, Style = "width:100%; height:100%; object-fit:cover;" },
            item.IsCompressed ? Label("已压缩", 10.5, "#fff", "craft-composer-image-badge") : null,
            Tip("移除这张图", CommandButton(Glyph(ArcIcons.CircleX, 11), item.RemoveCommand, css: "craft-composer-image-remove", label: "移除这张图")),
        ],
    }, item.Image.Id);

    private Node BuildReference(MentionItemViewModel item) => Tip(item.DetailOrMissing, new Div
    {
        Class = item.IsMissing ? "craft-composer-ref craft-composer-ref-missing" : "craft-composer-ref",
        Children =
        [
            Glyph(ArcIcons.Paperclip, 11, Muted),
            Label(item.Name, 11.5, css: "craft-composer-ellipsis", style: "max-width:180px;"),
            Tip("取消引用", CommandButton(Glyph(ArcIcons.CircleX, 11), vm.RemoveReferenceCommand, item, "craft-composer-ref-remove", "取消引用")),
        ],
    }, item.Id);

    private Node BuildMention() => new Div
    {
        Class = "craft-composer-mentions",
        Children = vm.HasMentionItems
            ? [Label("引用文件", 10, Muted, style: "margin:2px 7px 4px;"), .. vm.MentionItems.Select(BuildMentionRow)]
            : [Label(vm.MentionEmptyText, 11, Muted, style: "line-height:16px; margin:6px 8px 7px;")],
    };

    private Node BuildMentionRow(MentionItemViewModel item) => Tip(item.Detail, new Button
    {
        Class = item.IsSelected ? "craft-composer-option craft-composer-selected" : "craft-composer-option",
        OnClick = _ =>
        {
            Run(vm.AcceptMentionCommand, item);
            FocusInput(moveToEnd: true);
        },
        Children =
        [
            new Div { Class = "craft-composer-tile", Style = $"background:{item.TileBackground};", Children = [Glyph(item.Icon, 12, item.IconBrush)] },
            new Div { Class = "craft-composer-option-text", Children = [Label(item.Name, 12, css: "craft-composer-ellipsis"), Label(item.Detail, 10, Muted, "craft-composer-ellipsis")] },
            Label(item.SizeText, 9.5, Muted, style: "flex-shrink:0;"),
        ],
    }, item.Id);

    private Node BuildToolbar() => new Div
    {
        Class = "craft-composer-toolbar",
        Children =
        [
            new Div
            {
                Class = "craft-composer-row craft-composer-tools",
                Children =
                [
                    Tip("添加文件引用（也可以直接拖进来；发送时才读正文）", CommandButton(Glyph(ArcIcons.Paperclip, 16), vm.AttachCommand, css: "craft-composer-icon", label: "添加文件引用")),
                    Tip("引用工作区里的文件（输入 @）", CommandButton(Label("@", 15), vm.OpenMentionCommand, css: "craft-composer-icon", label: "引用工作区里的文件")),
                ],
            },
            Label(vm.InputHint, 10, Muted, "craft-composer-keyhint"),
            new Div
            {
                Class = "craft-composer-row craft-composer-tools craft-composer-trailing",
                Children =
                [
                    Trigger(Menu.Model, _modelButton, ArcIcons.Monitor, vm.ModelLabel, vm.ModelTooltip, extra: "craft-composer-model"),
                    Trigger(Menu.Permission, _permissionButton, ArcIcons.Shield, vm.PermissionLabel, vm.PermissionTooltip, vm.PermissionForeground,
                        vm.IsFullAccess ? "craft-composer-full" : null,
                        vm.PermissionPendingNextRun ? Tip("这一轮仍按切换前的档位执行，下一轮开始生效", Badge("下一轮生效", warning: true)) : null,
                        vm.HasSessionAllowedTools ? Tip("本次对话里点过「都允许」的工具，可恢复逐次确认", Badge(vm.SessionAllowedBadge, warning: true)) : null),
                    Tip(vm.MicTooltip, CommandButton(Glyph(ArcIcons.Mic, 16, vm.MicBrush), vm.ToggleVoiceCommand,
                        css: "craft-composer-icon", label: vm.MicTooltip, enabled: vm.CanUseVoice)),
                    vm.ShowSend ? Tip("发送（Enter）", CommandButton(Glyph(ArcIcons.ArrowUp, 17), vm.SendCommand, css: "craft-composer-send", label: "发送")) : null,
                    vm.ShowStop ? Tip("停止生成", CommandButton(Glyph(ArcIcons.Square, 11), vm.StopCommand, css: "craft-composer-stop", label: "停止生成")) : null,
                ],
            },
        ],
    };

    private Node BuildFooter() => new Div
    {
        Class = "craft-composer-toolbar craft-composer-footer",
        Children =
        [
            new Div
            {
                Class = "craft-composer-row craft-composer-wrap",
                Children =
                [
                    Trigger(Menu.Workspace, _workspaceButton, ArcIcons.Folder, vm.WorkspaceLabel, vm.WorkspacePathHint,
                        adornments: vm.IsWorkspacePinned ? [Badge("已固定")] : []),
                    Trigger(Menu.WorkStyle, _workStyleButton, ArcIcons.Sparkles, vm.WorkStyleLabel, vm.WorkStyleTooltip),
                    Label("本地运行", 10.5, Muted),
                ],
            },
            vm.ShowFullAccessNotice ? new Div
            {
                Class = "craft-composer-row craft-composer-trailing",
                Children = [Glyph(ArcIcons.CircleAlert, 12, Warning), Label("完全访问已开启，工具将直接执行", 11, Warning)],
            } : null,
        ],
    };

    private Node Trigger(Menu menu, Ref<Element> reference, SvgDocument icon, string label, string tip,
        string? color = null, string? extra = null, params Node?[] adornments) => Tip(tip, new Button
    {
        Ref = reference,
        Class = "craft-composer-pill " + extra,
        Style = color is null ? null : $"color:{color};",
        AriaLabel = label,
        Attributes = { ["aria-expanded"] = _menu == menu ? "true" : "false" },
        OnClick = _ =>
        {
            _menu = _menu == menu ? Menu.None : menu;
            Invalidate();
        },
        Children = [Glyph(icon, 13), Label(label, 12, css: "craft-composer-pill-label craft-composer-ellipsis"), .. adornments, Glyph(ArcIcons.ChevronDown, 11)],
    });

    private static Node Banner(SvgDocument icon, string? message, Node action, bool warning = false) => new Div
    {
        Class = warning ? "craft-composer-banner craft-composer-warning-banner" : "craft-composer-banner",
        Role = Role.Status,
        Children = [Glyph(icon, 13, warning ? Warning : Secondary), Label(message, 11.5, css: warning ? "craft-composer-setup-text" : "craft-composer-queue-text craft-composer-ellipsis"), action],
    };

    private static Node Notice(string? message, string color) => new Div
    {
        Class = "craft-composer-notice",
        Role = Role.Status,
        Children = [Label(message, 11, color)],
    };

    private static Node BuildDropHint(string title, string hint) => new Div
    {
        Class = "craft-composer-drop",
        Children = [Glyph(ArcIcons.Paperclip, 18), Label(title, 12.5), Label(hint, 10.5, Muted)],
    };

    private Node MenuPopup(Ref<Element> anchor, string title, PopperAlign align, Node content) => new Popup
    {
        Anchor = anchor,
        IsOpen = true,
        IsOpenChanged = open => { if (!open) CloseMenu(); },
        Side = Side.Top,
        Align = align,
        AriaLabel = title,
        Class = "craft-composer-popup",
        Content = content,
    };

    internal bool IsAutomationMenuOpen => _menu != Menu.None;

    internal void ShowAutomationMenu(string menu)
    {
        _menu = menu switch
        {
            "model" => Menu.Model,
            "permission" => Menu.Permission,
            "workstyle" => Menu.WorkStyle,
            "workspace" => Menu.Workspace,
            _ => throw new ArgumentException("Unknown composer menu.", nameof(menu)),
        };
        Invalidate();
    }

    internal void ShowDropPreview() => SetDropHint(
        ("松开即引用这 2 个文件", "和 @ 引用走同一条路，发送时才读正文"));

    private void CloseMenu()
    {
        _menu = Menu.None;
        Invalidate();
    }

    private Node BuildModelMenu()
    {
        var groups = vm.Models.GroupBy(model => string.IsNullOrWhiteSpace(model.ProviderName) ? "模型" : model.ProviderName);
        var rows = new List<Node>();
        foreach (var group in groups)
        {
            rows.Add(Label(group.Key, 10.5, Muted, style: "margin:8px 9px 3px;"));
            rows.AddRange(group.Select(BuildModelRow));
        }

        if (rows.Count == 0)
        {
            rows.Add(Label("还没配模型：去设置里添加一套（地址、Key、模型名），保存后这里就能选。", 11.5, Secondary,
                style: "line-height:17px; margin:8px 9px 9px;"));
        }

        return new Div
        {
            Style = "width:330px; padding:7px 8px 8px;",
            Children =
            [
                Label("模型", 12.5, style: "font-weight:600; margin:3px 9px;"),
                new ScrollViewer { VerticalScroll = true, HorizontalScroll = false, Style = "max-height:340px;", Content = new Div { Children = [.. rows] } },
            ],
        };
    }

    private Node BuildModelRow(ModelOption model)
    {
        var selected = string.Equals(model.Id, vm.CurrentProfileId, StringComparison.Ordinal);
        var context = model.ContextWindow > 0
            ? $"{model.ContextWindow / 1000d:0.#}k 上下文{(model.ContextWindowEstimated ? "*" : string.Empty)}"
            : string.Empty;
        var detail = string.Join(" · ", new[] { context, model.Description }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return Option(model.Name, detail, selected, () =>
        {
            CloseMenu();
            _ = vm.SetModelAsync(model.Id);
        }, tag: selected ? Badge("使用中") : null, key: model.Id);
    }

    private Node BuildPermissionMenu() => new Div
    {
        Class = "craft-composer-menu",
        Style = "width:334px;",
        Children =
        [
            Label("工具权限", 12.5, style: "font-weight:600;"),
            Label(vm.PermissionDetail, 11.5, Secondary, style: "line-height:17px;"),
            vm.HasSessionAllowedTools ? new Div
            {
                Class = "craft-composer-allowance",
                Children =
                [
                    Label($"本次对话已放行 {vm.SessionAllowedCount} 个工具，不再逐次确认", 11, Warning),
                    ActionButton(Label("恢复逐次确认", 11.5, Warning), () => { CloseMenu(); Run(vm.ResetSessionAllowedCommand); }),
                ],
            } : null,
            Divider(),
            PermissionOption(PermissionMode.Workspace, "工作区可写", "执行命令、调用 MCP 前先问你"),
            PermissionOption(PermissionMode.FullAccess, "完全访问", "所有工具直接执行，不再逐次确认"),
            PermissionOption(PermissionMode.ReadOnly, "只读", "不改文件、不执行命令"),
        ],
    };

    private Node PermissionOption(PermissionMode mode, string label, string detail) => Option(label, detail,
        vm.Permission == mode, () => _ = SetPermissionAsync(mode), mode == PermissionMode.FullAccess ? Warning : null);

    private async Task SetPermissionAsync(PermissionMode mode)
    {
        CloseMenu();
        if (mode == PermissionMode.FullAccess && !PermissionModeText.SkipsApproval(vm.Permission)
            && !await AskAsync(new Confirmation("确认允许完全访问？",
                "开启完全访问后，所有任务都会跳过确认步骤、直接操作这台电脑。请只在信任的任务里开启，包括以下内容：",
                "允许完全访问", "取消", Acknowledge: true)))
        {
            return;
        }

        if (IsMounted)
        {
            await vm.SetPermissionAsync(mode);
        }
    }

    private Node BuildWorkStyleMenu() => new Div
    {
        Class = "craft-composer-menu",
        Style = "width:320px;",
        Children =
        [
            Label("工作模式", 12.5, style: "font-weight:600;"),
            Label("决定这一轮怎么干：直接执行、先出计划、还是只回答不动手。切换后下一轮生效。", 11.5, Secondary, style: "line-height:17px;"),
            Divider(),
            WorkOption(WorkStyleText.Craft, "执行", "直接干活，边做边给结果"),
            WorkOption(WorkStyleText.Plan, "计划", "先出分步计划，等你确认再执行"),
            WorkOption(WorkStyleText.Ask, "仅问答", "只回答、读文件、做分析，不动手"),
        ],
    };

    private Node WorkOption(string mode, string label, string detail) => Option(label, detail,
        string.Equals(vm.WorkStyle, mode, StringComparison.Ordinal), () =>
        {
            CloseMenu();
            _ = vm.SetWorkStyleAsync(mode);
        });

    private Task<bool> ConfirmMissingAsync(string title, string message, string confirm, string cancel)
        => AskAsync(new Confirmation(title, message, confirm, cancel, Acknowledge: false));

    private Task<bool> AskAsync(Confirmation confirmation)
    {
        if (!IsMounted || _confirmationResult is not null)
        {
            return Task.FromResult(false);
        }

        _confirmation = confirmation;
        _acknowledged = false;
        _confirmationResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Invalidate();
        return _confirmationResult.Task;
    }

    private void CompleteConfirmation(bool confirm)
    {
        var result = _confirmationResult;
        if (result is null)
        {
            return;
        }

        _confirmationResult = null;
        _confirmation = null;
        _acknowledged = false;
        if (IsMounted)
        {
            Invalidate();
        }

        result.TrySetResult(confirm);
    }

    private Node BuildConfirmation(Confirmation confirmation) => new DialogHost
    {
        Title = confirmation.Title,
        Description = confirmation.Message,
        IsOpen = true,
        ShowCloseButton = false,
        IsLightDismissEnabled = false,
        IsOpenChanged = open => { if (!open) CompleteConfirmation(false); },
        Content = new Div
        {
            Class = "craft-composer-confirmation",
            OnKeyDownCapture = e =>
            {
                if (!e.IsComposing && e.Key == KeyValues.Escape)
                {
                    Consume(e);
                    CompleteConfirmation(false);
                }
            },
            Children =
            [
                confirmation.Acknowledge ? new Div
                {
                    Class = "craft-composer-confirmation-risks",
                    Children =
                    [
                        Risk("文件操作", "读取、创建、修改、上传或删除这台电脑上任意位置的文件"),
                        Risk("终端命令", "执行命令、安装软件和更改系统设置"),
                        Risk("访问互联网", "访问网站、发送数据并使用已启用的 MCP 连接器"),
                        new AwAUI.Controls.CheckBox
                        {
                            IsChecked = _acknowledged,
                            IsCheckedChanged = value => { _acknowledged = value == true; Invalidate(); },
                            Children = [new Text("我已了解风险，并对自己的数据安全负责")],
                        },
                    ],
                } : null,
                new Div
                {
                    Class = "craft-composer-dialog-actions",
                    Children =
                    [
                        ActionButton(new Text(confirmation.Cancel), () => CompleteConfirmation(false)),
                        ActionButton(new Text(confirmation.Confirm), () => CompleteConfirmation(true), "craft-composer-primary",
                            enabled: !confirmation.Acknowledge || _acknowledged),
                    ],
                },
            ],
        },
    };

    private static Node Risk(string title, string detail) => new Div
    {
        Children = [Label(title, 12.5, style: "font-weight:600;"), Label(detail, 11, Secondary)],
    };

    private void OnComposerKeyDown(KeyEvent e)
    {
        if (e.Key == KeyValues.Escape && !e.IsComposing && vm.IsRecording && _confirmation is null)
        {
            Consume(e);
            vm.CancelRecording();
        }
    }

    private void OnInputKeyDown(KeyEvent e)
    {
        if (e.IsComposing)
        {
            return;
        }

        // Do not cancel the editor's ordinary text paste. Native clipboards can contain both.
        if ((e.HasPrimaryModifier || e.Modifiers.HasFlag(KeyModifiers.Control))
            && (e.PhysicalKey == PhysicalKey.KeyV || string.Equals(e.Key, "v", StringComparison.OrdinalIgnoreCase)))
        {
            _ = TryPasteImageAsync();
        }

        var shift = e.Modifiers.HasFlag(KeyModifiers.Shift);
        if (vm.ShowMention)
        {
            switch (e.Key)
            {
                case "ArrowDown" when vm.HasMentionItems:
                    Consume(e);
                    vm.MoveMention(1);
                    return;
                case "ArrowUp" when vm.HasMentionItems:
                    Consume(e);
                    vm.MoveMention(-1);
                    return;
                case KeyValues.Enter when vm.HasMentionItems && !shift:
                    Consume(e);
                    vm.AcceptCurrentMention();
                    FocusInput(moveToEnd: true);
                    return;
                case KeyValues.Escape:
                    Consume(e);
                    Run(vm.CloseMentionCommand);
                    return;
            }
        }

        if (e.Key != KeyValues.Enter || shift)
        {
            return;
        }

        Consume(e);
        if (vm.IsRecording)
        {
            Run(vm.ToggleVoiceCommand);
        }
        else if (vm.IsSending)
        {
            vm.SendAfterReading();
        }
        else if (vm.IsTranscribing)
        {
            vm.SendAfterTranscription();
        }
        else
        {
            Run(vm.SendCommand);
        }
    }

    private async Task TryPasteImageAsync()
    {
        var clipboard = HostWindow?.Platform.Clipboard ?? Platform.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        Bitmap? bitmap;
        try
        {
            bitmap = await clipboard.GetImageAsync();
        }
        catch
        {
            // Unsupported or unavailable image data does not interfere with normal text paste.
            return;
        }

        if (bitmap is not null)
        {
            await Ui.OnUiAsync(() =>
            {
                if (!IsMounted)
                {
                    bitmap.Dispose();
                }
                else if (!vm.AddImage(bitmap))
                {
                    bitmap.Dispose();
                    vm.NotifyImageError("这张图没能保存到数据目录，检查写入权限或磁盘空间。");
                }
            });
        }
    }

    // The active page's content wrapper calls these handlers. The sidebar and status bar
    // intentionally aren't drop targets, and the composer does not register a second handler.
    public void OnDragOver(DragEvent e)
    {
        if (!IsMounted)
        {
            return;
        }

        ClearDropLeaveTimer();
        var payload = ComposerDropPayload.Read(e.Data);
        var files = payload.Paths.Where(path => !Directory.Exists(path)).ToArray();
        var folders = payload.Paths.Count - files.Length;
        if (files.Length == 0 && !payload.HasBitmap)
        {
            if (folders > 0)
            {
                e.Effect = DragDropEffects.None;
                SetDropHint(("文件夹不能直接拖进来", "把工作区切到那个目录，再用 @ 引用里面的文件"));
            }
            else
            {
                SetDropHint(null);
            }
            return;
        }

        if (!payload.Accepts || !e.AllowedEffects.HasFlag(DragDropEffects.Copy))
        {
            SetDropHint(null);
            return;
        }

        e.Effect = DragDropEffects.Copy;
        e.PreventDefault();
        SetDropHint(DescribeDrop(files, payload.HasBitmap));
    }

    public void OnDragLeave(DragEvent e)
    {
        ClearDropLeaveTimer();
        if (IsMounted && _dropHint is not null)
        {
            // Crossing descendants can issue drag-leave followed by another drag-over.
            _dropLeaveTimer = Root?.Clock?.Schedule(TimeSpan.FromMilliseconds(160), () =>
            {
                _dropLeaveTimer = null;
                SetDropHint(null);
            });
        }
    }

    public void OnDrop(DragEvent e)
    {
        if (!IsMounted)
        {
            return;
        }

        ClearDropLeaveTimer();
        SetDropHint(null);
        var payload = ComposerDropPayload.Read(e.Data);
        if (!payload.Accepts || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)
            || (!payload.HasBitmap && payload.Paths.All(Directory.Exists)))
        {
            return;
        }

        // Native data must be read before the event returns.
        var bitmap = payload.HasBitmap ? ComposerDropPayload.TryTakeBitmap(e.Data) : null;
        if (bitmap is null && payload.Paths.Count == 0)
        {
            vm.NotifyDropNotice("这张图片没能加进来：无法读取拖入的图片。");
            return;
        }

        e.Effect = DragDropEffects.Copy;
        Consume(e);
        _ = vm.AcceptDropAsync(payload.Paths, bitmap);
    }

    private void ClearDropLeaveTimer()
    {
        _dropLeaveTimer?.Dispose();
        _dropLeaveTimer = null;
    }

    private void SetDropHint((string Title, string Hint)? hint)
    {
        if (_dropHint != hint)
        {
            _dropHint = hint;
            Invalidate();
        }
    }

    private static (string Title, string Hint) DescribeDrop(IReadOnlyList<string> paths, bool hasBitmap)
    {
        var images = paths.Count(ComposerDropPayload.IsImagePath) + (hasBitmap ? 1 : 0);
        var files = paths.Count + (hasBitmap ? 1 : 0);
        if (images == files)
        {
            return (images == 1 ? "松开即添加这张图片" : $"松开即添加这 {images} 张图片", "和 Ctrl+V 贴图一样，发送时一起交给模型");
        }

        return (files == 1 ? "松开即引用这个文件" : $"松开即引用这 {files} 个文件",
            images > 0 ? $"其中 {images} 张图片会作为图片发送，其余发送时才读正文" : "和 @ 引用走同一条路，发送时才读正文");
    }
}

/// <summary>The workspace picker shared by the composer footer and home header.</summary>
public sealed class AwaWorkspacePicker(
    MainWindowViewModel main,
    Ref<Element> anchor,
    Action close,
    Side side = Side.Top) : Component
{
    private WorkspacePickerViewModel? _picker;
    internal string? InitialSearch { get; init; }
    internal bool StartInCreate { get; init; }
    private readonly Ref<Element> _search = new();
    private readonly Ref<Element> _name = new();

    private MainWindowViewModel Main => main;
    private Ref<Element> Anchor => anchor;
    private Side PlacementSide => side;
    private Action CloseCallback => close;
    protected override bool PropsEqual(Component other) => other is AwaWorkspacePicker picker
        && ReferenceEquals(main, picker.Main) && ReferenceEquals(anchor, picker.Anchor)
        && side == picker.PlacementSide && close == picker.CloseCallback
        && InitialSearch == picker.InitialSearch && StartInCreate == picker.StartInCreate;

    protected override void OnMount()
    {
        _picker = new WorkspacePickerViewModel(main) { SearchText = InitialSearch ?? string.Empty };
        if (StartInCreate && _picker.StartCreateCommand.CanExecute(null)) _picker.StartCreateCommand.Execute(null);
        _picker.PropertyChanged += OnPickerChanged;
        _picker.CloseRequested += OnCloseRequested;
        Invalidate();
        FocusField();
    }

    protected override void OnUnmount()
    {
        if (_picker is { } picker)
        {
            picker.PropertyChanged -= OnPickerChanged;
            picker.CloseRequested -= OnCloseRequested;
            _picker = null;
        }
    }

    private void OnCloseRequested(object? sender, EventArgs e) => close();

    private void OnPickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        Invalidate();
        if (e.PropertyName == nameof(WorkspacePickerViewModel.IsCreating))
        {
            FocusField();
        }
    }

    private void FocusField() => Root?.RequestAfterLayout(() =>
    {
        if (IsMounted && _picker is { } picker)
        {
            (picker.IsCreating ? _name : _search).Current?.Focus();
        }
    });

    protected override string? GlobalStyleSheet => ComposerStyles;

    protected override Node Build() => _picker is not { } picker ? new Fragment() : new Popup
    {
        Anchor = anchor,
        IsOpen = true,
        IsOpenChanged = open => { if (!open) close(); },
        AriaLabel = "工作空间",
        Side = side,
        Align = side == Side.Bottom ? PopperAlign.End : PopperAlign.Start,
        Class = "craft-composer-popup",
        Content = new Div
        {
            Class = "craft-composer-workspace",
            OnKeyDownCapture = e => OnKeyDown(picker, e),
            Children = picker.IsCreating ? BuildCreate(picker) : BuildList(picker),
        },
    };

    private NodeList BuildList(WorkspacePickerViewModel picker) =>
    [
        new Input { Ref = _search, Class = "craft-composer-workspace-input", AriaLabel = "搜索工作空间", Placeholder = "搜索工作空间", Value = picker.SearchText ?? string.Empty, OnInput = e => picker.SearchText = e.Value },
        picker.IsPinnedToTask ? Label(picker.PinHint, 10.5, Warning, "craft-composer-workspace-pin") : null,
        picker.HasItems
            ? new ScrollViewer
            {
                VerticalScroll = true,
                HorizontalScroll = false,
                Style = "max-height:212px;",
                Content = new Div { Children = [.. picker.Items.Select(item => BuildChoice(picker, item))] },
            }
            : Label(picker.EmptyText, 11, Muted, style: "line-height:17px; margin:6px 9px 7px;"),
        Divider(),
        picker.ShowAddLimit ? Label(picker.AddLimitHint, 10.5, Muted, style: "margin:4px 10px;") : null,
        WorkspaceAction(ArcIcons.Plus, "新建工作空间", picker.StartCreateCommand, picker.CanAddWorkspace),
        WorkspaceAction(ArcIcons.FolderOpen, "打开本地文件夹", picker.OpenFolderCommand, picker.CanAddWorkspace),
        Tip(picker.PlainPathHint, WorkspaceAction(ArcIcons.CircleX, "不使用工作空间", picker.ClearWorkspaceCommand, current: picker.IsPlainTask)),
    ];

    private static Node BuildChoice(WorkspacePickerViewModel picker, WorkspaceChoiceViewModel item) => Tip(item.ShortPath, new Button
    {
        Class = item.IsSelected ? "craft-composer-workspace-row craft-composer-selected" : "craft-composer-workspace-row",
        OnClick = _ => Run(picker.ChooseCommand, item),
        Children =
        [
            Glyph(ArcIcons.Folder, 14, Secondary),
            Label(item.Name, 12.5, css: "craft-composer-option-text craft-composer-ellipsis"),
            item.IsMissing ? Label("目录已不存在", 10, Muted) : null,
            item.IsCurrent ? Glyph(ArcIcons.Check, 13) : null,
        ],
    }, item.Path);

    private static Button WorkspaceAction(SvgDocument icon, string text, ICommand command, bool enabled = true, bool current = false)
        => CommandButton(new Div
        {
            Class = "craft-composer-row craft-composer-action-label",
            Children = [Glyph(icon, 14, Secondary), Label(text, 12.5, css: "craft-composer-option-text"), current ? Glyph(ArcIcons.Check, 13) : null],
        }, command, css: "craft-composer-workspace-row", label: text, enabled: enabled);

    private NodeList BuildCreate(WorkspacePickerViewModel picker) =>
    [
        Label("新建工作空间", 12.5, style: "font-weight:600; margin:3px 4px;"),
        new Input { Ref = _name, Class = "craft-composer-workspace-input", AriaLabel = "工作空间名称", Placeholder = "给工作空间起个名字", Value = picker.NewName ?? string.Empty, OnInput = e => picker.NewName = e.Value },
        Label(picker.CreatePreview, 10.5, Muted, "craft-composer-ellipsis", "margin:4px;"),
        picker.HasCreateError ? Label(picker.CreateError, 11, Danger, style: "margin:4px;") : null,
        new Div
        {
            Class = "craft-composer-dialog-actions",
            Children = [CommandButton("取消", picker.CancelCreateCommand), CommandButton("创建", picker.ConfirmCreateCommand, css: "craft-composer-primary")],
        },
    ];

    private static void OnKeyDown(WorkspacePickerViewModel picker, KeyEvent e)
    {
        if (e.IsComposing)
        {
            return;
        }

        // Preserve Space/Enter activation on focused buttons (and the native input on Tab).
        if (e.Key == KeyValues.Escape)
        {
            Consume(e);
            if (picker.IsCreating)
            {
                Run(picker.CancelCreateCommand);
            }
            else
            {
                picker.Close();
            }
            return;
        }

        if (e.Target is not InputElement)
        {
            return;
        }

        if (e.Key == KeyValues.Enter)
        {
            Consume(e);
            if (picker.IsCreating)
            {
                Run(picker.ConfirmCreateCommand);
            }
            else
            {
                picker.ActivateSelection();
            }
        }
        else if (!picker.IsCreating && e.Key is "ArrowDown" or "ArrowUp")
        {
            Consume(e);
            picker.MoveSelection(e.Key == "ArrowDown" ? 1 : -1);
        }
    }
}

internal static class AwaComposerControls
{
    internal const string Secondary = "#6f6f69";
    internal const string Muted = "#9c9c94";
    internal const string Danger = "#b3261e";
    internal const string Warning = "#a15c07";

    internal static void Run(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter))
        {
            command.Execute(parameter);
        }
    }

    internal static void Consume(Event e)
    {
        e.PreventDefault();
        e.StopPropagation();
    }

    internal static Node Tip(string? text, ElementNode child, object? key = null) => new ToolTip
    {
        Key = key,
        Content = string.IsNullOrWhiteSpace(text) ? null : text,
        Children = [child],
    };

    internal static Text Label(string? text, double size, string? color = null, string? css = null, string? style = null)
        => new Text(text ?? string.Empty)
        {
            Class = css,
            Style = FormattableString.Invariant($"font-size:{size}px;") + (color is null ? string.Empty : $"color:{color};") + style,
        };

    internal static Node Glyph(SvgDocument icon, int size, string? color = null) => new Div
    {
        Class = "craft-composer-glyph",
        Style = color is null ? null : $"color:{color};",
        Children = [new Icon(icon) { Size = $"{size}px" }],
    };

    internal static Text Badge(string? text, bool warning = false) => Label(text, 9.5, warning ? Warning : Muted,
        warning ? "craft-composer-badge craft-composer-warning-badge" : "craft-composer-badge");

    internal static Node Divider() => new Div { Class = "craft-composer-divider" };

    internal static Button CommandButton(string text, ICommand command, string css = "craft-composer-action")
        => CommandButton(new Text(text), command, css: css);

    internal static Button CommandButton(Node content, ICommand command, object? parameter = null,
        string css = "craft-composer-action", string? label = null, bool enabled = true)
        => ActionButton(content, () => Run(command, parameter), css, label, enabled && command.CanExecute(parameter));

    internal static Button ActionButton(Node content, Action click, string css = "craft-composer-action", string? label = null, bool enabled = true) => new()
    {
        Class = css,
        AriaLabel = label,
        Disabled = !enabled,
        OnClick = _ => click(),
        Children = [content],
    };

    internal static Node Option(string title, string detail, bool selected, Action click, string? color = null, Node? tag = null, object? key = null)
        => new Button
        {
            Key = key,
            Class = selected ? "craft-composer-option craft-composer-selected" : "craft-composer-option",
            OnClick = _ => click(),
            Children =
            [
                new Div { Style = "width:13px; flex-shrink:0;", Children = [selected ? Glyph(ArcIcons.Check, 12, color) : null] },
                new Div
                {
                    Class = "craft-composer-option-text",
                    Children =
                    [
                        Label(title, 12.5, color, "craft-composer-ellipsis", selected ? "font-weight:600;" : null),
                        detail.Length > 0 ? Label(detail, 10.5, Muted, "craft-composer-ellipsis") : null,
                    ],
                },
                tag,
            ],
        };

    internal const string ComposerStyles = """
        .craft-composer { display:flex; flex-direction:column; min-width:0; }
        .craft-composer-frame { position:relative; min-width:0; background:#fff; border:1px solid #d9d9d3;
            border-radius:22px; padding:10px 12px 9px 14px; box-shadow:0 10px 30px rgba(0,0,0,.07); }
        .craft-composer-input { display:block; width:100%; box-sizing:border-box; min-height:64px; max-height:160px;
            field-sizing:content; resize:none; overflow:auto; background:transparent; color:#1d1d1b; border:0; outline:0;
            padding:0 6px; font-family:inherit; font-size:14px; line-height:20px; }
        .craft-composer-input::placeholder { color:#9c9c94; }
        .craft-composer-row { display:flex; flex-direction:row; align-items:center; gap:5px; min-width:0; }
        .craft-composer-wrap { display:flex; flex-direction:row; flex-wrap:wrap; gap:6px; }
        .craft-composer-glyph { display:flex; flex-shrink:0; align-items:center; justify-content:center; }
        .craft-composer-toolbar { display:flex; flex-wrap:wrap; align-items:center; gap:3px 7px; margin-top:6px; }
        .craft-composer-footer { margin:7px 4px 0; }
        .craft-composer-tools { gap:2px; }
        .craft-composer-keyhint { flex:1; min-width:80px; }
        .craft-composer-trailing { margin-left:auto; flex-wrap:wrap; }
        .craft-composer-icon, .craft-composer-pill, .craft-composer-action, .craft-composer-primary,
        .craft-composer-send, .craft-composer-stop, .craft-composer-ref-remove, .craft-composer-image-remove,
        .craft-composer-option, .craft-composer-workspace-row {
            display:inline-flex; align-items:center; justify-content:center; gap:5px; box-sizing:border-box;
            padding:0; border:0; background:transparent; color:#1d1d1b; font-family:inherit;
            font-size:12px; cursor:pointer; }
        .craft-composer-icon:hover, .craft-composer-pill:hover, .craft-composer-action:hover,
        .craft-composer-option:hover, .craft-composer-workspace-row:hover, .craft-composer-selected { background:#f8f8f6; }
        .craft-composer-icon:disabled, .craft-composer-workspace-row:disabled,
        .craft-composer-primary:disabled { opacity:.48; cursor:default; }
        .craft-composer-icon { width:30px; height:30px; border-radius:8px; color:#6f6f69; }
        .craft-composer-pill { height:30px; min-width:0; border-radius:15px; padding:0 10px; color:#6f6f69; }
        .craft-composer-pill-label { max-width:180px; }
        .craft-composer-pill.craft-composer-full { background:#fdf3e2; }
        .craft-composer-pill.craft-composer-full:hover { background:#f8e8cb; }
        .craft-composer-badge { flex-shrink:0; padding:1px 4px; border-radius:5px; background:#f8f8f6; }
        .craft-composer-warning-badge, .craft-composer-allowance { background:#fdf3e2; }
        .craft-composer-send, .craft-composer-stop, .craft-composer-primary { background:#1c1c1a; color:#fff; }
        .craft-composer-send, .craft-composer-stop { width:34px; height:34px; border-radius:17px; }
        .craft-composer-send:not(:disabled):hover, .craft-composer-primary:not(:disabled):hover { background:#3a3a36; }
        .craft-composer-send:disabled { background:#c9c9c2; cursor:default; }
        .craft-composer-stop { background:#fff; color:#1d1d1b; border:1px solid #d9d9d3; }
        .craft-composer-stop:hover, .craft-composer-ref-remove:hover { background:#ededea; }
        .craft-composer-action, .craft-composer-primary { min-height:26px; padding:0 7px; border-radius:7px; font-size:11.5px; }
        .craft-composer-action { color:#6f6f69; }
        .craft-composer-attachments { display:flex; flex-direction:column; gap:6px; margin-bottom:7px; }
        .craft-composer-image { position:relative; width:68px; height:68px; border-radius:10px; overflow:hidden; background:#f8f8f6; }
        .craft-composer-image-remove { position:absolute; right:3px; top:3px; width:17px; height:17px;
            border-radius:9px; background:rgba(0,0,0,.70); color:#fff; }
        .craft-composer-image-remove:hover { background:rgba(0,0,0,.90); }
        .craft-composer-image-badge { position:absolute; left:3px; bottom:3px; background:rgba(0,0,0,.80); border-radius:5px; padding:1px 4px; }
        .craft-composer-ref { display:flex; flex-direction:row; align-items:center; gap:5px; min-width:0;
            border:1px solid #e8e8e4; border-radius:7px; padding:3px 4px 3px 7px; background:#f8f8f6; }
        .craft-composer-ref-missing { background:#fbeae8; border-color:#b3261e; }
        .craft-composer-ref-remove { width:16px; height:16px; border-radius:8px; color:#6f6f69; }
        .craft-composer-ellipsis { min-width:0; overflow:hidden; white-space:nowrap; text-overflow:ellipsis; }
        .craft-composer-mentions { background:#fff; border:1px solid #d9d9d3; border-radius:12px; padding:5px; margin-bottom:7px; }
        .craft-composer-option { display:flex; justify-content:flex-start; text-align:left;
            width:100%; min-width:0; gap:9px; padding:5px 8px; border-radius:8px; }
        .craft-composer-option-text { display:flex; flex:1; flex-direction:column; gap:1px; min-width:0; }
        .craft-composer-tile { display:flex; align-items:center; justify-content:center; width:24px; height:24px; flex-shrink:0; border-radius:6px; }
        .craft-composer-drop { position:absolute; inset:0; display:flex; flex-direction:column; gap:5px; align-items:center;
            justify-content:center; pointer-events:none; border:2px solid #1c1c1a; border-radius:16px; background:#fff; }
        .craft-composer-notice { margin:7px 4px 0; }
        .craft-composer-spinner { width:12px; height:12px; color:#9c9c94; }
        .craft-composer-banner { display:flex; flex-direction:row; gap:7px; align-items:center; background:#f8f8f6;
            border:1px solid #e8e8e4; border-radius:9px; padding:6px 10px; margin-bottom:7px; }
        .craft-composer-warning-banner { background:#fdf3e2; border-color:#efd9b8; margin:7px 0 0; }
        .craft-composer-queue-text, .craft-composer-setup-text { min-width:0; flex:1; }
        .craft-composer-popup.aw-popup { background:#fff; color:#1d1d1b; padding:0; border:1px solid #d9d9d3;
            border-radius:14px; box-shadow:0 10px 30px rgba(0,0,0,.07); }
        .craft-composer-menu { display:flex; flex-direction:column; gap:6px; padding:12px 14px; }
        .craft-composer-divider { height:1px; background:#e8e8e4; margin:2px 0; }
        .craft-composer-allowance { border-radius:9px; padding:7px 10px; }
        .craft-composer-confirmation-risks { display:flex; flex-direction:column; gap:12px; }
        .craft-composer-dialog-actions { display:flex; justify-content:flex-end; gap:6px; margin-top:8px; }
        .craft-composer-workspace { display:flex; flex-direction:column; width:292px; gap:2px; padding:6px; }
        .craft-composer-workspace-input { width:100%; box-sizing:border-box; border:1px solid #d9d9d3; border-radius:7px;
            padding:6px 8px; font-family:inherit; font-size:12.5px; background:#fff; color:#1d1d1b; }
        .craft-composer-workspace-pin { padding:6px 8px; border:1px solid #efd9b8; border-radius:8px; background:#fdf3e2; }
        .craft-composer-workspace-row { display:flex; width:100%; min-width:0; justify-content:flex-start;
            text-align:left; gap:9px; height:34px; padding:0 8px; border-radius:8px; }
        .craft-composer-action-label { flex:1; gap:9px; }
        """;
}
