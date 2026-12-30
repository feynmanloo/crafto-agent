using System.Collections.Specialized;
using System.Windows.Input;
using Crafto.UI.ViewModels;
using AwA.Arc;
using AwAUI.UI;
using INotifyPropertyChanged = System.ComponentModel.INotifyPropertyChanged;
using PropertyChangedEventArgs = System.ComponentModel.PropertyChangedEventArgs;
using ArcButton = AwA.Arc.Button;
using ArcInput = AwA.Arc.Input;

namespace Crafto.UI.AwaViews;

public sealed class AwaSettingsPage(SettingsViewModel vm) : Component
{
    private const string Gutter = "clamp(24px, 6vw, 72px)";
    private const string Muted = "var(--arc-text-muted)";
    private const string Success = "var(--arc-success)";
    private const string Danger = "var(--arc-danger)";
    private const string Warning = "var(--arc-warning)";
    private const string Ellipsis = "min-width:0; white-space:nowrap; overflow:hidden; text-overflow:ellipsis;";
    private const string Wrap = "overflow-wrap:anywhere;";
    private const string TwoColumns = "display:grid; grid-template-columns:minmax(0, 1fr) minmax(0, 1fr); gap:16px;";
    private const string InlineAction = "display:grid; grid-template-columns:minmax(0, 1fr) auto; align-items:start; gap:8px;";
    private static readonly SegmentedOption[] Sections = [new("system", "系统设置"), new("models", "模型设置")];

    private readonly SettingsViewModel _vm = vm;
    private readonly HashSet<INotifyPropertyChanged> _observedItems = [];
    private readonly ScrollController _pageScroll = new();
    private bool _showTechStack;
    private bool _showPermissionConfirm;
    private bool _permissionAcknowledged;
    private string? _npmRegistryDraft;

    protected override bool CanAdoptProps(Component other)
        => other is AwaSettingsPage page && ReferenceEquals(_vm, page._vm);

    protected override bool PropsEqual(Component other)
        => other is AwaSettingsPage page && ReferenceEquals(_vm, page._vm);

    protected override void OnMount()
    {
        _vm.PropertyChanged += OnPropertyChanged;
        _vm.Profiles.CollectionChanged += OnCollectionChanged;
        _vm.Providers.CollectionChanged += OnCollectionChanged;
        RefreshObservedItems();
    }

    private Action? ResetPageScroll()
    {
        Root?.RequestAfterLayout(() =>
        {
            if (IsMounted)
                _pageScroll.JumpTo(0, 0);
        });
        return null;
    }

