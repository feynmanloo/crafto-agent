# Crafto

Windows x64 / macOS arm64 桌面 AI 助理。Agent 循环用 [pi.net](https://github.com/AIDotNet/pi.net) 的 **Pi.CodingAgent**，
界面用 [AwAUI](https://awaui.com/) 和 AwA.Arc，交互参考 WorkBuddy：左侧任务与空间，
中间对话，右侧结果区，输入框里带模型、权限、模式和工作区选择；首页按场景与类别切换提示词模板。

![首页](docs/images/home.png)

## 现在能做什么

- **照 WorkBuddy 的三区骨架**：左侧任务与空间、中间对话、右侧「结果区」。结果区四栏——
  「概览」看工作区与本次任务、「产物」看改过什么、「全部文件」是工作区目录树（顶层 + 一层，
  可预览 / 打开 / 定位）、「变更」把所有逐行差异摊成一条连续的 diff；入口在顶栏常驻，
  没改过文件也能打开看目录，输入框跟着收进中间那一栏，不横跨到结果区下面。
- **侧栏**：助理 / 工作台 / 技能 / MCP / 插件五项。项目、专家、定时任务、资料库、设置与关于
  是「工作台」这一个页面里的五个分区，由页内 tab 切换，侧栏不再重复铺一遍；每一项都是真页面：
  - **项目**：按工作空间归类，显示任务数，可「在此新建任务」/ 打开 / 定位目录。
  - **专家**：6 套内置办公角色（周报、纪要、数据分析、校对、汇报提纲、深度研究）+ 自定义，
    选中的专家指令会注入之后每一轮提问。
  - **定时任务**：本地调度器每 30 秒轮询，到点以配置的工作区新建任务并立即发送；单次 / 每天 /
    每周（可多选星期）/ 每月（可多选日期）、有效期、模板预填、「从任务新建」、试跑一次、
    启停、删除，以及「运行记录」页。每条任务可挂**项目**、指定**专用模型 / 专家 / 权限档位**
    （由 `RunSettingsOverride` 派生设置副本，不动全局选择）、选择**结果推送**（系统提醒 /
    写入工作区结果文件 / 不推送）；「设置与关于」分区可开启开机自启。
  - **资料库**：登记本机文件 / 文件夹，可预览、打开、定位，或「引用到任务」——走和 @、拖放
    完全同一条「发送时才读正文」的链路；移除不删磁盘文件。
  - **设置与关于**：设置 / 数据目录 / 诊断信息直达 + 完整快捷键表。
- **首页按场景与类别挑模板**（WorkBuddy 的欢迎页）：日常办公 / 代码开发 / 设计创意三个场景标签
  各换一套模板，再按「文档处理 / 数据分析 / 幻灯片 / 深度研究 / 文件整理」切换下面四张卡片；
  **悬停卡片会在输入框里用灰字预览整段提示词**（只是预览，不进草稿、不会被发出去），点卡片填入、
  点右上角 ↗ 直接开始。「幻灯片」一栏会写明产出的是汇报大纲与讲稿（docx），不生成 pptx。
- **模式真的会改行为**：输入框下面「执行 / 计划 / 仅问答」三态（WorkBuddy 的 Craft / Plan / Ask），
  选「计划」先出分步计划等确认、选「仅问答」只读不动手，由 `PromptComposer` 作为一条
  system-reminder 注入这一轮提问；和「场景」是两件事，也不是只换高亮的假开关。
- **流式对话**：DeepSeek / OpenAI / Anthropic / 任意 OpenAI 兼容端点（Ollama、LM Studio、vLLM、One-API）。
- **真的会动手**：自建 8 个日常办公 / 编码工具 + CodingAgent 内置的 read / grep / find / ls / edit。
- **三个市场**：技能页搜 [skills.sh](https://skills.sh) 一键装技能（交给官方 CLI 解析仓库里那层任意路径，
  再把整目录拷进技能目录）、MCP 页搜 ModelScope 的服务列表（不可用时退回抓 mcp.so 目录）、
  插件页搜 npm 上的 `pi-package`；三个管理页都改成选项卡，把「本机已有」和「市场里的」分开摆。
- **技能与 MCP**：工作区 `.pi/skills` 的 `SKILL.md` 按需加载，技能页可从文件夹或 zip 导入；
  `.pi/mcp.json` 的 MCP 服务端启动时连接。
- **@ 直接引用文件**：输入框打 `@` 按名字搜当前工作区的文件——文件名精确 > 前缀 > 包含 > 路径 > 字符子序列，
  自动跳过 `node_modules` / `.git` 这类目录；选中即引用，**发送时才读内容**，不用先把文件导入到哪里。
- **粘贴图片**：输入框里 Ctrl+V 直接贴图（截图也行），缩略图挂在输入框上方，和文字一起发；
  图片落在数据目录的 `images/` 下，会话 JSON 只记路径，存档不会被 base64 撑大。
- **拖进来就行**：文件/图片拖到窗口任意位置都能接住，不用先去找输入框；
  图片按图片加，其它文件走引用，文件夹和重复项各有提示。
- **长会话能自己压缩**：CodingAgent 的上下文压缩与自动重试，不必手动清空。
- **三档权限**：只读 / 工作区 / 完全访问；执行命令会在对话里弹授权卡。
- **工具过程可见**：每次调用压成一行（「执行命令：dotnet build」+ 耗时），点开才看参数和结果；
  连续十几次调用也只是一列短行，不会把对话淹掉。
- **改了什么看得见**：写过的文件右侧列成一张产物清单，显示新建 / 修改 / 删除、增删行数，
  点开是逐行差异（`+` 绿 `−` 红），能直接打开文件或在资源管理器里定位。导出会话时会一起带上。
  工具卡说的是过程，这里说的是结果——两者不混在一起。
- **文档在应用内就能看**：产物卡上点「预览」，docx / xlsx / pptx / pdf 的内容直接开窗显示——
  标题层级、表格、工作表、按页正文都在。是文字预览不是版式预览，窗口里写明了，
  要看排版还是点「打开原文件」。
- **真的产出办公文件**：`read_document` 读 docx / xlsx / pptx / pdf，表格和标题层级都还原成 Markdown；
  `write_document` 把 Markdown 写成 .docx / .xlsx，标题、项目符号、表格、代码块都落成真正的样式。
- **多步任务先给计划**：模型调 `update_plan` 列出步骤，对话里显示成清单，做到哪一步标到哪一步
  （打勾 / 时钟 / 空心方块）。方向不对，在第一步之前就能叫停。
- **提问发错了能改**：用户消息点「编辑」就地改，保存后截断其后几轮并重新回答——
  比重新开一条任务把上下文全丢掉划算。
- **跑完会叫你**：窗口不在前台时，一轮结束会闪任务栏并响一声，失败用警示音、成功用提示音；
  嫌吵可以在设置里静音，任务栏闪烁不受影响。
- **会话留在本机**：一个会话一个 JSON 文件，第一句话一发出就落盘（不用等回复跑完）。
  侧栏「任务」列全部任务、按今天 / 昨天 / 最近 7 天分组，「空间」只是按目录再归一次类——
  归了空间的任务在「任务」里照样看得见。
- **工作区一点就换**：输入框下面那条点开是「搜索 + 工作区列表」，当前那个打勾；
  新建工作空间、打开本地文件夹、不使用工作空间都在这一个浮层里，首页右上角是同一个。
  **新建任务默认是普通任务**，上一次选的空间不跟过来；还没发第一条时挑的空间当场生效，
  发过话就钉在那条任务上——中途换目录，前面引用过的文件就对不上了。
  普通任务的文件落在 `~/.crafto`（像 `.claude` / `.codex` 那样藏在用户目录里，
  第一次用到时才建），不再把整个用户目录当工作区。
- **窗口记着上次的样子**：位置、尺寸、侧栏宽度（可拖动分隔条）、界面缩放（90%–125%，Ctrl+滚轮 / Ctrl+0）
  和最后看的那条任务，关掉再开直接接上；设置里可选「启动时：首页 / 上次会话」。
- **时间与引用看得清**：跨天的消息之间插日期分隔，时间悬停给完整日期；
  引用文件是带大小、行数、截断状态的标签，点一下在资源管理器中定位。
- **快捷键有张表**：Ctrl+/ 打开；Ctrl+N 新建任务、Ctrl+K 搜任务、Ctrl+F 会话内查找；
  审批卡支持 Ctrl+Enter 允许一次、Ctrl+Shift+Enter 本会话允许、Esc 拒绝。
- **Markdown**：标题、列表、表格、行内代码、代码块高亮。
- **语音输入**：NAudio 录音 + `/audio/transcriptions` 转写（端点需支持）。
- **技能页**：分「技能 / 技能市场」两栏——已装的卡片式浏览、按分类筛选、关键词搜索，
  开关与文件夹 / zip 导入都持久化；市场搜 skills.sh（列表没有描述，逐条从详情页的
  `<meta name="description">` 补）；插件注册的工具在技能页下方单独列一段，可逐个关掉。
- **MCP 页**：分「服务端 / 市场」两栏。服务端列出 `mcp.json` 里的配置，并**真的起一次进程握手**——
  已连接会给出工具数，起不来会给出原因（Windows 上 `npx` 少了 `cmd /c` 包装在这里就能看见），每张卡可重试。
  整段粘贴标准 JSON（`mcpServers` / VS Code 的 `servers` 写法）就能一次导入多个，也能从现成的
  `mcp.json` 文件读进来；只加一个 stdio 服务端时用表单。市场走 ModelScope 的 MCP 服务接口，
  接口不可用时退回抓 mcp.so 的目录页。
- **插件市场**：装的是 pi 自己的包——一个包可以同时带扩展、技能、提示词和主题。搜 npm 上的
  `pi-package`（和 pi 官方 gallery 同一份来源，分页加载），也可以手动填包名 / `npm:` 版本 / `git:` 地址 /
  本地目录；装用户级还是当前工作区（项目级）由页面上的开关决定。已装的能**停用**（包留在 `settings.json`，
  pi 不再加载它的资源）、能**检查更新并升级**、能一键卸载；扩展目录里手工放的 `.ts` / `.js` / `.dll`
  也一并列出。pi.net 的进程内 JS 宿主（1.4.5 引入，当前依赖 1.12.1）直接加载 TypeScript 扩展，
  不用先编译成程序集。
  插件注册的工具会进会话，并在「技能」页单独列出来、可以逐个关掉；它们没有本地元数据，按「会改本机」对待——
  只读模式不执行，其它模式逐次确认（和 MCP 工具同一套策略）。
  安装走本机 npm，默认源是 `registry.npmmirror.com`（设置 → 系统设置里可改）；npm/git 子进程会隐藏控制台窗口，
  并且不再继承指向本机的代理端口——从别的宿主进程继承来的临时代理经常已经关了，npm 会一直重试到看起来「卡死」。
- **导出会话**：对话页右上角一键存成 Markdown，工具调用、失败轮次、引用文件都在里面。

| 会话 | 设置 |
| --- | --- |
| ![会话](docs/images/chat.png) | ![设置](docs/images/settings.png) |

![技能](docs/images/tools.png)

![插件](docs/images/plugins.png)

![插件手动安装](docs/images/plugin-manual.png)

## 两个核心框架

界面由 **AwAUI + AwA.Arc** 实现，Agent 循环使用 **pi.net**。

| 层 | 框架 | 引用包 | 版本 |
| --- | --- | --- | --- |
| UI 框架 | [AwAUI](https://awaui.com/llms.txt) + [AwA.Arc](https://www.nuget.org/packages/AwAUI.Arc.Primitives) | `AwAUI.Desktop.App`、`AwAUI.Arc.Primitives`、`AwAUI.Arc.Fonts`、`AwAUI.Arc.Markdown`、`AwAUI.Arc.Highlighting` | 0.3.16 / 0.3.7 |
| Agent 框架 | [pi.net](https://github.com/AIDotNet/pi.net)（Pi 的 .NET 移植） | `Pi.CodingAgent` / `Pi.Agent`（传递引入 `Pi.Ai` / `Pi.Mcp` 等） | 1.12.1 |

- **AwAUI 负责窗口和布局，AwA.Arc 提供控件、主题、图标、字体、Markdown 与代码高亮**。桌面入口在
  `src/Crafto.Desktop/Program.cs`，组件在 `src/Crafto.UI/AwaViews/`，使用强类型 C# 而不是 XAML。
- **pi.net 负责 Agent**：`Sdk.CreateAgentSessionAsync` 装配出 `AgentSession`，技能、MCP、
  上下文压缩、自动重试都由它带着；模型出入仍由本项目自己的 provider 设置决定，
  通过 `ProviderConfigInput.StreamSimple` 直连 `Pi.Ai` 的流式实现，不读 `~/.pi/agent/auth.json`。
- **权限没有让给框架**：CodingAgent 的 `BeforeToolCall` 只服务扩展的 `tool_call` 事件，
  本项目在它外面串了一层三档权限与授权卡片（`PiAgentRuntime.InstallPermissionHook`）。
  只读模式下连 `edit` 都不会出现在工具集里。
- **两边只在一个地方碰面**：`Crafto.Desktop` 这个组合根。`UI` 不引用 `Pi.*`，
  `Agent` 不引用桌面 UI 框架。

包来自 NuGet，不依赖本地参考仓库。旧 Avalonia / TKCode.Arc 已从项目和运行时依赖中移除。
参阅[桌面 UI 迁移与依赖验收](docs/ui-framework-migration.md)。

## 其余技术栈

| 层 | 选型 | 版本 |
| --- | --- | --- |
| 运行时 | .NET | 11.0（`net11.0`，SDK 11.0.101） |
| MVVM | CommunityToolkit.Mvvm | 8.4.2 |
| 语音 | NAudio | 2.2.1 |
| 办公文档 | DocumentFormat.OpenXml / PdfPig | 3.5.1 / 0.1.16 |
| 测试 | xunit / Microsoft.NET.Test.Sdk | 2.9.3 / 18.11.0 |

## 快速开始

要求：安装 [`global.json`](global.json) 指定的 [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
（11.0.101，允许同一 11.0 系列的更新版）。桌面支持 Windows x64 和 macOS arm64；系统版本见
[.NET 11 支持的操作系统](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md)。
语音录制、开机自启、完成提示音和任务栏闪烁目前仅适用于 Windows。

在仓库根目录还原、构建并运行测试：

```bash
dotnet restore
dotnet build Crafto.slnx -c Release
dotnet test Crafto.slnx -c Release
```

从源码启动桌面应用：

```bash
dotnet run --project src/Crafto.Desktop
```

首次启动进入首页，点右上角「设置」或提示条里的「去设置」：

1. 进「模型设置」配一套：名称（可留空，留空就显示模型名）、Base URL、API Key、模型名；
2. 服务商预设只负责带默认值（DeepSeek / OpenAI / Anthropic / 自定义），协议按端点选
   Chat Completions / Responses / Anthropic Messages；
3. 需要多个渠道就点左边「+ 添加模型」继续加：每套有各自的地址、Key 和协议，互不影响；
4. 保存后，输入框下方那颗胶囊里随时切换当前模型。列表里只有你配过的那几套。

预设带出的默认值：

| 预设 | Base URL | 默认模型 | 协议 | 该厂商其它常用模型 |
| --- | --- | --- | --- | --- |
| DeepSeek | `https://api.deepseek.com/v1` | `deepseek-flash` | Chat Completions | `deepseek-v4-pro` |
| OpenAI | `https://api.openai.com/v1` | `gpt-6.1-sol` | Chat Completions | `gpt-6-astra`（需申请）、`gpt-6-luna` |
| Anthropic | `https://api.anthropic.com` | `claude-sonnet-5-5` | Anthropic Messages | `claude-opus-5-5`、`claude-haiku-5-5` |
| 自定义 | `http://localhost:11434/v1` | `qwen3.8:27b` | Chat Completions | `qwen3.8-flash`（云端 API 名） |

> 默认走「够用且便宜」的那一档：DeepSeek 用 Flash、Anthropic 用 Sonnet、本地用 27B。要更强就换成
> `deepseek-v4-pro` 或 `claude-opus-5-5`，Token 消耗也会跟着上去。
>
> 模型名填的是厂商 API 的 `model` 字段，不是 App 里的展示名，而且写法各家不一样：
> DeepSeek `deepseek-flash` 用连字符，Ollama 的 tag 用冒号（`qwen3.8:27b`），填错直接 404。
> 旧的 `deepseek-chat` / `deepseek-reasoner` 已于 2026-07-24 下线，`deepseek-v4-flash` 也已退役
> （请求会被转到 `deepseek-flash`，但别再写了）。
>
> 公司网关、代理这类自建端点选「自定义」：预设里的模型名只是该厂商的示例，
> App 不会替你猜端点上有哪些模型。旧版单套配置（settings.json 里的扁平 provider/apiKey/...）
> 会在首次启动时自动搬成一套模型，地址和预设对不上时标为「自定义」。

> 自定义端点必须是 OpenAI 兼容的 `/chat/completions`。本地 LLM 不再走 LLamaSharp，
> 用 Ollama / LM Studio 暴露一个兼容端点即可。

### 发布

下面是 Windows x64 的常规发布命令；macOS arm64 请看后面的 Native AOT。Windows 发布后运行产物目录中的
`Crafto.exe`，确认应用能打开首页；自包含版请另在未安装 .NET 的环境中确认启动。

框架依赖（体积小，要求目标机器装了 x64 .NET 11 Runtime 和 ASP.NET Core Runtime）：

```bash
dotnet publish src/Crafto.Desktop -c Release -r win-x64 --self-contained false -o dist/win-x64-framework
```

精简自包含 JIT（可选，完整分发输出目录，不需要另装 .NET）：

```bash
dotnet publish src/Crafto.Desktop -c Release -r win-x64 -p:CompactJit=true -o dist/win-x64-compact
python -I eng/verify-ui-dependencies.py --artifacts src/Crafto.Desktop/obj --artifacts dist/win-x64-compact
# 在 Windows 图形桌面上运行，需安装 Python 3 和 Node.js
python -I eng/smoke-aot.py dist/win-x64-compact/Crafto.exe
```

`CompactJit` 使用 SDK 的 ILLink 全量裁剪，但保留 `Pi.CodingAgent` 的动态插件注册入口和 JSON 反射支持。
`Pi.Mcp` 声明的 ASP.NET Core 框架引用不变，实际发布文件由链接器按可达性选择，不手工删除 DLL。
如果需要动态加载外部 .NET 插件或遇到反射兼容问题，请用普通自包含版：
`dotnet publish src/Crafto.Desktop -c Release -r win-x64 --self-contained true -o dist/win-x64-standard`。
每种模式请使用独立的干净输出目录。`CompactJit` 不影响 Native AOT。

自包含单文件（一个 exe，双击就跑，80 MB 量级，具体随依赖版本浮动）：

```bash
dotnet publish src/Crafto.Desktop -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:IncludeAllContentForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -o dist/win-x64-single
```

以下三个参数用于生成压缩后的单文件：

- `IncludeNativeLibrariesForSelfExtract` —— 发布时需要把随包附带的原生库一起打包
- `IncludeAllContentForSelfExtract` —— `Pi.CodingAgent` 带了一批内容文件（导出模板、schema、主题），
  不加这个它们会散落在 exe 旁边，变成「exe + Assets 目录」。.NET 11 会提示 `NETSDK1244`，
  因为这个兼容模式也会把托管程序集解包到磁盘；为保留单文件交付，这里继续使用。
- `EnableCompressionInSingleFile` —— 压到 80 MB 量级，不压约 150 MB

单文件发布的可执行文件为 `Crafto.exe`。`Desktop.csproj` 的 `DropPdbsFromPublish`
会排除发布目录中的 PDB 文件。

首次运行时内容文件会解到 `%TEMP%\.net\` 下，之后启动直接复用。

### macOS 本地预览版

在 Apple Silicon Mac 上运行 `python3 -I eng/publish-preview.py`（需要 .NET 11 SDK、Xcode 命令行工具和 xz）。
脚本读取 `Directory.Build.props` 中的正式版本号，按本机日期生成 `1.1.0-preview.20261227001` 形式的版本号，归档写入 `dist/<版本号>/`。
每天从 `001` 开始，每次发布占用一个序号，构建失败不复用。编号保存在 `${XDG_STATE_HOME:-~/.local/state}/crafto/previews`，清理 `dist/` 不会重置当天序号。普通构建与正式版本号不受影响。

### Native AOT（原生映像）

pi.net 从 **1.5.2.1** 起支持 Native AOT。本项目可发布 Windows x64 的 PE 映像或 macOS arm64 的
Mach-O 映像，不需要目标机安装 .NET 运行时。默认 Debug / Release 构建与测试不走 AOT 配置。
在目标系统上执行对应的命令：

```bash
# Windows x64：安装 VS / Build Tools 的「使用 C++ 的桌面开发」（MSVC x64 + Windows SDK）
dotnet publish src/Crafto.Desktop/Crafto.Desktop.csproj -c Release -r win-x64 -p:PublishAot=true -o dist/aot-win-x64

# Apple Silicon Mac：安装 Xcode Command Line Tools（xcode-select --install）或完整 Xcode
dotnet publish src/Crafto.Desktop/Crafto.Desktop.csproj -c Release -r osx-arm64 -p:PublishAot=true -o dist/aot-osx-arm64
# 从干净的发布目录打包；需安装 xz（brew install xz）
bash eng/package-osx-arm64.sh
```

[打包脚本](eng/package-osx-arm64.sh) 在临时副本中只保留 SkiaSharp 的 ARM64 切片，排除 `.dSYM` 和 `.pdb`，
再用 `xz -6` 生成 `dist/Crafto-aot-osx-arm64.tar.xz`。原始 `dotnet publish` 目录不变。
也可传入两个参数：发布目录和位于其外的目标归档路径。解压使用 `tar -xJf <归档路径> -C <空目录>`。

两种发布都需要 .NET 11 SDK，ILCompiler 由 NuGet 自动还原。Native AOT 不支持这两个系统之间交叉发布。

`-p:PublishAot=true` 会激活 [Directory.Build.props](Directory.Build.props) 的条件组和
[Directory.Build.targets](Directory.Build.targets)：

| 配置 | 作用 |
| --- | --- |
| `OptimizationPreference=Size`、`IlcFoldIdenticalMethodBodies=true` | 优先减小原生代码体积并合并相同的方法体，不改变现有程序集根和反射配置 |
| `JsonSerializerIsReflectionEnabledByDefault=true` | AOT 下默认关闭反射 JSON，必须打开，Pi 包内与本项目 source-gen 上下文链尾的反射兜底才有效 |
| `AotPreserveAll`（默认关闭） | 默认按可达性裁剪。排查问题可带 `-p:AotPreserveAll=true` 恢复 18 个程序集根及完整类型元数据，使用新的输出目录做对比 |
| `StorageJsonContext` | JIT 与 AOT 共用设置、会话、工作台和专家包的源生成 JSON 契约；工具参数使用 `AssistantAotJsonContext` |
| `DebugType=none` | 避免 ILC 甩出几百 MB 的 pdb；需要符号用 `-p:DebugType=portable` 覆盖 |

匿名类型在 AOT 下没有可生成的 `JsonTypeInfo`：连接测试与 MCP 握手的请求体改用 `JsonObject`
直接拼（`ConnectionProbe` / `McpProber`），工具参数的动态序列化走 `AgentJson` 的 source-gen
options。Pi 内部的反射式 JSON 由 1.5.2.1 自带的 `Aot/AotJson.cs` 覆盖，消费方无需改代码。

产物是 `Crafto.exe`（Windows）或 `Crafto`（macOS），以及旁边的原生运行库和
`Assets/`；**不是单文件**。请完整解压，不要只移动可执行文件。macOS 产物以命令行启动，未打包成
`.app`，也未做 Developer ID 签名或公证。本机验收可用：

```bash
# Windows：从仓库根目录的 PowerShell 启动
./dist/aot-win-x64/Crafto.exe

# macOS：用临时目录隔离数据和工作区；导航到设置页、验证无效输入，保存截图后退出
smoke_dir=$(mktemp -d)
mkdir -p "$smoke_dir/home" "$smoke_dir/pi"
HOME="$smoke_dir/home" PI_CODING_AGENT_DIR="$smoke_dir/pi" \
  ./dist/aot-osx-arm64/Crafto --data-dir "$smoke_dir/data" \
  --page settings --settings-invalid --screenshot "$smoke_dir/settings.png"
```

.NET 11 升级已在 macOS arm64 上验证还原、Release 构建、测试，以及普通版与 Native AOT 的真实桌面启动。
原生版通过首页、设置、对话和技能页截图检查；设置的无效值会禁用保存，从对话进入设置再返回会回到原任务。
Windows x64 框架依赖版及自包含单文件版已成功交叉发布；Windows 桌面启动仍需在 Windows 上验证。
`Pi.CodingAgent` 1.12.1 已要求 `YamlDotNet` 18.1.2 或更高版本，无需再单独引用来修复 [GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)。

### 原生包回归

在有图形桌面的本机安装 Python 3 和 Node.js 后，针对**解压后的可执行文件**运行：

```bash
check_dir=$(mktemp -d)
tar -xJf dist/Crafto-aot-osx-arm64.tar.xz -C "$check_dir"
python3 -I eng/smoke-aot.py "$check_dir/Crafto"
# macOS/Linux：再验证未选择项目时的用户级资源路径
python3 -I eng/smoke-aot.py "$check_dir/Crafto" --user-scope
```

脚本在临时目录创建独立设置、工作区、测试用 TypeScript 插件和 stdio MCP 服务。
只在临时设置中启用免审批，固定的工具调用来自本机回环地址上的模拟模型，不需要真实密钥。
检查 Word / Excel 文件往返、文本 PDF / PPTX 读取、扩展入口和工具执行阶段的动态导入、MCP 返回、流式回复与会话落盘。
这不能替代真实服务、其他插件和不同平台的兼容性验证。构建时不再全局抑制裁剪和 AOT 警告；
尤其在升级 Pi、Jint 等依赖后，应重新检查告警和执行这组测试。

### GitHub Actions

[Desktop build and publish](.github/workflows/desktop.yml) 在分支推送、Pull Request 和手动运行时，
用 `global.json` 指定的 SDK 在 Windows x64 和 macOS arm64 分别还原、构建、测试并执行 Native AOT 发布。
工作流还会用 `eng/verify-ui-dependencies.py` 扫描依赖图与发布目录，拒绝旧 Avalonia / TKCode.Arc 包和文件。
在 Actions 的运行详情页可下载两个 artifact，内含 `Crafto-aot-win-x64.zip` 和
`Crafto-aot-osx-arm64.tar.xz`；macOS 请解开内层 `.tar.xz` 以保留执行权限。

正式发版需推送与 `Directory.Build.props` 中应用版本相同的 `v主版本.次版本.修订号` 标签。
只有两个平台的构建、测试和归档上传均成功，才会为该标签发布 GitHub Release；分支推送、PR 和手动运行都不会发布 Release。

## 项目结构

```
Crafto/
├── Crafto.slnx
├── Directory.Build.props          # net11.0 / 语言版本 / 依赖版本变量 + AOT 条件组
├── Directory.Build.targets        # 按需恢复旧版 AOT 程序集保留范围
├── Directory.Packages.props       # 集中包版本
├── src/
│   ├── Crafto.Abstractions/              # 契约与 DTO（零依赖）
│   │   ├── IAssistantRuntime.cs          # 运行时、授权、会话、设置、语音接口
│   │   ├── AgentContracts.cs             # 事件、模型、工具描述、运行请求
│   │   ├── ChatSession.cs                # 会话 / 消息 / 工具调用 DTO
│   │   ├── AssistantSettings.cs          # 设置、provider 预设、权限、npm 镜像
│   │   ├── AgentPlugins.cs               # 插件 / 市场 DTO 与 IPluginStore 契约
│   │   ├── AgentSkills.cs                # 技能市场 DTO 与 ISkillMarket 契约
│   │   ├── McpMarket.cs                  # MCP 市场 DTO 与 IMcpMarket 契约
│   │   ├── WorkbenchData.cs              # 定时任务 / 项目 / 资料库 / 专家 DTO + TaskRunConfig
│   │   ├── ScheduleMath.cs               # 定时任务的日期与时间窗判定（纯函数）
│   │   ├── ExpertPack.cs                 # 专家包导入导出的数据结构
│   │   ├── RunSettingsOverride.cs        # 专用模型 / 权限派生设置副本，纯函数
│   │   └── AotJson.cs                    # Native AOT 的 source-gen JSON 上下文
│   ├── Crafto.Agent/                     # 唯一认识 pi.net 的项目
│   │   ├── PiAgentRuntime.cs             # 会话缓存、事件映射、权限钩子、abort
│   │   ├── CodingSessionFactory.cs       # ModelRuntime + Sdk 装配（技能 / MCP / 内置扩展）
│   │   ├── CapabilityScanner.cs          # 扫 .pi/skills 与 mcp.json，供界面展示
│   │   ├── PiPluginStore.cs              # pi 包安装 / 停用 / 升级 / 卸载 + npm 市场搜索
│   │   ├── PiPackageCommandRunner.cs     # npm / git 子进程（镜像、干净环境、隐藏窗口）
│   │   ├── SkillMarketStore.cs           # skills.sh 搜索与安装
│   │   ├── McpMarketStore.cs             # ModelScope 接口 + mcp.so 目录兜底
│   │   ├── ToolAccess.cs                 # 内置 / MCP / 插件工具的安全属性判定
│   │   ├── AgentJson.cs                  # 动态 object 参数的 AOT-safe 序列化 options
│   │   ├── PiStreamFactory.cs            # 测试可替换的 OpenAI / Anthropic 流式入口
│   │   ├── AgentToolRegistry.cs          # 自建工具清单 → ToolDefinition
│   │   └── Tools/                        # 8 个自建工具（读 / 列 / 搜走 CodingAgent 内置）
│   ├── Crafto.Storage/                   # settings.json / sessions/*.json / workbench.json / 技能导入
│   │   └── JsonWorkbenchStore.cs         # 定时任务 / 资料库 / 专家的存档
│   ├── Crafto.Speech/                    # NAudio 录音 + 转写
│   ├── Crafto.UI/                        # 窗口、页面、VM、样式
│   │   ├── AwaViews/                     # Shell / Sidebar / Home / Chat / Workbench / Tools / Mcp / Plugins / Settings
│   │   ├── ViewModels/                   # 命令、会话状态、消息 VM、市场 VM、WorkbenchViewModel
│   │   ├── Services/ScheduledTaskRunner.cs # 本地定时任务调度器（30 秒轮询）
│   │   ├── Services/AutoStartService.cs   # 开机自启（用户启动文件夹，可测试目录）
│   │   └── AssistantApp.cs               # AwAUI 原生应用和主窗口生命周期
│   └── Crafto.Desktop/                   # 入口、DI、Arc 初始化
├── tests/Crafto.Agent.Tests/             # 287 个测试
└── docs/
    ├── research.md               # 两个参考项目的结构与集成方式
    ├── migration.md              # 旧功能逐项盘点与取舍
    ├── architecture.md           # 分层、时序、权限、扩展点
    ├── ux-review-*.md            # 三轮交互评审记录
    └── images/                   # README 截图（含 plugins.png / plugin-manual.png）
```

## 分层与解耦

```
UI ──► Abstractions ◄── Agent ──► Pi.CodingAgent ──► Pi.Agent / Pi.Ai / Pi.Mcp
        ▲   ▲
   Storage  Speech
```

- `UI` 不引用任何 `Pi.*`，只消费 `IAssistantRuntime`、`AgentStreamEvent` 与 `AgentCapabilities`；
- `Agent` 不引用任何桌面 UI 框架，工具执行结果只返回文本；
- `Desktop` 是唯一同时认识两边的组合根。

想换 Agent 框架：实现 `IAssistantRuntime` 并在 `Program.cs` 替换注册。
想换 UI：`Agent` / `Storage` 不变。详见 [docs/architecture.md](docs/architecture.md)。

## 技能、MCP 与插件

没有选择工作区时，技能和 MCP 直接安装到 `~/.crafto`，不会再创建 `~/.crafto/.pi`。选择了存在且受信任的独立项目时，项目资源仍使用 `<工作区>/.pi`，同名 MCP 以项目级优先。显式设置 `PI_CODING_AGENT_DIR` 可覆盖用户级资源根，`--data-dir` 只控制应用设置和会话。

旧版升级请先退出 Crafto，备份后把 `~/.crafto/.pi/skills` 和 `mcp.json` 移到 `~/.crafto` 下。旧用户插件可从 `~/.pi/agent` 复制 `npm/` 和 `settings.json` 的 `packages` 清单；已有配置需合并而非覆盖，不要复制认证文件。

```
<工作区>/.pi/
├── skills/<名称>/SKILL.md     # 项目级技能，frontmatter 写 name / description
└── mcp.json                   # 项目级 MCP 服务端
~/.crafto/
├── skills/<名称>/SKILL.md     # 全局技能
└── mcp.json                   # 全局 MCP 服务端
```

- 技能的正文由内置 `read` 工具按需加载，模型只先看到名字和描述；`/skill:<名称>` 也能显式触发。
- MCP 服务端**必须写 `"exposure": "direct"`**，否则工具只留给 codemode，模型直接调不到。
- **Windows 上手写 `mcp.json` 时，`npx` / `npm` 这类命令必须用 `cmd /c` 包一层**：

```json
{
  "mcpServers": {
    "filesystem": {
      "command": "cmd",
      "args": ["/c", "npx", "-y", "@modelcontextprotocol/server-filesystem", "D:/work"],
      "exposure": "direct"
    }
  }
}
```

原因是 MCP 的 stdio 传输用 `UseShellExecute = false` 直接起进程，而 `CreateProcess` 不认
`.cmd` / `.bat` 垫片：写 `"command": "npx"`（或 `npx.cmd`）时服务端进程根本起不来，
表现是「配置在、工具永远不出现」，且没有明显报错。通过 MCP 页导入（粘贴 JSON 或填表单）时，
`CapabilityInstaller` 会自动补这层包装，不用自己写；直接手写文件则要自己写 `cmd /c`。
macOS / Linux 直接写 `npx`。
- 项目级 `.pi` 属于「需要信任」的配置（技能、MCP、`AGENTS.md` 都会进上下文）。
  桌面助理默认信任你选的工作区，`settings.json` 里把 `TrustWorkspace` 设为 `false` 可以关掉，
  关掉后只读用户级 `~/.crafto`。
- 技能页列出扫到的技能，MCP 页列出服务端并显示这一次真实握手的结果（配置在 ≠ 连上了）；
  加完文件点「重新扫描」，新配置在下一个会话生效。
- 技能页的「导入文件夹」选一个直接含 `SKILL.md` 的目录；「导入 zip」选一个 `.zip` 技能包。
  包里可以带一层外层目录，也可以把 `SKILL.md` 放在压缩包根上（用包名当技能名）；
  一个包只装一个技能，重名会拒绝，装完自动让会话重建。校验与解压在 `Storage/CapabilityInstaller`。
- MCP 页的「导入 JSON」认三种写法：`{"mcpServers": {...}}`、VS Code 的 `{"servers": {...}}`
  （含外面再套一层 `mcp`）、以及直接一层「名称 → 配置」。字段原样保留（`env` / `headers` /
  `url` / `cwd` 都不动），只做三件事：缺 `exposure` 补 `direct`、`npx` 这类命令补 Windows 启动层、
  校验能起得来；同名默认跳过，勾「覆盖同名」才替换。JSON 里的尾逗号和注释会被容忍。

三个市场的安装结果也落回同一套目录：技能市场把官方 CLI 拉下来的整目录拷进技能目录；
插件市场把源写进 `settings.json` 的 `packages`（用户级 `~/.crafto/settings.json`，
项目级 `<工作区>/.pi/settings.json`），npm 包分别安装到 `~/.crafto/npm` 或 `<工作区>/.pi/npm`；
MCP 市场把服务端配置写进 `mcp.json`。手工放进 `extensions/` 的 `.ts` / `.js` / `.dll`
不走包管理器，也会出现在插件页的清单里。新装的资源在下一次会话加载。

在 macOS 上从 Finder 启动时，插件和技能安装需要本机的 Node.js、npm 和 npx。Crafto 保留现有的命令搜索顺序，
并在需要时从 Homebrew、MacPorts、Volta 或 nvm 的常用安装目录补充搜索路径，不执行 shell 启动脚本。
如仍提示找不到命令，请在终端检查 `node -v`、`npm -v` 和 `npx -v`，安装或修复 Node.js 后重新启动 Crafto。
如果 `npx` 已启动但 GitHub 克隆超时，请检查 GitHub 的网络或代理，而不是更换 npm 源。
macOS 下从技能市场安装 `owner/repo` 时，若没有显式 HTTPS、ALL_PROXY、适用的 NO_PROXY 或 Git 代理配置，
Crafto 会查询系统代理（包括 PAC），仅为本次安装子进程设置 GitHub HTTPS 的 Git 代理，不改写全局配置。
插件市场的项目级安装只允许在存在且受信任的工作区执行，切换安装范围后须重新确认。

## 内置工具

工具分两拨，但同一件事只留一个实现：读文件、列目录、搜内容交给 CodingAgent 的内置工具，
自建工具（`Crafto.Agent/Tools`）只补它没有的能力，一共 8 个。
系统信息、进程管理、在浏览器打开这类低频动作用 `run_command` 或系统自带工具做，
少一个工具就少一次选错。

| 工具 | 说明 | 权限 |
| --- | --- | --- |
| `write_file` | 写工作区文件（含追加、自动建父目录） | 工作区可写 / 只读拦截 |
| `read_document` | 读 docx / xlsx / pptx / pdf，输出接近 Markdown 的结构 | 只读 |
| `write_document` | 把 Markdown 写成 .docx / .xlsx（标题、列表、表格、代码块） | 工作区可写 / 只读拦截 |
| `update_plan` | 多步任务列计划并更新进度，对话里显示成清单 | 只读 |
| `open_path` | 用系统程序打开文件/文件夹 | 只读 |
| `run_command` | 执行 shell 命令（60s 超时） | 需确认 |
| `fetch_url` | 抓网页正文 | 只读 |
| `current_time` | 当前时间与时区 | 只读 |

CodingAgent 提供的内置工具（`tools` allowlist 里固定启用）：

| 工具 | 说明 | 权限 |
| --- | --- | --- |
| `read` | 按行读文件，技能正文靠它加载 | 只读 |
| `grep` | 正则搜内容，遵循 `.gitignore` | 只读 |
| `find` | glob 找文件，遵循 `.gitignore` | 只读 |
| `ls` | 列目录 | 只读 |
| `edit` | 最小替换改文件 | 需确认 / 只读模式不启用 |
| `write` | 新建或整写文件 | 需确认 / 仅完全访问 |
| `mcp__<server>__<tool>` | MCP 服务端暴露的工具 | 需确认 / 只读模式拦截 |

写文件为什么还留 `write_file`：内置 `write` 只在「完全访问」启用，默认权限下新建文件走 `write_file`，
它带工作区沙箱、支持追加，且在工作区内写入不弹确认；改已有文件的单行才用 `edit`。

路径默认限制在当前工作区；要越界需要切到「完全访问」。
`open_path` 不会直接启动 `.exe` / `.bat` / `.ps1` 等可执行文件；需要运行时走 `run_command` 并确认。

## 测试

```bash
dotnet test Crafto.slnx
```

287 个测试，覆盖：

- Faux 模型驱动的完整 agent 循环与工具调用；
- 只读模式拦截、授权拒绝、缺 API Key；
- 切换权限后会话重建，只读模式立即生效；
- 项目级技能发现（真实 `SKILL.md` → system prompt）；
- MCP 端到端：测试里起一个 Node stdio 服务端，断言 `mcp__demo__echo` 进入可调用工具集；
- 本机 TCP 模拟 OpenAI SSE 端点，验证真实 HTTP 流式与工具声明；
- 文件工具的目录 / 读取 / 越界写入；
- 技能导入：文件夹与 zip（外层目录、根级 `SKILL.md`、缺清单、多技能、重名）各走一遍；
- settings / session 的 JSON 往返；
- 文档往返：Markdown 写成 docx / xlsx 再读回来，标题层级、表格、项目符号、代码块都得对得上；
- 行级 diff 与计划文本解析：新增 / 删除行数、上下文折叠、大文件降级、三种步骤状态；
- 插件市场：npm 镜像与干净进程环境、用户级 / 项目级安装、TypeScript 扩展由进程内 JS 宿主加载、
  插件工具进 allowlist，以及一遍真实的「安装 → 注册工具 → 分发 → 审批 → JS 执行」端到端链路；
- 设置项往返：`NpmRegistry`、`WorkStyle` 等新字段的克隆与持久化；
- 工作台：`workbench.json` 存档往返与坏档降级、`ScheduleMath` 的每日 / 每周（多选星期）/
  每月（多选日期）/ 单次 / 有效期 / 停用 / 非法时间判定，以及场景、模式、专家指令同时注入提示词；
  `TaskRunConfig` 解析项目 / 模型 / 专家 / 权限 / 推送，`RunSettingsOverride` 派生副本不污染全局设置，
  `ExpertPack` 只导出自定义档位并拒绝外来包，项目实体往返与定时任务解绑。

## 截图模式

用于 UI 回归和文档配图，不需要 API Key：

```bash
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page home
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page chat
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page settings
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page tools
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page mcp
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page plugins
```

`--page chat` 会加载一份内存里的示例会话（不写入 `sessions/`），用来检查消息、工具卡、表格渲染。
`mcp` / `plugins` / `tools` 三页的默认等待时间不同（9s / 5s / 11s）——MCP 要真起进程握手、
插件市场要等 npm 回来、技能页要真加载一次扩展，太早截会拍到「检测中…」；可以用 `--wait <毫秒>` 覆盖。

以下命令可在截图前打开对应的弹层：

```bash
# 把工作区浮层摆进一个无边框窗口再截，检查列表 / 新建 / 搜索三种版式
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --workspace-picker
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --workspace-picker --workspace-picker-create
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --workspace-picker --workspace-picker-query banana

# 在主窗口里真的打开浮层，让弹层自己出图（含 Flyout 外壳和真实定位）
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --workspace-flyout
```

新增的几处界面也走同一套验收参数：

```bash
# 快捷键总览
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --shortcuts

# 跨天消息：日期分隔与完整时间（--scroll-top 看最早一条）
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page chat --chat-dates --scroll-top

# 界面缩放 125%，设置页滚到底
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page settings --scroll-bottom --scale 1.25

# 授权卡版式；--press-escape 会真的发一次 Esc，验证「Esc 拒绝」
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page chat --approval-demo --press-escape --scroll-bottom

# 产物面板：文件卡 + 一段展开的逐行差异
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page chat --artifacts

# 结果区「全部文件」页：工作区目录树（没产物时也能打开）
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page chat --results-files

# 首页类别模板切换 / 悬停灰字预览
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page home --home-category documents
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page home --home-preview --home-category slides

# 工作模式浮层（弹层是独立 TopLevel，单独出图）
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page home --workstyle-flyout

# 结果区四栏任意一页：overview / artifacts / files / changes
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page chat --artifacts --results-tab overview

# 工作台五个分区（项目 / 专家 / 定时任务 / 资料库 / 设置与关于）
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page projects
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page experts
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page scheduled --workbench-demo
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page library
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page more

# 定时调度链路端到端验收（隔离存档 + 假回调，不需要 API Key）
dotnet run --project src/Crafto.Desktop -- --verify-scheduler --data-dir .tmp/verify

# 任务配置 / 模型权限覆盖 / 专家包 / 开机自启 / 结果文件 全链路验收
dotnet run --project src/Crafto.Desktop -- --verify-workbench --data-dir .tmp/verify

# 消息编辑态：最后一条提问变成输入框 + 保存并重发
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page chat --chat-edit

# 文档预览窗：--preview 指定文件，docx / xlsx / pptx / pdf / 纯文本都行
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page preview --preview "docs/Crafto-项目介绍.pdf"

# 设置页直接停在「系统设置」：检查权限、缩放、跑完提示三张卡片
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page settings --settings-system

# 悬停提示的皮：短提示 / 中等长度 / 长路径折行三种样例
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --tooltips

# 输入框拖放提示层：文件 / 图片 / 文件夹三种落点各是什么样
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --composer-drop

# 拖放探针：在输入框上真的走一遍路由（无 OLE，其余链路都是真的）
dotnet run --project src/Crafto.Desktop -- --drop-probe "D:/some/文件.md"

# 隔离数据目录：设置/会话都写到这里，验收启动恢复时不碰真实数据
dotnet run --project src/Crafto.Desktop -- --data-dir .tmp/verify
```

插件页自己也有一组验收参数，和界面上点的是同一条命令：

```bash
# 搜索 npm 市场（pi-package 关键词）
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page plugins --plugin-search memory

# 展开「手动安装」表单 / 翻到安装确认态 / 检查已装包的更新
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page plugins --plugin-manual
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page plugins --plugin-confirm
dotnet run --project src/Crafto.Desktop -- --screenshot out.png --page plugins --plugin-check-updates
```

`--plugin-install <包名 / git: 地址 / 本地目录>` 会**真的执行一次安装**（和点「安装」完全同一条命令），
只配合 `--data-dir` 的隔离目录用；加 `--plugin-confirm` 只是把市场第一条摆成确认态，不会真装。

还提供一个开发用的自动发送参数，用来跑真实的端到端链路：

```bash
dotnet run --project src/Crafto.Desktop -- --run "用三句话介绍你自己" --screenshot out.png
```

它会加载 `%APPDATA%\Crafto\settings.json`，走完整的 Agent → HTTP → UI → 会话落盘流程。

## 数据目录

应用始终使用 Crafto 目录。macOS 的配置目录为 `~/Library/Application Support/Crafto/`，Windows 为 `%APPDATA%\Crafto\`。
`--data-dir` 可显式指定配置目录；旧版专家包仍可导入。
升级前请退出应用，将旧版 `AvaloniaAssistant` 配置目录、`~/AvaloniaAssistant` 和 `~/.avaloniaassistant` 的内容分别迁移到对应的新目录，
并更新配置及会话中指向这些目录的绝对路径。若新目录已有数据，请先备份，不要直接覆盖。
Windows 若原来已启用开机自启，请在“更多”里关闭后重新开启，以更新启动器中的可执行文件路径。

```
%APPDATA%\Crafto\
├── settings.json               # 本应用设置（模型、权限、npm 镜像…）
├── sessions\<session-id>.json
├── images\                     # 粘贴的图片
└── workbench.json              # 项目、定时任务、资料库和专家

~/Crafto/Workspace/            # 默认工作区目录
~/.crafto/                     # 用户级资源与未选工作区时的普通任务文件
├── settings.json               # pi 的包清单 packages / 禁用工具（插件市场写这里）
├── npm\                        # 插件包装到这儿
├── extensions\                 # 手工放置的 .ts / .js / .dll 扩展
├── skills\<名称>\SKILL.md      # 全局技能
└── mcp.json                    # 全局 MCP 服务端
```

删除 `sessions\` 下的文件即可清空对应会话。设置页有「打开数据目录」；
插件页的「用户级 / 项目级」开关决定写 `~/.crafto/settings.json` 还是当前工作区的 `.pi/settings.json`。

## 已知边界

- **API Key 明文保存**在 `settings.json`，目前没有接 DPAPI；不要在共享机器上使用生产密钥。
- **语音转写依赖端点**支持 `/audio/transcriptions`；DeepSeek 官方端点不支持，会给出错误提示。
- **MCP 工具要写 `exposure: "direct"`**：不写就只有 codemode / tool_search 能碰到，模型直接调不到。
- **动态导入**：pi.net 1.12.1 已修复[顶层 `await import()` 加载](https://github.com/AIDotNet/pi.net/issues/9)，但 `pi-subagents` 0.91.0 仍受[相对 URL 解析问题](https://github.com/AIDotNet/pi.net/issues/10)影响，安装成功不代表工具已注册。
- **插件工具的 JS 宿主**（以下问题见于 pi.net 1.9.0，1.12.1 尚未复测）：
  `fs` 读不存在的文件时抛的是 .NET 异常，JS 的 `try/catch` 接不住
  （`pi-memory` 首次写入就会踩到，先建好 `~/.pi/agent/memory/MEMORY.md` 可绕开）；
  插件在 `session_start` 之后**动态注册**的工具不会被 allowlist 收进来。
- **有插件装了但跑不起来是正常的**：JS 宿主只实现了一部分 `node:*` 模块，比如 `pi-web-access` 的
  `dist/index.js` 一进来就 `require("node:async_hooks")`，宿主没有这个 shim，加载直接失败。
  这种情况「技能」页会明确写「有插件加载失败」和原因，不会只剩一个空清单。
- **停用插件的语义是「一条资源都不加载」**：`settings.json` 里那条记录会从字符串改成对象，四类资源写空数组；
  想只关扩展、保留技能，得自己改 `settings.json`。
- **Native AOT 下装不了外部 .NET 插件 DLL**：`AssemblyLoadContext` 需要 JIT，原生映像只能跑
  编译进去的扩展；JavaScript（Jint）扩展、技能、MCP、三个市场都不受影响。默认 JIT 构建仍完整支持。
- **AOT 产物不是单文件**：随包附带的原生库和 `Assets/` 必须和可执行文件放在一起，
  也不像自包含单文件那样解到 `%TEMP%`；这是原生映像的平台限制，不是打包参数没给全。
- **会话存档仍是本项目自己的 JSON**：CodingAgent 的会话跑在内存里，压缩结果不跨进程保存；
  重启后由 `sessions/*.json` 的历史重建上下文，压缩收益会重新累计。
- **上下文窗口读本地模型目录**：从 `~/.crafto/models-store.json` 取当前模型的 `contextWindow`，
  水位条和自动压缩用同一个值；目录里没有这个模型时退回 128k，界面上会标 `*` 并说明是估算。
- **图片要模型支持视觉**：不支持的模型由 pi.net 降级成占位符，不会报错，但也看不到图。
- **@ 只按文件名和路径匹配**：不是全文检索，搜文件里的内容要等后面的索引；二进制文件可以引用但没有正文。
- **产物面板抓不到 `run_command` 改的文件**：采集靠「工具调用前后对比文件」，走 shell 脚本改的东西
  连改了哪些文件都不知道，只能看命令输出。二进制文件（docx / 图片）只记一条「改过」，
  不给逐行差异——读出来全是乱码。
- **只生成 docx / xlsx**：pptx 需要母版和版式，随手拼出来的文件 PowerPoint 打不开，
  所以宁可报错让人先出 docx 大纲。旧版 .doc / .xls / .ppt 是二进制格式，读不了。
- **提示只有任务栏闪烁和提示音**：没做托盘图标和系统通知，那需要注册 AUMID，
  为一个提醒引入这套东西不划算；应用完全退出后也不会有任何提醒。
- **三个市场都依赖外部来源**：技能市场读 skills.sh、MCP 市场读 ModelScope（兜底 mcp.so）、
  插件市场读 npm registry；断网或对方改接口时只会得到空列表或失败提示，不做本地缓存。
  装进来的上游包按「别人写的代码」对待，兼容性不保证（技能页会明确写出加载失败的原因）。
- **定时任务随应用进程存活**：本地 30 秒轮询，「更多」页可开启开机自启（用户「启动」文件夹里的
  隐藏窗口启动器，不改注册表、不装服务）；应用退出期间到点的任务不会补跑。
- **定时任务可以给单条任务指定权限 / 模型 / 专家**：默认「沿用当前档位」，也可显式设只读或完全访问；
  专用模型与权限由 `RunSettingsOverride` 从全局设置派生副本，不改动用户当前选择。
- **专家是内置档位 + 自定义指令 + 本地专家包**：`导出 / 导入专家包` 是 JSON 文件，可在多台机器间搬；
  自定义专家的指令作为 system-reminder 注入本轮提问，和场景、模式并列生效。
- **平台范围**：应用发布支持 Windows x64 和 macOS arm64；部分平台功能（例如系统开机自启）仍以 Windows 为主。

## 与 WorkBuddy 的对齐范围

交互层面的对齐以「功能真跑通」为准，不做点进去没内容的空按钮。应用内「更多」页也放了同一张表。

| WorkBuddy 区域 | 状态 | 说明 |
| --- | --- | --- |
| 三区布局 / 结果区四视图 | 已对齐 | 概览 / 产物 / 全部文件 / 变更，顶栏入口常驻，输入框收进中间栏 |
| 场景 / 类别模板 / 悬停预览 | 已对齐 | 日常办公 / 代码开发 / 设计创意 + 六类模板，灰字预览只预览不发送 |
| 执行 / 计划 / 仅问答 | 已对齐 | `PromptComposer` 注入本轮提问 |
| 侧栏导航 | 已对齐 | 助理 / 工作台 / 技能 / MCP / 插件；工作台内用 tab 切项目 / 专家 / 定时任务 / 资料库 / 设置与关于 |
| 权限两档 + 完全访问确认 | 已对齐 | 默认权限逐次确认，完全访问需二次确认 |
| 定时任务 | 已对齐（本地） | 本地调度 + 项目来源 + 专用模型/专家/权限 + 结果推送 + 运行记录 + 开机自启 |
| 专家 | 已对齐（本地） | 6 套内置 + 自定义 + 专家包 JSON 导入导出 |
| 项目 | 已对齐（本地） | 独立项目实体，可挂定时任务、按项目新建任务 |
| 资料库 | 已对齐（本地） | 登记本机路径，引用进任务走 @ 同一条链路 |
| 云端沙箱 / 项目云端来源 | 明确不适用 | 需要账号体系与云端执行服务；本项目无服务端、无登录，全部数据留在本机 |
| 消息推送到企业微信 | 明确不适用 | 需要企业微信应用凭证与服务端中转；本地以系统提醒 + 工作区结果文件替代 |
| 云端专家市场 | 明确不适用 | 需要服务端目录与账号；本地以专家包导入导出替代 |
| 概览内置浏览器 | 明确不适用 | 不引入 WebView 运行时；使用应用内文档预览和系统默认程序 |
| 额度 / 积分 | 明确不适用 | 直连自建 OpenAI 兼容端点，没有平台账户与统一计费口径；界面显示 token 用量 |
| 助理（手机 / 微信远程任务） | 明确不适用 | 需要账号与消息网关；本应用是单机办公助理 |

## 文档

- [两个参考项目的调研与集成结论](docs/research.md)
- [旧项目功能盘点与迁移决定](docs/migration.md)
- [架构、时序、权限与扩展点](docs/architecture.md)
- [交互评审记录](docs/ux-review-interaction.md)、[细节篇](docs/ux-review-detail-interactions.md)、[第三轮](docs/ux-review-round3.md)

## 许可证

MIT，见 [LICENSE](LICENSE)。
