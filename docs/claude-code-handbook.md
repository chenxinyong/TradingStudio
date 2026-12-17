# Claude Code 学习手册

> 面向 TradingStudio 仓库的 Claude Code 学习路线、命令速查、配置模板与实战练习。
> 核对日期：2026-12-14 · 适用：VS Code 扩展 / CLI · 仓库：.NET 11 / C# 15

相关文档：[README.md](../README.md) · [docs/README.md](README.md)

## 目录

- [路线图](#roadmap)
- [一、基础操作](#basics)
- [二、进阶能力](#advanced)
- [三、项目配置](#config)
- [四、动手实战](#practice)
- [五、官方文档](#docs)
- [最小上手清单](#quickstart)

<a id="roadmap"></a>

## 路线图

学习顺序比一次看完更重要。下面四步是一份可以直接执行的路线，每一步都有明确的产出。

| 步骤 | 学什么 | 产出 |
| --- | --- | --- |
| 01 基础操作 | 提问、权限模式、中断与回退 | 能独立描述任务并控制权限 |
| 02 进阶能力 | Skills、子代理、Hooks、MCP | 能选对扩展点，而不是所有事都塞给主对话 |
| 03 项目配置 | CLAUDE.md、settings.json | 每个会话自动带上项目规则和安全边界 |
| 04 动手实战 | 用一个真实小任务走闭环 | 一个可验证的改动和一套固定工作流 |

> **想先见效？** 直接做「动手实战」的练习 A：生成 CLAUDE.md。它只用十几分钟，但会改变之后每个会话的质量。

<a id="basics"></a>

## 一、基础操作

这一层只要求三件事：把任务说清楚、知道哪些命令常用、知道当前权限模式意味着什么。

### 1.1 四种交互方式

| 方式 | 说明 |
| --- | --- |
| 自然语言 | 描述目标、范围、约束和验收标准。Claude 自己决定读哪些文件、跑哪些命令。 |
| `@` 引用 | 输入 `@` 选择文件或文件夹；VS Code 里按 `Alt+K` 直接引用当前文件或选区。 |
| 图片 | 截图、报错、设计稿直接拖进输入框。 |
| 命令 | 让 Claude 跑 `dotnet build/test`、`git diff`；CLI 里用 `!` 前缀自己执行 shell。 |

### 1.2 命令速查

日常高频：

| 命令 | 用途 | 备注 |
| --- | --- | --- |
| `/` | 打开当前版本的全部命令菜单 | 先看这个 |
| `/clear` | 清空当前上下文 | 换任务时用；别名 `/new`、`/reset` |
| `/compact` | 压缩上下文，保留要点 | 长会话 |
| `/context` | 查看上下文占用 | |
| `/rewind` | 回退代码和/或对话 | CLI 也可 `Esc Esc` |
| `/model` | 切换模型 | |
| `/plan <任务>` | 直接以计划模式开始 | VS Code 输入框也支持 |
| `/code-review` | 审查当前改动 | 别名 `/review` |
| `/simplify` | 只做复用、简化、清理 | |
| `/usage` | 查看用量 | 别名 `/cost` |

配置与扩展：

| 命令 | 用途 | 备注 |
| --- | --- | --- |
| `/init` | 生成或改进 `CLAUDE.md` | VS Code 用 `/` 菜单的 Instructions |
| `/memory` | 查看、编辑记忆文件 | VS Code 用 Memory 菜单 |
| `/permissions` | 管理允许、询问、拒绝规则 | |
| `/agents` `/skills` `/hooks` `/mcp` | 查看对应扩展配置 | |
| `/doctor` | 安装与配置诊断 | |
| `/help` | 帮助与命令列表 | |

`/config` 在 VS Code 面板里不会打开，请直接编辑设置文件；部分命令仅 CLI 可用。

### 1.3 权限模式

| 模式 | 行为 | 适用场景 |
| --- | --- | --- |
| `Manual` / `default` | 编辑、命令、网络访问前大多会询问 | 不熟悉的仓库、敏感操作 |
| `acceptEdits` | 自动批准工作目录内的文件编辑和常见文件命令 | 日常小改 |
| `plan` | 只调研并给出计划，编辑默认被阻止 | 大改、重构、先看方案 |
| `auto` | 例行操作自动执行，风险操作由后台分类器复核 | 日常开发；较新版本常作为默认起始模式 |
| `dontAsk` | 凡是会弹窗的一律拒绝，只跑已预先批准的操作 | 无人值守；仅命令行 flag |
| `bypassPermissions` | 几乎跳过所有询问 | 只在隔离容器 / VM，不要用于真实仓库 |

> **注意：** `plan` 模式下 shell 命令仍可能改文件，它不是只读沙箱。批准计划时按 `Shift+Tab` 会直接批准；想继续讨论计划，先按 `Esc`。
>
> 项目 settings 里不能把默认模式设为 `auto` 或 `bypassPermissions`；这类设置只认用户级或托管级配置，或用 `--permission-mode`。

### 1.4 中断、回退与上下文

| 操作 | 作用 |
| --- | --- |
| `Esc` | 中断当前响应或工具调用；界面上的 Stop 同效 |
| `Esc Esc` / `/rewind` | 回退检查点；VS Code 悬停消息后点弯箭头 |
| `/clear` | 换任务时清空上下文 |
| `/compact` | 长会话压缩，保留要点 |
| `/context` | 查看当前上下文占用 |
| `Ctrl+B` / Run in background | 把命令或子代理放到后台 |
| `/tasks` | 查看后台任务 |
| `/fork` / `/subtask` | 复制会话到后台 / 派生一个子任务 |

> **检查点不是 git 的替代品。** 它不追踪纯 Bash 改动，子代理的编辑大多不会恢复，外部改动也可能丢失。重要节点先提交。

### 1.5 提问公式

把一句话任务写成五个部分，Claude 的输出会稳定很多：

**目标 + 范围 + 约束 + 验收 + 先计划**

示例：

```text
阅读 docs/MarketData/README.md 和 docs/architecture/overview.md，给 TradingStudio.MarketData.Api 的 /api/bars 补一组参数边界校验（具体参数以代码为准）。不要改共享 DTO；补对应测试；先给计划，等我确认后再改。
```

三个习惯：

- 不确定就先读代码或问我，不要猜。
- 改完自己跑构建和测试，把输出贴给我。
- 一次只做一个任务；切换前 `/clear`。

<a id="advanced"></a>

## 二、进阶能力

主对话适合需要来回讨论的工作。下面这些机制适合把重复流程、脏活和外部系统从主对话里分出去。

### 2.1 四种扩展点

| 机制 | 解决什么 | 放在哪里 | 什么时候用 |
| --- | --- | --- | --- |
| Skills | 把固定流程和领域知识按需加载 | `.claude/skills/<name>/SKILL.md` | 每次都按同样步骤做的事 |
| 子代理 | 独立上下文做搜索、审查、并行任务 | `.claude/agents/<name>.md` | 不想让过程占满主对话 |
| Hooks | 在工具调用前后自动执行脚本 | `settings.json` | 格式化、拦截危险命令、通知 |
| MCP | 接入外部系统或数据源 | `.mcp.json` 或 `claude mcp add` | 数据库、GitHub、浏览器、内部 API |
| Plugins | 打包分发以上内容 | `.claude-plugin/plugin.json` | 团队共享 |
| Workflows | 用脚本编排大量子代理 | `.claude/workflows/` | 大规模并行任务 |

### 2.2 Skills

会话开始时只加载每个技能的一行 `description`，真正调用时才加载正文。调用方式是 `/skill-name`，也可以让 Claude 根据 description 自动判断。

自定义命令已合并进 skills；旧的 `.claude/commands/*.md` 仍可使用，同名时 skill 优先。适合放构建流程、发布检查、模块规范和固定写作模板。

完整示例见 [3.4 自定义技能](#skill-example)。

### 2.3 子代理

子代理有独立上下文和独立工具集，返回的是摘要。适合大范围搜索、提交前审查、并行独立任务。内置的 **Explore** 做只读搜索，**Plan** 做规划，**general-purpose** 处理通用任务。

定义文件是 YAML frontmatter 加 Markdown 正文，正文就是它的系统提示；`name` 和 `description` 必填，`tools`、`model` 等可选。

```markdown
---
name: dotnet-reviewer
description: 审查 .NET 改动，关注可空性、分析器、模块边界和测试覆盖。提交前使用。
tools: Read, Glob, Grep
model: sonnet
---
你是 TradingStudio 的代码审查员。只读审查，不修改文件。
重点：模块边界、Nullable/分析器告警、异常处理、测试缺口。
输出按严重程度排序的具体问题，带 文件:行号。
```

调用方式：让它自动委派，或直接说“用 dotnet-reviewer 子代理审查这些改动”。

### 2.4 Hooks

常用事件包括 `SessionStart`、`UserPromptSubmit`、`PreToolUse`、`PostToolUse`、`Stop`、`SessionEnd`。命令型 hook 从 stdin 读取 JSON，退出码 2 会阻止 `PreToolUse` 并把输出作为理由。

```json
{
  "hooks": {
    "PostToolUse": [
      {
        "matcher": "Edit|Write",
        "hooks": [
          {
            "type": "command",
            "shell": "powershell",
            "command": ".claude/hooks/format-changed.ps1",
            "timeout": 30
          }
        ]
      }
    ]
  }
}
```

脚本可以检查 `tool_input.file_path` 是否以 `.cs` 结尾，再对该文件运行 `dotnet format`。

> **Hooks 会执行任意脚本。** 启用前先审查脚本内容；不要让来源不明的 hook 直接跑在你的仓库里。

### 2.5 MCP

MCP 用来接入 GitHub、数据库、浏览器、内部 API 等外部系统。作用域有三种：`local` 仅当前项目，`project` 写入可提交的 `.mcp.json`，`user` 对你所有项目生效。

```bash
claude mcp add --transport http my-server https://example.com/mcp
claude mcp add --transport stdio my-local-server -- npx -y my-mcp-server
```

项目级 server 首次使用需要交互批准；会话内用 `/mcp` 查看状态、登录 OAuth、启停和重连。

### 2.6 插件、Workflow、后台任务

| 能力 | 说明 |
| --- | --- |
| Plugins | 把 skills、agents、hooks、MCP 打包分发。`/plugin` 打开安装管理；VS Code 是 `/plugins`。 |
| Workflows | 用 JavaScript 编排多个子代理。需要显式开启：提示里说“用 workflow”或包含 `ultracode`；`/workflows` 看进度，token 消耗也更大。 |
| 后台任务 | `Ctrl+B` 或 Run in background 放到后台；`/tasks` 查看；`/fork` 复制会话，`/subtask` 派生子任务。 |
| Artifacts | 私有、可交互的 HTML 页面。官方目前列在 CLI 和桌面端，VS Code 面板是否支持以你的版本为准。 |

<a id="config"></a>

## 三、项目配置

真正让 Claude Code 懂仓库的，不是更长的提示词，而是两层配置：CLAUDE.md 提供项目上下文，settings.json 提供强制边界。

### 3.1 记忆层级

| 层级 | 位置 | 说明 |
| --- | --- | --- |
| 企业策略 | `C:\Program Files\ClaudeCode\CLAUDE.md` | 组织统一 |
| 用户 | `~/.claude/CLAUDE.md` | 你所有项目 |
| 项目 | `./CLAUDE.md` 或 `./.claude/CLAUDE.md` | 提交仓库，团队共享 |
| 本地 | `./CLAUDE.local.md` | 个人偏好，加入 `.gitignore` |

这些文件是全部拼接加载，不是后者覆盖前者；越靠近工作目录的文件越晚读取。子目录里的 CLAUDE.md 在读写该目录时按需加载。`@path/to/file` 可以导入其他文件，相对导入文件解析，最多 4 层。每个文件建议控制在 200 行以内。也支持 `AGENTS.md` 和 `.claude/rules/*.md`。

### 3.2 给 TradingStudio 的 CLAUDE.md 草稿

仓库已提供 [CLAUDE.md](../CLAUDE.md)。以下是教学示例，实际约定以仓库根目录的版本为准。

```markdown
# TradingStudio

个人量化交易平台：行情采集、策略、交易执行、回测、风控、监控和工具的单仓。
当前已实现 MarketData 与 Tooling；其余模块状态见 README。

## 技术栈与构建
- .NET 11 / C# 15；Windows 项目使用 net11.0-windows。
- global.json 固定 SDK 11.0.100；NuGet 版本集中在 Directory.Packages.props。
- Directory.Build.props 开启 Nullable、分析器、警告即错误、确定性构建。
- 构建与测试（仓库根目录）：
  dotnet restore TradingStudio.sln
  dotnet build TradingStudio.sln --configuration Release --no-restore
  dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
- 提交前必须 0 警告 0 错误，相关测试通过。

## 模块边界（必须遵守）
- 服务端模块 src/Server/<Module>；客户端 src/Clients/<Client>；共享契约 src/Shared。
- src/Shared 不引用业务模块；业务模块可以引用 Shared。
- 业务模块之间不直接引用实现，通过共享契约、进程内事件或 API。
- Agents.Core/Agents.Abstractions 不引用业务模块；Agents.Host 是组合根。
- WPF/CLI 只引用共享契约和 API 客户端。
- 运维脚本放 src/Ops/；测试放 src/Tests/；运行时数据不提交。

## 安全
- CTP 凭据只从 SIMNOW_* 环境变量读取；DeepSeek 密钥只从服务端 DEEPSEEK_API_KEY 读取。
- 密钥、.env、本地配置永不写入仓库或文档。
- Agent 不直接访问 DuckDB/Parquet/CTP；实盘下单必须经 RiskPipeline 和人工审批。

## 工作约定
- 改代码前先读模块 README 和 docs/architecture/overview.md。
- 设计变更先更新架构文档，再改模块 README 与代码。
- 文档、注释和提交说明使用中文；保持现有命名与目录风格。
- 不要提交 bin/obj、publish 产物、数据库、日志、归档和质量报告。
- 不确定时先读代码或提问，不要猜测。
```

创建方式：在 Claude Code 里运行 `/init`（VS Code 用 `/` 菜单的 Instructions），或直接把上面的内容保存到仓库根目录的 `CLAUDE.md`。

### 3.3 settings.json：强制边界

优先级从高到低：托管策略 → 命令行 `--settings` → 项目本地 → 共享项目 → 用户。标量覆盖，`permissions.allow` 这类列表会合并。

```json
{
  "$schema": "https://json.schemastore.org/claude-code-settings.json",
  "permissions": {
    "allow": [
      "Bash(dotnet restore *)",
      "Bash(dotnet build *)",
      "Bash(dotnet test *)",
      "Bash(dotnet format *)",
      "Bash(git status *)",
      "Bash(git diff *)"
    ],
    "ask": ["Bash(git push *)"],
    "deny": [
      "Read(./.env)",
      "Read(./.env.*)",
      "Read(./**/secrets/**)"
    ]
  }
}
```

注意：

- 严格 JSON，不能写注释和尾逗号；加 `$schema` 可获得编辑器补全。
- `.claude/settings.local.json` 放个人设置，建议加入 `.gitignore`。
- 项目或本地 settings 里的 `defaultMode: "auto"` 和 `"bypassPermissions"` 不生效，必须在用户级或托管级配置，或用 `--permission-mode`。
- 想让 Claude 帮你改配置时，可以调用内置的 `update-config` skill。

### 3.4 自定义技能：/verify

<a id="skill-example"></a>

把构建和测试流程固定成一个技能，存到 `.claude/skills/verify/SKILL.md`。之后输入 `/verify` 就会按同一套步骤执行。

```markdown
---
name: verify
description: 构建并测试 TradingStudio；提交前或改动后使用。先 restore，再 Release 构建，再跑全量测试。
---
1. 运行 `dotnet restore TradingStudio.sln`
2. 运行 `dotnet build TradingStudio.sln --configuration Release --no-restore`
3. 运行 `dotnet test TradingStudio.sln --configuration Release --no-build --no-restore`
4. 汇总失败项；有失败就停止，不要继续改代码。
```

技能目录里可以放脚本和参考文件；会话开始时只加载 description，正文在调用时才加载。

### 3.5 安全边界

- 权限从最小集合开始；反复询问时再用 `/fewer-permission-prompts` 或手动加白名单。
- `deny` 先保护密钥文件；`ask` 留给 `git push`、部署和删除类命令。
- hooks 和 MCP server 都能执行代码或访问外部系统，只启用你审查过的来源。
- 不要把密钥写进 CLAUDE.md、skill 或任何会提交的文件。

<a id="practice"></a>

## 四、动手实战

四个练习按风险从低到高排列；勾选后可以直接在编辑器或 GitHub 里跟踪。

### 4.1 四个练习

- [ ] **A. 生成 CLAUDE.md** · 10–15 分钟 · 低风险
  - 用 3.2 的草稿创建项目根目录的 CLAUDE.md，然后让 Claude 复述项目规则，检查它是否理解正确。
  - 产出：仓库级项目记忆，之后每个会话自动加载。

- [ ] **B. 只读架构梳理** · 20 分钟 · 零风险
  - 让 Explore 子代理阅读 `src/Server/MarketData/`，输出项目清单、数据流和关键接口；不要改文件。
  - 产出：一份可核对的模块摘要，顺便观察子代理如何隔离上下文。

- [ ] **C. 小改动闭环** · 30–60 分钟 · 中风险
  - 选一个测试或文档改进，按 Plan → 编辑 → 构建/测试 → `/code-review` 的顺序完成。
  - 产出：一个可提交的改动和一套固定工作流。

- [ ] **D. 自动化与安全** · 20 分钟 · 低风险
  - 添加 dotnet 命令白名单、一个 PostToolUse 格式化 hook，以及 `/verify` 技能。
  - 产出：更少询问、更稳的提交前检查。

> **推荐顺序：** A → B → C；D 随时可做。C 需要你先选一个具体目标，否则很容易变成“让 Claude 随便改点什么”。

### 4.2 C 的候选目标

- 给 `TradingStudio.MarketData.Api.Tests` 补一个参数边界测试（先读现有测试风格）。
- 给 [docs/README.md](README.md) 或某个模块 README 修失效链接、补“如何验证”小节。
- 给一个已有 API 端点补输入校验和对应测试。

### 4.3 60 秒提交前检查

- [ ] `git diff` 里没有意外的文件或调试代码。
- [ ] `dotnet build` 和 `dotnet test` 通过（或跑 `/verify`），警告没有增加。
- [ ] `/code-review` 没有高危问题；小改动也可以只跑 `/simplify`。
- [ ] 提交信息说明“为什么改”，不是只列“改了什么”。

<a id="docs"></a>

## 五、官方文档

内容会随版本变化。遇到与本手册不一致的地方，以官方文档和你的 `/` 菜单为准。

| 主题 | 链接 |
| --- | --- |
| 命令参考 | https://code.claude.com/docs/en/commands |
| 交互与快捷键 | https://code.claude.com/docs/en/interactive-mode |
| 权限模式 | https://code.claude.com/docs/en/permission-modes |
| 记忆与 CLAUDE.md | https://code.claude.com/docs/en/memory |
| 设置参考 | https://code.claude.com/docs/en/settings |
| Skills | https://code.claude.com/docs/en/skills |
| 子代理 | https://code.claude.com/docs/en/sub-agents |
| Hooks | https://code.claude.com/docs/en/hooks |
| MCP | https://code.claude.com/docs/en/mcp |
| VS Code 扩展 | https://code.claude.com/docs/en/vs-code-guide |

<a id="quickstart"></a>

## 最小上手清单

如果不想一次读完，今天先做这五件事：

1. 创建 `CLAUDE.md`（练习 A）。
2. 在 `.claude/settings.json` 加 dotnet 白名单和密钥 `deny`（3.3）。
3. 创建 `/verify` 技能（3.4）。
4. 每个新任务先 `/clear`；大改先 `/plan`。
5. 提交前跑 `/code-review` 和构建测试。

完成这些之后，再回头补 2.x 的 Skills、子代理、Hooks 和 MCP。

---

## 版本与来源

本手册按 2026-12-14 的官方文档核对。Claude Code 迭代较快，具体行为以你当前版本的 `/` 菜单和设置文件为准。

- 命令参考：https://code.claude.com/docs/en/commands
- 交互与快捷键：https://code.claude.com/docs/en/interactive-mode
- 权限模式：https://code.claude.com/docs/en/permission-modes
- 记忆：https://code.claude.com/docs/en/memory
- 设置：https://code.claude.com/docs/en/settings
- Skills：https://code.claude.com/docs/en/skills
- 子代理：https://code.claude.com/docs/en/sub-agents
- Hooks：https://code.claude.com/docs/en/hooks
- MCP：https://code.claude.com/docs/en/mcp
- VS Code：https://code.claude.com/docs/en/vs-code-guide
