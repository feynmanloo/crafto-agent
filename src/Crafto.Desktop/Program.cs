using AppLaunchOptions = Crafto.UI.Services.AppLaunchOptions;
using AwA.Arc;
using AwA.Arc.Fonts;
using AwAUI.Desktop;
using AwAUI.UI;
using Crafto.Abstractions;
using Crafto.Agent;
using Crafto.Speech;
using Crafto.Storage;
using Crafto.UI;
using Crafto.UI.Services;
using Crafto.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using AppPaths = Crafto.Storage.AppPaths;

namespace Crafto.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // 先配置本机和内网直连，再允许 DI 建立任何 HttpClient。
        LocalNetworkProxy.Apply();
        // Finder 启动时没有终端的 Node.js 搜索路径；在创建市场服务前补齐。
        NodeToolPath.ConfigureForDesktop();
        ParseArguments(args);
        AppPaths.EnsureCreated();
        // pi.net 的内置 MCP 扩展会自行调用 Config.GetAgentDir()，必须在构造任何 Pi 服务前配置。
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR")))
        {
            Environment.SetEnvironmentVariable("PI_CODING_AGENT_DIR", PlainWorkspace.Root);
        }

        var services = new ServiceCollection();
        services.AddSingleton<ISettingsProvider>(_ => new JsonSettingsProvider());
        services.AddSingleton<ISessionStore>(_ => new JsonSessionStore());
        services.AddSingleton<IFilePicker, StorageFilePicker>();
        services.AddSingleton<IVoiceInput, NAudioVoiceInput>();
        services.AddSingleton<WorkspaceFileSearch>();
        services.AddSingleton<IPiStreamFactory, PiStreamFactory>();
        services.AddSingleton<AgentToolRegistry>();
        services.AddSingleton<IAssistantRuntime, PiAgentRuntime>();
        services.AddSingleton<IPluginStore, PiPluginStore>();
        services.AddSingleton<ISkillMarket, SkillMarketStore>();
        services.AddSingleton<IMcpMarket, McpMarketStore>();
        services.AddSingleton<MainWindowViewModel>();

        using var provider = services.BuildServiceProvider();
        using var builder = AwAppBuilder.Create()
            .UseShutdownMode(ShutdownMode.OnMainWindowClose)
            .UseArcTheme(theme => theme.Light().Accent("#1c1c1a").UseArcFonts())
            .ConfigureHost((host, _) =>
            {
                if (host.Dispatcher is { } dispatcher) Ui.UseDispatcher(dispatcher);
                host.Root.UseArcFonts();
            });
        return builder.RunApplication(new AssistantApp(provider), args);
    }

    private static void ParseArguments(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--screenshot" when index + 1 < args.Length:
                    AppLaunchOptions.ScreenshotPath = args[++index];
                    break;
                case "--page" when index + 1 < args.Length:
                    AppLaunchOptions.Page = args[++index];
                    AppLaunchOptions.HasExplicitPage = true;
                    break;
                case "--data-dir" when index + 1 < args.Length:
                    // 验收/便携模式：把设置、会话和图片全放到指定目录，不碰真实数据。
                    AppPaths.UseRoot(args[++index]);
                    AppLaunchOptions.IsolatedData = true;
                    break;
                case "--run" when index + 1 < args.Length:
                    AppLaunchOptions.RunPrompt = args[++index];
                    break;
                case "--composer-text" when index + 1 < args.Length:
                    AppLaunchOptions.ComposerText = args[++index];
                    break;
                case "--confirm-full-access":
                    AppLaunchOptions.ConfirmFullAccessDialog = true;
                    break;
                case "--press-enter":
                    AppLaunchOptions.PressEnter = true;
                    break;
                case "--mcp-import":
                    AppLaunchOptions.OpenMcpImport = true;
                    break;
                case "--plugin-install" when index + 1 < args.Length:
                    AppLaunchOptions.PluginInstall = args[++index];
                    break;
                case "--plugin-search" when index + 1 < args.Length:
                    AppLaunchOptions.PluginSearch = args[++index];
                    break;
                case "--plugin-manual":
                    AppLaunchOptions.PluginManual = true;
                    break;
                case "--plugin-confirm":
                    AppLaunchOptions.PluginConfirm = true;
                    break;
                case "--plugin-check-updates":
                    AppLaunchOptions.PluginCheckUpdates = true;
                    break;
                case "--wait" when index + 1 < args.Length && int.TryParse(args[index + 1], out var waitMs):
                    AppLaunchOptions.WaitMs = waitMs;
                    index++;
                    break;
                case "--composer-mention" when index + 1 < args.Length:
                    AppLaunchOptions.ComposerMention = args[++index];
                    break;
                case "--test-connection":
                    AppLaunchOptions.TestConnection = true;
                    break;
                case "--workspace-picker":
                    AppLaunchOptions.ShowWorkspacePicker = true;
                    break;
                case "--workspace-flyout":
                    AppLaunchOptions.OpenWorkspaceFlyout = true;
                    break;
                case "--workspace-picker-query" when index + 1 < args.Length:
                    AppLaunchOptions.WorkspacePickerQuery = args[++index];
                    break;
                case "--shortcuts":
                    AppLaunchOptions.ShowShortcuts = true;
                    break;
                case "--chat-dates":
                    AppLaunchOptions.ChatDates = true;
                    break;
                case "--artifacts":
                    AppLaunchOptions.ChatArtifacts = true;
                    break;
                case "--chat-edit":
                    AppLaunchOptions.ChatEdit = true;
                    break;
                case "--settings-system":
                    AppLaunchOptions.SettingsSystem = true;
                    break;
                case "--preview" when index + 1 < args.Length:
                    AppLaunchOptions.PreviewPath = args[++index];
                    break;
                case "--chat-empty":
                    AppLaunchOptions.ChatEmpty = true;
                    break;
                case "--permission-pending":
                    AppLaunchOptions.PermissionPending = true;
                    break;
                case "--verify-models":
                    AppLaunchOptions.VerifyModels = true;
                    break;
                case "--model-flyout":
                    AppLaunchOptions.ModelFlyout = true;
                    break;
                case "--verify-flyout-dismiss":
                    AppLaunchOptions.VerifyFlyoutDismiss = true;
                    break;
                case "--scroll-bottom":
                    AppLaunchOptions.ScrollToEnd = true;
                    break;
                case "--scroll-top":
                    AppLaunchOptions.ScrollToTop = true;
                    break;
                case "--approval-demo":
                    AppLaunchOptions.ApprovalDemo = true;
                    break;
                case "--approval-edited":
                    AppLaunchOptions.ApprovalDemo = true;
                    AppLaunchOptions.ApprovalEdited = true;
                    break;
                case "--press-escape":
                    AppLaunchOptions.PressEscape = true;
                    break;
                case "--approval-wait":
                    AppLaunchOptions.ApprovalWait = true;
                    break;
                case "--context-tight":
                    AppLaunchOptions.ContextTight = true;
                    break;
                case "--run-clock":
                    AppLaunchOptions.RunClock = true;
                    break;
                case "--demo-pin":
                    AppLaunchOptions.DemoPin = true;
                    break;
                case "--reading-ratio" when index + 1 < args.Length:
                    if (double.TryParse(
                            args[++index],
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var ratio))
                    {
                        AppLaunchOptions.ReadingRatio = ratio;
                    }

                    break;
                case "--settings-invalid":
                    AppLaunchOptions.SettingsInvalid = true;
                    break;
                case "--demo-toast":
                    AppLaunchOptions.DemoToast = true;
                    break;
                case "--composer-hint":
                    AppLaunchOptions.ComposerHint = true;
                    break;
                case "--home-preview":
                    AppLaunchOptions.HomePreview = true;
                    break;
                case "--home-category" when index + 1 < args.Length:
                    AppLaunchOptions.HomeCategory = args[++index];
                    break;
                case "--workstyle-flyout":
                    AppLaunchOptions.WorkStyleFlyout = true;
                    break;
                case "--results-files":
                    AppLaunchOptions.ResultsFilesTab = true;
                    break;
                case "--results-tab" when index + 1 < args.Length:
                    AppLaunchOptions.ResultsTab = args[++index];
                    break;
                case "--workbench-demo":
                    AppLaunchOptions.WorkbenchDemo = true;
                    break;
                case "--verify-scheduler":
                    AppLaunchOptions.VerifyScheduler = true;
                    break;
                case "--verify-workbench":
                    AppLaunchOptions.VerifyWorkbench = true;
                    break;
                case "--mcp-delete":
                    AppLaunchOptions.McpDelete = true;
                    break;
                case "--verify-back":
                    AppLaunchOptions.VerifyBack = true;
                    break;
                case "--verify-delete":
                    AppLaunchOptions.VerifyDelete = true;
                    break;
                case "--chat-search-close":
                    AppLaunchOptions.ChatSearchClose = true;
                    break;
                case "--verify-pin":
                    AppLaunchOptions.VerifyPin = true;
                    break;
                case "--settings-from-chat":
                    AppLaunchOptions.SettingsFromChat = true;
                    break;
                case "--verify-mcp":
                    AppLaunchOptions.VerifyMcp = true;
                    break;
                case "--composer-image" when index + 1 < args.Length:
                    AppLaunchOptions.ComposerImage = args[++index];
                    break;
                case "--verify-approval-bg":
                    AppLaunchOptions.VerifyApprovalBackground = true;
                    break;
                case "--verify-sidebar":
                    AppLaunchOptions.VerifySidebar = true;
                    break;
                case "--retry-confirm":
                    AppLaunchOptions.ShowRetryConfirm = true;
                    break;
                case "--scale" when index + 1 < args.Length:
                    if (double.TryParse(
                            args[++index],
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var scale))
                    {
                        AppLaunchOptions.FontScale = scale;
                    }

                    break;
                case "--workspace-picker-create":
                    AppLaunchOptions.WorkspacePickerCreate = true;
                    break;
                case "--chat-search" when index + 1 < args.Length:
                    AppLaunchOptions.ChatSearch = args[++index];
                    break;
                case "--chat-queued" when index + 1 < args.Length:
                    AppLaunchOptions.ChatQueued = args[++index];
                    break;
                case "--session-query" when index + 1 < args.Length:
                    AppLaunchOptions.SessionQuery = args[++index];
                    break;
                case "--running-dialog":
                    AppLaunchOptions.RunningDialog = true;
                    break;
                case "--composer-drop":
                    AppLaunchOptions.ComposerDrop = true;
                    break;
                case "--drop-probe" when index + 1 < args.Length:
                    AppLaunchOptions.DropProbePaths.Add(args[++index]);
                    break;
                case "--workspace-flow":
                    AppLaunchOptions.VerifyWorkspaceFlow = true;
                    break;
                case "--tooltips":
                    AppLaunchOptions.ShowTooltips = true;
                    break;
            }
        }
    }
}
