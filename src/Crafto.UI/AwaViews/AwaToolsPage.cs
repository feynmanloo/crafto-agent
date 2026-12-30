using AwA.Arc;
using AwAUI.UI;
using Crafto.UI.Services;
using Crafto.UI.ViewModels;
using static Crafto.UI.AwaViews.AwaCapabilityPageUi;

namespace Crafto.UI.AwaViews;

public sealed class AwaToolsPage(ToolsViewModel vm) : Component
{
    private ToolsViewModel ViewModel => vm;
    private AwaCapabilityPageSubscriptions? _subscriptions;
    private SkillPreview? _preview;

    protected override string GlobalStyleSheet => Styles;
    protected override bool PropsEqual(Component other) => CanAdoptProps(other);
    protected override bool CanAdoptProps(Component other) => other is AwaToolsPage page && ReferenceEquals(vm, page.ViewModel);

    protected override void OnMount()
    {
        _subscriptions = new(Root?.Host?.Dispatcher, Invalidate);
        _subscriptions.Watch(vm);
        _subscriptions.WatchCollection(vm.Skills, watchItems: false);
        _subscriptions.WatchCollection(vm.VisibleSkills);
        _subscriptions.WatchCollection(vm.MarketSkills);
        _subscriptions.WatchCommand(vm.SearchMarketCommand);
        _subscriptions.WatchCommand(vm.InstallSkillCommand);
        _subscriptions.WatchCommand(vm.InstallSkillZipCommand);
        vm.PreviewRequested += OnPreviewRequested;
    }

    protected override void OnUnmount()
    {
        vm.PreviewRequested -= OnPreviewRequested;
        _subscriptions?.Dispose();
        _subscriptions = null;
        _preview = null;
    }

    private void OnPreviewRequested(object? sender, SkillPreview preview) => _subscriptions?.Dispatch(() =>
    {
        _preview = preview;
        Invalidate();
    });

    protected override Node Build() => !vm.IsRuntimeAvailable
        ? Page(Header("技能", "暂不可用", vm.BackCommand, vm.BackHint, vm.HasReturnTarget),
            Tile(Caption("当前任务的技能目录不可用。")))
        : Page(
        Header("技能", vm.SubtitleText, vm.BackCommand, vm.BackHint, vm.HasReturnTarget,
            Search(vm.SearchText, "搜索技能", 232, text => vm.SearchText = text)),
        Column(12,
            vm.HasNotice ? Notice(vm.Notice, vm.NoticeIsError) : null,
            TabBar(),
            vm.ShowingSkills ? SkillsTab() : MarketTab()),
        new Dialog
        {
            Open = _preview is not null,
            Modal = true,
            OpenChanged = open => { if (!open) ClosePreview(); },
            Children = _preview is { } preview ? [PreviewContent(preview)] : [],
        });

    private Node TabBar()
    {
        var tabs = Row(6,
            Tabs(
                Tab("技能", vm.ShowingSkills, "技能目录里的 SKILL.md", vm.ShowSkillsTabCommand, vm.Skills.Count),
                Tab("技能市场", vm.ShowingSkillMarket, "skills.sh 上的公开技能", vm.ShowSkillMarketTabCommand)),
            new Div { Style = Fill },
            vm.ShowingSkills ? Row(6,
                ActionButton("打开目录", vm.OpenSkillsFolderCommand, hint: "在资源管理器里打开技能目录", icon: ArcIcons.Folder),
                ActionButton("重新扫描", vm.RefreshCapabilitiesCommand, hint: "重新扫描技能目录", icon: ArcIcons.RefreshCw),
                ActionButton("导入文件夹", vm.InstallSkillCommand, hint: "选一个含 SKILL.md 的文件夹装进来", icon: ArcIcons.Plus),
                ActionButton("导入 zip", vm.InstallSkillZipCommand, hint: "选一个含 SKILL.md 的 zip 技能包装进来", icon: ArcIcons.Plus)) : null);
        return tabs;
    }

    private Node SkillsTab() => Column(12,
        vm.HasCapabilityText ? Caption(vm.CapabilityText) : null,
        vm.VisibleSkills.Count > 0 ? Grid(3, vm.VisibleSkills.Select(SkillCard)) : null,
        vm.HasSkills ? null : Tile(Row(10,
            TileIcon(ArcIcons.Sparkles, skill: true, size: 32),
            new Div
            {
                Style = "display: flex; flex-direction: column; gap: 2px; " + Fill,
                Children =
                [
                    Subheading("还没有技能"),
                    Caption(vm.SkillsEmptyHint, "font-size: 11px;"),
                    Clipped(vm.SkillsRootText, $"{Mono} font-size: 10px; color: {Muted};"),
                ],
            },
            ActionButton("重新扫描", vm.RefreshCapabilitiesCommand))));

