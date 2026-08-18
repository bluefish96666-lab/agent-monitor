# Agent Island 路线图

一句话：一个本机状态条，先告诉你 agent 在不在干活、轮到你没有；额度、成本和项目账本挂在同一块岛上。不是 CodexBar 那种 59 家供应商仪表盘。

网站：[agent-island.dev](https://agent-island.dev)

## 产品方向（2026-08-18 合并）

宿主是本仓库（agent-monitor / Agent Island）。[Tokei](https://github.com/cclank/tokei) 并进来当本机账本。[CodexBar](https://github.com/steipete/CodexBar) 只抄额度看板的清晰度，不跟它拼供应商数量。三个仓库的 git 历史不合并。

冲突怎么判：状态和闹钟 > 额度准确性 > 供应商数量 > 好看的回顾页。对 CodexBar，我们做「正在跑的那几个 agent」，他们做「所有账单」。对 Tokei，我们做「叫你回来」，他们做「事后算账」；账本算法可以学，产品语气用岛。

## 现在已经有的

- 本机顶部条：Claude Code、Claude Desktop、Codex CLI、Codex 应用，以及 Antigravity、Grok、Cursor 的 live 状态（干活 / 闲 / 轮到你 / 要处理）。
- 一套检测引擎，两边原生：macOS 13+ SwiftUI，Windows 10/11 WPF（[windows/](../windows/)）。
- Your-turn 闹钟：弹窗、系统通知、声音、排队；已经在看这个会话时先按住。
- 用量、重置窗口、成本页，加上 Codex 重置卡和多账号停放、额度用尽换号。
- Claude Code / Codex CLI 本机 jsonl token 拆分（输入 / 输出 / 缓存 / 命中率）挂在用量行上，和额度窗、重置倒计时同一行。路径对齐 Tokei：`~/.claude/projects/**/*.jsonl`、`~/.codex/sessions/YYYY/MM/DD/rollout-*.jsonl`。去重也对齐：Claude 按 `message.id`，Codex 去掉 fork/rollout 复制前缀。
- 内置 Claude / Codex 价表；可选 `~/.config/agentisland/pricing_overrides.json`（Tokei 的 `models.in/out/cache_read/cache_write` 形状）。
- 本机渲染的周报 / 月报卡和岛内段位。
- 光效、单订阅布局、刘海 / 紧凑顶栏；英文和简体中文。
- 本机优先：无 Agent Monitor 账号，无产品遥测。

## P0 文档（已落地）

- 路线图改成「状态伴侣 + 本机账本」。
- README 标明：token 账本学 Tokei，额度看板学 CodexBar。
- 不开功能 PR，不并仓库。

## P1 下一刀（还没做的）

- 每个 provider 同一行同时有状态灯、额度窗、重置倒计时、token 拆分：Claude / Codex 已接本机账本；Antigravity / Grok / Cursor 仍只有额度窗。
- 菜单栏三档密度：双额度 / 单额度 / 仅图标。
- Windows 发布包跟到和 macOS 同一版本号（数据模型已对齐；用量行已能显示 Claude / Codex token 拆分）。
- 继续收紧闹钟和 deep-link（Claude Desktop / Claude Code CLI / Codex CLI / Codex 应用），以及首次权限、登录态、「为什么是这个状态」的说明。

## P2 再谈广度

- 热力图、项目页、年度回顾：交互学 Tokei，数据来自 P1。
- 新 agent 一个一个加：Gemini CLI、Hermes、Pi、Qwen、OpenCode。现有五个稳了再加。
- 供应商事故徽章、额度用尽闹钟打磨。
- 久坐提醒最后做，不是主线。
- 安装渠道按需求再加。

## 故意不做

- iOS。
- 云同步、产品遥测。Tokei 的 Git 多设备同步先不做。
- 大号 agent 控制台（用量图可以，指挥舱不行）。
- 把三个仓库合成一份 git 历史。
- 在 Claude + Codex 还不够稳之前扩 Gemini / Hermes / Pi / Qwen。
- 59 家供应商、远端 cookie 全家桶、Widget / Linux CLI（以后再说）。
- 在用户机器上远程跑代码。

一切保持本机、可读：读本地会话文件，显示本地状态，用机器上已有的凭据。
