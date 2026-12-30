# MAF 正式迁移：设计与验收

## 单一运行时

- 桌面直接注册 `IAssistantRuntime` → `MafAgentRuntime`。去掉旧运行时、切换设置、插件市场、插件包管理和旧发布资产。旧 `agentRuntime` 字段被忽略，保存设置时不再写入；旧会话和模型档案兼容，不删除旧文件。
- 保留 `ChatClientAgent` 组合，不启用带额外副作用的 Harness 默认能力。MAF/MEAI 执行有上限的串行函数循环；Crafto 在执行之前应用本轮权限、授权卡及文件路径约束。这是业务策略，不由模型指令代替。
- `AgentModeProvider` 使用宿主选定的执行、计划或问答模式，不注册模型切换或查询模式的工具。当前工作模式不改变权限。
- 聊天 JSON 仍是持久化真源。每轮重建 MAF 会话，不重放工具或审批；MAF `SlidingWindowCompactionStrategy` 在模型调用边界裁剪旧轮次，保留当前轮及工具结果配对，不改原始记录，不额外调用摘要模型。

## 框架复用与必要适配

| 能力 | 实现与边界 |
| --- | --- |
| OpenAI | 复用 `Microsoft.Agents.AI.OpenAI`/MEAI；Chat Completions 与 Responses 客户端按配置选择；Responses 不请求远端持久化。 |
| Anthropic Messages | MAF 1.29.0 的官方集成依赖曾在 Native AOT 实际崩溃的 SDK 路径；仅在 `IChatClient` 边界使用系统 JSON/SSE adapter。工具循环仍为 MAF。 |
| Skills | 复用 MAF 的标准工具名，保留 Crafto 的有界发现和按需读取。这避免发现时读完整正文和默认暴露技能脚本工具。工作区技能需信任；不自动运行脚本。受信工作区根目录的 AGENTS.md（含兼容替代名）通过有界 AIContextProvider 注入；不扫描父目录。 |
| MCP | 复用稳定 MCP C# SDK 客户端、stdio 和 Streamable HTTP；Crafto 配置与权限适配。只暴露直接工具；工作区档位连接与调用分开确认，MCP 调用不复用授权，只读档位不连接。stdio 只继承 SDK 默认环境，代理等变量可通过 `env` 显式映射；直接 MCP 工具结果目前支持文本和结构化 JSON，非文本会提示而不是静默丢弃。 |
| 文件与自建工具 | 沿用已验证的 Crafto 工作区文件及办公工具语义；用显式 `AIFunction` schema 和源生成的 JSON，不引入反射式签名推断。工作区限制不是 OS 沙箱。 |

## 数据迁移

新全局资源位于 Crafto 数据目录，新项目资源位于工作区 `.crafto`。旧路径 `.pi` 和 `~/.pi/agent`（或原 `PI_CODING_AGENT_DIR`）只读取独立技能、MCP 配置与旧模型窗口目录；不读取旧认证或插件包设置。项目级资源仍需信任。每一层级若存在 Crafto MCP 文件，该文件替代同层级旧文件；需要保留旧条目时先从旧 `mcp.json` 显式导入。旧配置和来自其它层级的配置卡片只读。

## 审查记录

- 重构感知审查：更换运行时后继续读取旧会话和模型配置；修正 DeepSeek 的 `max_tokens` 与工具循环 `reasoning_content` 回传；清理旧打包资产约束；用本地协议测试覆盖新装配。
- 对抗式审查：不执行缺少有效结束状态的模型工具调用；MCP 探测绑定显示的配置，审批说明目标和配置名但不显示凭据；阻止跨 MCP 连接复用授权；macOS 文本替换验证 ACL/所有权与安全元数据，无法保持时不修改原文件；禁止经资源目录链接改写旧数据。

## 验收

```sh
dotnet build Crafto.slnx -c Release
dotnet test Crafto.slnx -c Release --no-build
dotnet publish src/Crafto.Desktop -c Release -r osx-arm64 -p:PublishAot=true -o dist/aot-osx-arm64
python3 -I eng/verify-ui-dependencies.py --artifacts src/Crafto.Desktop/obj --artifacts dist/aot-osx-arm64
python3 -I eng/smoke-aot.py dist/aot-osx-arm64/Crafto --capabilities
python3 -I eng/smoke-aot.py dist/aot-osx-arm64/Crafto --protocol AnthropicMessages --capabilities
```

依赖检查同时验证项目、还原依赖图和制品没有旧程序集。冒烟用隔离目录、假密钥和本地回环端点，不代表真实网关或 Windows 的运行验证。
