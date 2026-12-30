# CodexPilot 1.4.16

> **OpenAI Codex 5 小时额度监控、自动续跑、新建对话排程、防休眠与双账号无缝接力（Windows 桌面端）**  
> **Lightweight Windows desktop assistant for OpenAI Codex: real-time 5-hour & weekly quota monitor, automatic session resume after `usageLimitExceeded`, scheduled new conversations with project & file/image attachments, wake lock, and dual-account same-thread relay.**

[![Release](https://img.shields.io/github/v/release/zaxx2006/CodexPilot?label=Release&color=ea580c)](https://github.com/zaxx2006/CodexPilot/releases/latest)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0d9488)](#开始使用)
[![Runtime](https://img.shields.io/badge/Dependencies-Zero%20%7C%20Single%20EXE-4b5563)](#构建与测试)
[![License](https://img.shields.io/badge/License-MIT-blue)](LICENSE)

轻量的 Windows 单文件桌面助手，直接对接本机 [Codex App Server](https://developers.openai.com/codex/app-server/)，用于实时查看 Codex 5 小时与周剩余额度、在额度耗尽（`usageLimitExceeded`）重置后自动续跑普通对话或原生 Goal、排程新建对话（支持选择项目与拖入图片/代码/文档附件）、自动发送 `hello` 卡窗口，以及双账号在原对话无缝接力。项目独立开发，与 OpenAI 无隶属关系。

---

## English Overview (For Global Users & Search)

**CodexPilot** is a lightweight, zero-dependency, single-executable Windows 10/11 desktop companion for **OpenAI Codex Desktop / Codex CLI (`codex app-server`)**. It eliminates manual babysitting of the **5-hour rolling usage limit** and **weekly quota**:

- **Real-Time Quota Monitor & Trends**: Tracks 5-hour and weekly remaining quotas, live reset countdown, today / 7-day trend curves with point-level hover tooltips, and a 5-hour window timeline forecast.
- **Reliable Auto-Resume (`usageLimitExceeded`)**: Automatically continues interrupted **normal chats** and **native Goals** when quota resets, verifying exact turn IDs and write ownership to prevent duplicate sends.
- **Scheduled New Conversations & Prompts with Attachments**: Queue a brand-new Codex conversation (standalone workspace or existing project/folder) or a follow-up prompt while quota is exhausted, attach local images (`localImage`), audio (`localAudio`), or code/text files, and optionally **auto-promote to continuous resume** if quota runs out mid-turn.
- **Dual-Account Same-Thread Relay**: Seamlessly hands over the *same* local conversation across two isolated ChatGPT accounts (`thread/resume.path`) whenever one account exhausts its 5-hour window.
- **Overnight Unattended Safety**: Built-in **System Wake Lock** (`SetThreadExecutionState`, allows display sleep without altering power plans), **Global Monitor**, **Timed Stop + One-Shot Hello**, **Auto Hello** window starter, and read-only CLI/UI diagnostics (`CodexPilot.exe --check`).
- **Tiny & Native**: Pure .NET Framework 4.8 WPF + system `winsqlite3`, single portable `.exe` (~400 KB), no Python, Node.js, Electron, or admin rights required.

👉 **[Download Latest CodexPilot.exe (Windows)](https://github.com/zaxx2006/CodexPilot/releases/latest/download/CodexPilot.exe)**

---

## 核心功能一览

| 功能模块 | 说明 |
| --- | --- |
| **实时额度与趋势分析** | 展示 5 小时剩余、本周剩余、重置倒计时；支持今日 / 近 7 天曲线（鼠标悬停查看精确采样点）与今日 5 小时窗口时间轴。 |
| **普通对话 & Goal 自动续跑** | 严格核对 `usageLimitExceeded` 与轮次 ID，额度恢复后自动续跑；再次耗尽则继续等待，不误触发正常完成或手动停止的对话。 |
| **新建对话 & 发送提示词** | 无额度时也可先排好队：支持新建对话（默认独立目录或指定项目/本机文件夹）与向已有对话发送提示词，支持**上传/拖拽图片、音频及代码文档**，并可勾选**执行中撞额度自动转为续跑**。 |
| **防自动休眠（Wake Lock）** | 默认开启。有活跃或等待中的任务时自动阻止系统空闲自动睡眠（允许息屏，不修改电源计划），暂停或无任务时自动释放。 |
| **双账号原对话接力** | 两个独立登录账号在同一个本地对话里无感接力，轮换续跑且不新建副本（支持 1 元赞助解锁）。 |
| **全局监控 & 自动 Hello** | 可选自动发现并接管进行中的对话；支持满额或每日定时新建对话发送 `hello` 并自动核验是否开启新 5 小时窗口。 |
| **续跑检查 & 定时停止** | 内置一键只读「续跑检查」和 PowerShell `--check` 诊断；支持给续跑任务设定定时停止并在满额后补发一次 Hello。 |

---

## 开始使用

[下载最新版 CodexPilot.exe（Windows）](https://github.com/zaxx2006/CodexPilot/releases/latest/download/CodexPilot.exe)

1. 使用 Windows 10/11，建议安装 .NET Framework 4.8。先安装 Codex 桌面端或带有 App Server 的 Codex CLI，并用 ChatGPT 账号登录。需要账号返回 5 小时额度窗口。
2. 把下载的 `CodexPilot.exe` 放到固定文件夹，再双击打开。启动时会自动创建桌面快捷方式，已有同名的其他快捷方式时会跳过。软件已运行时，再次双击快捷方式会唤回主窗口。运行程序只需要这一个文件，无需 Python、管理员权限或额外安装包。若从源码获取，请先运行 `build.cmd`。
3. 等待顶部状态胶囊显示「已连接」。首次使用不会自动发送消息。左下角「自动检测」默认每 10 分钟读取一次额度，可选 1、5、10、15、30 分钟，也可以选择「自定义…」输入正整数秒数。设置自动保存在本机，重启后继续使用。
4. 在「自动 Hello」一行点「编辑」，选择满额或每日定时，勾选「保存后启用」。也可直接点击「启用」使用默认的满额模式。当前额度已满时，启用后即可触发。
5. 点击右上角 **「＋ 新建任务」**，在顶部横向模式栏切换 **新建对话 / 发送提示词 / 对话续跑 / Goal 续跑 / 双账号接力**。需要选已有对话时，左侧默认「跟随 Codex」，支持折叠「项目」与「最近」、按标题/摘要/项目搜索或粘贴完整对话 ID，点击对话即可在下方核对最近问答。

## 新建对话、附件与模型设置

- **新建对话与项目选择**：「新建任务 → 新建对话」默认选择「不使用项目」，启动时会在 `%LOCALAPPDATA%\CodexPilot\Chats` 下为该对话建立独立工作目录；也可直接下拉选择 Codex 已有项目，或点击「浏览文件夹…」指定任意本机目录作为工作目录。
- **上传 / 拖拽文件与图片**：「新建对话」和「发送提示词」均支持点击「＋ 添加文件 / 图片」或直接把文件拖入提示词/附件区。图片与音频分别通过 Codex App Server 原生 `localImage` / `localAudio` 块发送；文本/代码文件会附带路径并在 64 KB 以内自动内联内容，其他二进制文档附带完整路径供 Codex 读取。
- **撞额度自动转为续跑**：「新建对话」和「发送提示词」支持勾选 **「执行中若因额度耗尽中断，自动转为续跑」**。即使当前额度已 0%、无法在桌面端发出首条消息，也可以先排队；等下个 5 小时周期发出首条提示词后，若执行中途再次耗尽额度，会自动记录中断轮次并无缝转为普通对话续跑，直至真正完成。
- **模型与推理强度**：先选模型，再选该模型支持的推理强度（例如 `gpt-6.3-astra` + `max`），默认沿用原设置。列表来自本机 Codex，可点「刷新模型」重新获取。明确指定的组合在发送前会二次校验，未获确认时停止；Goal 会额外核对恢复会话返回的模型及强度。

## 防自动休眠（Wake Lock）

主窗口顶部状态条右侧与系统托盘右键菜单均提供 **「防自动休眠」** 开关（默认开启）：

- 当存在正在执行、等待额度恢复的任务，或开启了全局监控 / 待执行的定时停止规则时，程序会调用 Windows `SetThreadExecutionState` 阻止系统因空闲进入自动睡眠；
- **允许显示器正常息屏**，不会修改你的 Windows 电源计划；暂停调度、任务清空或退出程序后立即释放；
- 注意：防自动休眠无法阻止**手动点击睡眠、笔记本合盖休眠或断电**，通宵挂机请保持插电、联网且不要合盖。

## 检查续跑

在主窗口「自动任务」一行，点击「新建任务」左侧的「续跑检查」。它核对调度器心跳、CLI、额度、模型设置、工作目录、附件完整性、任务类型和最近轮次。对已经确认额度中断或待发送续跑的任务，检测会短暂尝试接管目标对话随后释放，检测期间不会发送消息。

「接管检查通过」表示当前能取得对话写入权。「等待额度」的任务会在额度恢复后再次核验。「已确认执行」来自 App Server 的实际轮次事件。报告也保留最近一次执行证据；显示「等待执行确认」时，提示词已提交，仍需等该轮启动。遇到暂时的连接问题时，确认尚未提交的任务会自动重试；提交结果不明时请核对原对话。

Codex 桌面端可以保持打开。CodexPilot 可以运行其他可调度的对话。目标对话仍在执行或由其他客户端持有时，相关任务等待释放。若长期显示占用，可在 Codex 中切离该对话。

## 双账号接力

首次点击「双账号接力」时会显示支付宝收款码和解锁说明。输入密码后，解锁状态会通过 Windows 当前用户 DPAPI 加密保存，重启后可继续使用。更新前已启用的接力任务也会等待解锁。

1. 选择「新建任务 → 双账号接力」，在左侧选择正在执行或已因额度用尽而中断的普通对话，也可粘贴完整对话 ID。
2. 在右侧选择两个不同的 ChatGPT 账号。账号 1 默认优先选当前 Codex 登录。若日常会切换账号，建议两个位置都使用「登录新账号」单独授权，或用「已有目录」选择两个独立的 `CODEX_HOME`。两个账号都需要有权访问原对话和项目内容。
3. 核对续跑提示词，勾选「保存后启用」并保存。程序先监测当前轮次，只有这一轮明确因 `usageLimitExceeded` 失败时，才会向原对话发一次续跑提示词。
4. 首次优先检查账号 1；每次接力中途额度耗尽，优先检查另一账号。双方都没额度时按检测间隔和最近的额度重置时间复查，任一账号恢复就继续。接力次数不限，不会重复发送。

程序通过本机 Codex App Server 的实验性 `thread/resume.path` 恢复同一个本地会话，核对原对话 ID、会话文件和中断轮次，不新建对话、不复制聊天记录。新登录由 [Codex 官方授权流程](https://developers.openai.com/codex/app-server/) 完成，独立保存在 `%LOCALAPPDATA%\CodexPilot\Accounts` 下的子目录中，任务数据库不保存密码或登录令牌。

## 在 PowerShell 中做只读检查

先启动新版 CodexPilot，待主窗口显示已连接。在任意目录打开同一 Windows 用户的 PowerShell，粘贴整行：

```powershell
if ($p = Get-Process -Name CodexPilot -ErrorAction SilentlyContinue | Select-Object -First 1) { & $p.Path --check | Out-Host } else { 'CodexPilot 未运行' }
```

检查不会向对话发送任何内容，可按对话 ID 末 8 位核对每个任务的状态与模型强度：

| 输出 | 含义 |
| --- | --- |
| `[可续跑]` | 检查时已确认中断/启动条件、可用额度和调度条件，等待主程序执行 |
| `[等待额度]` | 已确认条件就绪，额度恢复后程序会重新检查并启动 |
| `[监控中]` | 正在跟踪，尚未识别出需要续跑的额度中断 |
| `[执行中]` | 任务已启动，对话正在执行，不要重复发送 |
| `[等待调度]` 或 `[等待重试]` | 等待启动核验、优先级、对话释放或重试时间 |
| `[未就绪]` 或 `[待核对]` | 根据同一行原因，检查任务、模型、目录/附件、登录状态或暂停设置 |

## 选择对话与全局监控

- **选择对话**：「跟随 Codex」读取本机 Codex 桌面端的项目名称、项目顺序与置顶列表，支持按「最近更新」「最近创建」切换排序与跨账号搜索当前目录历史；列表和摘要使用当前 Windows 用户密钥加密缓存（`%LOCALAPPDATA%\CodexPilot\threads-*.cache`），重启后复用 24 小时内列表。
- **全局监控**：点击「全局监控 · 关」启用后，按检测间隔扫描当前账号本机未归档对话，自动接管进行中及启用后新发生的 `usageLimitExceeded` 中断（有未结束 Goal 时优先原生 Goal 续跑，手动任务优先级高于全局监控，可随时排除单条对话）。

## 今日额度窗口与 Hello 核验

在「额度趋势」右侧切换到 **「时间轴」**。青绿色表示已有重置时间记录的历史窗口，橙色为当前窗口，圆点表示现在，虚线按连续使用每 5 小时一个窗口推算并随 Codex 返回值自动校正。

Hello 完成后会自动重读额度和重置时间，根据新窗口起点显示「检测到新窗口」「原窗口内发送」或「新窗口未确认」，避免同一满额窗口重复发送。

## 普通对话自动续跑与定时停止

- **普通对话自动续跑**：定期检查最新一轮，仅在该轮明确记录为 `failed` 且 `usageLimitExceeded`（或在 `systemError` 后经核实确为 5 小时额度耗尽）时触发，防止因手动停止、网络抖动或上下文超限误发。
- **定时停止后发送一次 Hello**：在普通对话或 Goal 续跑任务行点「定时停止」并设定本地日期时间；到点停用该续跑并停止后台执行，待原对话空闲且 5 小时剩余额度达到 100% 后自动补发一次 Hello。

## 触发和优先级

| 任务 | 运行条件 | 结束行为 |
| --- | --- | --- |
| **新建对话并发送 / 续跑** | 额度可用、工作目录与附件存在 | 创建新对话并发送首条提示词与附件；勾选自动续跑时，执行中撞 5h 额度耗尽自动转为普通对话续跑 |
| **发送提示词 / 发送并自动续跑** | 额度可用且目标对话空闲 | 向已有对话发送提示词与附件；单次模式发完停用，勾选自动续跑时撞额自动转为续跑 |
| **普通对话自动续跑** | 最新一轮确认因额度耗尽失败、额度可用且轮次未变 | 在原对话发送续跑提示词；再次耗尽则继续等待，直至正常完成 |
| **Goal 续跑** | 已保存原生 Goal 因额度停止（`usageLimited`）、额度可用且对话空闲 | 沿用原目标与预算续跑，不解除用户手动暂停 |
| **双账号接力** | 选定普通对话因额度耗尽中断（需先解锁） | 在原对话用双账号轮换续跑，双号均无额度时等待任一账号恢复 |
| **满额 / 定时 Hello** | 5 小时剩余 100% 或到达每日本地时间（固定最低优先级） | 在只读沙箱新建持久对话发送 `hello` 并自动核验新窗口 |

- 普通任务按 `P1` 至 `P99` 排序，数字越小越优先；同级不同对话可并发执行，同一对话严格互斥串行。
- 遇到审批或人工输入请求时任务会安全停止并提示「需人工确认」，不会代替用户批准操作。

## 统计与本地数据

- 今日与近 7 天曲线只记录程序实际采样的数据，鼠标悬停可查看采样时间、5 小时剩余与周剩余；离线空档不会强行连线。
- 配置、任务、采样和最近 250 条运行日志保存在 `%LOCALAPPDATA%\CodexPilot\pilot.db`（采样与日志保留约 8 天），Hello 工作目录在 `Hello` 子目录，无项目新建对话在 `Chats` 子目录。请勿把本地数据库、账号目录或私人对话上传到公开仓库。

## 常见使用场景 / FAQ

- **How do I automatically resume OpenAI Codex on Windows after hitting the 5-hour usage limit?**  
  Install CodexPilot, pick your running or rate-limited conversation under **普通对话自动续跑** (or enable **全局监控**), keep Wake Lock on, and CodexPilot will automatically continue the exact thread once the 5-hour window resets.
- **当前 5 小时额度已经是 0%，在 Codex 桌面端发不出去消息，怎么给下一个周期排队？**  
  使用 **「新建对话」** 或 **「发送提示词」**，勾选 **「执行中若因额度耗尽中断，自动转为续跑」** 并设置好 `P1 / P2` 优先级。等额度重置后 CodexPilot 会按优先级自动发出首条消息，若后半夜再次耗尽额度会自动接力续跑。
- **未找到 `codex.exe` 怎么办？**  
  程序会自动检索 `PATH`、WindowsApps 桌面安装包和常见 `npm` 目录；也可设置用户环境变量 `CODEXPILOT_CLI` 指向可信 `codex.exe` 完整路径后重启。
- **Windows SmartScreen 安全提示**  
  当前开源构建未做商业代码签名，你也可以直接查阅本仓库源码并在本机通过 `build.cmd` 自行编译。

## 构建与测试

在 Windows 10/11 中运行以下命令。构建使用系统内置的 .NET Framework 4.8 编译器、WPF、Windows Forms 托盘和 `winsqlite3`，无需 NuGet 或第三方依赖：

```bat
build.cmd
build.cmd test
build.cmd test smoke
```

- `build.cmd`：在根目录生成单文件 `CodexPilot.exe`
- `build.cmd test`：使用模拟 App Server 和内存数据库运行全量单元测试与集成测试
- `build.cmd test smoke`：额外测试主窗口、托盘图标、编辑器、并发调度与暂停恢复
- `build.cmd test models` / `build.cmd test probe`：只读核对本机真实账号的模型、额度与会话元数据（不提交任务）

发布源码时提交 `src/`、`tools/Check.cs`、`tests/Checks.cs`、`build.cmd`、`README.md`、`.gitignore` 和 `LICENSE`，单独把 `CodexPilot.exe` 上传至 GitHub Releases。

## 许可

MIT，详见 [LICENSE](LICENSE)。
