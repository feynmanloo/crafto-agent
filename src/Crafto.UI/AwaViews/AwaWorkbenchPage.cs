using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using Crafto.Abstractions;
using Crafto.UI.ViewModels;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.Threading;
using AwAUI.UI;
using CommunityToolkit.Mvvm.Input;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;
using UiSvg = AwAUI.UI.Svg;

namespace Crafto.UI.AwaViews;

public sealed class AwaWorkbenchPage(WorkbenchViewModel vm) : AwAUI.UI.Component
{
    private readonly WorkbenchViewModel _vm = vm;
    private IDispatcher? _dispatcher;
    private readonly HashSet<INotifyCollectionChanged> _choiceLists = [];

    // A new VM owns different subscriptions and must get a fresh component instance.
    protected override bool CanAdoptProps(AwAUI.UI.Component other) =>
        other is AwaWorkbenchPage page && ReferenceEquals(_vm, page._vm);

    protected override void OnMount()
    {
        _dispatcher = Reactive.CurrentThreadDispatcher ?? Reactive.DefaultDispatcher;
        _vm.PropertyChanged += OnVmChanged;
        foreach (var collection in Collections())
            collection.CollectionChanged += OnItemsChanged;
        foreach (var command in AsyncCommands())
            command.CanExecuteChanged += OnCommandChanged;
        UpdateChoiceSubscriptions();
        Invalidate();
    }

    protected override void OnUnmount()
    {
        _vm.PropertyChanged -= OnVmChanged;
        foreach (var collection in Collections())
            collection.CollectionChanged -= OnItemsChanged;
        foreach (var collection in _choiceLists)
            collection.CollectionChanged -= OnItemsChanged;
        _choiceLists.Clear();
        foreach (var command in AsyncCommands())
            command.CanExecuteChanged -= OnCommandChanged;
        _dispatcher = null;
    }

    private IEnumerable<INotifyCollectionChanged> Collections() =>
    [
        _vm.Projects, _vm.Experts, _vm.ScheduledTasks, _vm.RunRecords,
        _vm.Templates, _vm.TaskChoiceGroups, _vm.LibraryItems, _vm.Shortcuts,
    ];

