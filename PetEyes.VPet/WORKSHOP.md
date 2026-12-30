# 上传到创意工坊：完整流程

## 1. 关掉 VPet

插件 DLL 被游戏占用时无法替换。

## 2. 装新版本

```powershell
cd <本目录>
powershell -ExecutionPolicy Bypass -File install-plugin.ps1
```

它会：
- 把 `dist\PetEyes.dll` 复制到 `VPet\mod\PetEyes\plugin\`
- 写一份**格式正确**的 `info.lps`（注意：千万不要加裸文本的 `lang` 行，VPet 会判"该模组已损坏"）
- 生成 `icon.png`
- 在 `Setting.lps` 里把 `peteyes` 加进 `onmod` / `passmod`（`Setting.lps` 已自动备份）

## 3. 打开 VPet 验证

- 设置 → MOD 管理：PetEyes 应显示正常（不是"已损坏"）
- 勾启用，允许代码（会弹代码检测报告，见 README 的说明）
- 点「设置」填 API 地址/模型/Key（装过 DeepSeek 聊天 MOD 的话会自动继承，通常不用填）
- 重启游戏

日志：`%LOCALAPPDATA%\DeepSeekWhale\eyes\plugin.log`
正常应看到：

```
[plugin] 启动：数据目录=...
[plugin] API 就绪：https://api.deepseek.com / deepseek-flash / Key 已配置（已隐藏）
[plugin] 说：又在改这个。
```

前 2 分钟是热身期，之后每 `MinGapMinutes`（默认 10）分钟最多说一句。

## 4. 打包工坊目录

```powershell
powershell -ExecutionPolicy Bypass -File package-workshop.ps1
```

产物：`workshop\PetEyes\`

```
info.lps
icon.png        512x512
preview.png     1024x1024（工坊预览图）
README.md       用户向说明
LICENSE         MIT
plugin\PetEyes.dll
```

## 5. 上传

VPet → 设置 → MOD 管理 → 选中 PetEyes → 「上传至 Steam」。

首次上传会分配工坊物品 ID，游戏会把它写回 `info.lps`；之后更新用「更新至 Steam」。

## 6. 上传前自查清单

- [ ] 关掉游戏后重新打开，`plugin.log` 有"启动"和"API 就绪"
- [ ] 等 10 分钟以上，桌宠确实主动说过话
- [ ] 触发过一次"自己找活干"（体力 > 25、空闲时）
- [ ] MOD 设置窗口能打开、保存、测通连接
- [ ] 关掉 MOD 后游戏一切正常
- [ ] README 里的隐私说明与实际行为一致（截图不落盘、桌宠窗口被遮挡）
- [ ] 没有把个人 API Key 打进包里（检查 `plugin.json` 不在 mod 目录内）

## 架构说明（给维护者）

自包含单 DLL，**代理已经内置进游戏进程**，不再需要"启动桌宠眼睛"那个托盘程序：

| 文件 | 职责 |
|---|---|
| `Plugin.cs` | 生命周期、60 秒心跳、主动说话、自主行为、启动内置代理 |
| `PetEyesProxy.dll` | 内置代理：截图注入、联网搜索、记忆压缩、记账（游戏进程内监听 127.0.0.1:19001） |
| `ScreenGrab.cs` | 截屏（GDI）、遮挡桌宠窗口、前台窗口识别 |
| `Llm.cs` | OpenAI 兼容调用、用量计费 |
| `ModConfig.cs` | 设置持久化、DPAPI 加密 Key、从聊天 MOD 继承配置 |
| `SettingsForm.cs` | MOD 设置界面（WinForms） |
| `Dpapi.cs` | DPAPI 与日志 |

旧的 `PetEyesProxy`（同工作区的另一个项目）仍然可用，但**只是给本机用的增强版**，
它通过改写请求给聊天 MOD 注入屏幕上下文、联网搜索、记忆压缩；
工坊版本不需要它，也不会与它冲突（插件在说话时，代理的托盘播报会自动让位）。

## 内置代理（不再需要外部程序）

启动游戏时，插件会在**游戏进程内**拉起代理并监听 `127.0.0.1:19001`。
DeepSeek 聊天模组的 API 地址如果指向这个端口，聊天就会自动获得：
屏幕上下文、按需高清截图、联网搜索、记忆压缩、每日预算。

- 如果检测到端口上已经有代理（例如你还开着旧的托盘程序），插件会**复用它**，不会重复启动
- 退出游戏时内置代理随之停止，不会残留进程
- 日志分两份：`plugin.log`（插件）、`peteyes.log`（代理）