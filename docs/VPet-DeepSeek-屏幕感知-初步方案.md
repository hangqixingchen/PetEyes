# VPet 桌宠「联网 + 看屏幕 + 识别在干什么」初步方案

> 状态：初步方案，**未修改任何游戏/模组文件**。
> 编写时间：2026-12-14　适用环境：`D:\Steam\steamapps\common\VPet`

---

## 0. 结论先行

1. 你装的模组是创意工坊 **3855373177 `DeepSeekChatCustom` v40**，本质是一个 **OpenAI 兼容的流式聊天客户端 + 本地动作工具集**，已经支持「自定义接口地址」。
2. 因此**「看屏幕」和「联网」都不必先动模组本体**：写一个本地旁路服务（OpenAI 兼容代理），把「屏幕/活动上下文」和 DeepSeek 官方的 `deepseek_web_search` 服务端工具注入进去，模组只需要把 API 地址改成 `http://127.0.0.1:19001/v1`，零代码改动即可获得联网与视觉。
3. 「识别我正在干什么」分三层实现：**窗口/进程元数据（零风险、零成本）→ 系统 OCR（本地、免费）→ 视觉模型（按需、每张图 ≤384 tokens）**，默认只跑前两层，第三层要你显式打开。
4. 「主动陪伴」（桌宠主动吐槽你在写代码/久坐）需要定时器，模组里没有；这层用**独立 C# 插件（自己的 mod 文件夹）**实现，进程内直连 VPet 的 `Main.Say` / `Main.TimeHandle`，与模组互不干扰。
5. **不建议**现在去改模组的 IL。它的 `source/` 只有 ildasm 反汇编产物 + `build.ps1` 文本补丁脚本，维护成本高；而且工坊更新会覆盖整个文件夹。

推荐路线一句话：**旁路代理（零改动）+ 独立感知插件（新 mod）+ 可选后续再改模组本体**。

---

## 1. 现状盘点（实测结果）

### 1.1 游戏侧

| 项目 | 实测值 |
|---|---|
| 安装目录 | `D:\Steam\steamapps\common\VPet` |
| 运行时 | .NET 10（`VPet-Simulator.Windows.runtimeconfig.json` → `net10.0`，自带框架，非机器安装） |
| 主程序版本 | `VPet-Simulator.Windows.dll` 1.0.0.0（build `0b097322…`） |
| 模组目录 | `mod\<id>\info.lps`，代码型模组额外带 `plugin\<Name>.dll` |
| 插件基类 | `VPet_Simulator.Windows.Interface.MainPlugin`：`PluginName` / `LoadPlugin` / `GameLoaded` / `Setting` / `Save` / `EndGame`，持有 `IMainWindow MW` |
| 可用的关键接口 | `MW.Dispatcher`、`MW.Core`、`MW.Main`、`MW.TalkAPI`、`MW.AddEffect`、`MW.Activity`、`MW.ActivityLogs`、`MW.MODPath`、`MW.Event_NewDay` |
| 定时钩子 | `Main.TimeHandle`（"刷新时间时会调用该方法"，即核心逻辑 tick） |
| 说话接口 | `Main.Say(string, string, bool, string)`、`Main.SayRnd(...)`、`Main.Event_TouchHead/TouchBody`、`Event_WorkStart/End` |
| 宠物状态枚举 | `PetActivity`：`Idle / Sleep / Study / Work / Play / Travel / Other / TakeItem …`，可配合 `AddEffect` 做增益 |

### 1.2 DeepSeek 模组侧（3855373177）

