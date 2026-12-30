using AwA.Arc;
using AwAUI.UI;
using Crafto.UI.ViewModels;
using static Crafto.UI.AwaViews.AwaCapabilityPageUi;

namespace Crafto.UI.AwaViews;

public sealed class AwaMcpPage(McpViewModel vm) : Component
{
    private McpViewModel ViewModel => vm;
    private AwaCapabilityPageSubscriptions? _subscriptions;

    protected override string GlobalStyleSheet => Styles;
    protected override bool PropsEqual(Component other) => CanAdoptProps(other);
    protected override bool CanAdoptProps(Component other) => other is AwaMcpPage page && ReferenceEquals(vm, page.ViewModel);

    protected override void OnMount()
    {
        _subscriptions = new(Root?.Host?.Dispatcher, Invalidate);
        _subscriptions.Watch(vm);
        _subscriptions.WatchCollection(vm.Servers);
        _subscriptions.WatchCollection(vm.MarketItems);
        _subscriptions.WatchCommand(vm.SearchMarketCommand);
        _subscriptions.WatchCommand(vm.ImportFileCommand);
        _subscriptions.WatchCommand(vm.ProbeCommand);
    }

    protected override void OnUnmount()
    {
        _subscriptions?.Dispose();
        _subscriptions = null;
    }

    protected override Node Build() => !vm.IsRuntimeAvailable
        ? Page(Header("MCP", "暂不可用", vm.BackCommand, vm.BackHint, vm.HasReturnTarget),
            Tile(Caption("当前任务的 MCP 配置目录不可用。")))
        : Page(
        Header("MCP", vm.CountText, vm.BackCommand, vm.BackHint, vm.HasReturnTarget,
            ActionButton("重新扫描", vm.RefreshCommand, hint: "重新读取 mcp.json", icon: ArcIcons.RefreshCw),
            MakeButton("表单添加", () => OpenEditor(vm.ShowFormCommand),
                hint: "只加一个服务端，填名称和启动命令", icon: ArcIcons.Plus),
            MakeButton("导入 JSON", () => OpenEditor(vm.ShowImportCommand),
                hint: "整段粘贴标准 mcp.json，多个服务端一次写进去", icon: ArcIcons.FileText)),
        Column(12,
            Tabs(
                Tab("服务端", vm.ShowingServers, "mcp.json 里配好的服务端", vm.ShowServersTabCommand, vm.Servers.Count),
                Tab("市场", vm.ShowingMarket, "ModelScope 和 mcp.so 上的服务端", vm.ShowMarketTabCommand)),
            vm.HasNotice ? Notice(vm.Notice, vm.NoticeIsError,
                vm.CanUndo ? ActionButton("撤销", vm.UndoRemoveCommand, ButtonVariant.Ghost, vm.UndoText) : null) : null,
            vm.ShowingServers ? ServersTab() : MarketTab()));

    private void OpenEditor(System.Windows.Input.ICommand command)
    {
        Execute(vm.ShowServersTabCommand);
        Execute(command);
    }

    private Node ServersTab() => Column(12,
        vm.IsImportOpen ? ImportEditor() : null,
        vm.IsFormOpen ? ServerEditor() : null,
        vm.HasServers
            ? Grid(2, vm.Servers.Select(ServerCard))
            : Tile(Row(10,
                Icon(ArcIcons.Server, 16, Muted),
                Column(3, Subheading("还没有 MCP 服务端"),
                    Caption(vm.EmptyHint, "font-size: 11px;"),
                    Caption(vm.ConfigPathText, Mono)))));

    private Node ImportEditor() => Tile(
        Row(8, Txt("粘贴 mcp.json", $"{Fill} font-size: 12.5px; font-weight: 500;"),
            ActionButton("填入示例", vm.FillExampleCommand, ButtonVariant.Ghost, "填入一份能直接跑的示例，改个路径就能用")),
        new Textarea
        {
            Key = "mcp-json",
            Value = vm.ImportJson,
            ValueChanged = text => vm.ImportJson = text,
            Placeholder = "在这里粘贴 mcpServers 整段配置…",
            Rows = 9,
            Rest = new()
            {
                ["aria-label"] = "mcp.json 配置",
                ["style"] = $"{Mono} width: 100%; min-height: 176px; max-height: 272px; font-size: 11.5px; " +
                            "padding: 8px 10px; border-radius: 10px; background: var(--arc-surface-muted); resize: none;",
            },
        },
        Row(8,
            Caption("mcpServers 写法、VS Code 的 servers 写法，或者直接给一层「名称 → 配置」都能认。stdio 填 command / args，远程填 url / headers；exposure 自动补 direct，npx 这类命令自动补 Windows 启动层。", Fill),
            ActionButton("从文件…", vm.ImportFileCommand, ButtonVariant.Ghost, "选一个现成的 mcp.json 读进来，确认后再导入"),
            Chip("覆盖同名", vm.OverwriteExisting, vm.ToggleOverwriteCommand, "同名服务端是覆盖，还是留着原来的"),
            ActionButton("取消", vm.CancelImportCommand),
            ActionButton("导入", vm.ImportCommand, ButtonVariant.Primary)));

