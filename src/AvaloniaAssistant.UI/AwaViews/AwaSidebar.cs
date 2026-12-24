using System.Collections.Specialized;
using Component = AwAUI.UI.Component;
using PropertyChangedEventArgs = System.ComponentModel.PropertyChangedEventArgs;
using INotifyPropertyChanged = System.ComponentModel.INotifyPropertyChanged;
using System.Windows.Input;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using AvaloniaAssistant.UI.Services;
using AvaloniaAssistant.UI.ViewModels;
using static AvaloniaAssistant.UI.AwaViews.AwaUi;

namespace AvaloniaAssistant.UI.AwaViews;

internal sealed class AwaSidebar(MainWindowViewModel vm) : Component
{
    private readonly Ref<Element> _search = new();
    private readonly HashSet<INotifyCollectionChanged> _collections = [];
    private readonly HashSet<INotifyPropertyChanged> _rows = [];
    private object? _menuItem;
    private string? _rename;
    private string? _nameError;
    private bool _editing;
    private bool _confirmDelete;

    protected override void OnMount()
    {
        vm.PropertyChanged += Changed;
        vm.SearchRequested += FocusSearch;
        ObserveRows();
    }

    protected override void OnUnmount()
    {
        vm.PropertyChanged -= Changed;
        vm.SearchRequested -= FocusSearch;
        DetachRows();
    }

    private void ObserveRows()
    {
        DetachRows();
        ListenCollection(vm.Workspaces);
        ListenCollection(vm.SessionGroups);
        foreach (var group in vm.SessionGroups)
        {
            ListenCollection(group.Items);
            foreach (var row in group.Items) Listen(row);
        }
        foreach (var workspace in vm.Workspaces)
        {
            Listen(workspace);
            ListenCollection(workspace.Sessions);
            foreach (var row in workspace.Sessions) Listen(row);
        }
    }

