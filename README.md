# Crafto

Windows x64 / macOS arm64 桌面 AI 助理。唯一 Agent 运行时是 **[Microsoft Agent Framework（MAF）](https://github.com/microsoft/agent-framework)**。

界面用 [AwAUI](https://awaui.com/) 和 AwA.Arc，交互参考 WorkBuddy：左侧任务与空间，
中间对话，右侧结果区，输入框里带模型、权限、模式和工作区选择；首页按场景与类别切换提示词模板。

![首页](docs/images/home.png)

## 从旧版升级

旧模型配置、权限和聊天存档继续可用。旧 `agentRuntime` 字段会被忽略，下次保存时不再写入。旧第三方插件市场和插件宿主已移除；用户磁盘上的旧文件不会被删除或执行。独立 Skills 与 MCP 的兼容路径见下文，[迁移设计和验收](docs/maf-runtime-poc.md)说明框架边界。

## 现在能做什么

- **照 WorkBuddy 的三区骨架**：左侧任务与空间、中间对话、右侧「结果区」。结果区四栏——
  「概览」看工作区与本次任务、「产物」看改过什么、「全部文件」是工作区目录树（顶层 + 一层，
  可预览 / 打开 / 定位）、「变更」把所有逐行差异摊成一条连续的 diff；入口在顶栏常驻，
  没改过文件也能打开看目录，输入框跟着收进中间那一栏，不横跨到结果区下面。
- **侧栏**：助理 / 工作台 / 技能 / MCP 四项。项目、专家、定时任务、资料库、设置与关于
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
  由 MAF `AgentModeProvider` 注入当前模式的行为指令；模式、场景和实际工具权限彼此独立。
- **流式对话**：DeepSeek / OpenAI / Anthropic / 任意 OpenAI 兼容端点（Ollama、LM Studio、vLLM、One-API）。
- **真的会动手**：自建 8 个日常办公 / 编码工具 + 工作区文件工具 read / grep / find / ls / edit / write。
- **两个市场**：技能页搜 [skills.sh](https://skills.sh) 一键装技能（交给官方 CLI 解析仓库里那层任意路径，
  再把整目录拷进技能目录）、MCP 页搜 ModelScope 的服务列表（不可用时退回 mcp.so 目录）。
- **技能与 MCP**：工作区 `.crafto/skills` 的 `SKILL.md` 按需加载，技能页可从文件夹或 zip 导入；
  `.crafto/mcp.json` 的直接暴露工具按本轮权限连接和装配。
- **@ 直接引用文件**：输入框打 `@` 按名字搜当前工作区的文件——文件名精确 > 前缀 > 包含 > 路径 > 字符子序列，
  自动跳过 `node_modules` / `.git` 这类目录；选中即引用，**发送时才读内容**，不用先把文件导入到哪里。
- **粘贴图片**：输入框里 Ctrl+V 直接贴图（截图也行），缩略图挂在输入框上方，和文字一起发；
  图片落在数据目录的 `images/` 下，会话 JSON 只记路径，存档不会被 base64 撑大。
- **拖进来就行**：文件/图片拖到窗口任意位置都能接住，不用先去找输入框；
  图片按图片加，其它文件走引用，文件夹和重复项各有提示。
- **长会话能自己压缩**：MAF 的滑动窗口上下文裁剪，不必手动清空。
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
  `<meta name="description">` 补）。
- **MCP 页**：分「服务端 / 市场」两栏。服务端列出 `mcp.json` 里的配置，并**真的起一次进程握手**——
  已连接会给出工具数，起不来会给出原因（Windows 上 `npx` 少了 `cmd /c` 包装在这里就能看见），每张卡可重试。
  整段粘贴标准 JSON（`mcpServers` / VS Code 的 `servers` 写法）就能一次导入多个，也能从现成的
  `mcp.json` 文件读进来；只加一个 stdio 服务端时用表单。市场走 ModelScope 的 MCP 服务接口，
  接口不可用时退回抓 mcp.so 的目录页。
- **导出会话**：对话页右上角一键存成 Markdown，工具调用、失败轮次、引用文件都在里面。

| 会话 | 设置 |
| --- | --- |
| ![会话](docs/images/chat.png) | ![设置](docs/images/settings.png) |

![技能](docs/images/tools.png)

## 核心框架

- **AwAUI + AwA.Arc** 提供桌面窗口、组件、主题和 Markdown。
- **MAF .NET 1.29.0**：`ChatClientAgent`、`IChatClient`、MEAI 工具调用与 MAF 上下文裁剪。用 Microsoft OpenAI 客户端处理 Chat Completions 和 Responses；Anthropic Messages 通过专用 `IChatClient` 使用 .NET JSON / SSE，以避免官方 Anthropic SDK 的已知 Native AOT 序列化问题。
- **MCP C# SDK 2.2.0** 管理 stdio / Streamable HTTP 客户端与协议。Crafto 管理配置、信任、授权和会话文件。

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

### 发布与原生包回归

```bash
# 在相应目标操作系统上运行；Windows 的 RID 为 win-x64，macOS 为 osx-arm64。
dotnet publish src/Crafto.Desktop -c Release -r osx-arm64 -p:PublishAot=true -o dist/aot-osx-arm64
dotnet publish src/Crafto.Desktop -c Release -r osx-arm64 -p:CompactJit=true -o dist/compact-osx-arm64
python3 -I eng/verify-ui-dependencies.py --artifacts src/Crafto.Desktop/obj --artifacts dist/aot-osx-arm64
python3 -I eng/smoke-aot.py dist/aot-osx-arm64/Crafto --capabilities
python3 -I eng/smoke-aot.py dist/aot-osx-arm64/Crafto --protocol AnthropicMessages --capabilities
bash eng/package-osx-arm64.sh
```

Native AOT 需对应平台的工具链；Windows 需要 x64 MSVC，macOS 需要 Xcode 命令行工具。冒烟需可用图形桌面和 Node.js，使用独立设置及本地回环模型/MCP，不使用真实密钥。完整分发发布目录及原生库。`CompactJit` 是裁剪的自包含发布，不等同 Native AOT。

### GitHub Actions

[Desktop build and publish](.github/workflows/desktop.yml) 在分支推送、Pull Request 和手动运行时，
用 `global.json` 指定的 SDK 在 Windows x64 和 macOS arm64 分别还原、构建、测试并执行 Native AOT 发布。
工作流还会用 `eng/verify-ui-dependencies.py` 扫描依赖图与发布目录，拒绝旧 Avalonia / TKCode.Arc 包和文件。
在 Actions 的运行详情页可下载两个 artifact，内含 `Crafto-aot-win-x64.zip` 和
`Crafto-aot-osx-arm64.tar.xz`；macOS 请解开内层 `.tar.xz` 以保留执行权限。

正式发版需推送与 `Directory.Build.props` 中应用版本相同的 `v主版本.次版本.修订号` 标签。
只有两个平台的构建、测试和归档上传均成功，才会为该标签发布 GitHub Release；分支推送、PR 和手动运行都不会发布 Release。

## 项目结构

- `Crafto.Abstractions`：跨层的设置、工具、权限和流式事件契约。
- `Crafto.Agent`：唯一运行时 `MafAgentRuntime`、模型客户端和能力装配。
- `Crafto.Storage`：设置、会话、工作台、资源导入；`Crafto.Speech` 提供语音。
- `Crafto.UI`：桌面组件与 ViewModel；`Crafto.Desktop` 是依赖注入组合根。

## 技能与 MCP

新资源位于工作区 `.crafto/skills/` 和 `.crafto/mcp.json`，全局资源位于 Crafto 数据目录。工作区资源需要信任；技能正文与文本附件按需加载，不自动执行技能脚本。旧 `~/.pi/agent` 与工作区 `.pi` 的独立技能、MCP 配置仍可只读兼容；同一层级的 Crafto MCP 文件优先，写入新配置前可从旧文件显式导入。

MCP 支持 stdio 和 Streamable HTTP。只暴露 `exposure: "direct"` 的工具，或明确标为 `direct` 的逐工具覆盖；导入默认补 `direct`。只读权限不连接；工作区权限先确认配置服务的连接，再按工具确认调用。MCP 页面需要显式点击「检测」才发起探测。

## 内置工具

工具分两拨，但同一件事只留一个实现：读文件、列目录、搜内容由 Crafto 文件工具负责，
自建工具（`Crafto.Agent/Tools`）只补它没有的能力，一共 8 个。
系统信息、进程管理、在浏览器打开这类低频动作用 `run_command` 或系统自带工具做，
少一个工具就少一次选错。

| 工具 | 说明 | 权限 |
| --- | --- | --- |
| `write_file` | 写工作区文件（含追加、自动建父目录） | 工作区可写 / 只读拦截 |
| `read_document` | 读 docx / xlsx / pptx / pdf，输出接近 Markdown 的结构 | 只读 |
| `write_document` | 把 Markdown 写成 .docx / .xlsx（标题、列表、表格、代码块） | 工作区可写 / 只读拦截 |
| `update_plan` | 多步任务列计划并更新进度，对话里显示成清单 | 只读 |
| `open_path` | 用系统程序打开文件/文件夹 | 工作区模式逐次确认，限普通目录和文档/图片 |
| `run_command` | 执行 shell 命令（60s 超时） | 需确认 |
| `fetch_url` | 抓网页正文 | 工作区模式逐次确认，只访问公开 HTTP(S) 文本 |
| `current_time` | 当前时间与时区 | 只读 |

文件工具和 MCP（按权限与配置装配）：

| 工具 | 说明 | 权限 |
| --- | --- | --- |
| `read` | 按行读文件，技能正文靠它加载 | 只读 |
| `grep` | 正则或字面量搜索文本 | 只读 |
| `find` | glob 查找文件 | 只读 |
| `ls` | 列目录 | 只读 |
| `edit` | 最小替换改文件 | 需确认 / 只读模式不启用 |
| `write` | 新建或整写文件 | 需确认 / 仅完全访问 |
| `mcp__<server>__<tool>` | MCP 服务端暴露的工具 | 需确认 / 只读模式拦截 |

写文件为什么还留 `write_file`：内置 `write` 只在「完全访问」启用，默认权限下新建文件走 `write_file`，
它检查工作区路径、支持追加，且在工作区内写入不弹确认；改已有文件的单行才用 `edit`。

路径默认限制在当前工作区；要越界需要切到「完全访问」。
`open_path` 不会直接启动 `.exe` / `.bat` / `.ps1` 等可执行文件；需要运行时走 `run_command` 并确认。

## 测试

运行 `dotnet test Crafto.slnx`。本地模型、技能、工具、授权与 MCP 测试不需要真实 API Key。发布后另跑上面的桌面冒烟及依赖检查。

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

还提供一个开发用的自动发送参数，用来跑真实的端到端链路：

```bash
dotnet run --project src/Crafto.Desktop -- --run "用三句话介绍你自己" --screenshot out.png
```

它会加载 `%APPDATA%\Crafto\settings.json`，走完整的 Agent → HTTP → UI → 会话落盘流程。

## 数据目录与限制

Crafto 数据根保存 `settings.json`、`sessions/`、`images/`、`workbench.json` 和可选全局资源。可在设置查看实际路径；`--data-dir` 用于隔离验证。密钥、会话与工具结果都是本地敏感数据，不要公开或提交。

- 模型语音转写、视觉和推理取决于提供方；回环测试不代表真实网关验收。
- 工作模式是模型行为指令，不替代工具权限。文件路径检查不是操作系统沙箱；选择完全访问时只执行可信任务。
- 会话 JSON 保留完整历史。裁剪只影响请求上下文，不重放历史工具副作用。
- 独立 Skills 和直接 MCP 可用；已退役的插件包、脚本宿主和 Codemode 不再装载。

## 与 WorkBuddy 的对齐范围

交互层面的对齐以「功能真跑通」为准，不做点进去没内容的空按钮。应用内「更多」页也放了同一张表。

| WorkBuddy 区域 | 状态 | 说明 |
| --- | --- | --- |
| 三区布局 / 结果区四视图 | 已对齐 | 概览 / 产物 / 全部文件 / 变更，顶栏入口常驻，输入框收进中间栏 |
| 场景 / 类别模板 / 悬停预览 | 已对齐 | 日常办公 / 代码开发 / 设计创意 + 六类模板，灰字预览只预览不发送 |
| 执行 / 计划 / 仅问答 | 已对齐 | `PromptComposer` 注入本轮提问 |
| 侧栏导航 | 已对齐 | 助理 / 工作台 / 技能 / MCP；工作台内用 tab 切项目 / 专家 / 定时任务 / 资料库 / 设置与关于 |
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