    protected override void OnUnmount()
    {
        _vm.PropertyChanged -= OnPropertyChanged;
        _vm.Profiles.CollectionChanged -= OnCollectionChanged;
        _vm.Providers.CollectionChanged -= OnCollectionChanged;
        foreach (var item in _observedItems)
            item.PropertyChanged -= OnPropertyChanged;
        _observedItems.Clear();
        _showTechStack = false;
        _showPermissionConfirm = false;
        _permissionAcknowledged = false;
        _npmRegistryDraft = null;
    }

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_vm.IsSystemSection)
            _showTechStack = false;
        Invalidate();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshObservedItems();
        Invalidate();
    }

    private void RefreshObservedItems()
    {
        // Saves replace profile wrappers; removals must drop the item-level subscriptions too.
        var items = _vm.Profiles.Cast<INotifyPropertyChanged>().Concat(_vm.Providers).ToHashSet();
        foreach (var item in _observedItems)
        {
            if (!items.Contains(item))
                item.PropertyChanged -= OnPropertyChanged;
        }
        foreach (var item in items)
        {
            if (!_observedItems.Contains(item))
                item.PropertyChanged += OnPropertyChanged;
        }
        _observedItems.Clear();
        _observedItems.UnionWith(items);
    }

    protected override Node Build()
    {
        UseEffect(ResetPageScroll, _vm.IsSystemSection);
        return new Dialog
        {
            Modal = true,
            Open = _showPermissionConfirm,
            OpenChanged = SetPermissionConfirm,
            Children = [PageLayout(), PermissionConfirmation()],
        };
    }

    private Node PageLayout() => new Div
    {
        Style = "position:relative; display:flex; flex-direction:column; width:100%; height:100%; min-height:0; min-width:0;",
        Children =
        [
            Header(),
            new Div
            {
                Style = $"flex-shrink:0; padding:18px {Gutter} 0;",
                Children =
                [
                    new SegmentedControl
                    {
                        Options = Sections,
                        Value = _vm.IsSystemSection ? "system" : "models",
                        ValueChanged = section => _vm.SelectedSection = section,
                        Rest = new() { ["aria-label"] = "设置分区" },
                    },
                ],
            },
            new Div
            {
                Style = "flex:1; min-height:0; overflow-y:auto; overflow-x:hidden;",
                ScrollController = _pageScroll,
                Children =
                [
                    new Div
                    {
                        Style = $"padding:16px {Gutter} 26px;",
                        Children = [_vm.IsSystemSection ? SystemSection() : ModelsSection()],
                    },
                ],
            },
            Footer(),
            .. _vm.ShowSaveToast ? new Node[] { SaveToast() } : [],
        ],
    };

    private Node Header() => new Div
    {
        Style = "display:flex; align-items:flex-start; gap:8px; flex-shrink:0; padding:12px 20px 12px 18px; border-bottom:1px solid var(--arc-border);",
        Children =
        [
            ActionButton(new Icon(ArcIcons.ChevronLeft) { Size = "16px" }, Run(_vm.BackCommand), ButtonVariant.Ghost,
                title: _vm.BackHint, style: "padding-inline:8px;"),
            Column(1,
            [
                new Text("设置") { Role = Role.Heading, Style = "font-size:1rem; font-weight:600;" },
                Caption("模型服务、权限与工作区"),
                .. _vm.HasReturnTarget ? new Node[]
                {
                    ActionButton(Row(5, new Icon(ArcIcons.ChevronLeft) { Size = "11px" }, Caption(_vm.BackHint),
                        Caption("改完回来接着看")), Run(_vm.BackCommand), ButtonVariant.Ghost,
                        title: _vm.BackHint, style: "align-self:flex-start; padding-inline:0;"),
                } : [],
            ]),
        ],
    };

    private Node ModelsSection() => new Div
    {
        Key = "models",
        Style = "display:flex; flex-direction:column; gap:14px; min-width:0;",
        Children =
        [
            SectionHeading("模型", "可以配多套模型：每套有自己的地址、Key 和协议，输入框下方随时切换。密钥只保存在本机的 settings.json。"),
            new Div
            {
                Style = "display:grid; grid-template-columns:min(268px, 37%) minmax(0, 1fr); gap:16px; align-items:start;",
                Children =
                [
                    Column(6,
                        new ScrollArea
                        {
                            Orientation = ScrollOrientation.Vertical,
                            MaxHeight = "392px",
                            ShowFadeMask = false,
                            Children = [Column(6, _vm.Profiles.Select(ProfileRow).ToArray())],
                        },
                        ActionButton("+ 添加模型", Run(_vm.AddProfileCommand), ButtonVariant.Ghost, style: "align-self:flex-start;"),
                        Caption("同一家也可以配两套：比如官方直连和公司网关各留一份，切的时候只换一行。")),
                    _vm.SelectedProfile is { } profile ? ProfileEditor(profile) : SettingsCard(Caption("请选择或添加模型。")),
                ],
            },
            SettingsCard(
                Heading("采样参数"),
                Caption("Temperature 与 Max tokens 由所有模型共用，不跟着模型切换。"),
                new Div
                {
                    Style = TwoColumns,
                    Children =
                    [
                        TextField("settings-temperature", "Temperature", _vm.TemperatureText, value => _vm.TemperatureText = value,
                            description: "0 到 2，越高越发散。", error: _vm.TemperatureError),
                        TextField("settings-max-tokens", "Max tokens", _vm.MaxTokensText, value => _vm.MaxTokensText = value,
                            description: "单次回复的上限。", error: _vm.MaxTokensError),
                    ],
                }),
        ],
    };

    private static Node ProfileRow(ModelProfileViewModel profile) => new ArcButton
    {
        Key = profile.Id,
        Variant = profile.IsSelected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
        OnClick = _ => profile.SelectCommand.Execute(null),
        Rest = new()
        {
            ["style"] = "display:block; width:100%; min-width:0; height:auto; padding:9px 12px; text-align:left;",
            ["aria-pressed"] = profile.IsSelected ? "true" : "false",
            ["title"] = $"{profile.DisplayName} · {profile.Summary}",
        },
        Children =
        [
            new Div
            {
                Style = "display:grid; grid-template-columns:minmax(0, 1fr) auto; gap:8px; align-items:center; width:100%;",
                Children =
                [
                    Column(2,
                        new Text(profile.DisplayName) { Style = $"{Ellipsis} font-size:0.875rem; font-weight:500;" },
                        new Text(profile.Summary) { Style = $"{Ellipsis} font-size:0.75rem; color:{Muted};" }),
                    .. profile.IsActive ? new Node[] { new Badge { Variant = BadgeVariant.Accent, Children = ["使用中"] } } : [],
                ],
            },
        ],
    };

    private Node ProfileEditor(ModelProfileViewModel profile) => new Card
    {
        // PasswordField owns reveal state: never reuse it for another profile or after the VM replaces this wrapper.
        Key = profile,
        Rest = new() { ["style"] = "min-width:0; padding:16px 18px;" },
        Children =
        [
            Column(10,
                TextField("settings-profile-name", "名称", profile.Name, value => profile.Name = value,
                    placeholder: "例如 公司网关", description: "留空就显示模型名。"),
                Column(7,
                    FieldHeading("服务商预设"),
                    Row(6, _vm.Providers.Select(provider =>
                        Choice(provider.Name, provider.IsSelected, Run(provider.SelectCommand), provider.Description, provider.Preset.Kind)).ToArray()),
                    Caption("换预设会覆盖地址、模型和协议；自建网关选「自定义」。")),
                Divider(),
                Column(9,
                    FieldHeading("连接"),
                    TextField("settings-profile-url", "Base URL", profile.BaseUrl, value => profile.BaseUrl = value,
                        placeholder: "https://api.deepseek.com/v1", description: "填到 /v1 为止，末尾斜杠可有可无。"),
                    new Field
                    {
                        Label = "API Key",
                        For = "settings-profile-key",
                        Description = "只保存在本机 settings.json。",
                        Children =
                        [
                            new PasswordField
                            {
                                Id = "settings-profile-key",
                                Value = profile.ApiKey,
                                ValueChanged = value => profile.ApiKey = value,
                                Placeholder = "sk-...",
                            },
                        ],
                    }),
                Divider(),
                Column(9,
                    FieldHeading("模型与协议"),
                    new Div
                    {
                        Style = TwoColumns,
                        Children =
                        [
                            TextField("settings-profile-model", "模型", profile.ModelId, value => profile.ModelId = value,
                                placeholder: "deepseek-flash", description: "端点上的 model 字段。"),
                            TextField("settings-context-window", "上下文窗口", profile.ContextWindowText, value => profile.ContextWindowText = value,
                                placeholder: "留空自动", description: profile.ContextWindowHint, error: profile.ContextWindowError),
                        ],
                    },
                    Column(7,
                        FieldHeading(profile.ProtocolLabel),
                        Row(6,
                            Choice("Chat", profile.IsChatProtocolSelected, Run(profile.SetProtocolCommand, "chat")),
                            Choice("Responses", profile.IsResponsesProtocolSelected, Run(profile.SetProtocolCommand, "responses")),
                            Choice("Messages", profile.IsMessagesProtocolSelected, Run(profile.SetProtocolCommand, "messages"))),
                        Caption(profile.ProtocolHint))),
                Divider(),
                Row(8,
                    ActionButton("设为当前模型", Run(_vm.UseSelectedProfileCommand), disabled: profile.IsActive),
                    ActionButton("删除这一套", Run(_vm.DeleteSelectedProfileCommand), ButtonVariant.Ghost,
                        disabled: !_vm.CanDeleteProfile, style: $"color:{Danger};"),
                    Caption("改完点右下角保存"))),
        ],
    };

    private Node SystemSection() => new Div
    {
        Key = "system",
        Style = "display:flex; flex-direction:column; gap:14px; min-width:0;",
        Children =
        [
            SectionHeading("系统", "权限决定工具能做什么；工作区、缩放和启动页都是本机偏好。"),
            SettingsCard(
                Heading("权限与工作区"),
                Row(8,
                    Choice("只读", _vm.IsReadOnlySelected, Run(_vm.SetPermissionCommand, "readonly")),
                    Choice("工作区可写", _vm.IsWorkspaceSelected, Run(_vm.SetPermissionCommand, "workspace")),
                    _vm.IsFullAccessSelected
                        ? Choice("完全访问", true)
                        : Choice("完全访问", false, () => SetPermissionConfirm(true))),
                Caption("只读：不改文件、不执行命令。工作区可写：需要授权的操作逐次确认。完全访问：跳过逐次确认；各工具自身的路径和网络限制仍生效。"),
                Caption(_vm.PermissionSaveStatus),
                new Div
                {
                    Style = InlineAction,
                    Children =
                    [
                        TextField("settings-workspace", "工作区", _vm.WorkspacePath,
                            description: "任务默认在这个目录里读写；新建任务时可以另选。"),
                        ActionButton("选择…", Run(_vm.BrowseWorkspaceCommand), ButtonVariant.Ghost,
                            style: "margin-top:23px;"),
                    ],
                }),
            SettingsCard(
                Heading("MAF 本地工具（按所选权限预览）"),
                Caption(_vm.LocalToolPreview),
                Caption("只列内置和 Crafto 自建工具，不含按会话加载的 Skills 与 MCP。能提供给模型不等于模型每轮都会调用。")),
            SettingsCard(
                Heading("界面与启动"),
                PreferenceRow("界面缩放", Row(8,
                    Choice("90%", _vm.IsScale90, Run(_vm.SetScaleCommand, "0.9")),
                    Choice("100%", _vm.IsScale100, Run(_vm.SetScaleCommand, "1")),
                    Choice("110%", _vm.IsScale110, Run(_vm.SetScaleCommand, "1.1")),
                    Choice("125%", _vm.IsScale125, Run(_vm.SetScaleCommand, "1.25")),
                    Caption(_vm.ScaleText))),
                PreferenceRow("启动时", Row(8,
                    Choice("首页", _vm.IsStartupHome, Run(_vm.SetStartupCommand, "home")),
                    Choice("上次会话", _vm.IsStartupLast, Run(_vm.SetStartupCommand, "last")))),
                PreferenceRow("跑完提示", Row(8,
                    Choice("响一声", _vm.IsSoundOn, Run(_vm.SetSoundCommand, "on")),
                    Choice("静音", _vm.IsSoundOff, Run(_vm.SetSoundCommand, "off")),
                    Caption("窗口在后台时生效"))),
                Caption("缩放立即生效并自动保存；也可以随时按住 Ctrl 滚滚轮，Ctrl+0 回到 100%。窗口位置、尺寸和侧栏宽度在关窗时记住。")),
            SettingsCard(
                Heading("插件安装"),
                Caption("装 pi 插件走本机 npm。默认用国内镜像 registry.npmmirror.com——官方源在大陆经常几十秒才握手，npm 还会重试，看起来就像卡住了。留空则用 npm 自己的默认源。"),
                new Div
                {
                    Style = InlineAction,
                    Children =
                    [
                        new ArcInput
                        {
                            Id = "settings-npm-registry",
                            Value = _npmRegistryDraft ?? _vm.NpmRegistryText,
                            ValueChanged = UpdateNpmRegistry,
                            OnChange = _ => FinishNpmRegistryEdit(),
                            Placeholder = "https://registry.npmmirror.com",
                            Rest = new() { ["aria-label"] = "npm 源" },
                        },
                        ActionButton("恢复默认", ResetNpmRegistry, ButtonVariant.Ghost),
                    ],
                },
                Caption("保存后生效；技能市场安装使用此源。")),
            SettingsCard(
                Heading("关于"),
                Column(6,
                    PreferenceRow("版本", new Text(_vm.AppVersionText)),
                    PreferenceRow("技术栈", TechStackRow()),
                    PreferenceRow("数据目录", new Text(_vm.DataFolder) { Style = Ellipsis, Attributes = { { "title", _vm.DataFolder } } }),
                    PreferenceRow("快捷键", new Text("Ctrl+/ 查看全部"))),
                ActionButton("打开数据目录", Run(_vm.OpenDataFolderCommand), ButtonVariant.Ghost, style: "align-self:flex-start;")),
        ],
    };

    private Node TechStackRow()
    {
        var button = ActionButton(_showTechStack ? "嘘，替我保密" : "偷偷瞄一眼 👀", () =>
        {
            _showTechStack = !_showTechStack;
            Invalidate();
        }, selected: _showTechStack);
        return _showTechStack ? Row(8, button, new Text("问就是用的 .NET")) : Row(8, button);
    }

    private Node Footer()
    {
        var notices = new NodeList();
        if (_vm.ShowLeavePrompt)
        {
            notices.Add(Row(8,
                new Icon(ArcIcons.CircleAlert) { Size = "13px" },
                Caption("改动还没保存", Warning),
                ActionButton("保存并返回", Run(_vm.SaveAndLeaveCommand), ButtonVariant.Ghost, disabled: !_vm.CanSave),
                ActionButton("放弃改动", Run(_vm.DiscardAndLeaveCommand), ButtonVariant.Ghost)));
        }
        if (_vm.ShowTestResult && _vm.TestResultText is { } result)
        {
            notices.Add(new Div
            {
                Role = Role.Status,
                Style = "max-width:640px;",
                Children = [Caption(result, _vm.IsTesting ? Muted : _vm.TestOk ? Success : Danger)],
            });
        }
        if (!_vm.ShowLeavePrompt && !string.IsNullOrEmpty(_vm.SavedText))
            notices.Add(Caption(_vm.SavedText, _vm.IsSaveError ? Danger : Success));

        return new Div
        {
            Style = "display:grid; grid-template-columns:minmax(0, 1fr) auto; align-items:center; gap:8px; flex-shrink:0; padding:12px 28px; border-top:1px solid var(--arc-border);",
            Children =
            [
                new Div { Style = "display:flex; flex-direction:column; gap:2px; min-width:0;", Children = notices },
                Row(8,
                [
                    .. _vm.IsModelSection ? new Node[]
                    {
                        ActionButton(new Text(_vm.TestButtonText), Run(_vm.TestConnectionCommand), disabled: !_vm.CanTestConnection, key: "test"),
                    } : [],
                    ActionButton(new Text(_vm.SaveButtonText), Run(_vm.SaveCommand), ButtonVariant.Primary, disabled: !_vm.CanSave, key: "save"),
                ]),
            ],
        };
    }

    private Node SaveToast()
    {
        var failed = _vm.IsSaveError;
        return new Div
        {
            Role = failed ? Role.Alert : Role.Status,
            Style = $"position:absolute; z-index:1; top:62px; right:24px; max-width:calc(100% - 48px); padding:8px 12px; background:var(--arc-surface-raised); border:1px solid var(--arc-border); border-radius:var(--arc-radius-panel); color:{(failed ? Danger : Success)};",
            Children = [Row(7, new Icon(failed ? ArcIcons.CircleAlert : ArcIcons.CircleCheck) { Size = "15px" }, Caption(_vm.SaveToastText, failed ? Danger : Success))],
        };
    }

    private Node PermissionConfirmation() => new DialogContent
    {
        CloseLabel = "取消",
        Children =
        [
            new DialogHeader
            {
                Children =
                [
                    new DialogTitle { Children = ["确认允许完全访问？"] },
                    new DialogDescription { Children = ["开启完全访问后，所有任务都会跳过确认步骤、直接操作这台电脑。请只在信任的任务里开启，包括以下内容："] },
                ],
            },
            SettingsCard(
                PermissionRisk(ArcIcons.FileText, "文件操作", "读取、创建、修改、上传或删除这台电脑上任意位置的文件"),
                PermissionRisk(ArcIcons.Command, "终端命令", "执行命令、安装软件和更改系统设置"),
                PermissionRisk(ArcIcons.Globe, "访问互联网", "访问网站、发送数据并使用已启用的 MCP 连接器")),
            new Checkbox
            {
                Label = "我已了解风险，并对自己的数据安全负责",
                Checked = _permissionAcknowledged,
                CheckedChanged = acknowledged =>
                {
                    _permissionAcknowledged = acknowledged;
                    Invalidate();
                },
            },
            new DialogFooter
            {
                Children =
                [
                    ActionButton("取消", () => SetPermissionConfirm(false)),
                    ActionButton("允许完全访问", ConfirmPermission, ButtonVariant.Danger, disabled: !_permissionAcknowledged),
                ],
            },
        ],
    };

    private void SetPermissionConfirm(bool open)
    {
        var next = open && !_vm.IsFullAccessSelected;
        if (_showPermissionConfirm == next) return;
        _showPermissionConfirm = next;
        _permissionAcknowledged = false;
        Invalidate();
    }

    private void ConfirmPermission()
    {
        if (!_showPermissionConfirm || !_permissionAcknowledged)
            return;

        Run(_vm.SetPermissionCommand, "full")();
        SetPermissionConfirm(false);
    }

    private void UpdateNpmRegistry(string value)
    {
        // The VM normalizes domains immediately. Let users finish typing a scheme before showing the normalized value.
        _npmRegistryDraft = value;
        _vm.NpmRegistryText = value;
        Invalidate();
    }

    private void FinishNpmRegistryEdit()
    {
        _npmRegistryDraft = null;
        Invalidate();
    }

    private void ResetNpmRegistry()
    {
        Run(_vm.ResetNpmRegistryCommand)();
        FinishNpmRegistryEdit();
    }

    private static Node PermissionRisk(AwAUI.Svg.SvgDocument icon, string title, string description) => new Div
    {
        Style = "display:grid; grid-template-columns:auto minmax(0, 1fr); align-items:start; gap:10px;",
        Children = [new Icon(icon) { Size = "15px" }, Column(3, FieldHeading(title), Caption(description))],
    };

    private static Node SectionHeading(string title, string description) => Column(4,
        new Text(title) { Role = Role.Heading, Style = "font-size:1.0625rem; font-weight:600;" }, Caption(description));

    private static Node Heading(string title) => new Text(title) { Role = Role.Heading, Style = "font-size:0.9375rem; font-weight:600;" };

    private static Node FieldHeading(string title) => new Text(title) { Style = $"font-size:0.8125rem; font-weight:500; color:{Muted};" };

    private static Node Caption(string text, string color = Muted) => new Text(text)
    {
        Style = $"{Wrap} font-size:0.8125rem; line-height:1.45; color:{color};",
    };

    private static Node Divider() => new Div { Style = "height:1px; background:var(--arc-border);" };

    private static Node SettingsCard(params Node[] children) => new Card
    {
        Rest = new() { ["style"] = "min-width:0; padding:16px 18px;" },
        Children = [Column(10, children)],
    };

    private static Node PreferenceRow(string label, Node content) => new Div
    {
        Style = "display:grid; grid-template-columns:86px minmax(0, 1fr); gap:8px; align-items:center; font-size:0.875rem;",
        Children = [new Text(label) { Style = "color:var(--arc-text-secondary);" }, content],
    };

    private static Node Column(int gap, params Node[] children) => new Div
    {
        Style = $"display:flex; flex-direction:column; gap:{gap}px; min-width:0;",
        Children = new NodeList(children),
    };

    private static Node Row(int gap, params Node[] children) => new Div
    {
        Style = $"display:flex; flex-wrap:wrap; align-items:center; gap:{gap}px; min-width:0;",
        Children = new NodeList(children),
    };

    private static Node TextField(string id, string label, string value, Action<string>? changed = null,
        string? placeholder = null, string? description = null, string? error = null) => new Field
    {
        Label = label,
        For = id,
        Description = description,
        ErrorMessage = error,
        Invalid = !string.IsNullOrEmpty(error),
        Children =
        [
            new ArcInput
            {
                Id = id,
                Value = value,
                ValueChanged = changed,
                Placeholder = placeholder,
                ReadOnly = changed is null,
                Invalid = !string.IsNullOrEmpty(error),
            },
        ],
    };

    private static Node Choice(string label, bool selected, Action? action = null, string? title = null, object? key = null)
        => ActionButton(label, action, selected ? ButtonVariant.Primary : ButtonVariant.Secondary,
            title: title, selected: selected, key: key);

    private static ArcButton ActionButton(Node label, Action? action, ButtonVariant variant = ButtonVariant.Secondary,
        bool disabled = false, string? title = null, string? style = null, bool? selected = null, object? key = null)
    {
        var rest = new AttributeDictionary();
        if (title is not null)
        {
            rest["title"] = title;
            if (label is Icon)
                rest["aria-label"] = title;
        }
        if (style is not null)
            rest["style"] = style;
        if (selected is { } pressed)
            rest["aria-pressed"] = pressed ? "true" : "false";

        return new ArcButton
        {
            Key = key,
            Variant = variant,
            Size = ControlSize.Small,
            Disabled = disabled,
            OnClick = action is null ? null : _ => action(),
            Children = [label],
            Rest = rest,
        };
    }

    private static Action Run(ICommand command, object? parameter = null) => () =>
    {
        if (command.CanExecute(parameter))
            command.Execute(parameter);
    };
}
