# assets 目录说明

这个目录是运行与构建所需的数据，随仓库一起提供。

| 内容 | 是什么 |
|---|---|
| `responses.json` | 协议应答骨架（78 个 `Pr*` 键），登录、车库、房间的应答靠它。本项目单独维护 |
| `data\*.json` | 从客户端导出的数值表：等级曲线与奖励、车辆车身与齿轮上限、赛道索引、道具与成就 ID 等 |

构建时 `build\build.ps1` 会把它们压成 `LocalData.zip`（约 207KB）再内嵌进 exe，所以成品是单文件。`build.ps1` 会先检查这两个缺不缺，缺了直接告诉你缺哪一项。

**版权**：`data\` 里的数值来自《跑跑卡丁车：漂移》客户端资源包（`pakchunk0-WindowsNoEditor.pak`），版权归 NEXON；`responses.json` 的协议结构参考了 Kartrider: Drift Offline（作者 BlueYeeeee）。详细来源与授权状态见仓库根目录的 [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)。GPL-3.0 只覆盖本项目的代码，不覆盖这里的数据。

## 想自己重新生成 `data\`

前提：本机装了客户端，并准备好 `oo2core_9_win64.dll`（Oodle 解压库，随游戏分发，本项目不提供）。

```powershell
# 指向你的游戏目录（包含 KartDrift 文件夹的那一层）
$env:KARTRIFT_GAME_DIR = "D:\SteamLibrary\steamapps\common\KartRider Drift"

# 1) 查 pak 里有哪些文件
python tools\pakx.py find DataTable

# 2) 按名字提取（写到 extract2\）
python tools\pak_get.py extract2 "KtClientLevelUpRewardSetDef.uasset" "KtClientLevelUpRewardSetDef.uexp"

# 3) 解析并导出
$env:REBIRTH_ROOT = (Get-Location).Path
python tools\export_levels.py
```

其余表由 `tools\dt_dump.py`、`tools\build-bodies.py`、`tools\build-steam-bodies.py` 产出，用法见各脚本头部注释。