| 项目 | 实测值 |
|---|---|
| 位置 | `D:\Steam\steamapps\workshop\content\1920960\3855373177\` |
| 产物 | `plugin\DeepSeekChatCustom.dll`（95 KB） |
| 源码形态 | **只有反汇编 IL**：`source\DeepSeekChatCustom.il`（1.12 MB）+ `build.ps1`（用 .NET Framework 的 `ilasm.exe` 做正则定位 + 文本插入式打补丁）+ 一堆 `verify*.il / fixed*.dll / fix*.log` |
| 许可 | MIT（派生自社区插件 DeepSeekChat） |
| 配置存储 | `%LOCALAPPDATA%\DeepSeekWhale\chat.json`：`Model`、`ApiUrl`、`EncryptedKey`（DPAPI 加密）、`Persona`、`MemoryEnabled` |
| 对话存储 | `%LOCALAPPDATA%\DeepSeekWhale\conversation.json`：标准 `[{Role, Content, tool_calls, tool_call_id}]` |
| 请求格式 | `POST {ApiUrl}/chat/completions`，body：`model` / `messages` / `stream` / `max_tokens` / `tools` / `tool_choice`；SSE 解析到 `[DONE]` |
| 模型列表 | `{ApiUrl}/models`（模组内「获取模型列表」按钮） |
| 上下文拼装 | 人设 + 记忆召回（`MemoryRetriever`，**词法打分**，非向量） + 较早对话压缩（`ContextCompactor`） |
| 工具调用 | `NativeActions`：work / study / play / meal / snack / drink / medicine / gift / sleep / wake / touch_head / touch_body / move / move_left / move_right / idle_action / raise / release / item: / animation: 等 20+ 个，全部本地执行 |
| 界面 | 自绘 WPF：`ChatWindow`（聊天记录窗）、气泡、记忆窗、设置窗；实现 `ITalkAPI` |

### 1.3 能力缺口（也是这次要补的）

| 缺口 | 证据 |
|---|---|
| **没有任何定时器 / 主动行为** | 全文件无 `DispatcherTimer`、`Threading.Timer`、`Task.Delay`，只会在你点击/发消息时响应 |
| **完全看不到屏幕** | 无 `CopyFromScreen` / `BitBlt` / `Windows.Graphics.Capture` / OCR 调用 |
| **不能联网查资料** | 只会把聊天内容发给模型；没有搜索/抓取工具 |
| **消息只支持纯文本** | 请求 body 里从无 `image_url`，内容永远是字符串 |
| **不知道当前时间和自己的状态** | 全文件无 `DateTime.Now`；`IGameSave` 只用了 `Money/Level/Mode`，且只喂给动作工具，没进聊天 prompt |
| **记忆是关键词匹配** | `MemoryRetriever` 用 token 计数打分，无法做语义召回（"上次那个 bug" 找不到） |
| **人设与你想要的能力冲突** | 实测对话里它回答"看不见""不能联网"——因为人设提示词就是这么写的 |

---

## 2. 目标与非目标

**目标（按优先级）**

1. 它知道你此刻大概在干什么，并在聊天里自然用上（不监视感）。
2. 它能联网回答事实性问题并给出引用。
3. 它会**克制地**主动说一两句（久坐、深夜、切游戏、专注完成）。
4. 全部能力可一键关闭；截图不上云也能工作（本地 OCR 降级）。
5. 不改模组本体也能跑；以后想深度集成再改。

**非目标（这轮不做）**

- 不做键盘记录、不做剪贴板监听、不做麦克风常听。
- 不做"全屏录屏 + 上传视频"。
- 不改游戏平衡（不靠"看你工作"刷好感/金钱），最多加轻量 Buff，且默认关。

---

## 3. 三条技术路线对比

| | **A. 旁路代理 + 独立感知插件**（推荐） | **B. 只做独立插件**（不碰聊天） | **C. 直接改模组 IL** |
|---|---|---|---|
| 改模组本体 | 不改（只改 API 地址） | 不改 | 改，需 IL 补丁 + 重打包 |
| 联网 | 代理把 `deepseek_web_search` 注入 `tools` | 做不到（只能自己另发请求） | 加工具定义 + 解析服务端内容块 |
| 看屏幕 | 代理把环境文本/图片注入 `messages` | 只能自己调模型、自己弹气泡 | 改 `Content` 为多模态数组 |
| 主动说话 | 插件调 `Main.Say` | 同左 | 加定时器 + 复用模组记忆 |
| 工坊更新影响 | 无（模组换版也照常工作） | 无 | 每次更新都要重打补丁 |
| 维护成本 | 低 | 中 | 高（IL 文本补丁） |
| 失败影响面 | 代理挂了 → 退回直连，聊天照常 | 独立 | 改坏 → 聊天/游戏异常 |
| 工作量 | 10–14 人天到可用 | 6–8 人天（缺联网/视觉） | 20+ 人天且脆弱 |

**选 A**。C 只在最后做成"锦上添花"（比如让模组内出现「👀 看屏幕」按钮、思考气泡），不作为主线。

---

## 4. 推荐架构

```
┌──────────────────────────── VPet 进程 ────────────────────────────┐
│                                                                   │
│  ┌────────────────────┐        ┌──────────────────────────────┐   │
│  │ DeepSeekChatCustom │        │ PetEyes 插件（新增，独立 mod）│   │
│  │ （原样不动）        │        │  · 前台窗口/进程/空闲采集     │   │
│  │ ApiUrl=127.0.0.1   │        │  · 截图 + 本地 OCR            │   │
│  │        :19001/v1   │        │  · 活动时间线 / 日记          │   │
│  └─────────┬──────────┘        │  · 主动说话（Main.Say）       │   │
│            │ HTTP/SSE          │  · 设置窗 / 托盘 / 热键       │   │
│            ▼                   │  · 内嵌 127.0.0.1:19001 代理  │   │
│  ┌───────────────────────────────────────────────────────────┐   │
│  │            本地感知代理 LocalEyes Proxy（同进程 HttpListener）│   │
│  │  1) 注入 [屏幕环境] system 消息                              │   │
│  │  2) 按需附加截图（base64，或先 caption 再注入文本）           │   │
│  │  3) 合并 deepseek_web_search / deepseek_read_url 服务端工具   │   │
│  │  4) 归一化 SSE（剥掉服务端内容块，正文补 markdown 引用）      │   │
│  │  5) 失败即透明转发（passthrough）                            │   │
│  └───────────────────────────┬───────────────────────────────┘   │
└──────────────────────────────┼───────────────────────────────────┘
                               ▼
                 https://api.deepseek.com（或任意 OpenAI 兼容端点）
