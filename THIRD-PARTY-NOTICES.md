# 第三方来源与版权声明 / Third-Party Notices

本项目自写的代码以 GPL-3.0 授权（见 `LICENSE`）。**下列内容不属于本项目，也不在 GPL 覆盖范围内。**

## 1. 游戏客户端数据（NEXON）

`assets\data\` 下多数数值表（等级曲线 `level-curve.json`、`level-rewards.json`、`kart-bodies.json`、`kart-names.json`、`all-item-ids.json`、`achievement-ids.json`、`local-*.json` 等）以及 `assets\responses.json` 中的协议字段结构，来源于《跑跑卡丁车：漂移》零售客户端的资源包：

```
<KartRider Drift>\KartDrift\Content\Paks\pakchunk0-WindowsNoEditor.pak
```

导出方式为本仓库 `tools\pakx.py`（UE pak v11 / Oodle / AES），可自行复现。

- 版权归 **NEXON / Nexon Korea** 及相关权利人所有
- 本项目仅出于互操作与离线可玩性做格式解析，**不再分发任何游戏二进制、美术、音频资源**
- 本仓库未包含 `oo2core_9_win64.dll`（Oodle 解压库），它是商业组件，请从你自己的游戏目录或 Epic 官方发布中获取

## 2. Kartrider: Drift Offline（作者 BlueYeeeee）

- 仓库：<https://github.com/BlueYeeeee/Kartrider-Drift_Offline>（参考版本 0.2.12）
- 使用方式：`assets\responses.json` 的应答骨架（78 个键）以该项目的模板为参考改写；本项目对其做了本地化与行为修正（账号统一 `LocalQA`、回环地址、清除外链与作者标识、修复升级奖励弹框等），交接记录中记为约 14 处差异
- 该仓库**未声明开源许可证**。本项目不主张对其内容的所有权，仅作技术参考与致谢；如作者有异议，请联系后立即调整
- 未复制其 `native\` 代码、`launcher-csharp\` 代码或其 `vendor\` 目录下的 minhook / nlohmann 等依赖

## 3. 「跑跑漂移启动器」配置数据

- `assets\data\steam-race-body-source.json` → `steam-race-body.json` 的输入
- 来源：第三方启动器「跑跑漂移启动器」的 `LocalQa.Host` 配置 `local-menu.json`（本机实测可用的 55 字段 / 205 字节车身基准与逐档增量）
- 该数据决定车身包格式的合法性与齿轮改装是否生效，本项目仅做格式对齐，不主张版权

## 4. 运行时与构建依赖

| 组件 | 用途 | 许可 |
|---|---|---|
| .NET Framework 4.x | 运行时与 `csc` 编译器 | Microsoft，随 Windows 分发 |
| System.Windows.Forms / System.Drawing / System.IO.Compression | 界面、图标、内嵌资源 | Microsoft |
| kernel32 / user32 / gdi32 / dwmapi / uxtheme | 窗口、圆角、DPI、渲染 | Windows 系统 DLL |

界面控件、网关、协议编解码、JSON 解析、构建脚本均为本项目自写，未引入任何第三方库。

## 5. 图标

`build\app.ico` 为本项目自制，含 "R" 字样与 Rebirth 标识；其中的角色形象参考了《跑跑卡丁车：漂移》官方吉祥物，版权归原权利人。如用于商业场景请自行替换。

## 6. 免责

本项目与 NEXON、Nexon Korea、Steam 及游戏开发商、发行商无任何关联。所有商标与作品归其各自所有者。若任何权利人认为本仓库内容侵犯其权利，请提出，本项目将立即移除相关内容或停止公开。