    private Node ServerEditor() => Tile(
        Subheading(vm.FormTitle),
        EditorLine("名称", vm.Name, "filesystem", text => vm.Name = text),
        EditorLine("命令", vm.Command, "npx", text => vm.Command = text),
        EditorLine("参数", vm.Args, "-y @modelcontextprotocol/server-filesystem D:/work", text => vm.Args = text),
        Row(8,
            Caption("参数按空格拆成数组；exposure 自动写 direct，npx / npm 会自动补 Windows 启动层。要写 env、headers 或一次加多个，用「导入 JSON」。", Fill),
            ActionButton("取消", vm.CancelFormCommand),
            ActionButton(vm.SaveLabel, vm.SaveCommand, ButtonVariant.Primary)));

    private static Node EditorLine(string label, string value, string placeholder, Action<string> update) => new Div
    {
        Style = "display: grid; grid-template-columns: 56px minmax(0, 1fr); align-items: center; gap: 10px;",
        Children = [Caption(label, "font-size: 11px;"), Field(value, placeholder, update, label)],
    };

    private Node ServerCard(McpServerCardViewModel server)
    {
        var status = server.IsChecking || server.Connected is null
            ? Muted : server.Connected.Value ? "var(--arc-success)" : "var(--arc-danger)";
        var card = Tile(
            Row(6, TileIcon(ArcIcons.Server), Title(server.Name), Tag(server.IsProjectScope ? "项目级" : "用户级"),
                server.CanEdit ? Row(1,
                    IconAction("编辑这条配置（命令、参数、名称）", ArcIcons.Pencil, vm.EditCommand, server),
                    IconAction("从 mcp.json 移除", ArcIcons.Trash2, server.StartDeleteCommand)) : Tag("配置只读")),
            Column(4,
                Tip(server.Target, Clipped(server.Target, $"{Mono} font-size: 10.5px; color: {Muted};")),
                Row(6,
                    new Div { Style = $"width: 6px; height: 6px; flex-shrink: 0; border-radius: 50%; background: {status};" },
                    new Div
                    {
                        Style = Fill,
                        Children = [Tip(server.Detail, Description(server.StatusText, style: "font-size: 10.5px;"))],
                    },
                    server.ShowRetry ? ActionButton(server.Connected is null ? "检测" : "重试", vm.ProbeCommand, ButtonVariant.Ghost,
                        "连接到配置的服务；stdio 将启动本地进程", parameter: server) : null)),
            server.IsConfirmingDelete ? Confirmation("从 mcp.json 移除这个服务端？env 和 headers 会一起删掉。", false, null,
                ActionButton("取消", server.CancelDeleteCommand, ButtonVariant.Ghost),
                ActionButton("删除", vm.RemoveCommand, ButtonVariant.Danger, parameter: server)) : null);
        card.Key = server;
        return card;
    }

    private Node MarketTab() => Column(12,
        Row(8,
            Search(vm.MarketQuery, "搜 MCP 服务端（ModelScope）", 320, text => vm.MarketQuery = text, query =>
            {
                vm.MarketQuery = query;
                Execute(vm.SearchMarketCommand);
            }, enabled: vm.IsModelScopeSource),
            new Div { Style = Fill }, ActionButton("搜索", vm.SearchMarketCommand, enabled: vm.IsModelScopeSource)),
        Row(6,
            Chip("ModelScope", vm.IsModelScopeSource, vm.UseModelScopeSourceCommand),
            Chip("mcp.so 热门", vm.IsDirectorySource, vm.UseDirectorySourceCommand)),
        Caption(vm.MarketHint),
        vm.IsSearchingMarket ? Caption("正在搜…") : null,
        vm.HasMarketNotice ? Notice(vm.MarketNotice) : null,
        vm.MarketItems.Count > 0 ? Grid(2, vm.MarketItems.Select(MarketCard)) : null);

    private static Node MarketCard(McpMarketItemViewModel item)
    {
        var card = Tile(
            Row(10, TileIcon(ArcIcons.Server), Title(item.Name), ActionButton(item.ActionText, item.ActCommand, enabled: item.IsActionEnabled)),
            Tip(item.Description, Description(item.Description)),
            Row(5,
                item.HasCategory ? Tag(item.Category) : null,
                item.ShowViews ? Caption($"· {item.ViewsText} 浏览") : null,
                !item.CanInstall ? Caption("· 无标准配置", "color: var(--arc-warning);") : null));
        card.Key = (item.Info.Source, item.Info.Id);
        return card;
    }
}