```

**为什么把代理放进插件进程而不是独立托盘程序**

- 与游戏同生共死，用户不需要多开一个东西；托盘常驻容易忘、容易被误关。
- 能直接读 `MW.Main`/`IGameSave` 的游戏内状态（体力/心情/等级）和 `Main.TimeHandle`，主动行为更自然。
- 配置、日志、活动时间线都在一个数据目录里，设置窗复用 WPF 现成能力。

> 若担心"代理崩了导致聊天不可用"：代理只用 `HttpListener` + 顺序代码，异常一律 `pass-through`；再加一个"开机自检 + 一键停用"开关。

---

## 5. 「看屏幕」感知管线

### 5.1 三层理解，逐层加钱

| 层 | 输入 | 手段 | 成本 | 默认 |
|---|---|---|---|---|
| L1 元数据 | 前台窗口句柄 → 进程名/Exe 路径/窗口标题；`GetLastInputInfo` 空闲秒数；是否全屏；是否有音频会话；窗口矩形/显示器 | Win32 P/Invoke | 0 | ✅ 常开 |
| L2 本地文本 | 前台窗口截图 → **系统 OCR**（`Windows.Media.Ocr`，你机器已装 `en-us` + `zh-cn` 语言包）→ 关键词 | 本地 CPU | 0 | ✅ 常开 |
| L3 视觉理解 | 降采样截图 → 视觉模型 → 结构化 JSON | 每张 ≤384 tokens | 按需 | ⛔ 默认关 |

### 5.2 采集与节流

- **轮询 5 秒**一次元数据；前台窗口/进程变化时立刻采一次（事件驱动，最多 1 次/2 秒）。
- 触发「看屏幕」（截图）的条件，取并集但受硬上限：
  1. 你在聊天里问到了屏幕/在干嘛（关键词 + 模组消息内容）；
  2. 主动陪伴 tick 判定"值得看一眼"；
  3. 窗口发生跨类切换（如 IDE → 浏览器 → 游戏）且距上次 ≥ 60 秒；
  4. 手动热键 / 托盘菜单「现在看一眼」。
- 硬上限：**默认 1 张/60 秒，20 张/小时，200 张/天**，超限自动降级到 L1/L2。
- 截图规范：只截**前台窗口矩形**（不是整屏），长边 ≤1280、JPEG q≈70（约 80–150 KB），物理像素坐标（适配 DPI/多屏），跳过最小化/全屏独占/锁屏/HDR 不可用的窗口。

### 5.3 活动分类

先规则、后模型，规则能覆盖 80%：

| 信号 | 判定 |
|---|---|
| `Code.exe` / `devenv.exe` / `idea64.exe` / `Cursor.exe` + 标题含文件名 | 写代码（可细分：调试/编辑/终端） |
| `chrome/msedge/firefox` + 标题页名 | 浏览网页（再按域名细分：文档、视频、社交、购物） |
| `vlc/potplayer/mpv` 或浏览器 + 标题含 B 站/YouTube | 看视频 |
| `steam`/游戏进程 + 全屏 | 打游戏 |
| `WINWORD/EXCEL/PowerPoint/Acrobat` | 文档/学习 |
| `WeChat/QQ/Discord/Telegram` | 聊天 |
| 空闲秒数 > 180 且无音频 | 离开/发呆 |
| 空闲秒数 < 5 且同类持续 | 专注中 |

产出统一结构（**这就是喂给模型的东西**）：

```json
{
  "app": "Code.exe",
  "appName": "Visual Studio Code",
  "category": "coding",
  "title": "DeepSeekChat.il — vpet-mods",
  "startedAt": "2026-12-14T14:05:00+08:00",
  "durationSec": 1680,
  "idleSec": 3,
  "confidence": 0.9,
  "evidence": ["process", "title", "ocr:『chat/completions』"],
  "sensitive": false
}
```

### 5.4 隐私闸门（在采集层就拦掉）

- **默认黑名单**：密码管理器（1Password/Bitwarden/KeePass）、银行/支付、隐私浏览窗口（标题含 "InPrivate"/"隐身"）、远程桌面、截图工具本身、`SystemSettings` 账号页。
- 命中黑名单 → **不截图**，只记一条"（已跳过敏感窗口）"，并让桌宠"知趣地不问"。
- 排除自身：VPet 窗口、聊天窗、PetEyes 设置窗永远不截。
- 截图**默认只在内存里流转**；需要留档时写入 `%LOCALAPPDATA%\DeepSeekWhale\eyes\`，保留 10 分钟后自动删（可在设置里改成不落盘/保留 24h）。
- 主开关：托盘图标变色 + 气泡提示"我在看屏幕"；**Ctrl+Alt+Shift+P** 一键暂停（暂停时桌宠会明确说"我先闭眼了"）。
- 设置里提供「只看应用名/不看窗口标题」「只本地不上云」「白名单模式」三档。

---

## 6. 上下文注入格式（代理侧）

在 `messages` 最前面插一条 `system`（不动人设，避免和模组里的 `Persona` 打架），预算 **≤300 tokens**：

```
[环境] 2026-12-14 周一 14:32，本地时间。主人在 Windows 桌面上。
[屏幕] 正在 Visual Studio Code 里编辑 DeepSeekChat.il（约 28 分钟，持续专注，键盘活动正常）。
[近期] 14:05 起写代码；13:40–14:05 在浏览器查 DeepSeek API 文档；13:20 前在 B 站看视频。
[状态] 桌宠：体力 62%、心情 78%、等级 12；已连续陪伴 1 小时 48 分。
[规则] 这些是后台感知信息，只在相关时自然使用；不要逐条复述，不要说"我看到你的屏幕"；
       被问起时可以说"我瞄了一眼/我大概猜得到"；不确定就说不确定。
