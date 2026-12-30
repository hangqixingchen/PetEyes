# PetEyes Proxy

给 VPet 的 **DeepSeekChatCustom** 模组加上「看屏幕」和「联网」的本地小代理。

**模组本身一行代码都不用改**，只在它的 MOD 设置里把 API 地址改成 `http://127.0.0.1:19001/v1`。

---

## 功能状态（2026-12-14）

| 需求 | 状态 | 说明 |
|---|---|---|
| 每几分钟识别屏幕并主动问好 | ✅ 已生效 | 每 10 分钟看一次屏幕，结合画面用**托盘气泡**说一句（`Proactive.MinGapMinutes`） |
| 主动提问时更清晰的截图 | ✅ 已生效 | 你问屏幕相关问题时用 1920px + `detail:original`；主动问候用 1280 + low |
| 每次截图后清理 | ✅ 已生效 | 截图只在内存过一手；诊断图 10 分钟后自动删；每 30 分钟跑一次清理 |
| 定期总结记忆、防止过大 | ✅ 已生效 | 超过 40 条或 60KB 时压缩成一段摘要 + 最近 16 条，自动备份（只在 VPet 关着时做） |
| 自己检查状态、随机学习/工作/玩 | ⏳ 待启用 | VPet 插件已写好并装进 `mod\PetEyes`，但这份 VPet 版本**不加载本地 mod 目录里的插件**（详见下方「插件」） |
| 检查成果 | ✅ | 见文末「实测记录」 |

### 插件（自主行为）怎么启用

插件文件已经就位：`D:\Steam\steamapps\common\VPet\mod\PetEyes\{info.lps, plugin\PetEyes.dll}`，`Setting.lps` 里也已写入 `onmod`/`passmod`。但实测：

- 本地 `mod\` 目录里的插件 DLL **不会**被 VPet 加载（工坊 mod 的会）；
- 手动把一个假工坊条目加进 `Setting.lps` 也不会加载（VPet 只认 Steam 真正订阅过的物品）。

所以请先在 **VPet → 设置 → MOD 管理** 里看一眼有没有 **PetEyes**：

- **有** → 点「启用」+「允许代码」，重启游戏，插件日志会写到 `%LOCALAPPDATA%\DeepSeekWhale\eyes\plugin.log`；
- **没有** → 说明这一版 VPet 不支持本地 mod 插件，只能走「把插件代码并进某个工坊 mod」的路线（需要改那个 mod 的 DLL，风险更高，要单独评估）。

插件工作后，托盘播报会自动让位（检测到 `plugin.log` 15 分钟内有更新就不再重复说话）。

---

## 它做了什么

```
VPet 模组  →  http://127.0.0.1:19001/v1  →  PetEyes Proxy  →  api.deepseek.com
                                              │
                      ① 关掉思考模式（默认，省钱大头）
                      ② 夹住 max_tokens、历史只留 10 轮
                      ③ 塞一张「环境卡片」（时间/前台窗口/停留时长）
                      ④ 问屏幕相关的事时，附一张前台窗口截图
                      ⑤ 问时效性的事时，代理先调 Search API，把结果注入后再回答
                      ⑥ 记账，超预算自动降级
