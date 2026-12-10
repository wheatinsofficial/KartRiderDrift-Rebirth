# KartRiderDrift-Rebirth

**本项目所有内容均由 AI 完成，作者本人不懂代码、不懂程序、不懂开源，如有任何不妥或侵权内容，请联系作者删除。**

---

给《跑跑卡丁车：漂移》（KartRider: Drift）Steam 版做的一个离线启动器：本机起一个模拟服务端，让已经停服的客户端重新能登录、进车库、跑计时赛。

> **版本 0.1.82 — 早期可用版本，不是完全体。** 大厅、车库、改装、计时赛、等级与卢币已经跑通；成就/进度点数、排行榜、多人房间仍有缺口，详见[已知限制](#已知限制)。

> **关于数据**：成品在 [Releases](../../releases) 里，是**单文件 exe**，协议应答骨架与数值表已内嵌其中，下载即可用；需要改数值或自己编译时，数据也在仓库的 `assets\` 里（来源与授权状态见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)）。

---

## 它能做什么

- **离线登录**：不需要官方服务器，不需要联网，登录、车库、改装全部走本机
- **完整车库**：全新存档默认已拥有全部车辆与道具（原厂状态，无成绩）
- **计时赛**：成绩、幽灵车回放按客户端本地存档保存，可继承 `%LOCALAPPDATA%\KartDrift` 里已有的记录
- **等级与卢币**：按客户端 pak 里的真实经验曲线计算，每局结算会推进等级
- **界面**：Material 3 风格的自绘 WinForms，深色/浅色切换、DPI 感知、窗口任意拉伸

### 界面

![启动页](docs/screenshots/page0.png)

![车库](docs/screenshots/page1.png)

![设置](docs/screenshots/page2.png)

## 前置条件

1. **已经装了游戏本体**：Steam 版《跑跑卡丁车：漂移》，且是能离线运行的那份客户端。本项目**不包含任何游戏文件**。
2. **Windows 10 / 11 x64**。基于 .NET Framework 4.x，系统自带，不需要额外装运行库。
3. **端口 10207 空闲**，且回环连接不被代理劫持（程序会自动清掉 `http_proxy` 一类环境变量；开梯子不影响，环回流量不经过代理）。
4. **解压到有写权限的普通目录**。存档、日志、profile 都写在 exe 同目录，别放 `C:\Program Files`。

不需要管理员权限，不写注册表，不装驱动，不改游戏安装目录里的任何文件。

## 快速开始

**直接玩**：到 [Releases](../../releases) 下载 `KartRiderDrift-Rebirth-*.zip`，解压到任意有写权限的文件夹（别放 `C:\Program Files`），双击 `KartDriftRebirth.exe`，点「更改目录」选中游戏目录（程序会自动从 Steam 库登记信息里找，找不到才需要手选），再点右下角「启动游戏」。游戏期间保持启动器开启，退出后存档自动保存。

**自己编译**：按 [assets\README.md](assets/README.md) 准备好 `assets\` 里的数据，执行 `build\build.ps1`，产物在 `dist\`。

## 从源码构建

先补齐 `assets\`（见 [assets\README.md](assets/README.md)），然后：

```powershell
# 需要 .NET Framework 4.x（Win10/11 自带）与 PowerShell
powershell -ExecutionPolicy Bypass -File build\build.ps1
```

产物在 `dist\`：`KartDriftRebirth.exe`（主程序）、`KartDriftCli.exe`（无界面命令行）、`RebirthTestPad.exe`（协议测试台）。
构建脚本会先把 `assets\` 打包成 `LocalData.zip`，再用 `csc` 内嵌进 exe，所以成品是**单文件**，约 640KB。

跑自检：

```powershell
dist\KartDriftRebirth.exe --selftest out.txt
```

## 目录结构

```
src\            启动器源码（C# 5，无第三方依赖）
  Core\         路径、日志、JSON
  Gateway\      本地网关：WebSocket + HTTP + UDP ping、存档、协议应答
  Launch\       游戏探测与启动、UserDir 配置注入
  Ui\           自绘 Material 3 控件与主窗口
  Tools\        协议测试台
build\          csc 构建脚本、manifest、图标
assets\         内嵌资源：协议应答骨架 + 从客户端导出的数据表
tools\          pak 解包与资源生成脚本
research\       内存扫描、协议探测用的辅助脚本
docs\           截图
```

## 原理

四层，从下往上：

1. **本地网关**（`src\Gateway\`）：一个 TCP 端口同时承担 WebSocket（游戏协议，含自研二进制编码）与 HTTP，另开一个 UDP 端口回显 ping 数据报。请求按类型路由到存档计算，应答骨架来自 `assets\responses.json`。
2. **存档**：`data\state.json`，等级、卢币、库存、车辆改装全在这里，纯 JSON，可直接编辑。
3. **引导客户端**（`src\Launch\`）：在启动器自己目录下建一个独立的 UE4 UserDir（`profile\`），写入 `Game.ini` 的服务器表让客户端连 `ws://127.0.0.1:10207`，并补齐离线加载赛道所需的资产扫描规则；再直接拉起 `KartDrift-Win64-Shipping.exe`。游戏安装目录一个字节都不动。
4. **频道参数**：客户端进赛道前要的 18 个物理常量（质量、风阻、漂移系数）不是自己编的，是从客户端进程内存里读取它自己的构造函数立即数还原。

界面是纯自绘 WinForms（`src\Ui\`），不依赖任何 UI 库，所以能做到 DPI 精确、无系统边框、四角真正的圆角。

## 数据来源与致谢

仓库里的数据不是凭空编的，来源如下，请一并阅读 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)：

| 内容 | 来源 | 说明 |
|---|---|---|
| `assets\data\` 大部分数值表（等级曲线、车辆、齿轮、赛道、道具 ID、成就 ID） | **游戏客户端本体** `Content\Paks\pakchunk0-WindowsNoEditor.pak` | UE pak v11，Oodle 压缩 + AES，用本仓库 `tools\pakx.py` 自行解包导出。版权归 NEXON |
| `assets\data\steam-race-body-source.json` | 第三方启动器「跑跑漂移启动器」的 `local-menu.json` 配置 | 55 字段 / 205 字节的车身基准与逐档增量，决定包的格式合法性 |
| `assets\responses.json` | 参考 **Kartrider: Drift Offline**（作者 BlueYeeeee）0.2.12 的应答模板 | 78 个键，已改写为本地化版本（账号 `LocalQA`、回环地址、清外链），约 14 处行为差异。**协议结构参考了该项目，特此致谢** |
| 频道物理参数、协议字段名 | 游戏客户端运行时内存 | `research\` 里的扫描/反汇编脚本，见 `ChannelParam.cs` 注释 |
| `assets\data\level-config.json`（每局给多少经验/卢币） | **本地设计值** | pak 里没有这张表，原本在官方服务端，停服后只能自定 |

如果你要复用本项目的数据，请注意数据本身的版权不属于本项目。

## 已知限制

- **版本耦合**：协议字段、频道参数的内存偏移都对着特定客户端 build。换游戏版本或装第三方私服 pak 会失效（代码里对 `*ClassicLauncher*.pak` 有一条兜底路由）
- **成就与进度点数**：界面仍显示 0，尚未打通
- **排行榜 / 多人房间 / 好友**：未实现
- **杀毒软件可能误报**：程序会监听本地端口、并读取游戏进程内存，行为特征容易被启发式引擎盯上。代码全部公开，可自行审阅
- **不是完全体**：UI 与交互仍在迭代，遇到问题请附 `logs\launcher.log` 和 `logs\gateway.log` 提 issue

## 免责声明

- 本项目仅供**已合法购买游戏本体**的玩家做离线研究与单机体验
- **不提供、不分发任何游戏文件**（exe、pak、美术资源），请自备正版客户端
- 与 NEXON、Nexon Korea、游戏开发商及发行商**没有任何关联**，未获其授权或认可
- 不建议、不支持任何形式的商业使用或付费分发
- 使用本程序造成的一切后果由使用者自行承担；如权利人提出要求，本项目将立即停止公开

## 许可证

代码部分以 **GNU GPL v3.0** 授权，见 [LICENSE](LICENSE)。

采用 GPL 是为了防止有人把这份代码闭源套壳拿去卖：你可以修改、分发，但衍生作品必须同样开源。

**注意**：GPL 只覆盖本项目自写的代码。`assets\` 下的数据、`build\app.ico` 里的美术，以及游戏本身的任何资源，版权均不属于本项目，不在 GPL 覆盖范围内。

---

## English TL;DR

An offline launcher for **KartRider: Drift** (Steam). The official servers are gone, so this project emulates a local server (WebSocket + UDP ping on `127.0.0.1`), points an untouched game client at it, and gives you a working lobby, garage, time attack, level and Lucci progression.

- Requires **your own game installation**. No game files are distributed here.
- Single ~640KB exe, .NET Framework 4.x (built into Windows 10/11), no admin rights, no registry writes.
- Extract anywhere writable, run, pick the game folder, press launch.
- Protocol skeleton references [Kartrider: Drift Offline](https://github.com/BlueYeeeee/Kartrider-Drift_Offline) (thanks!). Numeric tables were unpacked from the retail client's PAK.
- Code: GPL-3.0. Data and artwork: property of their respective owners, not covered by the license.
- Early version (0.1.82). Achievements, leaderboards and multiplayer are not implemented yet.
