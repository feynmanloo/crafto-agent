using AwA.Arc;
using AwAUI.UI;
using Crafto.Abstractions;
using Crafto.UI.ViewModels;
using static Crafto.UI.AwaViews.AwaCapabilityPageUi;

namespace Crafto.UI.AwaViews;

public sealed class AwaPluginsPage(PluginsViewModel vm) : Component
{
    private PluginsViewModel ViewModel => vm;
    private AwaCapabilityPageSubscriptions? _subscriptions;

    protected override string GlobalStyleSheet => Styles;
    protected override bool PropsEqual(Component other) => CanAdoptProps(other);
    protected override bool CanAdoptProps(Component other) => other is AwaPluginsPage page && ReferenceEquals(vm, page.ViewModel);

    protected override void OnMount()
    {
        _subscriptions = new(Root?.Host?.Dispatcher, Invalidate);
        _subscriptions.Watch(vm);
        _subscriptions.WatchCollection(vm.Installed);
        _subscriptions.WatchCollection(vm.Market);
        _subscriptions.WatchCollection(vm.ManualExtensions, watchItems: false);
        _subscriptions.WatchCommand(vm.SearchCommand);
        _subscriptions.WatchCommand(vm.LoadMoreCommand);
        _subscriptions.WatchCommand(vm.CheckUpdatesCommand);
        _subscriptions.WatchCommand(vm.InstallManualCommand);
        _subscriptions.WatchCommand(vm.InstallCommand);
        _subscriptions.WatchCommand(vm.ToggleEnabledCommand);
        _subscriptions.WatchCommand(vm.UpdateCommand);
        _subscriptions.WatchCommand(vm.RemoveCommand);
    }

    protected override void OnUnmount()
    {
        _subscriptions?.Dispose();
        _subscriptions = null;
    }

    protected override Node Build() => Page(
        Header("插件", vm.InstalledCountText, vm.BackCommand, vm.BackHint, vm.HasReturnTarget,
            ActionButton("检查更新", vm.CheckUpdatesCommand, hint: "问一次 npm / git：装着的包有没有新版本",
                icon: ArcIcons.RefreshCw, enabled: !vm.IsCheckingUpdates),
            ActionButton("重新扫描", vm.RefreshCommand, hint: "重新读 settings.json 与扩展目录", icon: ArcIcons.RefreshCw),
            ActionButton("安装目录", vm.OpenPackagesFolderCommand, hint: vm.PackagesRootText, icon: ArcIcons.Folder),
            MakeButton("手动安装", ShowManual, hint: "包名、npm: 版本、git 地址或本地目录", icon: ArcIcons.Plus)),
        Column(12,
            vm.HasNotice ? Notice(vm.Notice, vm.NoticeIsError) : null,
            Tabs(
                Tab("已安装", vm.ShowingInstalled, "已经装上的包", vm.ShowInstalledTabCommand, vm.Installed.Count),
                Tab("市场", vm.ShowingMarket, "npm 上的 pi 包", vm.ShowMarketTabCommand, vm.Market.Count)),
            vm.ShowingInstalled ? InstalledTab() : MarketTab()));

    private void ShowManual()
    {
        Execute(vm.ShowInstalledTabCommand);
        Execute(vm.ShowManualCommand);
    }

    private Node InstalledTab() => Column(12,
        vm.IsManualOpen ? ManualForm() : null,
        vm.HasInstalled
            ? Grid(2, vm.Installed.Select(InstalledCard))
            : Tile(Row(10, Icon(ArcIcons.Package, 16, Muted), Column(3,
                Subheading("还没有装任何插件"),
                Caption("从市场里挑一个，或者用右上角「手动安装」填包名 / git 地址 / 本地目录。", "font-size: 11px;"),
                Caption(vm.PackagesRootText, Mono)))),
        vm.HasManualExtensions ? ExtensionList() : null);

    private Node ManualForm() => Tile(
        Subheading("从一个源安装"),
        Row(8,
            Chip(vm.InstallScopeText, vm.InstallToWorkspace, vm.ToggleInstallScopeCommand, vm.InstallScopeHint),
            Caption(vm.InstallScopeHint, Fill)),
        Row(8,
            new Div
            {
                Style = Fill,
                Children = [Field(vm.ManualSource, @"pi-mcp-adapter / npm:包@版本 / git:… / D:\work\my-plugin",
                    text => vm.ManualSource = text, "插件安装源")],
            },
            ActionButton("取消", vm.CancelManualCommand),
            ActionButton(vm.InstallManualCommand.IsRunning ? "安装中…" : "安装", vm.InstallManualCommand, ButtonVariant.Primary)),
        Caption(vm.InstallHint));