```

实测成本（`deepseek-flash`，空闲时段，真实账单）：

| 场景 | 输入 tokens | 缓存命中 | 输出 | 单次花费 |
|---|---|---|---|---|
| 普通闲聊 | ~1200 | ~1024 | ~5 | ¥0.0002 |
| 看屏幕（带图） | ~1070 | 0 | ~15 | ¥0.0011 |
| 联网搜索 | ~1250 | ~128 | ~12 | ¥0.0062（含 Search API 0.005/次） |

按 60 轮闲聊 + 3 次搜索/天估算，约 **¥1–3/月**（空闲时段；高峰翻倍）。日上限默认 `¥0.35`，到顶会自动降级。

---

## 安装（三步）

1. **确认 .NET 运行时**：需要 `.NET 10 Desktop Runtime`（`dotnet --list-runtimes` 里应有 `Microsoft.WindowsDesktop.App 10.x`）。
2. **双击 `install.cmd`**。
   它会：复制程序到 `%LOCALAPPDATA%\DeepSeekWhale\eyes\app`、从模组配置读 API Key、把模组的 API 地址切到本代理（**自动备份** `chat.json`）、启动托盘。
3. **重启 VPet**，然后随便聊一句。托盘出现蓝色眼睛图标就成功了。

开机自启：`install.ps1 -Autostart`（在启动文件夹放快捷方式）。

---

## 日常使用

| 操作 | 说明 |
|---|---|
| 托盘左键双击 | 打开健康检查页（今日花费、当前窗口、预算） |
| 托盘右键 → 暂停感知 | 等同热键 **Ctrl+Alt+Shift+P**：不截图、不联网，聊天照常 |
| 托盘右键 → 现在看一眼（诊断） | 立刻截一张前台窗口存到数据目录，用来看"它到底看到了什么" |
| 托盘右键 → 查看日志 | `peteyes.log`：每次请求的 token、花费、是否带图/联网、来源条数 |

**它看不到自己的窗口**：你在 VPet 聊天框里打字时，前台窗口是 VPet 自己；代理会自动退回到"聊天之前你在用的那个窗口"去截图（必要时用 PrintWindow，避免被挡住）。

---

## 配置（`%LOCALAPPDATA%\DeepSeekWhale\eyes\config.json`）

改完重启代理生效（托盘 → 退出，再双击 exe）。

| 字段 | 默认 | 说明 |
|---|---|---|
| `Port` | 19001 | 监听端口，改了记得同步改模组里的 API 地址 |
| `ThinkingEnabled` | false | 思考模式。**关着才便宜**；开了每轮多花 5–10 倍 |
| `MaxTokens` | 400 | 单轮输出上限（人设本来只要 1–12 字） |
| `HistoryTurns` | 10 | 只保留最近 N 轮对话 |
| `Screen.Mode` | auto | `auto` 按意图附图 / `always` 每条都带（贵）/ `never` 从不带 |
| `Screen.MaxEdge` | 1600 | 截图长边像素 |
| `Screen.BlacklistProcesses` | 密码管理器等 | 命中就不截图、不读标题 |
| `Search.Enabled` | true | 联网总开关 |
| `Search.DailyLimit` | 5 | 每天最多搜几次（预算够可以调到 10） |
| `Search.ResultCount` | 5 | 每次取几条结果（注入上下文，影响 token） |
| `Search.UnitCost` | 0.005 | Search API 单价，只用于记账 |
| `Search.UseServerTool` | false | 备用路线：改用服务端 `web_search` 工具（会和桌宠动作工具冲突，不建议开） |
| `Budget.DailyYuan` | 0.35 | 日预算（≈10 元/月） |
| `Budget.HourlyYuan` | 0.08 | 小时上限，防手滑连发 |

降级阶梯：用到 70% 关联网 → 85% 关截图 → 100% 只留纯文本对话。降级不会让聊天报错，也不会让它谎称查过。

---

## 隐私

- 截图**只在内存里过一手**，发完就丢；只有"现在看一眼（诊断）"会落盘（自己删）。
- 默认黑名单：1Password / Bitwarden / KeePass / 远程桌面 / 标题含"密码/银行/InPrivate/隐身"的窗口 → 既不截图也不读标题。
- 只读取"前台窗口的进程名 + 标题 + 停留时长"，不记录键盘、不读剪贴板、不常开录音。
- API Key 用 DPAPI（当前用户）加密存在 `config.json`，不写日志。

---

## 已知限制（都是实测出来的）

1. **回复是"整段出现"而不是逐字出现**。为了能统一剔除内心独白、服务端状态标签、模型自己重复写的"来源"行，代理会先收齐再一次性发给模组。桌宠回复短，体感差异很小。
2. **全屏独占的游戏可能截到黑图**，此时只报进程名（"你在打游戏"），不影响聊天。
3. **来源只显示站点名 + 域名**，最多 3 条（搜索结果的原始 URL 带有大量追踪参数，全塞进气泡会非常难看）。
4. **法定节假日没处理**：高峰/空闲按"工作日 9–12、14–18"近似。
5. 模型对"今天几号"没有内在概念，必须靠环境卡片；卡片里已注入日期，实测能把"上海今天天气"搜对。

---

## 故障排查

```powershell
# 分段诊断：DNS / TCP 443 / HTTPS /models
PetEyesProxy.exe --ping

# 三条真实请求自检（花几分钱），验收「闲聊 / 看图 / 联网」
PetEyesProxy.exe --selftest

# 前台跑，看每一次改写和计费
PetEyesProxy.exe --console
```

| 症状 | 处理 |
|---|---|
| 模组报"由于目标计算机积极拒绝…(127.0.0.1:19001)" | 代理没在跑。双击桌面「启动桌宠眼睛」，或托盘图标在线（蓝色眼睛）即可 |
| 模组报"连接失败"/超时 | 代理在跑但上游连不上：跑 `--ping` |
| 模组报 502 | 上游连不上：跑 `--ping`，多半是网络问题 |
| 回复里没有来源 | 不是联网轮次；或当日搜索次数到顶（日志会写"检索被限制"） |
| 它说"只看到咱俩的对话框"/"视频窗口不在前台" | 旧版本 bug（把桌宠自己的窗口当成目标截了）。现在截图会把桌宠窗口涂黑；用托盘「现在看一眼」可确认它到底看到了什么 |
| 它说"字太小看不清" | 默认 `detail:low`（512×512，省钱）。让它读文字时问法带"写的什么/这段代码/报错"，会自动用高清 |
| 花费涨得快 | 看 `peteyes.log` 里 `图=True` 的比例；把 `Screen.Mode` 改成 `never` |
| 代理自己消失了 | 看 `peteyes.log` 末尾：有「用户从托盘退出」= 手动退出；有「未处理异常」= 崩溃；**什么都没有 = 被外部结束** |

---

## 建议顺手改一句人设

模组原来的性格提示词写着"看不见""不能联网""不冒充看过的作品"，会和现在的能力打架。`persona\` 目录里有改好的完整版和精简版：

```powershell
powershell -ExecutionPolicy Bypass -File persona\apply-persona.ps1
```

（会自动备份 `chat.json`，重启 VPet 生效；`-Revert` 可还原。）

---

## 卸载 / 回滚

```powershell
# 停进程、删开机自启、把模组 chat.json 恢复成安装前的备份
powershell -ExecutionPolicy Bypass -File uninstall.ps1

# 连数据目录一起删（会丢失账本、日志、配置）
powershell -ExecutionPolicy Bypass -File uninstall.ps1 -Purge
```

也可以只回滚模组配置：`PetEyesProxy.exe --restore-mod`。

---

## 数据目录

```
%LOCALAPPDATA%\DeepSeekWhale\eyes\
├── app\               程序本体
├── config.json        配置（含 DPAPI 加密的 Key）
├── ledger.json        今日花费/请求数/搜索数
├── peteyes.log        运行日志
└── selftest\          自检用的临时账本
```