[能力] 你可以调用 deepseek_web_search 联网查资料，回答事实问题请附来源链接。
```

要点：

- **不确定就说不确定**：视觉模型会幻觉，用小模型给的 `confidence` 过滤，低于 0.6 只说"好像"。
- **防"监视感"**：不给精确的 OCR 全文，只给分类 + 关键词；不报"你打了 327 个字"。
- **压制"我看不见"**：环境段存在时，注入的 `[规则]` 优先；同时建议把模组 `Persona` 里"看不见"相关表述删掉（改模组设置即可，不需要改代码）。

---

## 7. 「联网」怎么做

DeepSeek 现在已经开放了服务端搜索工具（2026-11 的全家桶应用 API），对 Chat Completions 只需在 `tools` 里加：

```json
"tools": [
  {"type": "deepseek_web_search", "name": "deepseek_web_search"},
  {"type": "deepseek_read_url",  "name": "deepseek_read_url"}
]
```

代理在转发时把这两个服务端工具**合并**进模组自己那 20 多个本地工具里（模组不认识它们，但服务端认识；本地 `tool_calls` 逻辑不会收到这两类调用，因为它们是服务端执行的）。

需要注意的三件事：

1. **内容块回传**：服务端搜索在响应里会插入 `server_tool_use` / `web_search_tool_result` 等非文本块，官方要求"下一轮原样回传"。模组只保存字符串 `Content`，会把它们丢掉。→ 代理自己按会话缓存这些块并在下一轮补回（这是代理存在的第二个理由）。
2. **SSE 兼容**：模组只认 `delta.content` / `delta.tool_calls` / `[DONE]`。代理要把服务端多出来的事件**过滤成纯文本 + markdown 引用**（`[标题](url)`），否则模组可能显示异常。
3. **参数被忽略**：开启搜索后，`temperature/top_p/stop/seed` 等由服务端接管，模组传的值无效——不影响使用，写进 FAQ 即可。

其他联网能力（可选、便宜）：

| 需求 | 方案 |
|---|---|
| 天气/时间/汇率 | 本地工具直接打 HTTP（Open-Meteo 免 Key），不花 token |
| 新闻/资讯 | RSS 抓取 → 摘要 |
| 读网页链接 | `deepseek_read_url`（服务端） |
| 免费视觉兜底 | 智谱 `GLM-4V-Flash`（免费额度）或本地 Ollama `qwen2.5-vl` |
| 语音（下一步） | 官方独立 ASR / TTS 接口，做"语音聊天 + 桌宠朗读" |

---

## 8. 主动陪伴（桌宠主动说话）

模组没有定时器，所以由 PetEyes 订阅 `Main.TimeHandle`（或自建 5 秒 timer），在 `MW.Dispatcher` 上调 `Main.Say(...)` 弹气泡。

| 触发 | 条件 | 话术方向 |
|---|---|---|
| 换任务 | 活动类别切换且停留 ≥3 分钟 | "换战场了啊" / "这个 bug 还没死心？" |
| 久坐 | 连续键鼠活动 ≥45 分钟 | "站起来，两分钟。真的。" |
| 长时间空闲 | 无输入 ≥10 分钟且无音频 | 自己玩 / 打盹，不来烦你 |
| 深夜 | 00:00 后仍在工作/游戏 | "再不睡我要睡了。" |
| 收工 | 从 coding/gaming 切到关机前/桌面 | "今天写了不少。" |
| 回归 | 隔天首次启动 | 结合昨天日记说一句 |

**防打扰三道闸**：单次冷却 15 分钟；每天上限 20 条（默认 8 条）；「安静时段」+「别打扰我」开关（与模组人设里的"用户要求安静立即收住"一致）。
每条主动发言都写入活动日记，代理下一轮把它作为"你刚才说过这句话"的上下文，避免重复。

可选：把活动映射成宠物行为——写代码 → `Main.Display("work")`；打游戏 → `play`；长文档 → `study`。以及 `MW.AddEffect("陪伴", 30, "eyes")` 之类轻增益。**默认关闭**，因为会改变游戏平衡。

---

## 9. 性能与成本

| 项 | 预估 |
|---|---|
| 元数据采样 | <1 ms/次，5 秒一次，可忽略 |
| 截图（GDI BitBlt，单窗口 1280px） | 10–30 ms，后台线程 |
| 本地 OCR（Windows.Media.Ocr，1600×900） | 80–250 ms，CPU |
| 视觉模型（`deepseek-v4-flash-vision-exp`） | 首次 1–3 s，图片计费 ≤384 tokens/张（与 V4-Flash 同价） |
| 环境文本注入 | 250–350 tokens/轮（可被上下文缓存命中） |
| 联网搜索 | 按官方工具价目表，另计调用费 |

**省钱策略**：变更检测（窗口标题/进程没变就不重复分析）；同一张图在会话内复用；图片只在"问屏幕/主动 tick"时附；给代理加**每日预算上限**（超过就只走 L1/L2 本地信号）。

---

## 10. 工程落地

### 10.1 新增两个 mod（不动原模组）

```
D:\Steam\steamapps\common\VPet\mod\
├── DeepSeekChatCustom\            ← 从工坊目录复制一份（可选，防工坊更新）
└── PetEyes\                       ← 新增
    ├── info.lps                   （vupmod#PetEyes / 作者 / intro）
    ├── icon.png
    └── plugin\PetEyes.dll
