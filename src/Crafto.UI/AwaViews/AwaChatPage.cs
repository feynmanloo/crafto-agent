using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Crafto.UI.Services;
using Crafto.UI.ViewModels;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using StreamMark.AwAUI;
using StreamMark.AwAUI.Extensions;
using StreamMark.AwAUI.Images;
using StreamMark.AwAUI.Rendering;
using Arc = AwA.Arc;
using Component = AwAUI.UI.Component;

namespace Crafto.UI.AwaViews;

public sealed class AwaChatPage(ChatViewModel vm, MainWindowViewModel main) : Component
{
    private const string Surface = "var(--arc-surface, #FFFFFF)";
    private const string Subtle = "var(--arc-muted, #F8F8F6)";
    private const string Foreground = "var(--arc-foreground, #1D1D1B)";
    private const string Muted = "var(--arc-text-muted, #6F6F69)";
    private const string Border = "var(--arc-border, #E8E8E4)";
    private const string Accent = "var(--arc-primary, #1C1C1A)";
    private const string OnAccent = "var(--arc-primary-foreground, #FFFFFF)";
    private const string Warn = "var(--arc-warning, #8A5718)";
    private const string WarnSurface = "var(--arc-warning-bg, #FDF3E2)";
    private const string Danger = "var(--arc-danger, #B3261E)";
    private const string DangerSurface = "var(--arc-danger-bg, #FBEAE8)";
    private const string Mono = "font-family:var(--arc-font-mono, monospace);";
    private const string Wrap = "white-space:pre-wrap;overflow-wrap:anywhere;";
    private const string Truncate = "min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;";
    private const string CenterWidth = "width:100%;max-width:840px;margin:0 auto;";
    private const double FollowThreshold = 24;
    private static readonly AwAUI.Color SearchMatch = AwAUI.Color.Parse("#F9E59C");
    private static readonly AwAUI.Color SearchCurrent = AwAUI.Color.Parse("#FFC86E");
    private static readonly AwAUI.Color SearchInk = AwAUI.Color.Parse("#332500");

    // The default pipeline automatically fetches HTTPS images. Never allow untrusted
    // chat content to fetch URLs or read local resources, including after user consent.
    private static readonly ImagePipeline DisabledMarkdownImages = new(new ImagePipelineOptions
    {
        Policy = new ImagePolicy { AutoLoad = false, AutoLoadHttps = false, AllowHttp = false, AllowedFileRoots = [] },
        Fetchers = [new DisabledImageFetcher()]
    });

    private readonly AwaComposer _composer = new(vm.Composer, main);
    internal AwaComposer Composer => _composer;
    private readonly ScrollController _timeline = new() { ScrollAnchoring = false };
    private readonly Ref<Element> _viewport = new();
    private readonly Ref<Element> _searchInput = new();
    private readonly Dictionary<MessageViewModel, TimelineRow> _rows = [];
    private readonly HashSet<INotifyPropertyChanged> _resultRows = [];
    private readonly Dictionary<string, ScrollController> _resultScrolls = new()
    {
        ["overview"] = new(), ["artifacts"] = new(), ["files"] = new(), ["changes"] = new()
    };

    private UIRoot? _root;
    private MarkdownServices? _markdownServices;
    private bool _mounted;
    private bool _follow;
    private double _expectedOffset = double.NaN;
    private bool _scrollbarPressed;
    private double _lastMax = -1;
    private double? _restoreRatio;
    private IDisposable? _restoreTimer;
    private MessageViewModel? _pendingMessage;
    private bool _focusSearch;
    private HashSet<MessageViewModel> _searchHits = [];
    private MessageViewModel? _currentHit;
    private string _searchQuery = string.Empty;
    private PendingConfirmation? _confirmation;
    private Func<string, string, string, bool, Task<bool>>? _priorConfirmation;
    private Bitmap? _ownedViewerBitmap;
    private Bitmap? _viewerBitmap;
    private string _viewerCaption = string.Empty;
    private double _zoom = 1;
    private readonly Ref<Element> _viewerImage = new();
    private readonly ScrollController _viewerScroll = new();
    private double _viewerFitWidth;
    private long? _viewerDragPointer;
    private AwAUI.Point _viewerDragStart;
    private AwAUI.Point _viewerDragOffset;

    protected override void OnMount()
    {
        var root = _root = Root ?? throw new InvalidOperationException("Chat page mounted without a UI root.");
        _mounted = true;
        vm.PropertyChanged += OnPageChanged;
        vm.Messages.CollectionChanged += OnMessagesChanged;
        vm.Artifacts.CollectionChanged += OnResultsChanged;
        vm.WorkspaceFiles.CollectionChanged += OnResultsChanged;
        vm.ScrollToEndRequested += OnScrollToEndRequested;
        vm.ScrollToMessageRequested += OnScrollToMessageRequested;
        vm.SearchHighlightRequested += OnSearchHighlightRequested;
        _timeline.Scrolled += OnTimelineScrolled;
        root.LayoutCompleted += AfterLayout;
        _priorConfirmation = vm.ConfirmAsync;
        vm.ConfirmAsync = ConfirmAsync;
        SyncResultsSubscriptions();

        _lastMax = -1;
        _expectedOffset = double.NaN;
        _restoreRatio = vm.ReadingRatio is >= 0 and < 0.995 ? vm.ReadingRatio : null;
        if (_restoreRatio.HasValue)
        {
            // Markdown can add height after the first layout. Keep correcting until it settles,
            // unless the reader has already taken control of the scroll position.
            _restoreTimer = root.Clock?.Schedule(TimeSpan.FromMilliseconds(600), () =>
            {
                RestoreReadingPosition();
                _restoreRatio = null;
                SyncFollow(IsNearBottom());
            });
        }
        SyncFollow(!_restoreRatio.HasValue);
        _focusSearch = vm.IsSearchOpen;
        if (vm.IsSearchOpen)
        {
            _searchQuery = vm.SearchQuery.Trim();
            _searchHits = vm.SearchHitMessages.ToHashSet();
            ApplySearch();
        }
        root.RequestAfterLayout(() => { if (_mounted) AfterLayout(root); });
    }

    protected override void OnUnmount()
    {
        _mounted = false;
        if (_root is { } root)
            root.LayoutCompleted -= AfterLayout;
        _root = null;
        _timeline.Scrolled -= OnTimelineScrolled;
        vm.PropertyChanged -= OnPageChanged;
        vm.Messages.CollectionChanged -= OnMessagesChanged;
        vm.Artifacts.CollectionChanged -= OnResultsChanged;
        vm.WorkspaceFiles.CollectionChanged -= OnResultsChanged;
        vm.ScrollToEndRequested -= OnScrollToEndRequested;
        vm.ScrollToMessageRequested -= OnScrollToMessageRequested;
        vm.SearchHighlightRequested -= OnSearchHighlightRequested;
        foreach (var row in _resultRows)
            row.PropertyChanged -= OnResultChanged;
        _resultRows.Clear();
        CancelRestore();
        vm.PersistReadingRatio();
        if (vm.ConfirmAsync == ConfirmAsync)
            vm.ConfirmAsync = _priorConfirmation;
        _priorConfirmation = null;
        ResolveConfirmation(false);
        CloseViewer();
        _rows.Clear();
        _pendingMessage = null;
        _scrollbarPressed = false;
    }