    private Node InstalledCard(InstalledPluginViewModel item)
    {
        var detailColor = item.IsMissing ? "var(--arc-warning)" : item.IsEnabled ? Secondary : Muted;
        var card = Tile(
            Row(6, TileIcon(ArcIcons.Package), Title(item.Name), item.HasVersion ? Tag(item.VersionText) : null,
                Tag(item.ScopeText), Row(1,
                    IconAction("打开安装目录", ArcIcons.FolderOpen, item.OpenFolderCommand),
                    IconAction("卸载这个包", ArcIcons.Trash2, item.StartRemoveCommand))),
            Tip(item.Source, Clipped(item.Source, $"{Mono} font-size: 10.5px; color: {Muted};")),
            Tip(item.PathText, Description(item.ExtensionsText, 3, $"font-size: 10.5px; color: {detailColor};")),
            Row(6,
                ActionButton(item.EnableActionText, vm.ToggleEnabledCommand, ButtonVariant.Ghost,
                    "停用后 pi 不再加载它的扩展 / 技能，包仍留在 settings.json", enabled: !item.IsWorking, parameter: item),
                item.HasUpdate ? ActionButton("更新", vm.UpdateCommand, ButtonVariant.Ghost,
                    "新版本装好后，下一次会话重建时生效", enabled: !item.IsWorking, parameter: item) : null,
                item.IsWorking ? Caption("处理中…") : null),
            item.IsConfirmingRemove ? Confirmation(
                "卸载这个包？settings.json 里的记录一起删掉，它带的技能 / 提示词 / 主题也会跟着消失。", false, null,
                ActionButton("取消", item.CancelRemoveCommand, ButtonVariant.Ghost),
                ActionButton("卸载", vm.RemoveCommand, ButtonVariant.Danger, parameter: item)) : null);
        card.Key = item;
        return card;
    }

    private Node ExtensionList() => Column(8,
        Row(8, Txt("扩展目录里的扩展", $"{Fill} font-size: 12.5px; font-weight: 500;"),
            ActionButton("打开目录", vm.OpenExtensionsFolderCommand, ButtonVariant.Ghost, vm.ExtensionsRootText)),
        Column(6, vm.ManualExtensions.Select(ExtensionRow).ToArray()));

    private static Node ExtensionRow(AgentExtensionInfo item)
    {
        var tile = Tile(Row(8,
            Icon(ArcIcons.FileCode, 13, Muted),
            Clipped(item.Name, "font-size: 11.5px;"),
            Tip(item.Path, Clipped(item.Path, $"{Mono} max-width: 420px; font-size: 10px; color: {Muted};"))));
        tile.Key = item.Path;
        return tile;
    }

    private Node MarketTab() => Column(12,
        Row(8, Chip(vm.InstallScopeText, vm.InstallToWorkspace, vm.ToggleInstallScopeCommand, vm.InstallScopeHint),
            Caption(vm.MarketCountText, Fill),
            Search(vm.SearchText, "搜 pi 插件（npm）", 240, text => vm.SearchText = text, query =>
            {
                vm.SearchText = query;
                Execute(vm.SearchCommand);
            }),
            ActionButton("搜索", vm.SearchCommand)),
        Caption("数据来自 npm registry 的 pi-package 关键词，和 pi 官方 gallery 同一份来源。安装走本机 npm，包里的扩展下次会话加载；不是每个上游扩展都完整兼容（自定义渲染会降级成警告）。"),
        vm.Market.Count > 0 ? Grid(2, vm.Market.Select(MarketCard)) : null,
        vm.ShowMarketEmpty ? Tile(Subheading("没有搜到插件"),
            Caption("换个关键词；内网包或本地在改的目录用「手动安装」。", "font-size: 11px;")) : null,
        vm.HasMore ? new Div
        {
            Style = "display: flex; justify-content: center;",
            Children = [ActionButton(vm.LoadMoreText, vm.LoadMoreCommand, enabled: !vm.IsSearchingMarket)],
        } : null);

    private Node MarketCard(MarketPluginViewModel item)
    {
        var card = Tile(
            Row(6, Title(item.Name), item.HasVersion ? Tag(item.Version) : null,
                ActionButton(item.ActionText, item.StartInstallCommand, enabled: item.CanInstall)),
            Description(item.Description, 3, $"font-size: 11px; color: {Secondary};"),
            !string.IsNullOrEmpty(item.Progress) ? Description(item.Progress, style: "font-size: 10.5px;") : null,
            item.InstallError is { } error ? Notice(error, true) : null,
            Row(8, Clipped(item.Publisher, $"font-size: 10px; color: {Muted};"),
                ActionButton("npm", item.OpenPageCommand, ButtonVariant.Ghost,
                    "在浏览器里打开这个包的 npm 页面（README / 依赖 / 发布时间）"),
                Caption(item.PublishedText, "font-size: 10px;")),
            item.IsConfirming ? Confirmation(
                $"将 {item.Name} {vm.InstallScopeText}？扩展会以你的权限运行，能读文件、执行命令。", true, vm.InstallScopeHint,
                ActionButton("取消", item.CancelInstallCommand, ButtonVariant.Ghost),
                ActionButton("确认安装", vm.InstallCommand, ButtonVariant.Primary, enabled: item.CanInstall, parameter: item)) : null);
        card.Key = item.Name;
        return card;
    }
}