    private Node SkillCard(SkillItemViewModel skill)
    {
        const string switchHint = "关掉后这一轮不再把它放进系统提示（文件保留）";
        var tile = Tile(
            Row(8, TileIcon(ArcIcons.Sparkles, skill: true), Title(skill.Name), Tag(skill.ScopeText),
                Tip(switchHint, new Switch
                {
                    Checked = skill.IsEnabled,
                    CheckedChanged = enabled => skill.IsEnabled = enabled,
                    Rest = new() { ["aria-label"] = $"启用技能 {skill.Name}" },
                })),
            Tip(skill.Description, Description(skill.Description)),
            Row(0, ActionButton("查看 SKILL.md", vm.PreviewSkillCommand, ButtonVariant.Ghost,
                "看这个技能的正文：触发条件、步骤、用到的工具", enabled: true, parameter: skill)));
        var card = Tip(skill.Directory, tile);
        card.Key = skill;
        return card;
    }

    private Node MarketTab() => Column(12,
        Row(8,
            Search(vm.MarketQuery, "搜技能（skills.sh，至少两个字）", 320, text => vm.MarketQuery = text, query =>
            {
                vm.MarketQuery = query;
                Execute(vm.SearchMarketCommand);
            }),
            new Div { Style = Fill }, ActionButton("搜索", vm.SearchMarketCommand)),
        Caption(vm.IsSearchingMarket ? "正在搜 skills.sh…" : "公开技能目录，装完就和本地技能一样用。"),
        vm.HasMarketNotice ? Notice(vm.MarketNotice) : null,
        vm.ShowMarketEmpty ? Tile(Row(10, TileIcon(ArcIcons.Sparkles, skill: true, size: 32),
            Column(2, Subheading("搜 skills.sh 上的技能"),
                Caption("上面填个关键词（至少两个字），回车或点「搜索」。挑中哪个点「安装」，它就会落到你的技能目录里。",
                    "font-size: 11px;")))) : null,
        vm.MarketSkills.Count > 0 ? Grid(2, vm.MarketSkills.Select(MarketCard)) : null);

    private static Node MarketCard(SkillMarketItemViewModel skill)
    {
        var card = Tip(skill.Url, Tile(
            Row(10, TileIcon(ArcIcons.Sparkles, skill: true), Title(skill.Name),
                ActionButton(skill.ActionText, skill.InstallCommand, enabled: skill.CanInstall)),
            Tip(skill.Description, Description(skill.Description)),
            Row(5, Tag(skill.Source, "max-width: 150px;"), Caption("·"), Caption(skill.InstallsText + " 次安装"))));
        card.Key = skill.Info.Slug;
        return card;
    }

    private Node PreviewContent(SkillPreview preview) => new DialogContent
    {
        Class = "capability-preview",
        ShowCloseButton = true,
        CloseLabel = "关闭（Esc）",
        // This is a read-only input, not a markdown renderer: copy preserves the original source.
        Children =
        [
            Row(10,
                TileIcon(ArcIcons.Sparkles, skill: true, size: 26),
                Column(2,
                    new DialogTitle { Children = [Clipped(preview.Name, "font-size: 16px; font-weight: 600;")] },
                    new DialogDescription { Children = [Caption("SKILL.md 原文：模型先看到的是名字和描述，正文按需加载")] })),
            Tip(preview.Path, Clipped(Ui.ShortenPath(preview.Path), $"{Mono} font-size: 10px; color: {Muted};")),
            new AwA.Arc.Textarea
            {
                Value = preview.Content,
                ReadOnly = true,
                Rows = 20,
                Rest = new()
                {
                    ["aria-label"] = "SKILL.md 原文",
                    ["style"] = $"{Mono} width: 100%; min-height: 0; flex: 1; padding: 10px 12px; font-size: 11.5px; line-height: 18px; " +
                                  "background: var(--arc-surface-muted); overflow-y: auto; white-space: pre-wrap; resize: none;",
                },
            },
            Row(8,
                Caption("关掉技能只会让它不进系统提示，这个文件不会被改动。", Fill),
                MakeButton("在资源管理器中打开", () => Ui.RevealInExplorer(preview.Path), ButtonVariant.Ghost),
                MakeButton("关闭（Esc）", ClosePreview)),
        ],
    };

    private void ClosePreview()
    {
        _preview = null;
        Invalidate();
    }
}
