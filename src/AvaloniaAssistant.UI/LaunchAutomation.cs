using AppPaths = AvaloniaAssistant.Storage.AppPaths;
using AppLaunchOptions = AvaloniaAssistant.UI.Services.AppLaunchOptions;
using AwAUI.Imaging;
using AwAUI.Platform;
using static AvaloniaAssistant.UI.AwaViews.AwaUi;
using AvaloniaAssistant.UI.AwaViews;
using AwAUI.UI;
using AvaloniaAssistant.Abstractions;
using AvaloniaAssistant.Storage;
using AvaloniaAssistant.Storage.Documents;
using AvaloniaAssistant.UI.Services;
using AvaloniaAssistant.UI.ViewModels;

namespace AvaloniaAssistant.UI;

internal static class LaunchAutomation
{
    internal static async Task RunAsync(MainWindowViewModel viewModel, Window window, DesktopApplicationLifetime desktop, AwaShell shell)
    {
        var captureWindow = window;
        try
        {
        {
            await viewModel.InitializeAsync();

            // 验收用：真跑一遍调度链路（到点判定 → 发起任务 → 写运行记录 → 落盘），
            // 用隔离的临时存档和假的发起回调，不碰真实数据、不需要 API Key。
            if (AppLaunchOptions.VerifyScheduler)
            {
                var directory = Path.Combine(Path.GetTempPath(), "ava-scheduler-verify", Guid.NewGuid().ToString("n"));
                Directory.CreateDirectory(directory);
                var store = new JsonWorkbenchStore(directory);
                await store.LoadAsync();

                var now = DateTimeOffset.Now;
                store.Data.ScheduledTasks.Add(new ScheduledTask
                {
                    Name = "验证用每日任务",
                    Prompt = "汇总一下今天的文件",
                    Frequency = ScheduleFrequency.Daily,
                    Hour = now.Hour,
                    Minute = now.Minute,
                });

                var fired = 0;
                var runner = new ScheduledTaskRunner(store, _ =>
                {
                    fired++;
                    return Task.FromResult<string?>("verify-session");
                });
                runner.PrimeWindow(now.AddMinutes(-2));
                await runner.CheckNowAsync();

                var persisted = new JsonWorkbenchStore(directory);
                await persisted.LoadAsync();
                var record = persisted.Data.RunRecords.FirstOrDefault();
                // ASCII 标签：Windows 控制台默认 GBK，中文在重定向到日志里会变成乱码，
                // 验收输出就用可读的英文键，值照旧来自真实链路。
                Console.WriteLine(
                    $"[verify-scheduler] fired={fired}"
                    + $" / runRecords={persisted.Data.RunRecords.Count}"
                    + $" / status={(record?.Status ?? "none")}"
                    + $" / session={(record?.SessionId ?? "none")}"
                    + $" / stillEnabled={persisted.Data.ScheduledTasks[0].Enabled}"
                    + $" / storedOnDisk={File.Exists(persisted.FilePath)}");

                Directory.Delete(directory, recursive: true);
                desktop.Shutdown();
                return;
            }

            // 验收用：把「按任务绑定模型/专家/权限/项目」「专家包」「开机自启」「结果文件」
            // 全部走一遍真实代码路径，结果用 ASCII 键打到控制台（GBK 控制台不会乱码）。
            if (AppLaunchOptions.VerifyWorkbench)
            {
                var directory = Path.Combine(Path.GetTempPath(), "ava-workbench-verify", Guid.NewGuid().ToString("n"));
                var startup = Path.Combine(directory, "startup");
                var workspace = Path.Combine(directory, "workspace");
                Directory.CreateDirectory(workspace);

                var data = new WorkbenchData();
                data.Projects.Add(new Project { Id = "p1", Name = "Q4", WorkspacePath = workspace });
                data.Experts.Add(new ExpertPreset
                {
                    Id = "e1", Name = "weekly", Directive = "three-part-report", Enabled = true,
                });
                var task = new ScheduledTask
                {
                    Name = "verify",
                    ProjectId = "p1",
                    ModelProfileId = "m2",
                    ExpertId = "e1",
                    Permission = TaskPermissionText.FullAccess,
                    NotifyChannel = TaskNotificationText.File,
                    Hour = 9,
                };

                var config = TaskRunConfig.From(task, data);
                Console.WriteLine(
                    $"[verify-workbench] project={config.ProjectName} / workspace={config.WorkspacePath == workspace}"
                    + $" / expertDirective={(config.ExpertDirective ?? "none")}"
                    + $" / permission={config.Permission} / notify={config.NotifyChannel}");

                // 专用模型 + 权限：派生副本，不动全局设置
                var settings = new AssistantSettings();
                settings.Models.Add(ModelProfile.Create(AgentProviderKind.DeepSeek, "A", usePresetDefaults: true));
                settings.Models.Add(ModelProfile.Create(AgentProviderKind.OpenAI, "B", usePresetDefaults: true));
                settings.NormalizeModels();
                settings.ActivateModel(settings.Models[0].Id);
                settings.Permission = PermissionMode.Workspace;
                var originalId = settings.ActiveModelId;
                var originalPermission = settings.Permission;

                var overridden = RunSettingsOverride.Apply(
                    settings, settings.Models[1].Id, PermissionMode.FullAccess);
                Console.WriteLine(
                    $"[verify-workbench] override modelChanged={overridden.Model != settings.Model}"
                    + $" / permission={overridden.Permission}"
                    + $" / globalUnchanged={settings.ActiveModelId == originalId && settings.Permission == originalPermission}"
                    + $" / isClone={!ReferenceEquals(overridden, settings)}");

                // 专家包：只收自定义、坏包不给任何东西
                data.Experts.Add(new ExpertPreset
                {
                    Id = "e2", Name = "mine", Directive = "my-directive", BuiltIn = false,
                });
                var pack = ExpertPack.Create(data.Experts);
                var restored = ExpertPack.Normalize(pack);
                Console.WriteLine(
                    $"[verify-workbench] expertPack exported={pack.Experts.Count}"
                    + $" / restored={restored.Count} / badPack={ExpertPack.Normalize(new ExpertPack.Pack { Kind = "wrong" }).Count}");

                // 开机自启：临时目录里放 / 删启动器，不碰用户真实的启动项
                var autoStart = new AutoStartService(startup, @"C:/app/AvaloniaAssistant.exe");
                autoStart.SetEnabled(true);
                var launcher = File.Exists(autoStart.LauncherPath)
                    ? File.ReadAllText(autoStart.LauncherPath)
                    : string.Empty;
                Console.WriteLine(
                    $"[verify-workbench] autostart enabled={autoStart.IsEnabled}"
                    + $" / hiddenWindow={launcher.Contains(", 0, False")}"
                    + $" / containsExe={launcher.Contains("AvaloniaAssistant.exe")}");
                autoStart.SetEnabled(false);
                Console.WriteLine($"[verify-workbench] autostart disabled={!autoStart.IsEnabled}");

                // 结果文件：调度器真跑一次，文件应落在项目工作目录里
                var store = new JsonWorkbenchStore(directory);
                await store.LoadAsync();
                store.Data.Projects.AddRange(data.Projects);
                store.Data.Experts.AddRange(data.Experts);
                store.Data.ScheduledTasks.Add(task);
                var runner = new ScheduledTaskRunner(store, _ => Task.FromResult<string?>("verify-session"));
                await runner.TriggerAsync(task);
                var resultFile = Path.Combine(workspace, "定时任务结果.md");
                Console.WriteLine(
                    $"[verify-workbench] resultFile={File.Exists(resultFile)}"
                    + $" / runRecords={store.Data.RunRecords.Count}"
                    + $" / detail={(store.Data.RunRecords.FirstOrDefault()?.Detail ?? "none")}");

                Directory.Delete(directory, recursive: true);
                desktop.Shutdown();
                return;
            }

            if (!string.IsNullOrWhiteSpace(AppLaunchOptions.SessionQuery))
            {
                viewModel.SessionQuery = AppLaunchOptions.SessionQuery;
            }

            switch (AppLaunchOptions.Page)
            {
                case "chat" when AppLaunchOptions.ChatEmpty:
                    await viewModel.StartNewChatAsync((string?)null);
                    break;
                case "chat":
                    viewModel.LoadDemoSidebar();
                    viewModel.LoadDemoChat(AppLaunchOptions.ChatDates);
                    if (viewModel.CurrentPage is ChatViewModel demoChat)
                    {
                        if (!string.IsNullOrWhiteSpace(AppLaunchOptions.ChatQueued))
                        {
                            // 连"正在生成"一起摆出来：排队条只在生成期间出现，单摆一条会看不到真实版式
                            demoChat.Composer.IsBusy = true;
                            demoChat.Composer.QueuedHint = "已排队：" + AppLaunchOptions.ChatQueued;
                        }

                        if (AppLaunchOptions.PermissionPending)
                        {
                            // 生成中切了档位：本轮仍按旧档位跑，pill 上要标「下一轮生效」
                            demoChat.Composer.IsBusy = true;
                            demoChat.Composer.PermissionPendingNextRun = true;
                        }

                        if (!string.IsNullOrWhiteSpace(AppLaunchOptions.ChatSearch))
                        {
                            demoChat.OpenSearchCommand.Execute(null);
                            demoChat.SearchQuery = AppLaunchOptions.ChatSearch;

                            if (AppLaunchOptions.ChatSearchClose)
                            {
                                // 关掉查找条：正文里的高亮必须一起消失
                                demoChat.CloseSearchCommand.Execute(null);
                            }
                        }

                        if (AppLaunchOptions.ApprovalDemo)
                        {
                            demoChat.AddDemoApproval(AppLaunchOptions.ApprovalEdited);
                        }

                        if (AppLaunchOptions.ChatArtifacts)
                        {
                            demoChat.ShowDemoArtifacts();
                        }

                        if (AppLaunchOptions.ChatEdit)
                        {
                            demoChat.ShowDemoMessageEdit();
                        }

                        if (AppLaunchOptions.ApprovalWait)
                        {
                            // 常驻条只在 gate 真挂起时出现，截图模式没有 gate，这里直接摆出来
                            demoChat.PendingApprovalText = "等待你确认：执行命令 dotnet build";
                        }

                        if (AppLaunchOptions.ContextTight)
                        {
                            // 84%：越过 70% 的警示线，检查水位条和那行提示的间距
                            demoChat.ContextTokens = 108_000;
                        }

                        if (AppLaunchOptions.RunClock)
                        {
                            // 「已经跑了一会儿」：状态词旁边那颗秒表平时只有真跑起来才有
                            demoChat.ShowDemoRunning();
                        }

                        if (AppLaunchOptions.DemoToast)
                        {
                            // 导出回执：真实导出要过系统另存为对话框，截不到
                            demoChat.ShowDemoToast();
                        }

                        if (!string.IsNullOrWhiteSpace(AppLaunchOptions.ComposerImage)
                            && File.Exists(AppLaunchOptions.ComposerImage))
                        {
                            // 贴图：4K 原图会被压到长边 1568，角上应该出现「已压缩」
                            var image = ImageDecoder.Load(AppLaunchOptions.ComposerImage);
                            if (!demoChat.Composer.AddImage(image)) image.Dispose();
                        }

                        if (AppLaunchOptions.ComposerHint)
                        {
                            // 麦克风在没配 Key 时的就地说明：真点一下才有，截图里直接摆
                            demoChat.Composer.SetupHint =
                                "语音输入要用模型服务的 Key 做转写：先在设置里填 API Key，这段文字会留在这里。";
                        }
                    }

                    break;
                case "chat-empty":
                    // 新任务还没说过话：看空状态里的上下文和三个入口提示
                    await viewModel.StartNewChatAsync((string?)null);
                    break;
                case "settings":
                    if (AppLaunchOptions.SettingsFromChat)
                    {
                        // 从一条任务进设置：页头应该出现「返回…」的面包屑
                        viewModel.LoadDemoSidebar();
                        viewModel.LoadDemoChat();
                    }

                    await viewModel.OpenSettingsAsync();
                    if (AppLaunchOptions.SettingsSystem && viewModel.CurrentPage is SettingsViewModel systemPage)
                    {
                        systemPage.SelectedSection = "system";
                    }

                    if (AppLaunchOptions.TestConnection && viewModel.CurrentPage is SettingsViewModel settingsPage)
                    {
                        await settingsPage.TestConnectionCommand.ExecuteAsync(null);
                    }

                    if (AppLaunchOptions.SettingsInvalid && viewModel.CurrentPage is SettingsViewModel invalidPage)
                    {
                        // 摆出两个填错的值：字段下面该出红字，保存该被拦下
                        invalidPage.TemperatureText = "2.6";
                        invalidPage.MaxTokensText = "四万";
                        Console.WriteLine($"[settings-invalid] 错误={invalidPage.HasFieldErrors} 保存可点={invalidPage.CanSave}");
                    }

                    break;
                case "preview" when !string.IsNullOrWhiteSpace(AppLaunchOptions.PreviewPath):
                {
                    var target = Path.GetFullPath(AppLaunchOptions.PreviewPath);
                    var text = await DocumentRead.ReadAsync(target, Ui.PreviewMaxChars, CancellationToken.None);
                    captureWindow = Ui.CreateDocumentWindow(target, text);
                    captureWindow.Show(window);
                    break;
                }
                case "tools":
                    if (AppLaunchOptions.SettingsFromChat)
                    {
                        viewModel.LoadDemoSidebar();
                        viewModel.LoadDemoChat();
                    }

                    viewModel.OpenTools();
                    break;
                case "mcp":
                    if (AppLaunchOptions.SettingsFromChat)
                    {
                        viewModel.LoadDemoSidebar();
                        viewModel.LoadDemoChat();
                    }

                    if (AppLaunchOptions.McpDelete)
                    {
                        // mcp.json 在「工作区/.pi」下：先把演示工作区摆出来，卡片才有内容可删
                        viewModel.LoadDemoSidebar();
                    }

                    viewModel.OpenMcp();
                    if (AppLaunchOptions.OpenMcpImport && viewModel.CurrentPage is McpViewModel mcp)
                    {
                        mcp.ShowImport();
                        mcp.FillExample();
                    }

                    if (AppLaunchOptions.McpDelete
                        && viewModel.CurrentPage is McpViewModel mcpPage
                        && mcpPage.Servers.FirstOrDefault() is { } card)
                    {
                        // 删除第一步：卡片翻成「确认删除」，不是一键就没
                        card.StartDeleteCommand.Execute(null);
                    }
                    break;
                case "plugins":
                    if (AppLaunchOptions.SettingsFromChat)
                    {
                        viewModel.LoadDemoSidebar();
                        viewModel.LoadDemoChat();
                    }

                    viewModel.OpenPlugins();
                    if (viewModel.CurrentPage is PluginsViewModel pluginsPage)
                    {
                        if (!string.IsNullOrWhiteSpace(AppLaunchOptions.PluginSearch))
                        {
                            pluginsPage.SearchText = AppLaunchOptions.PluginSearch;
                            await pluginsPage.SearchCommand.ExecuteAsync(null);
                        }

                        if (!string.IsNullOrWhiteSpace(AppLaunchOptions.PluginInstall))
                        {
                            // 真装：走的是和点「安装」完全同一条命令
                            pluginsPage.ManualSource = AppLaunchOptions.PluginInstall;
                            await pluginsPage.InstallManualCommand.ExecuteAsync(null);
                        }

                        if (AppLaunchOptions.PluginManual)
                        {
                            pluginsPage.ShowManual();
                        }

                        if (AppLaunchOptions.PluginCheckUpdates)
                        {
                            await pluginsPage.CheckUpdatesCommand.ExecuteAsync(null);
                        }
                    }
                    break;
                case "projects":
                case "experts":
                case "scheduled":
                case "library":
                case "more":
                    viewModel.LoadDemoSidebar();
                    switch (AppLaunchOptions.Page)
                    {
                        case "projects": viewModel.OpenWorkbenchSection(WorkbenchSection.Projects); break;
                        case "experts": viewModel.OpenWorkbenchSection(WorkbenchSection.Experts); break;
                        case "scheduled": viewModel.OpenWorkbenchSection(WorkbenchSection.Scheduled); break;
                        case "library": viewModel.OpenWorkbenchSection(WorkbenchSection.Library); break;
                        default: viewModel.OpenWorkbenchSection(WorkbenchSection.More); break;
                    }

                    // 存档是构造函数里异步读的，截图要等它落地；顺便摆一个真实表单/模板态。
                    await viewModel.WorkbenchReady;
                    if (AppLaunchOptions.WorkbenchDemo && viewModel.CurrentPage is WorkbenchViewModel page)
                    {
                        page.ShowTaskForm = true;
                        page.TaskName = "每日简报";
                        page.TaskPrompt = "帮我汇总工作区里最近一天新增或改动的文件，列成一份简短的日报。";
                        page.ShowProjectForm = true;
                        page.NewProjectName = "Q4 预算";
                        page.NewProjectDescription = "季度预算与归档";
                    }
                    break;
            }

            // 验收用：首页的类别切换与模板灰字预览（不需要真实鼠标悬停）。
            if (viewModel.CurrentPage is HomeViewModel home
                && (AppLaunchOptions.HomePreview || !string.IsNullOrWhiteSpace(AppLaunchOptions.HomeCategory)))
            {
                if (!string.IsNullOrWhiteSpace(AppLaunchOptions.HomeCategory))
                {
                    var category = home.Categories.FirstOrDefault(
                        item => item.Key == AppLaunchOptions.HomeCategory);
                    if (category is not null)
                    {
                        home.SelectCategoryCommand.Execute(category);
                    }
                }

                if (AppLaunchOptions.HomePreview && home.Cards.FirstOrDefault() is { } card)
                {
                    home.PreviewCard(card);
                }
            }

            // 验收用：单独打开结果区的「全部文件」页（没有产物时也能打开）
            if (AppLaunchOptions.ResultsFilesTab
                && viewModel.CurrentPage is ChatViewModel resultsChat
                && !resultsChat.ShowArtifactPanel)
            {
                resultsChat.ToggleArtifactPanelCommand.Execute(null);
                resultsChat.ShowResultsTabCommand.Execute("files");
            }

            // 验收用：结果区四页任意一页（overview / artifacts / files / changes）
            if (!string.IsNullOrWhiteSpace(AppLaunchOptions.ResultsTab)
                && viewModel.CurrentPage is ChatViewModel tabChat)
            {
                if (!tabChat.ShowArtifactPanel)
                {
                    tabChat.ToggleArtifactPanelCommand.Execute(null);
                }

                tabChat.ShowResultsTabCommand.Execute(AppLaunchOptions.ResultsTab);
            }

            // 验收用：从对话进设置再「返回」，看落回哪里、那条任务还在不在。
            if (AppLaunchOptions.VerifyBack)
            {
                if (viewModel.CurrentPage is not ChatViewModel)
                {
                    viewModel.LoadDemoSidebar();
                    viewModel.LoadDemoChat();
                }

                var returnTarget = viewModel.CurrentPage;
                var before = (viewModel.CurrentPage as ChatViewModel)?.Title ?? "(无)";
                await viewModel.OpenSettingsAsync();
                var entered = viewModel.CurrentPage is SettingsViewModel;
                var hintInSettings = viewModel.ReturnHint;

                viewModel.GoBack();

                var page = viewModel.CurrentPage;
                Console.WriteLine(
                    $"[verify-back] 原任务：{before} / 进设置：{entered} / 设置里返回提示：{hintInSettings}"
                    + $" / 返回后：{page?.GetType().Name}"
                    + $" / 任务：{(page as ChatViewModel)?.Title ?? "(无)"}"
                    + $" / 同一实例：{ReferenceEquals(page, returnTarget)}");
            }

            // 验收用：保存一轮之后，侧栏那一行的对象还该是同一个（N8）
            if (AppLaunchOptions.VerifySidebar)
            {
                viewModel.LoadDemoSidebar();
                viewModel.LoadDemoChat();

                if (viewModel.CurrentPage is ChatViewModel current)
                {
                    var flat = viewModel.SessionGroups.SelectMany(group => group.Items).ToList();
                    var item = flat.First(candidate => candidate.Id == current.Session.Id);
                    var witness = flat.First(candidate => candidate.Id != current.Session.Id);

                    current.Session.Title = "整理电脑配置清单（改过名）";
                    current.Session.UpdatedAt = DateTimeOffset.Now;
                    await viewModel.SaveSessionAsync(current.Session);

                    var after = viewModel.SessionGroups.SelectMany(group => group.Items)
                        .First(candidate => candidate.Id == current.Session.Id);
                    var witnessAfter = viewModel.SessionGroups.SelectMany(group => group.Items)
                        .First(candidate => candidate.Id == witness.Id);

                    var workspaceRow = viewModel.Workspaces
                        .SelectMany(workspace => workspace.Sessions)
                        .FirstOrDefault(row => row.Id == current.Session.Id);

                    Console.WriteLine(
                        $"[verify-sidebar] 同一行对象={ReferenceEquals(item, after)}"
                        + $" 标题={after.Title} 见证行未换={ReferenceEquals(witness, witnessAfter)}"
                        + $" 位于第一组第 {viewModel.SessionGroups[0].Items.IndexOf(after) + 1} 行"
                        + $" 空间那一行也同步={workspaceRow?.Title == after.Title}");

                    // 跨天：改到昨天，应该整行搬到「昨天」组，对象还是同一个
                    current.Session.UpdatedAt = DateTimeOffset.Now.AddDays(-1);
                    await viewModel.SaveSessionAsync(current.Session);

                    var movedGroup = viewModel.SessionGroups
                        .FirstOrDefault(group => group.Items.Any(row => row.Id == current.Session.Id));
                    var moved = movedGroup?.Items.First(row => row.Id == current.Session.Id);

                    Console.WriteLine(
                        $"[verify-sidebar] 跨天落组={movedGroup?.Header ?? "(丢了)"}"
                        + $" 同一行对象={ReferenceEquals(item, moved)}");
                }
            }

            // 验收用：会话卡在审批上并切到后台，标题还认不认得出「等你确认」
            if (AppLaunchOptions.VerifyApprovalBackground)
            {
                viewModel.LoadDemoSidebar();
                viewModel.LoadDemoChat();

                if (viewModel.CurrentPage is ChatViewModel waiting)
                {
                    waiting.IsBusy = true;
                    waiting.PendingApprovalText = "执行命令 dotnet build";
                    var onCurrent = viewModel.WindowTitle;

                    await viewModel.NewTaskCommand.ExecuteAsync(null);

                    var behind = viewModel.WindowTitle;

                    // 再造一条「正在执行」：标题要把两件事并排写出来，不能只显示一个
                    string combined;
                    if (viewModel.CurrentPage is ChatViewModel runner)
                    {
                        runner.IsBusy = true;
                        combined = viewModel.WindowTitle;
                        runner.IsBusy = false;
                    }
                    else
                    {
                        combined = "(没拿到当前页)";
                    }

                    Console.WriteLine(
                        $"[verify-approval-bg] 当前页='{onCurrent}'"
                        + $" 切走后='{behind}'"
                        + $" 后台审批数={viewModel.PendingApprovalCount}"
                        + $" 并列='{combined}'");
                }
            }

            // 验收用：MCP 删除三步，逐步比对 mcp.json 的原文
            if (AppLaunchOptions.VerifyMcp)
            {
                viewModel.LoadDemoSidebar();
                viewModel.OpenMcp();

                if (viewModel.CurrentPage is McpViewModel page && page.Servers.FirstOrDefault() is { } server)
                {
                    var config = Path.Combine(viewModel.Settings.WorkspacePath, ".pi", "mcp.json");

                    var before = File.Exists(config) ? File.ReadAllText(config) : string.Empty;
                    server.StartDeleteCommand.Execute(null);
                    var afterConfirm = File.Exists(config) ? File.ReadAllText(config) : string.Empty;

                    page.RemoveCommand.Execute(server);
                    var afterRemove = File.Exists(config) ? File.ReadAllText(config) : string.Empty;

                    page.UndoRemoveCommand.Execute(null);
                    var afterUndo = File.Exists(config) ? File.ReadAllText(config) : string.Empty;

                    Console.WriteLine(
                        $"[verify-mcp] 确认态未写盘={afterConfirm == before}"
                        + $" 删除生效={!afterRemove.Contains(server.Name)}"
                        + $" 撤销还原={afterUndo == before}");
                }
            }

            // 验收用：置顶一次、取消一次，看分组顺序和磁盘上的 pinned
            if (AppLaunchOptions.VerifyPin)
            {
                if (viewModel.CurrentPage is not ChatViewModel)
                {
                    viewModel.LoadDemoSidebar();
                    viewModel.LoadDemoChat();
                }

                string Describe() => string.Join(
                    " | ",
                    viewModel.SessionGroups.Select(group => $"{group.Header}:{group.Items.Count}"));

                const string target = "demo-2";
                await viewModel.TogglePinAsync(target);
                Console.WriteLine($"[verify-pin] 置顶后 {Describe()}");

                await viewModel.TogglePinAsync(target);
                Console.WriteLine($"[verify-pin] 取消后 {Describe()}");
            }

            // 验收用：滚过一段再删任务，看存档会不会被 Dispose 写回来
            if (AppLaunchOptions.VerifyDelete)
            {
                if (viewModel.CurrentPage is not ChatViewModel)
                {
                    viewModel.LoadDemoSidebar();
                    viewModel.LoadDemoChat();
                }

                if (viewModel.CurrentPage is ChatViewModel target)
                {
                    var id = target.Session.Id;
                    target.ReportReadingRatio(0.4);
                    await viewModel.DeleteSessionAsync(id);

                    var file = Path.Combine(AppPaths.Sessions, id + ".json");
                    Console.WriteLine(
                        $"[verify-delete] id={id} 页面={viewModel.CurrentPage?.GetType().Name}"
                        + $" 存档还在={File.Exists(file)}");
                }
            }

            if (!string.IsNullOrWhiteSpace(AppLaunchOptions.RunPrompt))
            {
                await viewModel.StartNewChatAsync(AppLaunchOptions.RunPrompt);
            }

            // 验收用：真点一遍「换工作区 → 不使用工作空间 → 新建任务」。
            if (AppLaunchOptions.VerifyWorkspaceFlow)
            {
                await RunWorkspaceFlowAsync(viewModel);
            }

            // 验收用：真点一遍「加一套模型 → 设为当前 → 保存 → 重新读盘 → 切换 → 删除」
            if (AppLaunchOptions.VerifyModels)
            {
                await RunModelsFlowAsync(viewModel);
            }

            if (!string.IsNullOrWhiteSpace(AppLaunchOptions.ComposerText))
            {
                ActiveComposer().Text = AppLaunchOptions.ComposerText;
                ActiveComposer().RequestFocus();
            }

            if (!string.IsNullOrWhiteSpace(AppLaunchOptions.ComposerMention))
            {
                await ActiveComposer().ReferenceByNameAsync(AppLaunchOptions.ComposerMention);
            }

            if (AppLaunchOptions.PressEnter)
                await ActiveComposer().SendCommand.ExecuteAsync(null);
            }

            if (AppLaunchOptions.PressEscape && viewModel.CurrentPage is ChatViewModel chat)
            {
                if (chat.IsSearchOpen)
                {
                    chat.CloseSearchCommand.Execute(null);
                }
            }

            if (AppLaunchOptions.FontScale is double scale)
            {
                viewModel.SetFontScale(scale, persist: false);
            }

            if (AppLaunchOptions.ConfirmFullAccessDialog)
            {
                shell.ShowOverlay("切换到完全访问？", Text("完全访问允许工具在工作空间之外读写文件和执行命令。仅在你信任当前任务时启用。", "white-space:normal;"),
                    Action("取消", shell.DismissOverlay),
                    Action("设为完全访问", async () => { shell.DismissOverlay(); await ActiveComposer().SetPermissionAsync(PermissionMode.FullAccess); }, AwA.Arc.ButtonVariant.Danger));
            }

            if (AppLaunchOptions.ShowShortcuts) shell.ShowShortcuts();
            if (AppLaunchOptions.ShowWorkspacePicker) shell.ShowWorkspacePicker(AppLaunchOptions.WorkspacePickerQuery, AppLaunchOptions.WorkspacePickerCreate);
            if (AppLaunchOptions.RunningDialog)
            {
                shell.ShowOverlay("还有任务在运行", Text("2 个任务还没完成。退出会停止运行并保存已有对话。", "white-space:normal;"),
                    Action("继续运行", shell.DismissOverlay), Action("停止并退出", () => { viewModel.StopAllRuns(); desktop.Shutdown(0); }, AwA.Arc.ButtonVariant.Danger));
            }
            if (AppLaunchOptions.ShowRetryConfirm)
            {
                shell.ShowOverlay("从这里重跑？", Text("会先删掉这条提问之后的 17 轮对话，再重新回答。删掉的内容不能恢复。", "white-space:normal;"),
                    Action("取消", shell.DismissOverlay), Action("重跑并删除", shell.DismissOverlay, AwA.Arc.ButtonVariant.Danger));
            }
            if (AppLaunchOptions.ShowTooltips)
            {
                shell.ShowTooltips();
            }

            if (AppLaunchOptions.DropProbePaths.Count > 0)
            {
                var drop = await ActiveComposer().AcceptDropAsync(AppLaunchOptions.DropProbePaths, null);
                Console.WriteLine($"[drop-probe] {drop}");
            }

            var probeComposer = AppLaunchOptions.OpenWorkspaceFlyout || AppLaunchOptions.ModelFlyout
                || AppLaunchOptions.WorkStyleFlyout || AppLaunchOptions.ComposerDrop || AppLaunchOptions.VerifyFlyoutDismiss;
            if (probeComposer) await Task.Delay(250); // Popup anchors exist only after layout commits.
            var composer = shell.ActiveComposer;
            if (AppLaunchOptions.VerifyFlyoutDismiss && composer is null)
            {
                Console.Error.WriteLine("[verify-flyout-dismiss] no active composer");
                desktop.Shutdown(3);
                return;
            }
            if (AppLaunchOptions.OpenWorkspaceFlyout) composer?.ShowAutomationMenu("workspace");
            if (AppLaunchOptions.ModelFlyout) composer?.ShowAutomationMenu("model");
            if (AppLaunchOptions.WorkStyleFlyout) composer?.ShowAutomationMenu("workstyle");
            if (AppLaunchOptions.ComposerDrop) composer?.ShowDropPreview();

            if (AppLaunchOptions.VerifyFlyoutDismiss && composer is not null)
            {
                composer.ShowAutomationMenu("permission");
                await Task.Delay(250);
                var opened = composer.IsAutomationMenuOpen;
                DispatchPointerClick(window, 285, 21);
                await Task.Delay(160);
                var byPointer = !composer.IsAutomationMenuOpen;
                composer.ShowAutomationMenu("permission");
                await Task.Delay(250);
                DispatchKey(window, PhysicalKey.Escape, "Escape");
                await Task.Delay(160);
                var byEscape = !composer.IsAutomationMenuOpen;
                Console.WriteLine($"[verify-flyout-dismiss] opened={opened} dismissedByPointer={byPointer} dismissedByEscape={byEscape}");
                desktop.Shutdown(opened && byPointer && byEscape ? 0 : 3);
                return;
            }

            if (string.IsNullOrWhiteSpace(AppLaunchOptions.ScreenshotPath))
            {
                return;
            }

            var waitingForRun = !string.IsNullOrWhiteSpace(AppLaunchOptions.RunPrompt) || AppLaunchOptions.PressEnter;

            // MCP 页的探测是真实起进程（本机已缓存的 npx 约 6 秒），
            // 按普通页面等 1.6 秒只会截到「检测中…」。
            var waitingForMcpProbe = string.Equals(AppLaunchOptions.Page, "mcp", StringComparison.OrdinalIgnoreCase);

            // 插件页第一屏要等 npm 市场回来，否则截到的是「正在查 npm…」。
            var waitingForPluginMarket = string.Equals(AppLaunchOptions.Page, "plugins", StringComparison.OrdinalIgnoreCase);

            // 技能页的「插件工具」要真加载一次扩展（TS 转译实测 ~7 秒），普通 1.6 秒截到的是「正在读…」。
            var waitingForPluginTools = string.Equals(AppLaunchOptions.Page, "tools", StringComparison.OrdinalIgnoreCase);
            var wait = AppLaunchOptions.WaitMs ?? (waitingForRun ? 4500
                : waitingForMcpProbe ? 9000
                : waitingForPluginMarket ? 5000
                : waitingForPluginTools ? 11000
                : 1600);
            await Task.Delay(wait);

            // 市场结果是异步回来的，确认态要等它落地之后再翻，否则 FirstOrDefault 拿到空序列。
            if (AppLaunchOptions.PluginConfirm
                && viewModel.CurrentPage is PluginsViewModel confirmPage
                && confirmPage.Market.FirstOrDefault() is { } marketItem)
            {
                marketItem.StartInstallCommand.Execute(null);
                await Task.Delay(200);
            }
            if ((AppLaunchOptions.ScrollToEnd || AppLaunchOptions.ScrollToTop) && captureWindow.Host?.Root.RootElement is { } root)
            {
                var scroll = Elements(root).Select(element => element.ScrollController)
                    .OfType<ScrollController>().OrderByDescending(item => item.ViewportSize.Height).FirstOrDefault();
                if (scroll is not null)
                {
                    scroll.JumpTo(0, AppLaunchOptions.ScrollToEnd ? scroll.MaxOffset.Y : 0);
                    await Task.Delay(160);
                }
            }

            var output = Path.GetFullPath(AppLaunchOptions.ScreenshotPath);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            using var screenshot = captureWindow.Host?.CaptureSnapshot(1)
                ?? throw new InvalidOperationException("未能捕获窗口画面。");
            PngCodec.Save(screenshot, output);
            desktop.Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            if (!string.IsNullOrWhiteSpace(AppLaunchOptions.ScreenshotPath))
            {
                desktop.Shutdown(1);
            }
        }

        ComposerViewModel ActiveComposer() => viewModel.CurrentPage is ChatViewModel active ? active.Composer : viewModel.Home.Composer;
    }