    private IEnumerable<IAsyncRelayCommand> AsyncCommands() =>
    [
        _vm.PickProjectWorkspaceCommand, _vm.CreateProjectCommand, _vm.NewTaskInProjectCommand,
        _vm.DeleteProjectCommand, _vm.ClearExpertCommand, _vm.ExportExpertPackCommand,
        _vm.ImportExpertPackCommand, _vm.AddExpertCommand, _vm.SelectExpertCommand, _vm.DeleteExpertCommand,
        _vm.CreateTaskCommand, _vm.RunNowCommand, _vm.ToggleTaskCommand, _vm.DeleteTaskCommand,
        _vm.ClearRunsCommand, _vm.AddLibraryFilesCommand, _vm.AddLibraryFolderCommand,
        _vm.PreviewLibraryItemCommand, _vm.RemoveLibraryItemCommand, _vm.OpenSettingsCommand,
        _vm.CopyDiagnosticsCommand, _vm.ToggleAutoStartCommand,
    ];

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e) => RequestRender();

    private void OnCommandChanged(object? sender, EventArgs e) => RequestRender();

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RequestRender(updateChoices: ReferenceEquals(sender, _vm.TaskChoiceGroups));

    private void RequestRender(bool updateChoices = false)
    {
        if (_dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Post(() => RequestRender(updateChoices));
            return;
        }

        if (!IsMounted)
            return;
        if (updateChoices)
            UpdateChoiceSubscriptions();
        Invalidate();
    }

    private void UpdateChoiceSubscriptions()
    {
        var current = _vm.TaskChoiceGroups.Select(group => group.Choices).ToHashSet<INotifyCollectionChanged>();
        foreach (var removed in _choiceLists.Where(list => !current.Contains(list)).ToArray())
        {
            removed.CollectionChanged -= OnItemsChanged;
            _choiceLists.Remove(removed);
        }
        foreach (var list in current)
            if (_choiceLists.Add(list))
                list.CollectionChanged += OnItemsChanged;
    }

    protected override Node Build() => new Div
    {
        Class = "crafto-workbench",
        Children =
        [
            BuildHeader(),
            new Div
            {
                Class = "wb-scroll",
                Key = (_vm.Section, _vm.IsScheduled && _vm.IsScheduledRunsTab),
                Children =
                [
                    new Div
                    {
                        Class = "wb-content",
                        Children =
                        [
                            _vm.IsReady ? _vm.Section switch
                            {
                                WorkbenchSection.Projects => BuildProjects(),
                                WorkbenchSection.Experts => BuildExperts(),
                                WorkbenchSection.Scheduled => BuildScheduled(),
                                WorkbenchSection.Library => BuildLibrary(),
                                _ => BuildMore(),
                            } : Caption("正在加载工作台…"),
                        ],
                    },
                ],
            },
        ],
    };

    private Node BuildHeader()
    {
        var header = new Div
        {
            Class = "wb-header",
            Children =
            [
                Row(
                    Action("返回", _vm.BackCommand, visual: Icon(ArcIcons.ChevronLeft), hint: "返回"),
                    Stack(Heading(_vm.Title, pageTitle: true), Caption(_vm.Subtitle))),
                Tabs(
                    Choice("项目", _vm.IsProjects, _vm.SelectSectionCommand, "projects"),
                    Choice("专家", _vm.IsExperts, _vm.SelectSectionCommand, "experts"),
                    Choice("定时任务", _vm.IsScheduled, _vm.SelectSectionCommand, "scheduled"),
                    Choice("资料库", _vm.IsLibrary, _vm.SelectSectionCommand, "library"),
                    Choice("设置与关于", _vm.IsMore, _vm.SelectSectionCommand, "more")),
            ],
        };
        if (_vm.HasNotice)
            header.Children.Add(new Div { Class = "wb-notice", Role = Role.Status, Children = [Caption(_vm.Notice)] });
        return header;
    }

    private Node BuildProjects()
    {
        var content = Stack(WithActions(Heading("项目"), Action("+ 新建项目", _vm.ToggleProjectFormCommand)));
        if (_vm.ShowProjectForm)
        {
            content.Children.Add(Card(Stack(
                Fields(
                    Field("项目名称", _vm.NewProjectName, value => _vm.NewProjectName = value, "例如 Q4 预算"),
                    Field("说明（可空）", _vm.NewProjectDescription, value => _vm.NewProjectDescription = value, "这个事项是做什么的")),
                new Div
                {
                    Class = "wb-picker",
                    Children =
                    [
                        Field("工作目录", _vm.NewProjectWorkspace, value => _vm.NewProjectWorkspace = value, "D:/work/Q4预算"),
                        Action("选择…", _vm.PickProjectWorkspaceCommand, hint: "选择项目工作目录"),
                    ],
                },
                Row(Action("创建项目", _vm.CreateProjectCommand, variant: ButtonVariant.Primary)))));
        }

        if (!_vm.HasProjects)
            content.Children.Add(Caption("还没有项目。项目是独立的一条记录：有名称、说明和工作目录，定时任务可以挂到它下面。"));
        foreach (var project in _vm.Projects)
        {
            var details = Stack(Heading(project.Name));
            if (project.HasDescription)
                details.Children.Add(Caption(project.Description));
            details.Children.Add(PathText(project.PathShort, project.Path));
            details.Children.Add(Caption(project.TaskCountText));
            content.Children.Add(Card(WithActions(details,
                Action("在此新建任务", _vm.NewTaskInProjectCommand, project),
                Action("打开目录", _vm.OpenProjectCommand, project),
                Action("定位", _vm.RevealProjectCommand, project),
                Action("删除", _vm.DeleteProjectCommand, project)), project.Project.Id));
        }
        content.Children.Add(Caption("一个事项一个目录，输入和产出分开放。任务仍会按空间归到侧栏里；删项目只删这条记录，不动磁盘上的文件。"));
        return content;
    }

    private Node BuildExperts()
    {
        var content = Stack(
            WithActions(Heading(_vm.ActiveExpertLabel),
                Action("取消专家设定", _vm.ClearExpertCommand),
                Action("+ 自定义专家", _vm.ToggleExpertFormCommand),
                Action("导出专家包", _vm.ExportExpertPackCommand),
                Action("导入专家包", _vm.ImportExpertPackCommand)),
            Caption("专家是一套会注入本轮提问的角色指令；和首页的「场景」、输入框的「模式」并列生效，只作用于之后的提问。"));
        if (_vm.ShowExpertForm)
        {
            content.Children.Add(Card(Stack(
                Heading("自定义专家"),
                Fields(
                    Field("名称", _vm.NewExpertName, value => _vm.NewExpertName = value, "例如 合同审阅"),
                    Field("一句话说明", _vm.NewExpertDescription, value => _vm.NewExpertDescription = value, "这套专家擅长什么")),
                Multiline("专家指令（发给模型的内容）", _vm.NewExpertDirective, value => _vm.NewExpertDirective = value,
                    "例如：你是合同审阅助手，逐条列出风险条款并给出修改建议…"),
                Row(Action("添加", _vm.AddExpertCommand, variant: ButtonVariant.Primary)))));
        }

        var experts = new Div { Class = "wb-grid wb-grid-two" };
        foreach (var expert in _vm.Experts)
        {
            var title = Row(Heading(expert.Name));
            if (expert.BuiltIn)
                title.Children.Add(Tag("内置"));
            var actions = Row(Action("启用", _vm.SelectExpertCommand, expert));
            if (!expert.BuiltIn)
                actions.Children.Add(Action("删除", _vm.DeleteExpertCommand, expert));
            experts.Children.Add(Card(Stack(title, Caption(expert.Description),
                new Text(expert.Directive) { Class = "wb-caption wb-directive", Attributes = { ["title"] = expert.Directive } },
                actions), expert.Id));
        }
        content.Children.Add(experts);
        return content;
    }

    private Node BuildScheduled() => Stack(
        Tabs(
            Choice("定时任务", _vm.IsScheduledTasksTab, _vm.ShowScheduledTabCommand, "tasks"),
            Choice("运行记录", _vm.IsScheduledRunsTab, _vm.ShowScheduledTabCommand, "runs")),
        _vm.IsScheduledRunsTab ? BuildRuns() : BuildScheduledTasks());

    private Node BuildScheduledTasks()
    {
        var templates = new Div { Class = "wb-grid wb-grid-three" };
        foreach (var template in _vm.Templates)
        {
            var button = Action(template.Name, _vm.ApplyTemplateCommand, template, ButtonVariant.Secondary,
                visual: Stack(Heading(template.Name), Caption(template.Description), Caption(template.FrequencyText)),
                hint: $"{template.Name} · {template.Description} · {template.FrequencyText}");
            button.Key = template.Name;
            button.Class = "wb-template";
            templates.Children.Add(button);
        }

        var content = Stack(
            Row(Action("+ 新建", _vm.ToggleTaskFormCommand),
                Action("从任务新建", _vm.CreateFromTaskCommand, hint: "回首页，在输入框里用一句话描述要创建的定时任务")),
            Heading("常用模板（点一下预填表单，不会直接建任务）"), templates);
        if (_vm.ShowTaskForm)
            content.Children.Add(BuildTaskForm());
        content.Children.Add(Heading("已配置"));
        if (!_vm.HasScheduledTasks)
            content.Children.Add(Caption("还没有定时任务。选一个模板，或者点「从任务新建」用一句话描述。"));
        foreach (var task in _vm.ScheduledTasks)
        {
            content.Children.Add(Card(WithActions(
                Stack(Row(Tag(task.SourceText), Heading(task.Name)), Caption(task.PromptPreview),
                    Caption(task.ScheduleText), Caption(task.WorkspaceText), Caption(task.ConfigText), Caption(task.LastRunText)),
                Action("试跑一次", _vm.RunNowCommand, task),
                Action(task.ToggleLabel, _vm.ToggleTaskCommand, task),
                Action("删除", _vm.DeleteTaskCommand, task)), task.Task.Id));
        }
        content.Children.Add(Caption("执行权限沿用设置里的档位。无人值守时若用默认权限，遇到需要确认的工具调用会停在等待确认，直到你回来；重要任务建议先「试跑一次」再放开频率。"));
        return content;
    }

    private Node BuildTaskForm()
    {
        var frequencies = Row();
        for (var index = 0; index < _vm.FrequencyNames.Length; index++)
            frequencies.Children.Add(Choice(_vm.FrequencyNames[index], _vm.TaskFrequencyIndex == index,
                _vm.SetFrequencyCommand, index.ToString(CultureInfo.InvariantCulture)));

        var form = Stack(
            Heading("新建定时任务"),
            Fields(
                Field("名称", _vm.TaskName, value => _vm.TaskName = value, "例如 每日简报"),
                Field("工作空间（留空=沿用当前）", _vm.TaskWorkspace, value => _vm.TaskWorkspace = value, "D:/work/日报")),
            Multiline("提示词（到点后真正发给模型的内容）", _vm.TaskPrompt, value => _vm.TaskPrompt = value,
                "例如：汇总工作区里最近一天新增或改动的文件…"),
            Caption("频率"), frequencies,
            Fields(
                Field("时（0–23）", _vm.TaskHourText, value => _vm.TaskHourText = value),
                Field("分（0–59）", _vm.TaskMinuteText, value => _vm.TaskMinuteText = value),
                Field("有效期至 yyyy-MM-dd（可空）", _vm.TaskValidTo, value => _vm.TaskValidTo = value)),
            Fields(
                Field("单次日期 yyyy-MM-dd", _vm.TaskOnceDate, value => _vm.TaskOnceDate = value),
                Field("每周几（0=周日，逗号分隔）", _vm.TaskWeekdays, value => _vm.TaskWeekdays = value),
                Field("每月几号（逗号分隔）", _vm.TaskMonthDays, value => _vm.TaskMonthDays = value)),
            Heading("附加配置"));
        foreach (var group in _vm.TaskChoiceGroups)
        {
            var choices = Row();
            foreach (var choice in group.Choices)
                choices.Children.Add(Choice(choice.Label, choice.IsSelected, _vm.SelectTaskChoiceCommand, choice));
            var groupNode = Stack(Caption(group.Label), choices);
            groupNode.Key = group.Label;
            form.Children.Add(groupNode);
        }
        form.Children.Add(Row(Action("创建", _vm.CreateTaskCommand, variant: ButtonVariant.Primary)));
        return Card(form, "task-form");
    }

    private Node BuildRuns()
    {
        var content = Stack(WithActions(Caption("每次触发都记一条，点不了也没关系，新任务本身在侧栏里。"),
            Action("清空记录", _vm.ClearRunsCommand)));
        if (!_vm.HasRunRecords)
            content.Children.Add(Caption("还没有运行记录。"));
        foreach (var run in _vm.RunRecords)
        {
            content.Children.Add(Card(WithActions(Stack(Heading(run.TaskName), Caption(run.Detail)),
                new Badge
                {
                    Variant = run.Status == "失败" ? BadgeVariant.Danger : BadgeVariant.Secondary,
                    ShowDot = true,
                    Children = [new Text(run.Status)],
                },
                Caption(run.StartedAt.ToLocalTime().ToString("MM-dd HH:mm"))), run.Id));
        }
        return content;
    }

    private Node BuildLibrary()
    {
        var content = Stack(
            Row(Action("+ 添加文件", _vm.AddLibraryFilesCommand), Action("+ 添加文件夹", _vm.AddLibraryFolderCommand)),
            Caption("只登记本机路径，不复制文件；移除资料库不会删磁盘上的文件。「引用到任务」走和 @、拖放完全同一条链路，发送时才读正文。"));
        if (!_vm.HasLibraryItems)
            content.Children.Add(Caption("还没有资料。点上面「添加文件」，或把常用文档、表格、PDF 加进来统一管理。"));
        foreach (var file in _vm.LibraryItems)
        {
            var actions = new List<Node>();
            if (file.Exists)
            {
                actions.Add(Action("引用到任务", _vm.ReferenceLibraryItemCommand, file));
                if (file.CanPreview)
                    actions.Add(Action("预览", _vm.PreviewLibraryItemCommand, file));
                actions.Add(Action("打开", _vm.OpenLibraryItemCommand, file));
                actions.Add(Action("定位", _vm.RevealLibraryItemCommand, file));
            }
            actions.Add(Action("删除", _vm.RemoveLibraryItemCommand, file));
            content.Children.Add(Card(WithActions(Stack(
                Row(Icon(file.Item.IsDirectory ? ArcIcons.Folder : ArcIcons.FileText), Heading(file.Name), Tag(file.TypeText)),
                PathText(file.PathShort, file.Item.Path), Caption($"{file.AddedText} 添加")), [..actions]), file.Item.Id));
        }
        return content;
    }

    private Node BuildMore()
    {
        var shortcuts = Stack();
        foreach (var shortcut in _vm.Shortcuts)
        {
            shortcuts.Children.Add(new Div
            {
                Class = "wb-shortcut",
                Children = [new Text(shortcut.Keys) { Class = "wb-key" }, new Text(shortcut.Description)],
            });
        }
        return Stack(
            Card(WithActions(Stack(Heading("Crafto"), Caption($"版本 {_vm.VersionText}"),
                    PathText($"数据目录：{_vm.DataFolderText}", _vm.DataFolderText)),
                Action("设置", _vm.OpenSettingsCommand), Action("打开数据目录", _vm.OpenDataFolderCommand),
                Action("复制诊断信息", _vm.CopyDiagnosticsCommand))),
            Heading("快捷键"), Card(shortcuts),
            Card(WithActions(Stack(Heading(_vm.AutoStartLabel),
                    Caption("开启后在用户「启动」文件夹放一个隐藏窗口的启动器，定时任务到点才有机会跑；关闭即删除，不改注册表、不装服务。")),
                Action(_vm.IsAutoStartEnabled ? "关闭" : "开启", _vm.ToggleAutoStartCommand), Caption("默认关闭"))),
            Caption("会话内容与模型密钥只存在本机，不上传云端。"));
    }

    private static ArcButton Action(string label, ICommand command, object? parameter = null,
        ButtonVariant variant = ButtonVariant.Ghost, Node? visual = null, string? hint = null) => new()
    {
        Variant = variant,
        Size = ControlSize.Small,
        Disabled = !command.CanExecute(parameter),
        OnClick = _ =>
        {
            if (command.CanExecute(parameter))
                command.Execute(parameter);
        },
        Children = [visual ?? new Text(label)],
        Rest = new() { ["aria-label"] = label, ["title"] = hint },
    };

    private static ArcButton Choice(string label, bool selected, ICommand command, object parameter)
    {
        var button = Action(label, command, parameter, selected ? ButtonVariant.Secondary : ButtonVariant.Ghost);
        button.Rest!["aria-pressed"] = selected ? "true" : "false";
        button.Class = selected ? "wb-selected" : null;
        return button;
    }

    private static Div Field(string label, string value, Action<string> set, string? placeholder = null) => new()
    {
        Class = "wb-field",
        Children =
        [
            Caption(label),
            new ArcInput
            {
                Size = ControlSize.Small, Value = value, ValueChanged = set, Placeholder = placeholder,
                Rest = new() { ["aria-label"] = label },
            },
        ],
    };

    private static Div Multiline(string label, string value, Action<string> set, string placeholder) => new()
    {
        Class = "wb-field",
        Children =
        [
            Caption(label),
            new Textarea
            {
                Value = value, ValueChanged = set, Placeholder = placeholder, Rows = 3,
                Rest = new() { ["aria-label"] = label },
            },
        ],
    };

    private static Div Stack(params Node[] children) => new() { Class = "wb-stack", Children = [..children] };

    private static Div Row(params Node[] children) => new() { Class = "wb-row", Children = [..children] };

    private static Div Tabs(params Node[] children) => new() { Class = "wb-tabs wb-row", Children = [..children] };

    private static Div Fields(params Node[] children) => new() { Class = "wb-fields", Children = [..children] };

    private static Div WithActions(Node details, params Node[] actions) => new()
    {
        Class = "wb-row wb-between",
        Children = [new Div { Class = "wb-fill", Children = [details] }, Row(actions)],
    };

    private static Card Card(Node content, object? key = null) => new()
    {
        Class = "wb-card", Key = key, Children = [content],
    };

    private static Text Heading(string title, bool pageTitle = false) => new(title)
    {
        Class = pageTitle ? "wb-title" : "wb-heading",
    };

    private static Text Caption(string? text) => new(text ?? string.Empty) { Class = "wb-caption" };

    private static Text PathText(string shortPath, string fullPath) => new(shortPath)
    {
        Class = "wb-caption wb-path", Attributes = { ["title"] = fullPath },
    };

    private static Badge Tag(string text) => new() { Children = [new Text(text)] };

    private static UiSvg Icon(SvgDocument icon) => new(icon)
    {
        Style = "width: 16px; height: 16px; flex-shrink: 0;",
        Attributes = { ["aria-hidden"] = "true" },
    };

    protected override string ScopedStyleSheet => """
        .crafto-workbench { display: flex; flex-direction: column; flex: 1; height: 100%; min-width: 0; min-height: 0; color: var(--arc-foreground); }
        .crafto-workbench .wb-header { display: flex; flex-direction: column; flex-shrink: 0; gap: 10px; padding: 16px 26px 12px; border-bottom: 1px solid var(--arc-border); }
        .crafto-workbench .wb-scroll { flex: 1; min-width: 0; min-height: 0; overflow-x: hidden; overflow-y: auto; }
        .crafto-workbench .wb-content { width: 100%; max-width: 972px; box-sizing: border-box; padding: 18px 26px 28px; }
        .crafto-workbench .wb-title { font-size: 17px; font-weight: 600; }
        .crafto-workbench .wb-heading { font-size: 13px; font-weight: 600; }
        .crafto-workbench .wb-caption { font-size: 12px; line-height: 1.5; color: var(--arc-text-secondary); overflow-wrap: anywhere; }
        .crafto-workbench .wb-path { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .crafto-workbench .wb-directive { max-height: 4.5em; overflow: hidden; color: var(--arc-text-muted); }
        .crafto-workbench .wb-row { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; min-width: 0; }
        .crafto-workbench .wb-between { justify-content: space-between; }
        .crafto-workbench .wb-fill { flex: 1 1 200px; min-width: 0; }
        .crafto-workbench .wb-stack { display: flex; flex-direction: column; gap: 9px; min-width: 0; }
        .crafto-workbench .wb-tabs, .crafto-workbench .wb-notice { align-self: flex-start; max-width: 100%; padding: 4px; background: var(--arc-surface-muted); border-radius: var(--arc-radius-control); }
        .crafto-workbench .wb-notice { align-self: stretch; padding: 8px 12px; }
        .crafto-workbench .wb-selected { color: var(--arc-accent); border-color: var(--arc-accent); }
        .crafto-workbench .wb-card { padding: 12px 14px; min-width: 0; }
        .crafto-workbench .wb-grid { display: grid; gap: 10px; }
        .crafto-workbench .wb-grid-two { grid-template-columns: repeat(2, minmax(0, 1fr)); }
        .crafto-workbench .wb-grid-three { grid-template-columns: repeat(3, minmax(0, 1fr)); }
        .crafto-workbench .wb-template { justify-content: flex-start; min-width: 0; min-height: 84px; padding: 10px 12px; white-space: normal; text-align: left; }
        .crafto-workbench .wb-fields, .crafto-workbench .wb-picker { display: flex; flex-wrap: wrap; gap: 9px; }
        .crafto-workbench .wb-picker { align-items: flex-end; }
        .crafto-workbench .wb-field { display: flex; flex-direction: column; gap: 4px; min-width: 0; }
        .crafto-workbench .wb-fields > .wb-field, .crafto-workbench .wb-picker > .wb-field { flex: 1 1 150px; }
        .crafto-workbench .wb-shortcut { display: grid; grid-template-columns: minmax(110px, 200px) minmax(0, 1fr); gap: 8px; font-size: 12px; }
        .crafto-workbench .wb-key { font-family: monospace; color: var(--arc-text-secondary); }
        @media (max-width: 620px) {
            .crafto-workbench .wb-header, .crafto-workbench .wb-content { padding-left: 14px; padding-right: 14px; }
            .crafto-workbench .wb-grid-two, .crafto-workbench .wb-grid-three { grid-template-columns: minmax(0, 1fr); }
        }
        """;
}
