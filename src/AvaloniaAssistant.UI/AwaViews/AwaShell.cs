using Component = AwAUI.UI.Component;
using PropertyChangedEventArgs = System.ComponentModel.PropertyChangedEventArgs;
using INotifyPropertyChanged = System.ComponentModel.INotifyPropertyChanged;
using System.Windows.Input;
using AwA.Arc;
using AwAUI.Localization;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using AvaloniaAssistant.UI.Services;
using AvaloniaAssistant.UI.ViewModels;
using static AvaloniaAssistant.UI.AwaViews.AwaUi;

namespace AvaloniaAssistant.UI.AwaViews;

internal sealed class AwaShell(MainWindowViewModel vm) : Component
{
    public const string StyleSheet = """
        .crafto-flat { display:flex;align-items:center;gap:7px;border:1px solid transparent;border-radius:8px;padding:6px 8px;background:transparent;color:inherit;font:inherit;cursor:pointer; }
        .crafto-flat:hover,.crafto-flat:focus-visible { background:#ededea;color:#1d1d1b; }
        .crafto-selected { background:white;border-color:#e8e8e4;color:#1d1d1b; }
        .crafto-suggestions { display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:10px; }
        .crafto-session-option { opacity:0; }
        .crafto-session-row:hover .crafto-session-option,.crafto-session-option:focus-visible { opacity:1; }
        .crafto-resizer { width:8px;flex:none;cursor:ew-resize; }
        .crafto-resizer:hover { background:#dfdfda; }
        """;

    private readonly AwaSidebar _sidebar = new(vm);
    private readonly Ref<Element> _resizer = new();
    private readonly Ref<Element> _workspaceAnchor = new();
    private readonly LocalizationManager _locale = ArcLocalization.CreateManager(ArcLocalization.GetCulture("zh-CN"));
    private long? _resizePointer;
    private double _dragStart;
    private double _startWidth;
    private object? _pageModel;
    private Component? _page;
    private Node? _overlay;
    private bool _workspacePicker;
    private string? _workspaceSearch;
    private bool _workspaceCreate;

    internal AwaComposer? ActiveComposer => _page switch
    {
        AwaHomePage home => home.Composer,
        AwaChatPage chat => chat.Composer,
        _ => null,
    };