    protected override Node Build() => new Div
    {
        Style = $"display:flex;flex-direction:column;width:100%;height:100%;min-width:0;min-height:0;position:relative;color:{Foreground};font:13px var(--arc-font-body, sans-serif);",
        OnKeyDownCapture = OnPageKeyDown,
        OnDragOver = _composer.OnDragOver,
        OnDragLeave = _composer.OnDragLeave,
        OnDrop = _composer.OnDrop,
        Children = Nodes(
            Header(),
            vm.IsSearchOpen ? SearchBar() : null,
            new Div
            {
                Style = "display:flex;flex:1;min-width:0;min-height:0;",
                Children = Nodes(
                    new Div
                    {
                        Style = "display:flex;flex-direction:column;flex:1;min-width:0;min-height:0;",
                        Children = Nodes(Timeline(), Footer())
                    },
                    vm.ShowArtifactPanel ? ResultsPanel() : null)
            },
            _confirmation is { } confirmation ? ConfirmationDialog(confirmation) : null,
            _viewerBitmap is { } image ? ImageDialog(image) : null)
    };

    private Node Header() => Row($"flex:0 0 auto;gap:6px;padding:10px 16px;border-bottom:1px solid {Border};",
        Button("", vm.BackCommand, Arc.ArcIcons.ChevronLeft, "返回首页"),
        Column("flex:1;min-width:0;gap:2px;", Label(vm.Title, "font-weight:600;" + Truncate),
            Label(vm.HeaderSubtitle, $"font-size:10.5px;color:{Muted};" + Truncate, vm.UsageHint)),
        Button("", () => { Execute(vm.OpenSearchCommand); _focusSearch = true; Invalidate(); }, Arc.ArcIcons.Search, "在对话里查找（Ctrl+F）"),
        Button("", vm.ExportCommand, Arc.ArcIcons.FileText, "导出为 Markdown"),
        Button(vm.HasArtifacts ? vm.ArtifactCount.ToString(CultureInfo.CurrentCulture) : "", vm.ToggleArtifactPanelCommand,
            Arc.ArcIcons.FolderOpen, vm.ArtifactToggleHint, active: vm.ShowArtifactPanel),
        Row($"gap:6px;max-width:240px;padding:4px 9px;border-radius:11px;background:{Subtle};",
            Label(vm.StatusText, $"font-size:10.5px;color:{Muted};" + Truncate),
            vm.HasRunClock ? Caption(vm.RunClockText, "white-space:nowrap;") : null));

    private Node SearchBar() => Column($"gap:3px;padding:6px 18px;border-bottom:1px solid {Border};background:{Subtle};",
        Row("justify-content:flex-end;flex-wrap:wrap;gap:5px;",
            Glyph(Arc.ArcIcons.Search, 13),
            new Arc.Input
            {
                Value = vm.SearchQuery,
                ValueChanged = value => vm.SearchQuery = value,
                Placeholder = "在对话里查找",
                Size = Arc.ControlSize.Small,
                Ref = _searchInput,
                Rest = new() { { "style", "width:188px;max-width:100%;" }, { "aria-label", "在对话里查找" } }
            },
            Caption(vm.SearchCounter, "min-width:78px;"),
            Button("", vm.PreviousSearchHitCommand, Arc.ArcIcons.ChevronUp, "上一处（Shift+Enter）"),
            Button("", vm.NextSearchHitCommand, Arc.ArcIcons.ChevronDown, "下一处（Enter）"),
            Button("", vm.CloseSearchCommand, Arc.ArcIcons.CircleX, "关闭（Esc）")),
        vm.HasSearchSnippet ? Caption(vm.SearchSnippet, "text-align:right;" + Truncate, vm.SearchSnippet) : null);

    private Node Timeline()
    {
        var rows = new NodeList(vm.Messages.Count);
        foreach (var message in vm.Messages)
        {
            if (!_rows.TryGetValue(message, out var row))
            {
                row = new TimelineRow(this, message) { Key = message };
                _rows.Add(message, row);
                UpdateSearch(row, message);
            }
            rows.Add(row);
        }

        return new Div
        {
            Style = "flex:1;min-height:0;min-width:0;position:relative;",
            Children = Nodes(
                new Div
                {
                    Ref = _viewport,
                    TabIndex = 0,
                    AriaLabel = "对话记录",
                    ScrollController = _timeline,
                    Style = "width:100%;height:100%;overflow-y:auto;overflow-x:hidden;overscroll-behavior-y:contain;",
                    OnWheel = OnTimelineWheel,
                    OnPointerDownCapture = OnTimelinePointerDown,
                    OnPointerUpCapture = EndScrollbarPress,
                    OnPointerCancel = EndScrollbarPress,
                    OnKeyDownCapture = OnTimelineKeyDown,
                    Children = { new Div { Style = CenterWidth + "box-sizing:border-box;padding:18px 26px 12px;", Children = rows } }
                },
                vm.ShowEmptyState ? EmptyTimeline() : null,
                vm.ShowFloatingHint
                    ? Row("position:absolute;bottom:14px;left:0;right:0;justify-content:center;pointer-events:none;",
                        Button(vm.FloatingHint ?? "回到最新", vm.JumpToLatestCommand, Arc.ArcIcons.ArrowDown,
                            active: true, style: "pointer-events:auto;border-radius:18px;padding:6px 13px;"))
                    : null)
        };
    }

    private Node EmptyTimeline() => Column("position:absolute;inset:0;align-items:center;justify-content:center;gap:9px;padding:0 22px 28px;text-align:center;pointer-events:none;",
        Row($"justify-content:center;width:44px;height:44px;border-radius:14px;background:{Subtle};", Glyph(Arc.ArcIcons.Sparkles, 20)),
        Label("这个任务还没开始", "font-size:15px;font-weight:600;"),
        Caption(vm.HeaderSubtitle, "max-width:400px;" + Truncate),
        Card("text-align:left;", Row("gap:8px;", Glyph(Arc.ArcIcons.Paperclip, 12), Caption("输入 @ 引用工作区里的文件，发送时才读正文")),
            Row("gap:8px;", Glyph(Arc.ArcIcons.Folder, 12), Caption("把文件拖进对话区域，松开即引用")),
            Row("gap:8px;", Glyph(Arc.ArcIcons.Copy, 12), Caption("Ctrl+V / ⌘V 贴图，图片会和文字一起发"))),
        Caption("新任务默认是普通任务；要从某个目录开始，先在输入框下面选工作区。", "max-width:380px;" + Wrap));