    private static IEnumerable<Element> Elements(Element root)
    {
        yield return root;
        foreach (var child in root.ElementChildren)
        {
            foreach (var element in Elements(child))
            {
                yield return element;
            }
        }
    }

    private static void DispatchPointerClick(Window window, int x, int y)
    {
        var input = window.Host?.Root.Input;
        if (input is null) return;
        var p = new AwAUI.Point(x, y);
        input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, p,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
        input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, p,
            PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero));
    }

    internal static void DispatchKey(Window window, PhysicalKey physicalKey, string key)
    {
        var input = window.Host?.Root.Input;
        if (input is null) return;
        input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, physicalKey, KeyModifiers.None, false, 0, TimeSpan.Zero), key);
        input.DispatchKey(new RawKeyEvent(RawKeyEventType.Up, physicalKey, KeyModifiers.None, false, 0, TimeSpan.Zero), key);
    }

    /// <summary>
    /// 验收「不使用工作空间」和「新建任务默认不带工作区」：走界面上的命令，不直接改设置。
    /// 最后故意从后台线程存一次设置——SaveAsync 内部全是 ConfigureAwait(false)，
    /// Changed 就是从那个线程上抛出来的，界面上崩的正是这一下。
    /// </summary>
    private static async Task RunWorkspaceFlowAsync(MainWindowViewModel viewModel)
    {
        var workspace = Path.Combine(AppPaths.Root, "verify-workspace");
        Directory.CreateDirectory(workspace);

        await viewModel.SelectWorkspaceAsync(workspace);
        Console.WriteLine($"[verify] 选好工作区：'{viewModel.Settings.WorkspacePath}'");
        Console.WriteLine($"[verify] 输入框显示：'{viewModel.Home.Composer.WorkspaceLabel}'");

        await viewModel.NewTaskCommand.ExecuteAsync(null);
        var chat = viewModel.CurrentPage as ChatViewModel;
        Console.WriteLine($"[verify] 新建任务带的工作区：'{chat?.Session.WorkspacePath}'");
        Console.WriteLine($"[verify] 新任务输入框显示：'{chat?.Composer.WorkspaceLabel}'");

        // 新任务还没开口就挑一个空间：这条任务得当场用上，不能等下一次新建
        await viewModel.SelectWorkspaceAsync(workspace);
        await Task.Delay(200);
        Console.WriteLine($"[verify] 挑完空间，任务用的目录：'{chat?.Session.WorkspacePath}'");

        var picker = new WorkspacePickerViewModel(viewModel);
        await picker.ClearWorkspaceCommand.ExecuteAsync(null);
        await Task.Delay(200);
        Console.WriteLine($"[verify] 不使用工作空间后：设置='{viewModel.Settings.WorkspacePath}' 任务='{chat?.Session.WorkspacePath}'");
        Console.WriteLine($"[verify] 输入框显示：'{chat?.Composer.WorkspaceLabel}' / 标题栏：'{chat?.HeaderSubtitle}'");

        // 设置变更事件是从保存所在的线程上抛的。从后台线程再存一次设置，
        // 界面（Models、SendCommand 的 CanExecuteChanged）能不能扛住，就看这一下。
        await Task.Run(() => viewModel.SettingsProvider.SaveAsync(viewModel.Settings));
        await Task.Delay(300);
        Console.WriteLine("[verify] 后台线程存设置：没抛异常");
    }

    /// <summary>
    /// 多模型配置的端到端验收：全部走设置页和输入框上的命令，最后重新建一个
    /// <see cref="JsonSettingsProvider"/> 从磁盘读回来，确认存进去的真是刚才那份。
    /// </summary>
    private static async Task RunModelsFlowAsync(MainWindowViewModel viewModel)
    {
        if (viewModel.CurrentPage is not SettingsViewModel settings)
        {
            await viewModel.OpenSettingsAsync();
            settings = (SettingsViewModel)viewModel.CurrentPage!;
        }

        Console.WriteLine(
            $"[verify-models] 进来 {settings.Profiles.Count} 套，当前='{settings.SelectedProfile?.DisplayName}'"
            + $" active={settings.Settings.ActiveModelId}");

        settings.AddProfileCommand.Execute(null);
        var added = settings.SelectedProfile!;
        added.Name = "本地 Ollama";
        added.BaseUrl = "http://localhost:11434/v1";
        added.ApiKey = "ollama";
        added.ModelId = "qwen3.8:27b";
        added.SetProtocolCommand.Execute("chat");
        settings.UseSelectedProfileCommand.Execute(null);

        Console.WriteLine(
            $"[verify-models] 加完：{string.Join(" / ", settings.Profiles.Select(item => item.DisplayName))}"
            + $"，当前='{added.DisplayName}'，未保存={settings.HasUnsavedChanges}");

        await settings.SaveCommand.ExecuteAsync(null);
        Console.WriteLine($"[verify-models] 保存完成，提示='{settings.SavedText}'");

        // 重新读盘：界面上的列表不算数，磁盘上那份才算
        var reloaded = new JsonSettingsProvider();
        await reloaded.LoadAsync();
        var current = reloaded.Current;
        Console.WriteLine(
            $"[verify-models] 读盘 {current.Models.Count} 套，当前='{current.ActiveModel?.DisplayName}'"
            + $" model={current.Model} url={current.BaseUrl} key={(current.ApiKey.Length > 0 ? "有" : "空")}");
        Console.WriteLine(
            $"[verify-models] 输入框可选：{string.Join(" / ", viewModel.Runtime.Models.Select(item => item.Name))}");
        Console.WriteLine($"[verify-models] 胶囊：'{viewModel.Home.Composer.ModelLabel}'");

        // 从输入框切回第一套：切换要连带地址/Key/协议一起换
        var first = current.Models[0];
        await viewModel.Home.Composer.SetModelAsync(first.Id);
        Console.WriteLine(
            $"[verify-models] 切回 '{first.DisplayName}'：胶囊='{viewModel.Home.Composer.ModelLabel}'"
            + $" model={viewModel.Settings.Model} url={viewModel.Settings.BaseUrl}"
            + $" protocol={viewModel.Settings.EffectiveProtocol}");

        // 删掉刚加的那套，再存一次
        await viewModel.OpenSettingsAsync();
        settings = (SettingsViewModel)viewModel.CurrentPage!;
        var target = settings.Profiles.FirstOrDefault(item => item.DisplayName == "本地 Ollama");
        if (target is not null)
        {
            settings.SelectedProfile = target;
            settings.DeleteSelectedProfileCommand.Execute(null);
            await settings.SaveCommand.ExecuteAsync(null);
        }

        var afterDelete = new JsonSettingsProvider();
        await afterDelete.LoadAsync();
        Console.WriteLine(
            $"[verify-models] 删完读盘 {afterDelete.Current.Models.Count} 套，当前='{afterDelete.Current.ActiveModel?.DisplayName}'"
            + $"，输入框={string.Join(" / ", viewModel.Runtime.Models.Select(item => item.Name))}");
    }
}