```

- 若担心工坊更新：把工坊模组**退订**、改用本地复制版；或保留工坊版、只把 `ApiUrl` 指向代理。
- PetEyes 是独立 `MainPlugin`，与模组各自注册，互不冲突（建议 M1 先实测双插件并存）。

### 10.2 技术选型

| 项 | 选择 | 理由 |
|---|---|---|
| 语言/框架 | C# / .NET 10（`net10.0-windows`），类库 + WPF 设置窗 | 与游戏同运行时，直接引用 `VPet-Simulator.Windows.Interface.dll` / `VPet-Simulator.Core.dll` |
| 截屏 | 先 `BitBlt`/`PrintWindow`；需要按窗口捕获/排除遮挡时上 `Windows.Graphics.Capture` | 前者简单稳定，后者支持单窗口、HDR |
| OCR | `Windows.Media.Ocr`（已装 zh-cn） | 零依赖零成本 |
| 代理 | `HttpListener`（避免 Kestrel 依赖进游戏进程） | 轻量、无额外包 |
| 视觉 | `deepseek-v4-flash-vision-exp`（同价）、GLM-4V-Flash（免费兜底）、Ollama 本地 | 三条路都留 |
| 存储 | `%LOCALAPPDATA%\DeepSeekWhale\eyes\`：`settings.json`、`activity.jsonl`、`diary\YYYY-MM-DD.md` | 与模组同目录，好找好备份 |
| Key | 复用模组 `chat.json` 里的 DPAPI 加密 Key（同用户可解密），或 PetEyes 自己存一份 | 避免你填两遍 |
| 设置界面 | WPF 窗口（可参考模组做法），托盘右键菜单 | 与模组风格一致 |

### 10.3 代理接口契约（最小集）

| 路由 | 行为 |
|---|---|
| `POST /v1/chat/completions` | 注入环境 system、按需附图、合并服务端工具、SSE 归一化、失败 passthrough |
| `GET /v1/models` | 透传上游；上游失败时返回本地缓存的模型名列表 |
| `GET /health` | 返回 `{ok, activity, budget, paused}` 供设置窗/自检 |
| `POST /v1/eyes/look` | 手动"看一眼"（返回结构化活动 + 可选图） |

### 10.4 分阶段里程碑

| 阶段 | 内容 | 产出/验收 | 估工 |
|---|---|---|---|
| **M0 准备** | 备份 `chat.json`/`conversation.json`；复制模组到 `mod\`；确认 `deepseek-v4-flash-vision-exp` 与搜索工具在你的 Key 下可用；定隐私默认值 | 能回滚；代理空壳能接住聊天 | 0.5–1 天 |
| **M1 骨架** | PetEyes 采集 L1 + 截图 + 本地代理注入 `[环境][屏幕]` 文本 | 问"我在干什么"能答出应用/时长/专注度；关掉插件聊天恢复正常 | 2–3 天 |
| **M2 视觉** | L2 OCR + L3 视觉（caption 模式 + 多模态模式二选一）；活动时间线；敏感窗口拦截 | 抽样 20 次，能正确区分「写代码/看视频/打游戏/看文档/聊天」，≥80% 正确；单张图成本与延迟达标 | 3–4 天 |
| **M3 联网+主动** | 服务端搜索工具 + 引用渲染；主动陪伴规则/冷却/静音；热键暂停 | "帮我查明天上海天气"能带链接；一天主动发言 ≤8 条且不重复 | 3–4 天 |
| **M4 记忆+设置** | 活动日记/日报、预算面板、黑白名单、白名单模式、托盘与设置窗、打包发布 | 断网/超额/敏感窗口三种异常可自愈；设置全部可存可恢复 | 3–4 天 |
| （可选）M5 深度集成 | 打 IL 补丁：模组内加「看屏幕」按钮与新工具、思考气泡、语音 | 需要重新评估 IL 维护成本 | 5+ 天 |

合计 **10–14 人天**到"日常可用"（M1–M4）。

### 10.5 验收清单（M4 结束时逐条勾）

- [ ] 代理停掉后，模组聊天功能完全正常（无感降级）
- [ ] 黑名单窗口出现时，无截图、无 OCR、桌宠不提及
- [ ] 暂停热键生效，托盘图标状态可辨
- [ ] 每日预算到顶后自动降级，不报错
- [ ] 全屏独占游戏下不黑屏刷屏、不误判
- [ ] 关掉全部感知后，原本的聊天/记忆/动作功能 100% 保留
- [ ] 明文 Key 不出现在任何日志/活动文件里

---

## 11. 风险与规避

| 风险 | 影响 | 规避 |
|---|---|---|
| 工坊更新覆盖模组目录 | 配置/改动丢失 | 本地副本 + 退订；或只保留"改 ApiUrl"这一处易重做的配置 |
| 模组源码只有 IL | 想加功能就要写 IL 补丁 | 主线不碰本体；新增能力全在新插件/代理里 |
| 服务端搜索的内容块与模组不兼容 | 报错/丢引用/多轮失忆 | 代理做协议 shim + 保真回归测试；异常 passthrough |
| `vision-exp` 是实验模型，且"视觉 + 工具调用"组合未验证 | 动作工具失灵 | 先做 **caption 两段式**（视觉模型只出描述，聊天仍用文本模型），M2 再试直传 |
| 视觉幻觉 | 桌宠瞎说"你在看猫片" | confidence 门槛 + "好像/可能"话术 + 只给分类不给细节 |
| 隐私顾虑 | 用户不信任 | 默认本地、默认关闭、可见指示灯、一键暂停、白名单模式 |
| 截图与 OCR 阻塞 UI | 卡顿 | 全部后台线程 + 限频；`Dispatcher` 只用于更新气泡 |
| 全屏独占/HDR/多屏 | 黑图、错位 | 检测后跳过；物理像素 + Per-Monitor DPI |
| 双插件冲突 | 加载失败/重复说话 | M1 先验证；PetEyes 不注册 `TalkAPI`，只调 `Main.Say` |
| 成本失控 | 账单 | 每日预算 + 变更检测 + 缓存 + 降级链 |
| 合规 | 发布风险 | 个人自用无碍；若上工坊需注明数据流、遵循 DeepSeek 服务协议与工坊规则 |

---

## 12. 需要你先定的事

1. **定位**：只要"能聊屏幕 + 能联网"，还是要"会主动关心我"？（决定 M3 做多重）
2. **隐私底线**：截图允许上云吗？能否接受"默认纯本地（窗口标题 + OCR），云端视觉要手动开"？
3. **预算**：每月 API 预算大概多少？我按这个设每日上限与模型路由。
4. **视觉通道**：用 DeepSeek 的 `deepseek-v4-flash-vision-exp`，还是免费 GLM-4V-Flash / 本地 Ollama？
5. **改不改模组本体**：接受"零改动 + 旁路代理"，还是希望最后在模组里看到原生入口（M5）？
6. **发布**：自用，还是打算上创意工坊？（影响打包、许可声明、默认隐私策略）

---

## 13. 参考资料

- DeepSeek 多模态模型（图片 ≤384 tokens/张）：<https://api-docs.deepseek.com/zh-cn/news/news260821/>
- DeepSeek 全家桶应用 API（`deepseek_web_search` / `deepseek_read_url`）：<https://api-docs.deepseek.com/zh-cn/news/news261113/>
- 构建 Chatbot（Chat Completions 下的工具写法与内容块回传）：<https://api-docs.deepseek.com/zh-cn/guides/build_a_chatbot/>
- Windows 屏幕捕获 API：<https://learn.microsoft.com/zh-cn/windows/apps/develop/media-authoring-processing/screen-capture>
- 免费视觉模型 GLM-4V-Flash：<https://docs.bigmodel.cn/cn/guide/models/free/glm-4v-flash>
