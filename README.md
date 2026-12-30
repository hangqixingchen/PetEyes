# PetEyes

给 [VPet](https://store.steampowered.com/app/1920960/VPet/) 桌宠接上 DeepSeek 的「眼睛」和联网搜索能力的实验项目。

这个仓库包含两种实现方式：

| 目录 | 说明 |
|---|---|
| `PetEyesProxy/` | 本地 HTTP 代理（默认 `127.0.0.1:19001`）。在 VPet 的 **DeepSeekChatCustom** 模组里把 API 地址指向它即可：代理负责注入屏幕画面、按需联网搜索、关闭思考模式、压缩历史、记账和预算控制。 |
| `PetEyes.VPet/` | VPet 插件版。直接读取 VPet 的当前聊天记录与前台窗口画面，用 VPet 自己的气泡、窗体和动作说话、提问或做表情。 |

> 当前实现面向 Windows 与 VPet，需要 .NET 10 SDK。API Key 只保存在本机，并由 Windows DPAPI（当前用户）加密；**本仓库不包含任何 API Key**。

## 目录结构

```
.
├─ docs/                      设计方案与实施记录
├─ PetEyesProxy/              本地代理版
│  ├─ src/                    代理、重写、搜索、记账等 C# 源码
│  ├─ persona/                人设配置说明与示例
│  ├─ install.cmd / install.ps1
│  └─ uninstall.ps1
├─ PetEyes.VPet/              插件版
│  ├─ *.cs                    VPet 插件源码
│  ├─ install-plugin.ps1      安装插件到 VPet mod 目录
│  ├─ package-workshop.ps1    打 Steam 创意工坊包
│  ├─ WORKSHOP.md             上传创意工坊流程
│  └─ workshop/               工坊包模板（README、LICENSE）
├─ LICENSE                    MIT
└─ README.md
```

## 快速开始

### 1. PetEyesProxy（代理版）

1. 安装 [.NET 10 SDK](https://dotnet.microsoft.com/)。
2. 构建并安装：

```powershell
cd PetEyesProxy
dotnet publish -c Release -o dist
Copy-Item install.cmd,install.ps1,uninstall.ps1 dist
# 关闭 VPet
.\dist\install.cmd
```

3. 在 VPet 的 DeepSeekChatCustom 模组设置里把 API 地址改为 `http://127.0.0.1:19001/v1`；第一次运行时在代理设置里填入自己的 DeepSeek API Key（详见 [PetEyesProxy/README.md](PetEyesProxy/README.md)）。

### 2. PetEyes.VPet（插件版）

1. 关闭 VPet。
2. 如需本机编译，先按自己的 VPet 安装位置调整 `PetEyes.VPet/PetEyes.VPet.csproj` 中的 `HintPath`（默认是 `D:\Steam\steamapps\common\VPet\`）。
3. 构建并安装：

```powershell
cd PetEyes.VPet
dotnet publish -c Release -r win-x64 --self-contained false -o dist
powershell -ExecutionPolicy Bypass -File install-plugin.ps1
```

4. 重新打开 VPet，在 **设置 → MOD 管理** 里启用 PetEyes 并允许代码。安装和打包细节见 [PetEyes.VPet/WORKSHOP.md](PetEyes.VPet/WORKSHOP.md)。

> 该版本 VPet 对本地 `mod` 目录插件的加载方式可能有差异；如果插件没有载入，可参考 `PetEyesProxy/README.md` 中关于「插件（自主行为）」的说明。

## 安全与隐私

- 仓库中不包含 API Key、聊天记录或本机运行配置。
- API Key 通过 Windows DPAPI 加密后只保存在本机（例如 `%LOCALAPPDATA%\DeepSeekWhale\eyes\` 或 VPet 模组配置中），需要首次使用时在设置界面填写。
- 截图仅用于理解当前提问/主动问候；截图、聊天和账本等运行数据都在本机，不会提交到仓库。
- `chat.json`、`config.json`、`chat.json.safety-backup`、`_q*`、`_test-*` 等本地文件已被 `.gitignore` 忽略。请勿手动把它们加入 Git。
- 如果你曾在测试文件或截图中写入过 API Key，发布前或升级时请到 DeepSeek 控制台**撤销并重新生成**该 Key。
- 本项目会读取屏幕画面并发送给 DeepSeek API，请在使用前确认你接受相应的隐私影响，并避免在敏感窗口中使用。

## 文档

- [VPet-DeepSeek-看屏幕与联网-实施方案v2.md](docs/VPet-DeepSeek-看屏幕与联网-实施方案v2.md)
- [VPet-DeepSeek-屏幕感知-初步方案.md](docs/VPet-DeepSeek-屏幕感知-初步方案.md)
- [PetEyesProxy/README.md](PetEyesProxy/README.md)
- [PetEyes.VPet/WORKSHOP.md](PetEyes.VPet/WORKSHOP.md)
- [PetEyesProxy/persona/README.md](PetEyesProxy/persona/README.md)

## License

MIT，见 [LICENSE](LICENSE)。