    private void ListenCollection(INotifyCollectionChanged collection)
    {
        if (_collections.Add(collection)) collection.CollectionChanged += CollectionChanged;
    }
    private void Listen(INotifyPropertyChanged row)
    {
        if (_rows.Add(row)) row.PropertyChanged += Changed;
    }
    private void DetachRows()
    {
        foreach (var collection in _collections) collection.CollectionChanged -= CollectionChanged;
        foreach (var row in _rows) row.PropertyChanged -= Changed;
        _collections.Clear();
        _rows.Clear();
    }
    private void FocusSearch(object? sender, EventArgs e) => _search.Current?.Focus();
    private void Changed(object? sender, PropertyChangedEventArgs e) => Invalidate();
    private void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ObserveRows();
        Invalidate();
    }

    protected override Node Build()
    {
        var links = new Div
        {
            Style = Column + "gap:3px;flex:none;padding-bottom:4px;",
            Children =
            {
                Nav("助理", ArcIcons.Sparkles, vm.OpenHomeCommand, vm.IsHomeSelected),
                Nav("工作台", ArcIcons.FolderOpen, vm.OpenWorkbenchCommand, vm.IsWorkbenchSelected),
                Nav("技能", ArcIcons.Zap, vm.OpenToolsCommand, vm.IsToolsSelected),
                Nav("MCP", ArcIcons.Server, vm.OpenMcpCommand, vm.IsMcpSelected),
                Nav("插件", ArcIcons.Package, vm.OpenPluginsCommand, vm.IsPluginsSelected),
            },
        };
        var sessions = new Div { Style = Column + "gap:2px;padding-bottom:4px;flex:none;" };
        if (vm.IsTaskSectionExpanded)
        {
            if (vm.ShowEmptyTasksHint) sessions.Children.Add(Text("还没有任务，点上面「新建任务」开始。", "color:#77776f;font-size:11px;padding:4px 8px;"));
            if (vm.ShowNoSearchResults) sessions.Children.Add(Text(vm.SearchEmptyText, "color:#77776f;font-size:11px;padding:4px 8px;"));
            foreach (var group in vm.SessionGroups)
            {
                sessions.Children.Add(Text(group.Header, "color:#77776f;font-size:11px;padding:5px 8px 0;"));
                foreach (var row in group.Items) sessions.Children.Add(SessionRow(row));
            }
        }
        var workspaces = new Div { Style = Column + "gap:3px;flex:none;" };
        if (vm.IsWorkspaceSectionExpanded)
        {
            foreach (var workspace in vm.Workspaces) workspaces.Children.Add(WorkspaceRow(workspace));
            if (vm.ShowWorkspaceEmptyHint)
            {
                workspaces.Children.Add(Text("还没有空间。选择一个文件夹，新建的任务就挂在这个空间下。", "color:#77776f;font-size:11px;padding:4px 8px;"));
            }
            workspaces.Children.Add(Flat("添加工作区", () => Run(vm.AddWorkspaceCommand), ArcIcons.Plus, "justify-content:flex-start;color:#6f6f69;"));
        }

        return new Div
        {
            Style = Column + $"position:relative;flex:none;width:{vm.SidebarWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)}px;min-height:0;background:#f1f1ef;padding:16px 12px 10px;gap:9px;",
            OnKeyDown = e =>
            {
                if (e.Key == "Escape" && _menuItem is not null) { CloseMenu(); e.StopPropagation(); }
            },
            Children =
            {
                new Div
                {
                    Style = Row + "gap:9px;flex:none;",
                    Children =
                    {
                        Brand(34),
                        new Div
                        {
                            Style = Column + "flex:1 1 0;",
                            Children = { Text("Avalonia Assistant", Ellipsis + "font-size:13px;font-weight:650;"), Text(vm.VersionText, "font-size:10px;color:#6f6f69;") },
                        },
                        Flat("", () => Run(vm.ToggleSidebarCommand), ArcIcons.PanelLeft, tip: "收起侧边栏"),
                    },
                },
                Flat("新建任务", () => Run(vm.NewTaskCommand), ArcIcons.Plus, "height:38px;flex:none;justify-content:flex-start;background:white;border:1px solid #e8e8e4;margin-top:5px;", tip: "新建任务（Ctrl+N）"),
                new AwA.Arc.Input
                {
                    Ref = _search, Value = vm.SessionQuery, ValueChanged = text => vm.SessionQuery = text,
                    Placeholder = "搜索任务（Ctrl+K）", Size = ControlSize.Small,
                    Leading = Glyph(ArcIcons.Search, 13),
                    Trailing = vm.IsSearching ? Flat("", () => Run(vm.ClearSearchCommand), ArcIcons.X, "padding:2px;", tip: "清空搜索") : null,
                },
                new Div
                {
                    Style = Column + "flex:1 1 0;min-height:0;overflow:auto;gap:6px;",
                    Children =
                    {
                        links,
                        new Div { Style = "height:1px;background:#e8e8e4;flex:none;" },
                        Section(vm.TaskSectionText, vm.IsTaskSectionExpanded, vm.ToggleTaskSectionCommand),
                        sessions,
                        new Div { Style = "height:1px;background:#e8e8e4;flex:none;" },
                        new Div
                        {
                            Style = Row + "justify-content:space-between;flex:none;",
                            Children = { Section(vm.WorkspaceSectionText, vm.IsWorkspaceSectionExpanded, vm.ToggleWorkspaceSectionCommand), Flat("", () => Run(vm.AddWorkspaceCommand), ArcIcons.Plus, "padding:6px;", tip: "添加工作区") },
                        },
                        workspaces,
                    },
                },
                vm.HasSidebarNotice ? Text(vm.SidebarNotice, "font-size:11px;color:#6f6f69;padding:4px 8px;white-space:normal;") : null,
                new Div
                {
                    Style = Row + "gap:8px;flex:none;padding:7px 8px;background:white;border:1px solid #e8e8e4;border-radius:12px;",
                    Children =
                    {
                        new Div { Style = "width:30px;height:30px;border-radius:50%;display:flex;align-items:center;justify-content:center;background:#e5e0f7;color:#504084;flex:none;", Children = { Text(vm.UserInitial, "font-weight:650;") } },
                        new Div { Style = Column + "flex:1 1 0;", Children = { Text(vm.UserName, Ellipsis + "font-size:12px;"), Text(vm.PlanText, Ellipsis + "font-size:10px;color:#6f6f69;") } },
                        Flat("", () => Run(vm.OpenSettingsCommand), ArcIcons.Settings, tip: "设置"),
                    },
                },
                _menuItem is null ? null : Menu(),
            },
        };
    }

    private static Node Nav(string title, SvgDocument icon, ICommand command, bool active) => Flat(title, () => Run(command), icon, "justify-content:flex-start;text-align:left;", active);

    private static Node Section(string title, bool open, ICommand command) => Flat(title, () => Run(command), open ? ArcIcons.ChevronDown : ArcIcons.ChevronRight,
        "justify-content:flex-start;flex:none;color:#6f6f69;font-size:11px;padding:4px 6px;");

    private Node SessionRow(SessionItemViewModel row) => new Div
    {
        Key = row.Id,
        Class = "crafto-session-row",
        Style = Row + "gap:2px;",
        Children =
        {
            new AwAUI.UI.Button
            {
                Class = row.IsActive ? "crafto-flat crafto-selected" : "crafto-flat",
                Attributes = { ["title"] = $"{row.Title} · {row.UpdatedText}" }, Style = Row + "gap:5px;flex:1 1 0;justify-content:flex-start;padding:5px 7px;text-align:left;",
                OnClick = _ => Run(row.OpenCommand),
                OnPointerDown = e => { if (e.Button == AwAUI.Platform.PointerButtons.Right) OpenMenu(row); },
                Children =
                {
                    row.IsPinned ? Glyph(ArcIcons.Pin, 12) : null,
                    new Div
                    {
                        Style = Column + "flex:1 1 0;",
                        Children =
                        {
                            Text(row.DisplayTitle, Ellipsis + "font-size:12px;"),
                            row.HasMatchSnippet ? Text(row.MatchSnippet, Ellipsis + "font-size:10px;color:#6f6f69;") : null,
                        },
                    },
                    row.HasUnread ? Text("●", "color:#5b4bb6;font-size:9px;") : null,
                    row.NeedsApproval ? Text("待确认", "color:#a15c07;font-size:10px;") : row.ShowRunningSpinner ? Text("运行中", "color:#a15c07;font-size:10px;") : Text(row.TimeText, "font-size:10px;color:#77776f;white-space:nowrap;"),
                },
            },
            More("任务选项", row),
        },
    };

    private Node WorkspaceRow(WorkspaceItemViewModel workspace)
    {
        var rows = new Div { Style = Column + "margin-left:13px;padding-left:4px;border-left:1px solid #e8e8e4;" };
        if (workspace.IsExpanded)
        {
            foreach (var row in workspace.Sessions) rows.Children.Add(SessionRow(row));
        }
        return new Div
        {
            Key = workspace.Path,
            Style = Column,
            Children =
            {
                new Div
                {
                    Class = "crafto-session-row",
                    Style = Row + (workspace.IsActive ? "background:white;border-radius:9px;" : ""),
                    Children =
                    {
                        new AwAUI.UI.Button
                        {
                            Class = "crafto-flat", Attributes = { ["title"] = workspace.Path }, Style = Row + "flex:1 1 0;padding:4px 6px;justify-content:flex-start;",
                            OnClick = _ => Run(workspace.ToggleCommand),
                            OnPointerDown = e => { if (e.Button == AwAUI.Platform.PointerButtons.Right) OpenMenu(workspace); },
                            Children =
                            {
                                Glyph(workspace.IsExpanded ? ArcIcons.ChevronDown : ArcIcons.ChevronRight, 11),
                                Glyph(ArcIcons.Folder, 14), Text(workspace.Name, Ellipsis + "flex:1 1 0;text-align:left;"),
                                workspace.ShowCount ? Text(workspace.CountText, "font-size:10px;color:#77776f;") : null,
                            },
                        },
                        Flat("", () => Run(workspace.NewSessionCommand), ArcIcons.Plus, "padding:4px;", tip: "在此工作区新建任务"),
                        More("工作区选项", workspace),
                    },
                },
                workspace.IsExpanded ? rows : null,
            },
        };
    }

    private Node More(string label, object row) => new AwAUI.UI.Button
    {
        Class = "crafto-flat crafto-session-option", Style = "padding:3px;flex:none;", AriaLabel = label, Attributes = { ["title"] = label },
        OnClick = _ => OpenMenu(row), Children = { Glyph(ArcIcons.Ellipsis, 14) },
    };

    private void OpenMenu(object item)
    {
        _menuItem = item;
        _editing = _confirmDelete = false;
        _nameError = null;
        Invalidate();
    }

    private void CloseMenu()
    {
        _menuItem = null;
        Invalidate();
    }

    private Node Menu()
    {
        var item = _menuItem!;
        var list = new Div
        {
            Style = Column + "gap:4px;padding:9px;min-width:185px;max-width:100%;background:white;border:1px solid #e8e8e4;box-shadow:0 9px 24px #0002;border-radius:10px;",
            OnClick = e => e.StopPropagation(),
        };
        var title = item is SessionItemViewModel task ? task.Title : ((WorkspaceItemViewModel)item).Name;
        list.Children.Add(Text(title, Ellipsis + "font-weight:600;padding:4px 6px;"));
        if (_editing)
        {
            list.Children.Add(new AwA.Arc.Input { Value = _rename, ValueChanged = text => _rename = text, OnSubmit = async _ => await SaveNameAsync(item) });
            if (_nameError is not null) list.Children.Add(Text(_nameError, "color:#b3261e;font-size:11px;"));
            list.Children.Add(Action("保存", async () => await SaveNameAsync(item)));
            list.Children.Add(Action("取消", CloseMenu));
        }
        else if (_confirmDelete && item is SessionItemViewModel deleting)
        {
            list.Children.Add(Text("删除后无法撤销。", "font-size:12px;color:#6f6f69;padding:4px;"));
            list.Children.Add(Action("确认删除", () => { CloseMenu(); deleting.Remove(); }, ButtonVariant.Danger));
            list.Children.Add(Action("取消", CloseMenu));
        }
        else
        {
            if (item is SessionItemViewModel session)
            {
                list.Children.Add(Flat(session.PinLabel, () => { CloseMenu(); session.TogglePin(); }, ArcIcons.Pin));
                list.Children.Add(Flat("重命名", () => Edit(title), ArcIcons.Pencil));
                list.Children.Add(Flat("删除任务", () => { _confirmDelete = true; Invalidate(); }, ArcIcons.Trash2, style: "color:#b3261e;"));
            }
            else
            {
                var workspace = (WorkspaceItemViewModel)item;
                if (!workspace.IsActive) list.Children.Add(Flat("设为当前工作区", async () => { CloseMenu(); await vm.SelectWorkspaceAsync(workspace.Path); }, ArcIcons.Check));
                list.Children.Add(Flat("打开文件夹", () => { CloseMenu(); workspace.OpenFolder(); }, ArcIcons.FolderOpen));
                list.Children.Add(Flat("重新选择目录…", () => { CloseMenu(); Run(workspace.RepickCommand); }, ArcIcons.Folder));
                list.Children.Add(Flat("重命名", () => Edit(title), ArcIcons.Pencil));
                list.Children.Add(Flat(workspace.IsActive ? "移除，改为普通任务" : "从列表中移除", () => { CloseMenu(); Run(workspace.RemoveCommand); }, ArcIcons.Trash2, style: "color:#b3261e;"));
            }
        }
        return new Div
        {
            Style = "position:absolute;inset:0;display:flex;align-items:center;justify-content:center;z-index:6;",
            OnClick = _ => CloseMenu(),
            Children = { list },
        };
    }

    private void Edit(string title)
    {
        _editing = true;
        _rename = title;
        Invalidate();
    }

    private async Task SaveNameAsync(object item)
    {
        var proposed = _rename?.Trim() ?? "";
        if (proposed.Length == 0)
        {
            _nameError = "名称不能为空。";
            Invalidate();
            return;
        }
        _nameError = item is SessionItemViewModel row ? await row.RenameAsync(proposed) : await ((WorkspaceItemViewModel)item).RenameAsync(proposed);
        if (_nameError is null) CloseMenu(); else Invalidate();
    }
}