    private Node Footer()
    {
        var percent = (vm.ContextUsageRatio * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        return Column("flex:0 0 auto;min-width:0;",
            Column("width:100%;max-width:760px;box-sizing:border-box;margin:0 auto;gap:5px;padding:0 18px;",
                vm.ShowContextMeter ? Column("gap:3px;margin-bottom:3px;",
                    new Div
                    {
                        Style = $"height:3px;background:{Border};border-radius:3px;",
                        Attributes = { { "title", vm.ContextMeterHint } },
                        Children = { new Div { Style = $"width:{percent};min-width:4px;height:3px;background:{vm.ContextMeterBrush};border-radius:3px;" } }
                    },
                    Caption(vm.ContextUsageText, vm.IsContextTight ? $"color:{Warn};" : "", vm.ContextMeterHint)) : null,
                vm.HasPendingApproval ? Button(vm.PendingApprovalText ?? "有操作等待授权", vm.JumpToApprovalCommand,
                    Arc.ArcIcons.Shield, "定位到待确认的操作", style: $"justify-content:flex-start;background:{WarnSurface};color:{Warn};padding:6px 9px;") : null,
                vm.HasToast ? Row($"justify-content:space-between;flex-wrap:wrap;gap:6px;padding:4px 8px;background:{Subtle};border:1px solid {Border};border-radius:8px;",
                    Row("gap:5px;min-width:0;", Glyph(Arc.ArcIcons.CircleCheck, 13), Caption(vm.ToastText, Wrap)),
                    Row("gap:4px;", Button(vm.ToastActionLabel, vm.OpenToastTargetCommand),
                        Button("", vm.DismissToastCommand, Arc.ArcIcons.CircleX, "关闭提示"))) : null),
            _composer);
    }

    private Node ResultsPanel()
    {
        var tab = vm.IsFilesTab ? "files" : vm.IsChangesTab ? "changes" : vm.IsArtifactsTab ? "artifacts" : "overview";
        return Column($"flex:0 1 304px;width:304px;max-width:44%;min-width:0;min-height:0;background:{Subtle};border-left:1px solid {Border};",
            Column("padding:10px 10px 7px;gap:6px;",
                Row("justify-content:space-between;", Label("结果", "font-weight:600;"),
                    Button("", vm.ToggleArtifactPanelCommand, Arc.ArcIcons.ChevronRight, "收起结果区")),
                Row("flex-wrap:wrap;gap:2px;", ResultsTab("概览", "overview", tab), ResultsTab("产物", "artifacts", tab),
                    ResultsTab("全部文件", "files", tab), ResultsTab("变更", "changes", tab)),
                vm.IsArtifactsTab ? Caption(vm.ArtifactSummary) : null),
            new Div
            {
                Key = tab,
                Style = "min-height:0;flex:1;overflow-y:auto;overflow-x:hidden;overscroll-behavior-y:contain;padding:0 8px 10px;",
                ScrollController = _resultScrolls[tab],
                Children = { tab switch { "files" => WorkspaceFiles(), "changes" => Changes(), "artifacts" => Artifacts(), _ => Overview() } }
            });
    }

    private Node ResultsTab(string title, string tab, string current) =>
        Button(title, vm.ShowResultsTabCommand, parameter: tab, active: tab == current);

    private Node Overview() => Column("gap:8px;",
        Card("", Section("工作空间"), Label(vm.OverviewWorkspaceShort, Wrap, vm.OverviewWorkspacePath),
            Row("", Button("打开目录", vm.OpenWorkspaceFolderCommand, Arc.ArcIcons.FolderOpen))),
        Card("", Section("工作区内容"), Row("gap:18px;", OverviewCount(vm.OverviewFileCount, "文件"), OverviewCount(vm.OverviewFolderCount, "文件夹"))),
        Card("", Section("本次任务"), Label(vm.OverviewModel, Wrap), Caption(vm.OverviewChangesText, Wrap),
            vm.HasOverviewChanges ? Caption("「变更」页可看逐行差异。") : null),
        Card("", Section("应用内预览"), !vm.HasOverviewPreviewFiles ? Caption("工作区里暂时没有可预览的文档。") : null,
            List(vm.OverviewPreviewFiles, file => Row("gap:4px;", Label(file.Name, "flex:1;" + Truncate, file.Detail),
                Button("预览", file.PreviewCommand), Button("打开", file.OpenCommand)))));

    private static Node OverviewCount(int count, string type) => Column("gap:2px;",
        Label(count.ToString(CultureInfo.CurrentCulture), "font-size:18px;font-weight:600;"), Caption(type));

    private Node Artifacts() => vm.HasArtifacts
        ? List(vm.Artifacts, file => Artifact(file, false), "gap:8px;")
        : Card("", Caption("这次任务还没有产生文件。"));

    private Node WorkspaceFiles() => Column("gap:8px;", Caption(vm.WorkspaceFilesHint, Wrap),
        List(vm.WorkspaceFiles, file => Card("",
            Row("gap:6px;", Glyph(file.Icon, 14), Label(file.Name, "flex:1;" + Truncate, file.Detail), Caption(file.SizeText)),
            file.HasFolder ? Caption(file.Folder, Truncate, file.Detail) : null,
            Row("gap:3px;flex-wrap:wrap;", file.CanPreview ? Button("预览", file.PreviewCommand) : null,
                Button("打开", file.OpenCommand), Button("定位", file.RevealCommand, title: "在资源管理器中定位"))), "gap:7px;"));

    private Node Changes() => vm.HasChangeGroups
        ? List(vm.ChangeGroups, file => Artifact(file, true), "gap:8px;")
        : Card("", Caption("这次任务没有可显示的逐行差异。"));

    private Node Artifact(ArtifactViewModel file, bool changesOnly) => Card("",
        Row("gap:6px;", Glyph(Arc.ArcIcons.FileText, 14, file.KindBrush),
            Label(file.FileName, "flex:1;font-weight:600;" + Truncate, file.Detail),
            Caption(changesOnly ? file.ChangeText : file.KindText, $"color:{file.KindBrush};")),
        !changesOnly && file.HasFolder ? Caption(file.Folder, Truncate, file.DisplayPath) : null,
        !changesOnly ? Row("gap:6px;flex-wrap:wrap;", Caption(file.ChangeText, $"color:{file.KindBrush};"),
            file.HasSize ? Caption(file.SizeText) : null) : null,
        !changesOnly ? Row("gap:3px;flex-wrap:wrap;",
            file.HasDiff ? Button(file.IsExpanded ? "收起差异" : "查看差异", file.ToggleCommand,
                file.IsExpanded ? Arc.ArcIcons.ChevronDown : Arc.ArcIcons.ChevronRight, file.ExpandHint) : null,
            file.CanPreview ? Button("预览", file.PreviewCommand) : null, Button("打开", file.OpenCommand),
            Button("定位", file.RevealCommand, title: "在资源管理器中定位")) : null,
        changesOnly || file.IsExpanded ? Diff(file) : null);

    private static Node Diff(ArtifactViewModel file) => new Div
    {
        Style = $"overflow:auto;overscroll-behavior:contain;max-height:260px;border:1px solid {Border};border-radius:6px;user-select:text;" + Mono,
        Children = new NodeList(file.Lines.Select(line => (Node)new Div
        {
            Style = $"min-width:max-content;padding:1px 5px;color:{line.Foreground};background:{line.Background};font-size:10.5px;white-space:pre;",
            Children = { line.Text }
        }))
    };

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatViewModel.IsSearchOpen) && vm.IsSearchOpen)
            _focusSearch = true;
        if (e.PropertyName != nameof(ChatViewModel.ReadingRatio))
            Invalidate();
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add)
        {
            var remaining = vm.Messages.ToHashSet();
            foreach (var message in _rows.Keys.Where(message => !remaining.Contains(message)).ToArray())
                _rows.Remove(message);
        }
        Invalidate();
    }

    private void OnResultsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SyncResultsSubscriptions();
        Invalidate();
    }

    private void SyncResultsSubscriptions()
    {
        var current = vm.Artifacts.Cast<INotifyPropertyChanged>().Concat(vm.WorkspaceFiles).ToHashSet();
        foreach (var row in _resultRows.Where(row => !current.Contains(row)).ToArray())
        {
            row.PropertyChanged -= OnResultChanged;
            _resultRows.Remove(row);
        }
        foreach (var row in current)
            if (_resultRows.Add(row))
                row.PropertyChanged += OnResultChanged;
    }

    private void OnResultChanged(object? sender, PropertyChangedEventArgs e) => Invalidate();

    private void OnSearchHighlightRequested(object? sender, SearchHighlightRequest request)
    {
        _searchQuery = (request.Query ?? string.Empty).Trim();
        _searchHits = request.Hits?.ToHashSet() ?? [];
        _currentHit = request.Target;
        ApplySearch();
    }

    private void ApplySearch()
    {
        foreach (var (message, row) in _rows)
            UpdateSearch(row, message);
    }

    private void UpdateSearch(TimelineRow row, MessageViewModel message) =>
        row.SetSearch(_searchHits.Contains(message) ? _searchQuery : string.Empty, ReferenceEquals(message, _currentHit));

    private void OnPageKeyDown(KeyEvent e)
    {
        if (e.IsComposing || _confirmation is not null || _viewerBitmap is not null)
            return;
        if (e.HasPrimaryModifier && string.Equals(e.Key, "f", StringComparison.OrdinalIgnoreCase))
        {
            Execute(vm.OpenSearchCommand);
            _focusSearch = true;
            Invalidate();
            Handled(e);
            return;
        }
        if (vm.IsSearchOpen)
        {
            if (e.Key == "Escape")
            {
                Execute(vm.CloseSearchCommand);
                Handled(e);
            }
            else if (e.Key == "Enter" && _searchInput.Current is { } input && e.Target is { } target && input.IsInclusiveAncestorOf(target))
            {
                Execute((e.Modifiers & KeyModifiers.Shift) != 0 ? vm.PreviousSearchHitCommand : vm.NextSearchHitCommand);
                Handled(e);
            }
            return;
        }
        if (vm.Composer.ShowMention || vm.Composer.IsRecording)
            return;
        if (e.Key == "Escape" && vm.TryAnswerApproval(allow: false, always: false) ||
            e.Key == "Enter" && (e.Modifiers & KeyModifiers.Control) != 0 &&
            vm.TryAnswerApproval(allow: true, always: (e.Modifiers & KeyModifiers.Shift) != 0))
            Handled(e);
    }

    private static void Handled(Event e)
    {
        e.PreventDefault();
        e.StopPropagation();
    }

    private void OnScrollToEndRequested(object? sender, bool force)
    {
        if (force && !_scrollbarPressed)
        {
            CancelRestore();
            _pendingMessage = null;
            SyncFollow(true);
        }
        if (_follow && !_scrollbarPressed)
            _root?.RequestAfterLayout(() => { if (_mounted) FollowEnd(); });
    }

    private void OnScrollToMessageRequested(object? sender, MessageViewModel message)
    {
        if (_scrollbarPressed)
            return;
        CancelRestore();
        SyncFollow(false);
        _pendingMessage = message;
        if (_root is { } root)
            root.RequestAfterLayout(() => { if (_mounted) AfterLayout(root); });
    }

    private void AfterLayout(UIRoot root)
    {
        if (_viewport.Current is not { } viewport)
            return;
        if (_focusSearch && vm.IsSearchOpen && _searchInput.Current is { } input)
        {
            _focusSearch = false;
            input.Focus();
        }
        if (_pendingMessage is { } target)
        {
            _pendingMessage = null;
            if (_rows.TryGetValue(target, out var row) && row.Anchor.Current is { IsAttached: true } anchor)
            {
                // Jump immediately using client coordinates. The built-in ScrollIntoView
                // animates asynchronously and can fight a concurrent layout/extent clamp.
                var bounds = anchor.GetBoundingClientRect();
                var visible = viewport.GetBoundingClientRect();
                if (bounds.Top < visible.Top || bounds.Height > visible.Height && bounds.Bottom > visible.Bottom)
                    JumpTo(_timeline.OffsetY + bounds.Top - visible.Top);
                else if (bounds.Bottom > visible.Bottom)
                    JumpTo(_timeline.OffsetY + bounds.Bottom - visible.Bottom);
                ReportPosition();
            }
        }
        var max = _timeline.MaxOffset.Y;
        if (Math.Abs(max - _lastMax) < 0.5)
            return;
        _lastMax = max;
        if (_restoreRatio.HasValue)
            RestoreReadingPosition();
        else
            FollowEnd();
    }

    private void OnTimelineScrolled(ScrollEvent e)
    {
        if (!_mounted || Math.Abs(e.Delta.Y) < 0.1)
            return;
        // Scrolled is emitted during the frame, not necessarily inside JumpTo.
        var expected = _expectedOffset;
        _expectedOffset = double.NaN;
        if (Math.Abs(e.Offset.Y - expected) < 1)
            return;
        if (_restoreRatio.HasValue && _lastMax != _timeline.MaxOffset.Y)
            return;
        CancelRestore();
        SyncFollow(!_scrollbarPressed && IsNearBottom());
        ReportPosition();
    }

    private void OnTimelineWheel(WheelEvent e)
    {
        if (e.DeltaY == 0 || !ReferenceEquals(e.Target?.GetScrollContainer(), _timeline))
            return;
        CancelRestore();
        if (e.DeltaY < 0)
            SyncFollow(false);
    }

    private void OnTimelineKeyDown(KeyEvent e)
    {
        if (!ReferenceEquals(e.Target, _viewport.Current))
            return;
        var offset = _timeline.OffsetY;
        var page = _timeline.ViewportSize.Height;
        var target = e.Key switch
        {
            "ArrowUp" => offset - 36, "ArrowDown" => offset + 36,
            "PageUp" => offset - page, "PageDown" => offset + page,
            "Home" => 0, "End" => _timeline.MaxOffset.Y,
            _ => double.NaN
        };
        if (double.IsNaN(target))
            return;
        CancelRestore();
        JumpTo(target);
        SyncFollow(IsNearBottom());
        ReportPosition();
        Handled(e);
    }

    private void OnTimelinePointerDown(PointerEvent e)
    {
        if (e.Button != PointerButtons.Left || _timeline.MaxOffset.Y <= 0 || _viewport.Current is not { } viewport)
            return;
        var bounds = viewport.GetBoundingClientRect();
        if (e.Position.X >= bounds.Right - 13 && e.Position.X <= bounds.Right)
        {
            _scrollbarPressed = true;
            CancelRestore();
            SyncFollow(false);
        }
    }

    private void EndScrollbarPress(PointerEvent e)
    {
        if (!_scrollbarPressed)
            return;
        _scrollbarPressed = false;
        SyncFollow(IsNearBottom());
        ReportPosition();
    }

    private void CancelRestore()
    {
        _restoreTimer?.Dispose();
        _restoreTimer = null;
        _restoreRatio = null;
    }

    private void RestoreReadingPosition()
    {
        if (_mounted && _restoreRatio is { } ratio && _timeline.MaxOffset.Y > 0)
            JumpTo(_timeline.MaxOffset.Y * ratio);
    }

    private bool IsNearBottom() => _timeline.MaxOffset.Y - _timeline.OffsetY <= FollowThreshold;

    private void SyncFollow(bool follow)
    {
        _follow = follow;
        vm.IsAtBottom = follow;
        if (follow)
            vm.ClearFloatingHint();
    }

    private void FollowEnd()
    {
        if (!_follow || _scrollbarPressed || _restoreRatio.HasValue)
            return;
        JumpTo(_timeline.MaxOffset.Y);
        ReportPosition();
    }

    private void JumpTo(double target)
    {
        target = Math.Clamp(target, 0, _timeline.MaxOffset.Y);
        if (Math.Abs(_timeline.OffsetY - target) < 0.5)
            return;
        _expectedOffset = target;
        _timeline.JumpTo(0, target);
    }

    private void ReportPosition()
    {
        if (_restoreRatio.HasValue)
            return;
        var max = _timeline.MaxOffset.Y;
        vm.ReportReadingRatio(max <= 1 ? 1 : _timeline.OffsetY / max);
    }

    private Task<bool> ConfirmAsync(string title, string message, string confirm, bool dangerous)
    {
        if (!_mounted)
            return Task.FromResult(false);
        ResolveConfirmation(false);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _confirmation = new(title, message, confirm, dangerous, completion);
        Invalidate();
        return completion.Task;
    }

    private Node ConfirmationDialog(PendingConfirmation request) => new Arc.Dialog
    {
        Key = "chat-confirm", Open = true, OnOpenChange = open => { if (!open) ResolveConfirmation(false); },
        Children = new()
        {
            new Arc.DialogContent
            {
                ShowCloseButton = false,
                Rest = new() { { "style", "max-width:440px;width:calc(100vw - 32px);" } },
                Children = new()
                {
                    new Arc.DialogTitle { Children = new() { request.Title } },
                    new Arc.DialogDescription { Children = new() { request.Message } },
                    Row("justify-content:flex-end;gap:7px;margin-top:10px;", Button("取消", () => ResolveConfirmation(false)),
                        Button(request.Label, () => ResolveConfirmation(true), primary: true,
                            style: request.Dangerous ? $"background:{Danger};border-color:{Danger};" : ""))
                }
            }
        }
    };

    private void ResolveConfirmation(bool confirmed)
    {
        var request = _confirmation;
        _confirmation = null;
        if (request is null)
            return;
        if (_mounted)
            Invalidate();
        request.Completion.TrySetResult(confirmed);
    }

    private void OpenViewer(ChatImageThumbnail thumbnail)
    {
        CloseViewer();
        try
        {
            if (File.Exists(thumbnail.Source.Path))
                _ownedViewerBitmap = ImageDecoder.Load(thumbnail.Source.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            // Keep the thumbnail usable when the original no longer decodes.
        }
        _viewerBitmap = _ownedViewerBitmap ?? thumbnail.Bitmap;
        _viewerCaption = $"{_viewerBitmap.Width}×{_viewerBitmap.Height} · " +
            (_ownedViewerBitmap is null ? "原图已不可用" : thumbnail.Source.DisplaySize);
        _zoom = 1;
        _viewerFitWidth = 0;
        Invalidate();
    }

    private Node ImageDialog(Bitmap image) => new Arc.Dialog
    {
        Key = "chat-image", Open = true, OnOpenChange = open => { if (!open) CloseViewer(); },
        Children = new()
        {
            new Arc.DialogContent
            {
                ShowCloseButton = false,
                Rest = new() { { "style", "width:calc(100vw - 48px);max-width:1100px;" } },
                Children = new()
                {
                    new Arc.DialogTitle { Children = new() { "查看图片" } },
                    Row("justify-content:space-between;flex-wrap:wrap;gap:6px;", Caption(_viewerCaption),
                        Row("gap:4px;", Button("−", () => ZoomBy(0.8), title: "缩小"),
                            Button("适合窗口", FitViewer),
                            Button("+", () => ZoomBy(1.25), title: "放大"),
                            Button("关闭", CloseViewer, Arc.ArcIcons.X))),
                    new Div
                    {
                        Style = "min-height:0;max-height:72vh;overflow:auto;overscroll-behavior:contain;user-select:none;" + (_zoom > 1 ? "cursor:grab;" : ""),
                        ScrollController = _viewerScroll,
                        OnWheel = e => { if (e.DeltaY != 0) { ZoomBy(e.DeltaY < 0 ? 1.25 : 0.8); Handled(e); } },
                        OnPointerDown = BeginViewerPan,
                        OnPointerMove = PanViewer,
                        OnPointerUp = EndViewerPan,
                        OnPointerCancel = EndViewerPan,
                        Children =
                        {
                            new Image
                            {
                                Ref = _viewerImage, Source = ImageSource.FromBitmap(image), Alt = _viewerCaption,
                                Style = "display:block;object-fit:contain;margin:0 auto;pointer-events:none;" + (_zoom == 1 || _viewerFitWidth <= 0
                                    ? "max-width:100%;max-height:70vh;"
                                    : $"width:{(_zoom * _viewerFitWidth).ToString("0.##", CultureInfo.InvariantCulture)}px;max-width:none;")
                            }
                        }
                    }
                }
            }
        }
    };

    private void ZoomBy(double factor)
    {
        if (_zoom == 1 && _viewerImage.Current is { } image)
            _viewerFitWidth = image.GetBoundingClientRect().Width;
        _zoom = Math.Clamp(_zoom * factor, 0.1, 8);
        Invalidate();
    }

    private void FitViewer()
    {
        _zoom = 1;
        _viewerScroll.JumpTo(0, 0);
        Invalidate();
    }

    private void BeginViewerPan(PointerEvent e)
    {
        if (_zoom <= 1 || e.Button != PointerButtons.Left || e.CurrentTarget is not { } target)
            return;
        var bounds = target.GetBoundingClientRect();
        if (e.Position.X >= bounds.Right - 13 || e.Position.Y >= bounds.Bottom - 13)
            return;
        _viewerDragPointer = e.PointerId;
        _viewerDragStart = e.Position;
        _viewerDragOffset = _viewerScroll.Offset;
        target.SetPointerCapture(e.PointerId);
        Handled(e);
    }

    private void PanViewer(PointerEvent e)
    {
        if (_viewerDragPointer == e.PointerId)
            _viewerScroll.JumpTo(_viewerDragOffset.X + _viewerDragStart.X - e.Position.X,
                _viewerDragOffset.Y + _viewerDragStart.Y - e.Position.Y);
    }

    private void EndViewerPan(PointerEvent e)
    {
        if (_viewerDragPointer != e.PointerId)
            return;
        _viewerDragPointer = null;
        e.CurrentTarget?.ReleasePointerCapture(e.PointerId);
    }

    private void CloseViewer()
    {
        var owned = _ownedViewerBitmap;
        var wasOpen = _viewerBitmap is not null;
        _viewerBitmap = null;
        _ownedViewerBitmap = null;
        _viewerDragPointer = null;
        if (_mounted && wasOpen)
        {
            Invalidate();
            if (owned is not null)
                _root?.RequestAfterLayout(owned.Dispose);
        }
        else
            owned?.Dispose();
    }

    private MarkdownServices GetMarkdownServices()
    {
        if (_markdownServices is not null)
            return _markdownServices;
        var defaults = Arc.Markdown.DefaultServices;
        return _markdownServices = new MarkdownServices
        {
            Plugins = defaults.Plugins,
            Math = defaults.Math,
            Highlighter = defaults.Highlighter,
            Diagrams = defaults.Diagrams,
            HtmlColors = defaults.HtmlColors,
            MenuText = defaults.MenuText,
            CodeBlocks = defaults.CodeBlocks,
            Images = DisabledMarkdownImages,
            Links = new LinkPolicy { AllowedSchemes = ["http", "https"], AllowRelative = false }
        };
    }

    private async void OpenMarkdownLink(LinkClickedEventArgs e)
    {
        // Intercept every destination, not just known-dangerous schemes. StreamMark must
        // not do a second, unrestricted launch when this handler declines the address.
        e.Handled = true;
        if (!_mounted || !Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
            return;
        try
        {
            if (e.RequiresConfirmation && !await ConfirmAsync("打开外部链接", uri.AbsoluteUri, "打开", false))
                return;
            if (_mounted && HostWindow?.Platform.Launcher is { IsSupported: true } launcher)
                await launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private sealed class DisabledImageFetcher : IImageFetcher
    {
        public bool IsRemote => false;
        public bool CanFetch(string scheme) => true;
        public Task<ImageFetchResult> FetchAsync(ImageFetchRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(ImageFetchResult.Blocked("聊天 Markdown 不加载图片"));
    }

    private async void Copy(string value)
    {
        if (value.Length == 0 || !_mounted)
            return;
        try
        {
            if (HostWindow?.Platform.Clipboard is { IsSupported: true } clipboard)
                await clipboard.SetTextAsync(value);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private sealed record PendingConfirmation(string Title, string Message, string Label, bool Dangerous, TaskCompletionSource<bool> Completion);

    private static NodeList Nodes(params Node?[] nodes)
    {
        var children = new NodeList(nodes.Length);
        foreach (var node in nodes)
            if (node is not null)
                children.Add(node);
        return children;
    }

    private static Div Column(string style, params Node?[] children) => new()
    {
        Style = "display:flex;flex-direction:column;min-width:0;" + style,
        Children = Nodes(children)
    };

    private static Div Row(string style, params Node?[] children) => new()
    {
        Style = "display:flex;align-items:center;min-width:0;" + style,
        Children = Nodes(children)
    };

    private static Div List<T>(IEnumerable<T> items, Func<T, Node> render, string style = "") where T : class => new()
    {
        Style = "display:flex;flex-direction:column;min-width:0;" + style,
        Children = new NodeList(items.Select(item => { var node = render(item); node.Key = item; return node; }))
    };

    private static Div Card(string style, params Node?[] children) =>
        Column($"background:{Surface};border:1px solid {Border};border-radius:10px;padding:9px 11px;gap:6px;" + style, children);

    private static Text Label(string? text, string style = "", string? title = null) =>
        WithTitle(new Text(text ?? "") { Style = style }, title);

    private static Text Caption(string? text, string style = "", string? title = null) =>
        Label(text, $"font-size:10.5px;color:{Muted};" + style, title);

    private static Text Section(string text) => Caption(text, "font-weight:600;");

    private static Div Glyph(SvgDocument icon, int size = 14, string? color = null) => Row(
        $"flex:none;justify-content:center;width:{size}px;height:{size}px;" + (color is null ? "" : $"color:{color};"),
        new Svg(icon) { Width = size, Height = size });

    private static T WithTitle<T>(T element, string? title) where T : ElementNode
    {
        if (!string.IsNullOrWhiteSpace(title))
            element.Attributes.Add("title", title);
        return element;
    }

    private static Button Button(string label, ICommand command, SvgDocument? icon = null, string? title = null,
        bool primary = false, bool active = false, string style = "", bool enabled = true, object? parameter = null) =>
        Button(label, () => Execute(command, parameter), icon, title, primary, active, style, enabled && command.CanExecute(parameter));

    private static Button Button(string label, Action action, SvgDocument? icon = null, string? title = null,
        bool primary = false, bool active = false, string style = "", bool enabled = true) => WithTitle(new Button
    {
        Style = "display:inline-flex;align-items:center;justify-content:center;gap:4px;min-height:24px;padding:3px 7px;" +
            $"font:inherit;font-size:11px;color:{(primary ? OnAccent : Foreground)};border:1px solid {(primary ? Accent : active ? Border : "transparent")};" +
            $"background:{(primary ? Accent : active ? Subtle : "transparent")};border-radius:6px;cursor:{(enabled ? "pointer" : "default")};" +
            (enabled ? "" : "opacity:0.5;") + style,
        AriaLabel = string.IsNullOrEmpty(label) ? title : null,
        Disabled = !enabled,
        OnClick = _ => { if (enabled) action(); },
        Children = Nodes(icon is null ? null : Glyph(icon, 13), string.IsNullOrEmpty(label) ? null : Label(label))
    }, title);

    private static void Execute(ICommand command, object? parameter = null)
    {
        if (command.CanExecute(parameter))
            command.Execute(parameter);
    }

    private sealed class TimelineRow(AwaChatPage page, MessageViewModel message) : Component
    {
        public Ref<Element> Anchor { get; } = new();
        private readonly HashSet<ToolCallViewModel> _tools = [];
        private string _query = string.Empty;
        private bool _current;
        private Arc.Markdown? _markdown;
        private MarkdownStream? _stream;
        private string _streamedText = string.Empty;
        private bool _streamCompleted;
        private bool _mounted;

        protected override void OnMount()
        {
            _mounted = true;
            message.PropertyChanged += OnChanged;
            if (message is AssistantMessageViewModel assistant)
            {
                assistant.Tools.CollectionChanged += OnToolsChanged;
                assistant.Plan.CollectionChanged += OnPlanChanged;
                SyncTools(assistant);
            }
        }

        protected override void OnUnmount()
        {
            _mounted = false;
            message.PropertyChanged -= OnChanged;
            if (message is AssistantMessageViewModel assistant)
            {
                assistant.Tools.CollectionChanged -= OnToolsChanged;
                assistant.Plan.CollectionChanged -= OnPlanChanged;
            }
            foreach (var tool in _tools)
                tool.PropertyChanged -= OnChanged;
            _tools.Clear();
            _stream?.Dispose();
            _stream = null;
            _markdown = null;
            _streamedText = string.Empty;
            _streamCompleted = false;
        }

        public void SetSearch(string query, bool current)
        {
            if (_query == query && _current == current)
                return;
            _query = query;
            _current = current;
            ApplyMarkdownSearch();
            if (_mounted)
                Invalidate();
        }

        private void OnChanged(object? sender, PropertyChangedEventArgs e) => Invalidate();

        private void OnPlanChanged(object? sender, NotifyCollectionChangedEventArgs e) => Invalidate();

        private void OnToolsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            SyncTools((AssistantMessageViewModel)message);
            Invalidate();
        }

        private void SyncTools(AssistantMessageViewModel assistant)
        {
            var current = assistant.Tools.ToHashSet();
            foreach (var tool in _tools.Where(tool => !current.Contains(tool)).ToArray())
            {
                tool.PropertyChanged -= OnChanged;
                _tools.Remove(tool);
            }
            foreach (var tool in current)
                if (_tools.Add(tool))
                    tool.PropertyChanged += OnChanged;
        }

        protected override Node Build() => new Div
        {
            Ref = Anchor,
            Style = "min-width:0;",
            Children = Nodes(message.ShowDateHeader ? Caption(message.DateHeaderText, "display:block;text-align:center;margin:6px 0 4px;") : null,
                message switch
                {
                    UserMessageViewModel user => User(user),
                    AssistantMessageViewModel assistant => Assistant(assistant),
                    ApprovalMessageViewModel approval => Approval(approval),
                    NoticeMessageViewModel notice => Notice(notice),
                    _ => null
                })
        };

        private Node User(UserMessageViewModel user) => Column("align-items:flex-end;gap:6px;margin:3px 0 16px;",
            Column($"max-width:86%;align-items:flex-end;gap:6px;background:{Subtle};border:1px solid {Border};border-radius:14px;padding:9px 12px;",
                user.ShowText && !string.IsNullOrWhiteSpace(user.Text) ? Highlighted(user.Text, Wrap + "user-select:text;align-self:stretch;") : null,
                user.IsEditing ? Column("width:470px;max-width:100%;gap:6px;",
                    Editor(user.EditText, value => user.EditText = value, "编辑这条提问", 4),
                    Row("gap:6px;justify-content:flex-end;", Button("取消", user.CancelEditCommand),
                        Button("保存并重跑", user.SaveEditCommand, primary: true, enabled: user.CanSaveEdit))) : null,
                user.HasImages ? Row("justify-content:flex-end;flex-wrap:wrap;gap:6px;", user.Thumbnails.Select(Thumbnail).ToArray()) : null,
                user.HasAttachments ? List(user.Attachments, attachment => Row("gap:5px;justify-content:flex-end;flex-wrap:wrap;",
                    Button(attachment.Name, () => Ui.RevealInExplorer(attachment.FullPath ?? attachment.Path), Arc.ArcIcons.Paperclip, attachment.Detail),
                    Caption(attachment.Caption, Wrap, attachment.Detail)), "gap:3px;") : null),
            Row("gap:5px;", user.CanEdit ? Button("编辑", user.StartEditCommand, Arc.ArcIcons.Pencil, "编辑这条提问并重新开始") : null,
                Caption(user.TimeText, title: user.FullTimeText)));

        private Node Thumbnail(ChatImageThumbnail thumbnail) => new Button
        {
            Key = thumbnail,
            Style = $"padding:0;border:1px solid {Border};border-radius:8px;overflow:hidden;cursor:pointer;background:{Surface};",
            AriaLabel = "查看图片", Attributes = { { "title", "查看图片" } }, OnClick = _ => page.OpenViewer(thumbnail),
            Children = { new Image
            {
                Source = ImageSource.FromBitmap(thumbnail.Bitmap), Alt = "聊天图片",
                Style = "display:block;width:120px;height:90px;object-fit:cover;"
            } }
        };

        private Node Assistant(AssistantMessageViewModel assistant) => Row("align-items:flex-start;gap:10px;margin:4px 0 19px;",
            Row($"justify-content:center;flex:none;width:27px;height:27px;margin-top:2px;border-radius:8px;background:{Accent};color:{OnAccent};",
                Glyph(Arc.ArcIcons.Sparkles, 15)),
            Column("flex:1;gap:7px;",
                assistant.HasPlan ? Plan(assistant) : null,
                assistant.HasReasoning ? Card($"background:{Subtle};padding:6px 8px;",
                    Disclosure(assistant.ToggleReasoningCommand, Arc.ArcIcons.Sparkles, Label("思考过程", "flex:1;"), assistant.IsReasoningOpen),
                    assistant.IsReasoningOpen ? Column("max-height:220px;overflow:auto;overscroll-behavior:contain;user-select:text;", Caption(assistant.Reasoning, Wrap)) : null) : null,
                assistant.HasTools ? List(assistant.Tools, Tool, "gap:2px;") : null,
                assistant.HasText ? MarkdownBody(assistant) : null,
                assistant.ShowTyping ? Row("gap:7px;", new Arc.ArcSpinner { Rest = new() { { "style", "width:14px;height:14px;" } } }, Caption("正在处理…")) : null,
                assistant.HasError ? AssistantError(assistant) : null,
                assistant.HasStopNote ? Caption("已停止生成") : null,
                assistant.ShowActions ? Row("justify-content:space-between;flex-wrap:wrap;gap:4px;",
                    Row("gap:2px;flex-wrap:wrap;", assistant.HasText ? Button(assistant.CopyLabel, assistant.CopyCommand, Arc.ArcIcons.Copy) : null,
                        Button("重试", assistant.RetryCommand, Arc.ArcIcons.RefreshCw, "重新生成这条回复（会丢弃它之后的内容）"),
                        assistant.ShowContinue ? Button("继续", assistant.ContinueCommand, Arc.ArcIcons.Play, "接着这条回复往下写") : null),
                    Row("gap:7px;flex-wrap:wrap;", assistant.HasModel ? Caption(assistant.Model, title: "这条回复使用的模型") : null,
                        assistant.HasTokens ? Caption(assistant.TokenText) : null, Caption(assistant.TimeText, title: assistant.FullTimeText))) : null));

        private Node MarkdownBody(AssistantMessageViewModel assistant)
        {
            var text = assistant.Text;
            if (_markdown is null || _stream is not null && (!_streamCompleted && !text.StartsWith(_streamedText, StringComparison.Ordinal)
                    || _streamCompleted && (assistant.IsStreaming || text != _streamedText))
                || _stream is null && (assistant.IsStreaming || _markdown.Text != text))
            {
                _stream?.Dispose();
                var services = page.GetMarkdownServices();
                _stream = assistant.IsStreaming ? services.CreateStream(smooth: false) : null;
                _streamedText = string.Empty;
                _streamCompleted = false;
                _markdown = new Arc.Markdown
                {
                    Key = new object(), Text = _stream is null ? text : "", Stream = _stream,
                    InlineStyle = "min-width:0;", FontSize = 13, Services = services,
                    OpensLinks = false, OnLinkClicked = page.OpenMarkdownLink, UseMonarchHighlighting = true,
                    OnDocumentReady = ApplyMarkdownSearch
                };
            }
            if (_stream is not null && !_streamCompleted)
            {
                if (text.Length > _streamedText.Length)
                {
                    _stream.Push(text[_streamedText.Length..]);
                    _streamedText = text;
                }
                if (!assistant.IsStreaming)
                {
                    _streamCompleted = true;
                    _stream.Complete();
                }
            }
            return _markdown;
        }

        private void ApplyMarkdownSearch()
        {
            if (_markdown is not { IsDocumentReady: true } markdown)
                return;
            if (_query.Length == 0)
                markdown.ClearSearch();
            else
                markdown.Find(_query, false);
        }

        private static Node Plan(AssistantMessageViewModel assistant) => Card("max-width:620px;",
            Row("justify-content:space-between;gap:6px;", Row("gap:6px;", Glyph(Arc.ArcIcons.ListChecks, 14), Label("执行计划", "font-weight:600;")),
                Caption(assistant.PlanSummary)),
            List(assistant.Plan, step => Row("align-items:flex-start;gap:7px;",
                Glyph(step.IsDone ? Arc.ArcIcons.CircleCheck : step.IsCurrent ? Arc.ArcIcons.Clock : Arc.ArcIcons.Square, 13, step.GlyphBrush),
                Label(step.Text, $"font-size:11.5px;color:{step.Foreground};" + Wrap + (step.IsDone ? "text-decoration:line-through;" : ""))), "gap:4px;"));

        private Node Tool(ToolCallViewModel tool)
        {
            var matchingResult = _current && Matches(tool.Result);
            var expanded = tool.IsExpanded || matchingResult;
            return Column("gap:4px;",
                Disclosure(tool.ToggleCommand, tool.Icon, Highlighted(tool.Summary, $"flex:1;color:{Muted};" + Truncate), expanded,
                    tool.ExpandHint, tool.ShowStatus ? Caption(tool.StatusText, $"color:{tool.StatusBrush};white-space:nowrap;") : null,
                    Caption(tool.DurationText, "white-space:nowrap;")),
                expanded ? Column($"gap:4px;margin:0 0 5px 19px;padding-left:8px;border-left:1px solid {Border};",
                    tool.CanOpenTarget ? Row("", Button(tool.OpenTargetHint, tool.OpenTargetCommand, Arc.ArcIcons.ArrowUpRight, tool.Target)) : null,
                    tool.ShowCopyTarget ? Row("", Button("复制目标", () => page.Copy(tool.Target), Arc.ArcIcons.Copy, tool.Target)) : null,
                    Section("参数"), Code(tool.Arguments, "json", 140),
                    tool.HasResult ? Row("justify-content:space-between;", Section("结果"),
                        Button("复制结果", () => page.Copy(tool.Result ?? ""), Arc.ArcIcons.Copy)) : null,
                    tool.HasResult ? Matches(tool.Result)
                        ? Column("max-height:200px;overflow:auto;overscroll-behavior:contain;user-select:text;", Highlighted(tool.Result, Mono + Wrap))
                        : Code(tool.Result, "", 200) : null) : null);
        }

        private Node AssistantError(AssistantMessageViewModel assistant) => Card($"background:{DangerSurface};border-color:#F0CFCB;",
            Row("justify-content:space-between;align-items:flex-start;gap:7px;",
                Row("gap:6px;", Glyph(Arc.ArcIcons.CircleAlert, 13, Danger),
                    Label(assistant.ErrorTitle, $"font-weight:600;color:{Danger};" + Wrap)),
                assistant.ShowErrorAction ? Button(assistant.ErrorActionLabel ?? "处理", assistant.RunErrorActionCommand, style: $"color:{Danger};") : null),
            !string.IsNullOrWhiteSpace(assistant.ErrorHint) ? Caption(assistant.ErrorHint, Wrap) : null,
            Code(assistant.Error, "", 88));

        private Node Approval(ApprovalMessageViewModel approval) => approval.ShowActions
            ? Card($"margin:5px 0 12px 37px;background:{WarnSurface};border-color:#EBCFA4;gap:8px;",
                Row("gap:7px;", Glyph(Arc.ArcIcons.Shield, 16, Warn), Label(approval.Label, "flex:1;font-weight:600;" + Wrap),
                    Caption(approval.ToolName, $"color:{Warn};" + Mono)),
                Caption(approval.Reason, "font-size:11.5px;" + Wrap),
                approval.AllowReuse ? Column($"gap:4px;padding:7px 9px;background:{Surface};border-radius:7px;",
                    Row("justify-content:space-between;", Section("参数（可以直接改）"),
                        approval.HasEdits ? Button("还原", approval.ResetArgumentsCommand, title: "改回模型给的原始参数") : null),
                    Editor(approval.EditedArguments, value => approval.EditedArguments = value, "工具参数", 3, monospace: true),
                    approval.HasEditError ? Caption(approval.EditError, $"color:{Danger};" + Wrap) : null)
                    : Code(approval.Arguments, "json", 80),
                Row("gap:5px;flex-wrap:wrap;",
                    approval.AllowReuse && approval.HasEdits ? Button("按修改重试", approval.AllowEditedCommand, title: "拒绝这次调用，把改后的参数交给模型重发", primary: true)
                        : Button("允许一次", approval.AllowCommand, primary: true),
                    Button("拒绝", approval.DenyCommand, style: $"color:{Danger};"),
                    approval.AllowReuse ? Button(approval.AlwaysLabel, approval.AllowAlwaysCommand, title: "这个工具在本次对话里不再逐次询问", style: "margin-left:auto;") : null),
                approval.HasEdits ? Caption("这次调用会被拦下，模型带着新参数重发，重发的那一次不再重复询问。", Wrap) : null,
                Caption(approval.AllowReuse ? "Ctrl+Enter 允许一次 · Ctrl+Shift+Enter 本会话允许 · Esc 拒绝"
                    : "Ctrl+Enter 允许一次 · Esc 拒绝", "text-align:right;" + Wrap))
            : Card($"margin:2px 0 12px 37px;background:{Subtle};padding:4px 7px;",
                Disclosure(approval.ToggleExpandedCommand, Arc.ArcIcons.Shield, Label(approval.ResolutionText, $"flex:1;color:{Muted};" + Wrap),
                    approval.IsExpanded, approval.ExpandHint, Caption(approval.ToolName, Mono)),
                approval.IsExpanded ? Code(approval.Arguments, "json", 160) : null);

        private Node Notice(NoticeMessageViewModel notice) => Row("justify-content:center;margin:5px 0 12px;",
            Highlighted(notice.Text, $"padding:4px 9px;border-radius:8px;font-size:11px;background:{(notice.IsError ? DangerSurface : Subtle)};" +
                $"color:{(notice.IsError ? Danger : Muted)};" + Wrap));

        private static Node Editor(string value, Action<string> change, string placeholder, int rows, bool monospace = false) => new Arc.Textarea
        {
            Value = value, ValueChanged = change, Placeholder = placeholder, Rows = rows,
            Rest = new() { { "aria-label", placeholder }, { "style", "width:100%;box-sizing:border-box;resize:none;" + (monospace ? Mono : "") } }
        };

        private static Node Disclosure(ICommand command, SvgDocument icon, Node summary, bool open, string? hint = null, params Node?[] meta) => new Button
        {
            Style = $"width:100%;display:flex;align-items:center;gap:6px;text-align:left;padding:4px 6px;background:transparent;border:0;border-radius:5px;color:{Muted};cursor:pointer;",
            Attributes = { { "title", hint ?? (open ? "收起" : "展开") }, { "aria-expanded", open ? "true" : "false" } },
            OnClick = _ => Execute(command),
            Children = Nodes([Glyph(icon, 12), summary, .. meta, Glyph(open ? Arc.ArcIcons.ChevronDown : Arc.ArcIcons.ChevronRight, 11)])
        };

        private Node Code(string? text, string language, int height) => Column($"max-height:{height}px;overflow:auto;overscroll-behavior:contain;",
            new Arc.CodeBlock { Code = text ?? "", Language = language, ShowLineNumbers = false, ShowCopyButton = false, OnCopy = page.Copy });

        private bool Matches(string? text) => _query.Length > 0 && text?.Contains(_query, StringComparison.OrdinalIgnoreCase) == true;

        private Text Highlighted(string? content, string style)
        {
            var text = Label(content, style);
            if (!Matches(content))
                return text;
            var spans = new List<TextHighlightSpan>();
            var at = 0;
            while ((at = content!.IndexOf(_query, at, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var end = at + _query.Length;
                spans.Add(new TextHighlightSpan(at, end, _current && spans.Count == 0 ? SearchCurrent : SearchMatch, SearchInk));
                at = end;
            }
            text.HighlightSpans = spans;
            return text;
        }
    }
}
