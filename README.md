# PetEyes · 会看屏幕、会自己联网的 VPet 桌宠

<p align="center">
  <img src="docs/screenshots/preview.png" alt="PetEyes 图标" width="120">
</p>

适用于 Steam 免费游戏[《虚拟桌宠模拟器》](https://store.steampowered.com/app/1920960/)（VPet）的第三方 MOD。它每隔几分钟瞄一眼你的屏幕，用一句 1~12 字的短话主动搭话；空闲时自己挑活干；遇到需要实时信息的问题，会先判断要不要联网，再查资料并把来源一起给你。还附带一个内置本地代理，让 DeepSeek 聊天类 MOD 也能获得屏幕上下文、联网和记忆压缩能力；另有表情包管理面板，支持导入图片和调整发送间隔。

<p>
  <strong>平台</strong> Windows 10/11 &nbsp;·&nbsp;
  <strong>运行时</strong> .NET 10 &nbsp;·&nbsp;
  <strong>形态</strong> VPet 代码插件 + 本地代理 &nbsp;·&nbsp;
  <strong>许可</strong> MIT
</p>

> **非官方项目。** 与 VPet、DeepSeek 官方均无关联；所有商标归各自所有者。

> [!WARNING]
> **请先读完下面的警告再使用。** 这个项目会截取你的屏幕并发送到第三方 AI 服务，会产生费用，并且以“代码插件”形式运行在游戏进程内、拥有你的用户权限。

![表情包管理面板](docs/screenshots/emote-panel.png)

---

## 目录

- [重要警告](#重要警告)
- [功能](#功能)
- [架构](#架构)
- [安装与使用](#安装与使用)
- [热键](#热键)
- [主要设置项](#主要设置项)
- [数据与日志](#数据与日志)
- [已知限制](#已知限制)
- [目录结构](#目录结构)
- [文档](#文档)
- [第三方与许可](#第三方与许可)
- [免责声明](#免责声明)
- [English summary](#english-summary)

---

## 重要警告

### 1. 截图会离开你的电脑

启用「看屏幕」或通过聊天类 MOD 提问时，插件会截取当前窗口/屏幕，发送到**你在设置里填写的 API 服务商**（默认是 `https://api.deepseek.com`）。

- 截图**可能包含密码、聊天记录、财务信息、工作资料、他人隐私**等敏感内容
- 截图存在于内存中，发完即丢；但**它确实被发送到了第三方服务器**，对方如何存储/训练取决于该服务商的隐私政策
- 插件会把自己（VPet 的窗口）涂黑，**但不会自动遮挡其他软件里的敏感信息**
- 建议：只在愿意上云的窗口前开启；不需要时关闭「看屏幕」；使用前自行评估隐私与合规风险
- 本项目**不提供任何代理加密、脱敏或本地模型保证**；若需完全本地化，请自行替换为本地模型并自行审查

### 2. 会产生 API 费用

- 本项目**不包含 API Key**，需要你自备；默认模型 `deepseek-flash`、默认走 DeepSeek 付费接口
- 主动说话、联网问答、聊天代理增强都会按 token/次计费（联网搜索另计约 0.005 元/次，以服务商价格为准）
- 设置里的「每日预算」是**本地软限制**（估算阈值），只能降低风险，**不能保证账单不超支**，也可能因汇率/价格变动而低估
- 估算：默认配置下主动说话一条约 ¥0.001；实际费用以服务商账单为准
- 建议：先从很低的日预算开始，观察一两天的 `peteyes.log` 再调高

### 3. 它拥有你的用户权限

这是运行在 VPet 进程内的**代码插件**，不是沙盒脚本。它会：

- 通过 GDI 截屏、读取前台窗口的**进程名与标题**、读取 VPet 自身状态
- 访问网络（直接连接你配置的 API；联网搜索走 DeepSeek Search API）
- 读写 `%LOCALAPPDATA%\DeepSeekWhale\...` 与本机配置文件
- 注册**全局热键**（`Ctrl+Alt+E`、`Ctrl+Alt+Q`→W→A→`Ctrl+Shift+Q` 中首个可用的联网问答键、`Ctrl+Alt+M`）
- 在 `127.0.0.1:19001` 启动一个**本地 HTTP 代理**，接收来自聊天模组的 OpenAI 兼容请求
- 对第三方「表情包」MOD 做**运行时反射接管**（停用其定时器、按可调间隔调用其显示方法）

**请只从你信任的来源下载，并在使用前审阅源码。** 首次启用时 VPet 会弹出代码插件检测报告（会列出访问网络、调用原生函数、文件访问等），这是预期行为；请确认你接受后再允许。

### 4. 隐私与合规

- 不要在共享电脑、公司/学校设备上，或未经他人同意时对包含他人信息的屏幕启用本插件
- `peteyes.log` 会记录回复片段、截图尺寸、花费等信息，**分享日志前请先脱敏**
- API Key 用 Windows DPAPI（当前用户）加密保存在 `%LOCALAPPDATA%\DeepSeekWhale\eyes\plugin.json` / `config.json`，不写入日志；但同一 Windows 用户仍可解密，请保护好你的账户
- **不要**把 `plugin.json`、`config.json`、`chat.json`、`*.bak-*`、日志或任何 API Key 提交到 Git
- 本仓库**不包含任何 API Key、聊天记录或本机运行配置**；如果你曾在测试文件或截图中暴露过 Key，请立即到服务商控制台**撤销并重新生成**

### 5. 会修改其他文件/其他 MOD 的设置

- `install-plugin.ps1` 会备份并修改 `VPet\Setting.lps`（写入 `onmod` / `passmod`）
- 若要让聊天类 MOD 用上代理增强，需要**手动把该 MOD 的 API 地址改成** `http://127.0.0.1:19001/v1`；`PetEyesProxy/install.ps1` 也会自动修改 `chat.json`（带备份）
- 这些改动是可回滚的（脚本会留 `.bak-*` 备份），但**请先自行备份游戏存档和配置**
- 本仓库**不包含** `DeepSeekChatCustom` 等第三方 MOD 的二进制/改名版本。第三方 MOD 的版权与许可归其作者；请勿把他人 MOD 的 DLL 打包进本仓库或在未经许可的情况下重新分发

### 6. 兼容性与无担保

- 仅支持 Windows + [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/)；构建依赖本机安装的 VPet DLL（见“安装与使用 → 构建”）
- 针对特定 VPet 版本与特定第三方 MOD 版本开发；游戏或 MOD 更新后可能失效或行为变化（表情包反射接管、聊天模组配置格式尤其容易受影响）
- 不保证任何特定效果或收益；按“现状”提供，**不提供任何明示或默示担保**（详见 [LICENSE](LICENSE)）

---

## 功能

| 功能 | 说明 |
|---|---|
| **主动看屏幕** | 每 N 分钟（默认 10）截一张当前屏幕，交给带视觉能力的模型说 1~12 个字；支持安静时段、每日条数上限、每日预算 |
| **自主行为** | 空闲时随机挑工作/学习/玩耍来做；体力过低会跳过；可在调节面板里改间隔或关闭 |
| **联网问答** | `Ctrl+Alt+W` 呼出：先让模型判断“要不要联网”，需要时走 DeepSeek Search API 并把来源一起显示；也可设为「总是联网 / 不联网」 |
| **聊天代理（内置）** | 游戏进程内启动 `127.0.0.1:19001` 的 OpenAI 兼容代理：给聊天类 MOD 注入时间/前台环境卡片、按意图附截图、联网注入、裁剪历史、压缩记忆、记账与预算降级 |
| **表情包管理** | 需装第三方 MOD「萝莉斯学会发送表情包」；面板可导入/打开四类心情图片，并接管其发送间隔（默认 1~2 分钟，可调） |
| **预算保护** | 日预算（默认 ¥0.35）、每日条数上限、安静时段；超预算会拒绝请求 |
| **全在游戏内** | 插件启动时在游戏进程里拉起代理，**不需要单独开托盘程序**；退出游戏随进程关闭 |

![联网问答面板](docs/screenshots/ask-panel.png)

---

## 架构

```
VPet（Windows，.NET 10）
├─ PetEyes.dll                       ← 插件（PetEyes.VPet/）
│  ├─ 主动说话 / 自主行为 / 热键与各面板
│  ├─ 联网问答（判断器 + Search API）
│  ├─ 表情包管理（反射桥接第三方表情包 MOD）
│  └─ 启动内置代理
└─ PetEyesProxy.dll                  ← 内嵌代理（PetEyesProxy/，在游戏进程内）
   └─ 监听 127.0.0.1:19001（OpenAI 兼容）
      ├─ 给聊天模组注入时间/前台窗口环境卡片
      ├─ 按意图附截图（当前用户提问时用高清）
      ├─ 时效类问题调用 DeepSeek Search API 注入检索结果
      ├─ 裁剪历史、压缩长期记忆
      └─ 记账、日/时预算、降级与日志
```

- 仓库包含两种形态：
  - `PetEyes.VPet/`：**插件版（推荐）**。直接读取 VPet 的当前聊天记录与前台窗口画面，内嵌代理，不需要单独开托盘程序。
  - `PetEyesProxy/`：**独立代理版**。可单独运行/调试；当插件检测到端口已有代理时会直接复用（不会重复启动）。
- `PetEyesProxy.exe` 独立托盘版仍保留在 `PetEyesProxy/`，用于单独运行/调试；**日常使用不需要它**。
- 与代理相关的配置在 `%LOCALAPPDATA%\DeepSeekWhale\eyes\config.json`；插件自己的配置在 `plugin.json`。

---

## 安装与使用

> 本仓库只包含源码与文档，**不含编译产物、第三方 MOD 或 API Key**。首次使用请按下面的顺序构建并安装。

### 环境

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)（构建）；运行只需要 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download)
- 已安装 VPet（Steam 版）
- 一个 OpenAI 兼容的 API 地址、模型名与 API Key；**看屏幕需要支持图像输入的模型**（默认 `deepseek-flash`）

### 构建

需要 .NET 10 SDK + Windows。

1. 打开 `PetEyes.VPet/PetEyes.VPet.csproj`，把其中引用 VPet DLL 的 `HintPath` 改成**你自己的 VPet 安装路径**（当前示例是 `D:\Steam\steamapps\common\VPet\...`）。
2. 按顺序构建（插件引用了代理程序集，先构建代理）：
   ```powershell
   cd PetEyesProxy
   dotnet build -c Release

   cd ../PetEyes.VPet
   dotnet build -c Release -warnaserror
   dotnet publish -c Release -r win-x64 --self-contained false -o dist
   ```
3. 如需构建独立代理版：
   ```powershell
   cd PetEyesProxy
   dotnet publish -c Release -o dist
   Copy-Item install.cmd,install.ps1,uninstall.ps1 dist
   ```
4. 打包/安装脚本：
   ```powershell
   cd ../PetEyes.VPet
   powershell -ExecutionPolicy Bypass -File install-plugin.ps1
   powershell -ExecutionPolicy Bypass -File package-workshop.ps1
   ```

提交前请确保 `.gitignore` 排除了：`bin/`、`obj/`、`dist/`、`workshop/**/plugin/*.dll`（如果你不想发布二进制）、`**/*.log`、`**/*.bak*`、`chat.json`、`plugin.json`、`config.json`、个人截图等本地文件。

### 安装到本机（插件版，推荐）

1. 关闭 VPet。
2. 在 `PetEyes.VPet/` 下运行（或手动复制 `dist\`）：
   ```powershell
   powershell -ExecutionPolicy Bypass -File install-plugin.ps1
   ```
   脚本会把 `PetEyes.dll` 与 `PetEyesProxy.dll` 放到 `VPet\mod\PetEyes\plugin\`，写入合法 `info.lps`，并备份/更新 `Setting.lps` 的启用项。
3. 启动 VPet → 设置 → MOD 管理 → 启用 PetEyes，并在代码检测报告里允许代码。
4. 点击 PetEyes 的「设置」，填入 API 地址/模型/Key（如已装 DeepSeek 聊天 MOD 会自动继承 `chat.json` 里的配置；**仍需确认 Key 是有效的**）。
5. 重启游戏；查看 `%LOCALAPPDATA%\DeepSeekWhale\eyes\plugin.log`。

> 部分 VPet 版本对本地 `mod` 目录插件的加载方式可能有差异；如果插件没有载入，可参考 [PetEyesProxy/README.md](PetEyesProxy/README.md) 中关于「插件（自主行为）」的说明。

### 可选：让聊天类 MOD 也获得屏幕/联网/记忆增强

1. 安装并启用 `DeepSeekChatCustom` 之类的聊天 MOD。
2. 把它的 API 地址改成：`http://127.0.0.1:19001/v1`。
3. 重启游戏。插件会自动启动内置代理；未改地址时聊天仍走原来的直连，不受影响。
4. 要撤销：把 API 地址改回原值（或使用 `PetEyesProxy` 的 `uninstall.ps1` 恢复备份）。

### 可选：独立运行 PetEyesProxy

1. 按上面的「构建 → 如需构建独立代理版」生成 `PetEyesProxy/dist/`。
2. 关闭 VPet 后，在 `dist/` 下运行 `install.cmd`（内部调用 `install.ps1`）。
3. 在 VPet 的 DeepSeekChatCustom 模组设置里把 API 地址改为 `http://127.0.0.1:19001/v1`；第一次运行时在代理设置里填入自己的 DeepSeek API Key。
4. 卸载/回滚使用同目录的 `uninstall.ps1`。更多细节见 [PetEyesProxy/README.md](PetEyesProxy/README.md)。

### 可选：表情包管理

需安装第三方 MOD「萝莉斯学会发送表情包」（创意工坊 `3027023665`）。

- 图片放在 MOD 根目录四个文件夹：`HappyImage`（开心）、`NomalImage`（普通）、`PoorConditionImage`（低落）、`IllImage`（生病）；支持 png/jpg/jpeg/gif/bmp/tif
- 入口：桌宠右键菜单「表情包管理…」、`Ctrl+Alt+M`，或 PetEyes 设置里的「表情包…」按钮
- 面板可分别导入图片、打开文件夹、调整发送间隔；导入后即时重载
- 默认由 PetEyes 接管发送节奏（默认 1.0~2.0 分钟，可设小数分钟）；取消接管会恢复该 MOD 原生的 1~2 分钟
- 每张**固定显示 6 秒**（该 MOD 写死，此处无法调整）

---

## 热键

| 热键 | 作用 |
|---|---|
| `Ctrl+Alt+E` | 调节面板：主动说话 / 自主行为间隔 |
| `Ctrl+Alt+Q` 起自动降级 | 联网问答（依次尝试 `Ctrl+Alt+Q` → `W` → `A` → `Ctrl+Shift+Q`，本机最终为 `Ctrl+Alt+W`，实际按键见日志） |
| `Ctrl+Alt+M` | 表情包管理面板 |

热键注册失败不会影响其他入口：仍可通过 VPet 的 MOD 设置打开面板。

---

## 主要设置项

保存在 `%LOCALAPPDATA%\DeepSeekWhale\eyes\plugin.json`：

| 设置 | 默认 | 说明 |
|---|---|---|
| `ApiUrl` | `https://api.deepseek.com` | OpenAI 兼容接口基地址 |
| `Model` | `deepseek-flash` | 需支持图像输入才能看图 |
| `KeyProtected` | 空 | Windows DPAPI 加密后的 Key；**不要提交/分享** |
| `ProactiveEnabled` / `MinGapMinutes` | 开 / 10 | 主动说话开关与最短间隔（分钟） |
| `DailyLimit` | 12 | 每天最多主动发言条数 |
| `QuietStart` / `QuietEnd` | 23:30 / 08:00 | 安静时段 |
| `ScreenEnabled` / `MaxEdge` | 开 / 1600 | 是否截图及截图长边 |
| `AutoActionEnabled` / `ActionMin…Max` | 开 / 18~45 | 自主行为开关与间隔（分钟） |
| `DailyBudgetYuan` | 0.35 | 每日预算（元）——本地软限制 |
| `WebSearchMode` | `auto` | `auto` 先判断是否需要联网；`always` 总是联网；`never` 不联网 |
| `ProxyEnabled` / `ProxyPort` | 开 / 19001 | 内置代理开关与端口 |
| `EmoteTakeover` / `EmoteMin…Max` | 开 / 1.0~2.0 | 表情包接管与发送间隔（分钟，可小数） |

代理侧配置（`...\eyes\config.json`）包括截图黑名单进程、历史轮数、搜索每日上限、日/时预算等，详见 [PetEyesProxy/README.md](PetEyesProxy/README.md)。

---

## 数据与日志

| 路径 | 内容 |
|---|---|
| `%LOCALAPPDATA%\DeepSeekWhale\eyes\plugin.json` | 插件配置（含加密 Key） |
| `%LOCALAPPDATA%\DeepSeekWhale\eyes\config.json` | 代理配置（含加密 Key） |
| `...\eyes\plugin.log` / `peteyes.log` | 运行日志（含回复片段，分享前请脱敏） |
| `...\eyes\ledger.json`、`plugin-spend.json` | 花费记录 |
| `...\eyes\look.jpg` 等 | 诊断截图，约 1 分钟后自动清理；聊天/主动截图不落盘 |
| `%LOCALAPPDATA%\DeepSeekWhale\chat.json` | 聊天类 MOD 配置（API 地址/人设；由该 MOD 管理，修改前请备份） |

彻底移除：取消订阅/删除 MOD 目录，删除 `VPet\mod\PetEyes\`，删除 `%LOCALAPPDATA%\DeepSeekWhale\eyes\`（会丢失账本与日志），并把聊天 MOD 的 API 地址改回原值。

---

## 已知限制

- 聊天代理的回复是**整段返回**（非流式），为了统一剔除工具/状态/多余来源行
- 全屏独占游戏可能截到黑图，此时只上报窗口信息
- 环境卡片注入日期，模型本身对“今天几号”没有固有概念；个别回答仍可能不准确
- 自动联网判断器会额外发起一次**极小**的模型调用（约 45 输入 tokens）；极端情况下可能误判
- 联网搜索使用 **DeepSeek Search API**（`/v1/tools/search`）；换用其他服务商时需要相应调整或关闭联网
- 高峰/空闲时段按估算规则划分，不处理法定节假日
- 表情包功能依赖第三方 MOD 的内部方法名/字段名；对方更新后可能失效（届时会退化为“未找到/无效果”）
- 仅支持 Windows；构建产物与第三方 MOD 的二进制不在本仓库内

---

## 目录结构

```
.
├─ PetEyes.VPet/              VPet 插件源码（推荐入口）
│  ├─ *.cs                    Plugin.cs、ModConfig.cs、EmoteForm.cs、EmoteMod.cs 等
│  ├─ install-plugin.ps1      安装到本机 VPet
│  ├─ package-workshop.ps1    生成 Steam 创意工坊包
│  ├─ WORKSHOP.md             上传创意工坊流程
│  └─ workshop/               创意工坊模板（README、LICENSE）
├─ PetEyesProxy/              本地代理源码（可独立运行，也可被插件内嵌）
│  ├─ src/                    代理、重写、搜索、记账等 C# 源码
│  ├─ persona/                人设配置说明与示例
│  ├─ install.cmd / install.ps1
│  ├─ uninstall.ps1
│  └─ README.md
├─ docs/                      设计方案、实施记录与 README 截图
│  ├─ screenshots/            README 用截图
│  ├─ VPet-DeepSeek-看屏幕与联网-实施方案v2.md
│  └─ VPet-DeepSeek-屏幕感知-初步方案.md
├─ LICENSE                    MIT
└─ README.md
```

---

## 文档

- [VPet-DeepSeek-看屏幕与联网-实施方案v2.md](docs/VPet-DeepSeek-看屏幕与联网-实施方案v2.md)
- [VPet-DeepSeek-屏幕感知-初步方案.md](docs/VPet-DeepSeek-屏幕感知-初步方案.md)
- [PetEyesProxy/README.md](PetEyesProxy/README.md)
- [PetEyes.VPet/WORKSHOP.md](PetEyes.VPet/WORKSHOP.md)
- [PetEyesProxy/persona/README.md](PetEyesProxy/persona/README.md)

---

## 第三方与许可

- 本项目代码以 **MIT** 许可发布（见 [LICENSE](LICENSE)），Copyright (c) 2026 PetEyes contributors。
- VPet、DeepSeek 及其他第三方 MOD（含 `DeepSeekChatCustom`、「萝莉斯学会发送表情包」等）的代码、图片与二进制**不在本仓库**，其版权归各自作者所有；本仓库不授予再分发它们的权利。
- 本仓库不含任何 API Key、个人配置或聊天记录。

## 免责声明

本项目为个人自用工具，按“现状”提供，不附带任何明示或默示担保。使用本项目造成的任何费用、数据泄露、游戏异常、MOD 冲突或其他损失，由使用者自行承担。请遵守你所在地区的法律法规以及所使用 API 服务商的条款。

---

## English summary

<details>
<summary>Show English summary</summary>

PetEyes is an unofficial Windows plugin for [VPet](https://store.steampowered.com/app/1920960/) that gives the desktop pet "eyes" and a "network":

- periodically screenshots the screen and sends it to a vision-capable LLM (default: DeepSeek) for short proactive remarks;
- performs self-directed activities when idle;
- provides an auto-classified web-search Q&A panel;
- runs an embedded OpenAI-compatible local proxy (`127.0.0.1:19001`) that enhances chat mods with time/foreground context, screenshots, web search, history trimming, memory compression, cost tracking and budget limits;
- optionally manages a third-party emote mod.

**Requirements:** Windows 10/11, .NET 10 (Desktop Runtime for running; SDK for building from source), VPet (Steam), and your own OpenAI-compatible API endpoint/model/API key (a vision-capable model is required for screen awareness). The repository contains source code and docs only — no compiled binaries, third-party mods, API keys, chat logs or local configuration.

**Warnings:** screenshots are sent to a third-party AI service and may contain sensitive information; API usage costs money and the local budget is only a soft limit; the plugin is a code plugin with full user privileges, reads foreground process names/titles, registers global hotkeys, modifies `Setting.lps` and hosts a local HTTP proxy. Only download from a source you trust and review the source before use. Third-party mods are not included. Provided as-is, with no warranty; not affiliated with VPet or DeepSeek.

**License:** MIT — see [LICENSE](LICENSE).

</details>