    protected override void OnMount() => vm.PropertyChanged += Changed;
    protected override void OnUnmount()
    {
        vm.PropertyChanged -= Changed;
        _locale.Dispose();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.CurrentPage) or nameof(MainWindowViewModel.IsSidebarVisible) or nameof(MainWindowViewModel.SidebarWidth)) Invalidate();
    }

    protected override Node Build() => Provide(_locale, new Div
    {
        Style = Row + "align-items:stretch;width:100%;height:100%;min-height:0;background:#f4f4f2;color:#1d1d1b;font-family:var(--arc-font-body);font-size:13px;position:relative;",
        OnKeyDownCapture = HandleKey,
        OnWheel = HandleWheel,
        Children =
        {
            vm.IsSidebarVisible ? _sidebar : CollapsedRail(),
            vm.IsSidebarVisible ? new Div
            {
                Ref = _resizer, Class = "crafto-resizer", Attributes = { ["title"] = "拖动调整侧栏宽度" },
                OnPointerDown = BeginResize, OnPointerMove = Resize, OnPointerUp = EndResize, OnPointerCancel = EndResize,
            } : null,
            new Div
            {
                Style = Column + "position:relative;flex:1 1 0;min-height:0;margin:8px 8px 8px 0;background:#fff;border:1px solid #e8e8e4;border-radius:16px;overflow:hidden;",
                Children = { CurrentPage() },
            },
            _workspacePicker ? new Div
            {
                Style = "position:absolute;left:calc(50% - 160px);top:40%;z-index:9;",
                Children =
                {
                    new Div { Ref = _workspaceAnchor, Style = "width:1px;height:1px;" },
                    new AwaWorkspacePicker(vm, _workspaceAnchor, CloseWorkspacePicker)
                    { InitialSearch = _workspaceSearch, StartInCreate = _workspaceCreate },
                },
            } : null,
            _overlay,
        },
    });

    private Component CurrentPage()
    {
        var model = vm.CurrentPage ?? vm.Home;
        if (ReferenceEquals(_pageModel, model) && _page is not null) return _page;

        _pageModel = model;
        _page = model switch
        {
            ChatViewModel chat => new AwaChatPage(chat, vm),
            SettingsViewModel settings => new AwaSettingsPage(settings),
            ToolsViewModel tools => new AwaToolsPage(tools),
            McpViewModel mcp => new AwaMcpPage(mcp),
            PluginsViewModel plugins => new AwaPluginsPage(plugins),
            WorkbenchViewModel workbench => new AwaWorkbenchPage(workbench),
            _ => new AwaHomePage(vm.Home, vm),
        };
        _page.Key = model;
        return _page;
    }

    private Node CollapsedRail() => new Div
    {
        Style = Column + "width:48px;flex:none;align-items:center;gap:5px;padding-top:14px;background:#f1f1ef;",
        Children =
        {
            Rail("展开侧边栏", ArcIcons.PanelLeft, vm.ToggleSidebarCommand),
            new Div { Style = "width:22px;height:1px;background:#e8e8e4;margin:4px 0;" },
            Rail("助理", ArcIcons.Sparkles, vm.OpenHomeCommand, vm.IsHomeSelected),
            Rail("工作台", ArcIcons.FolderOpen, vm.OpenWorkbenchCommand, vm.IsWorkbenchSelected),
            Rail("技能", ArcIcons.Zap, vm.OpenToolsCommand, vm.IsToolsSelected),
            Rail("MCP", ArcIcons.Server, vm.OpenMcpCommand, vm.IsMcpSelected),
            Rail("插件", ArcIcons.Package, vm.OpenPluginsCommand, vm.IsPluginsSelected),
            Rail("设置", ArcIcons.Settings, vm.OpenSettingsCommand, vm.IsSettingsSelected),
        },
    };

    private static Node Rail(string text, SvgDocument icon, ICommand command, bool active = false)
        => Flat("", () => Run(command), icon, style: "justify-content:center;width:34px;height:34px;", active: active, tip: text);

    private void BeginResize(PointerEvent e)
    {
        if (e.Button != PointerButtons.Left || _resizer.Current is not { } handle) return;
        _resizePointer = e.PointerId;
        handle.SetPointerCapture(e.PointerId);
        _dragStart = e.Position.X;
        _startWidth = vm.SidebarWidth;
        e.PreventDefault();
    }

    private void Resize(PointerEvent e)
    {
        if (_resizePointer == e.PointerId) vm.SidebarWidth = _startWidth + e.Position.X - _dragStart;
    }

    private void EndResize(PointerEvent e)
    {
        if (_resizePointer != e.PointerId) return;
        _resizePointer = null;
        _resizer.Current?.ReleasePointerCapture(e.PointerId);
        _ = vm.PersistSidebarWidthAsync();
    }

    private void HandleKey(KeyEvent e)
    {
        if (e.Key == "Escape" && (_overlay is not null || _workspacePicker))
        {
            _overlay = null;
            _workspacePicker = false;
            Invalidate();
            e.StopPropagation();
            return;
        }

        if (e.IsComposing || (!e.HasPrimaryModifier && !e.Modifiers.HasFlag(KeyModifiers.Control))) return;
        switch (e.Key.ToLowerInvariant())
        {
            case "n": Run(vm.NewTaskCommand); break;
            case "k":
                if (!vm.IsSidebarVisible) Run(vm.ToggleSidebarCommand);
                HostWindow?.Host?.Dispatcher?.Post(vm.RequestSearch);
                break;
            case ",": Run(vm.OpenSettingsCommand); break;
            case "f" when vm.CurrentPage is ChatViewModel chat: Run(chat.OpenSearchCommand); break;
            case "/": ShowShortcuts(); break;
            case "+": case "=": Zoom(.05); break;
            case "-": Zoom(-.05); break;
            case "0": vm.SetFontScale(1, persist: true); break;
            default: return;
        }
        e.PreventDefault();
        e.StopPropagation();
    }

    private void HandleWheel(WheelEvent e)
    {
        if ((!e.Modifiers.HasFlag(KeyModifiers.Control) && !e.Modifiers.HasFlag(KeyModifiers.Meta)) || e.DeltaY == 0) return;
        Zoom(e.DeltaY > 0 ? -.05 : .05);
        e.PreventDefault();
    }

    private void Zoom(double delta) => vm.SetFontScale(vm.FontScale + delta, persist: true);

    public void ShowShortcuts()
    {
        var rows = new Div { Style = Column + "gap:6px;" };
        foreach (var (key, label) in new (string, string)[]
        {
            ("Ctrl+N", "新建任务"), ("Ctrl+K", "搜索任务"), ("Ctrl+F", "在对话里查找"),
            ("Ctrl+,", "设置"), ("Ctrl+/", "快捷键"), ("Ctrl+滚轮", "缩放界面"), ("Ctrl+0", "恢复 100%"),
            ("Enter", "发送或排队"), ("Shift+Enter", "换行"), ("@", "引用工作区文件"), ("Ctrl+V", "粘贴图片"),
            ("Ctrl+Enter", "允许工具一次"), ("Ctrl+Shift+Enter", "本会话允许工具"), ("Esc", "关闭浮层或拒绝审批"),
        })
        {
            rows.Children.Add(new Div { Style = Row + "gap:8px;", Children = { Text(key, "width:140px;padding:3px 6px;background:#f4f4f2;border-radius:4px;font-size:12px;"), Text(label) } });
        }
        ShowOverlay("快捷键", rows, Action("关闭", DismissOverlay));
    }

    public void ShowTooltips()
    {
        var samples = new Div { Style = Column + "gap:8px;" };
        foreach (var (label, content) in new (string, string)[]
        {
            ("侧栏空间行的 +（短提示）", "新建会话"),
            ("工具行（中等长度）", "展开看参数与结果"),
            ("长文本要折行：完整路径", "examples/src/AvaloniaAssistant.Agent/PiAgentRuntime.cs"),
        })
        {
            samples.Children.Add(new Tooltip
            {
                Content = content, DelayMs = 0,
                Children = [Action(label, static () => { })],
            });
        }
        ShowOverlay("悬停提示", samples, Action("关闭", DismissOverlay));
    }

    public void ShowWorkspacePicker(string? search = null, bool create = false)
    {
        _workspaceSearch = search;
        _workspaceCreate = create;
        _workspacePicker = true;
        Invalidate();
    }

    private void CloseWorkspacePicker()
    {
        _workspacePicker = false;
        Invalidate();
    }

    public void ShowOverlay(string title, Node body, params Node[] actions)
    {
        var footer = new Div { Style = Row + "justify-content:flex-end;gap:8px;" };
        foreach (var action in actions) footer.Children.Add(action);
        _overlay = new Div
        {
            Style = "position:absolute;inset:0;z-index:10;background:rgba(0,0,0,.24);display:flex;justify-content:center;align-items:center;",
            OnClick = _ => DismissOverlay(),
            Children =
            {
                new Div
                {
                    Style = Column + "width:460px;max-width:94%;max-height:90%;overflow:auto;padding:20px;gap:14px;background:white;border-radius:14px;box-shadow:0 12px 40px #0003;",
                    OnClick = e => e.StopPropagation(),
                    Children = { Text(title, "font-size:17px;font-weight:650;"), body, footer },
                },
            },
        };
        Invalidate();
    }

    public void DismissOverlay()
    {
        _overlay = null;
        Invalidate();
    }
}
