# -*- coding: utf-8 -*-
"""生成 Steam 版逐车车身资产 steam-race-body.json。

数据来源与分工（不要混用）：
  * assets/data/steam-race-body-source.json
      来自「跑跑漂移启动器」的 LocalQa.Host 配置 local-menu.json。
      这是本机 Steam 客户端实测可用的 55 字段 / 205 字节基准与逐档增量；
      它决定包的格式、合法性以及齿轮改装是否生效。
  * ../_ref/kartdriftlocal/KartDriftLocal-0.2.12-source/resources/data/
        local-sampled-speed-gear-map.json
      249 辆竞速车的实采「重置性能」基线（Nexon 66 字段结构）。
      只取每台车的重置基线，与锚点车求差，得到逐车固有差异；
      不把 66 字段结构或 Nexon 齿轮增量直接用于 Steam 包。

产物：
  assets/data/steam-race-body.json
    baseline  55 字段 Steam 基准（参考启动器实测值）
    gears     齿轮名 → 档位 → 累计增量（由参考启动器逐档表累加）
    karts     车型 → 相对锚点车的字段差值（249 辆实采 + 2 辆未覆盖为空）
    anchor    锚点车型
"""
import json
import os
import struct

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
ASSETS = os.path.join(ROOT, "assets", "data")
SOURCE = os.path.join(ASSETS, "steam-race-body-source.json")
SAMPLED = os.path.join(
    ROOT, "..", "_ref", "kartdriftlocal", "KartDriftLocal-0.2.12-source",
    "resources", "data", "local-sampled-speed-gear-map.json")
OLD = os.path.join(ASSETS, "kart-bodies.json")
OUT = os.path.join(ASSETS, "steam-race-body.json")

# Steam 版 205 字节线上包字段顺序（与 src/Gateway/RaceBody.cs 的 Order 一致）
WIRE = [
    "Mass", "forwardAccelForce", "driftEscapeForce", "backwardAccelForce", "gripBrake",
    "slipBrake", "useTransformBooster", "transAccelFactor", "boostAccelFactor", "normalBoosterTime",
    "teamBoosterTime", "animalBoosterTime", "startBoosterTime", "startBoosterTimeItem", "startBoosterTimeSpeed",
    "startForwardAccelFactor", "startForwardAccelFactorItem", "startForwardAccelFactorSpeed", "maxSteerDeg", "steerConstraint",
    "frontGripFactor", "rearGripFactor", "driftTrigFactor", "driftTrigTime", "driftSlipFactor",
    "cornerDrawFactor", "driftLeanFactor", "steerLeanFactor", "forceSlipEscapeFactor", "driftMaxGauge",
    "driftGaugePreservePercent", "airFriction", "dragFactor", "antiCollideBalance", "draftMulAccelFactor",
    "draftTick", "driftBoostMulAccelFactor", "driftBoostTick", "chargeBoostBySpeed", "bUseExtendedAfterBooster",
    "boostAccelFactorOnlyItem", "evadeForce", "bMotorCycleType", "bAutoLongSlideDrift", "speedSlotCapacity",
    "itemSlotCapacity", "specialSlotCapacity", "autoChargeLowSpeed", "bTransformAutoCharge", "descEngineGrade",
    "descBalance", "descStability", "descEnchantCap", "descCornering", "TransformTime",
]
BOOLS = {"useTransformBooster", "bUseExtendedAfterBooster", "bMotorCycleType",
         "bAutoLongSlideDrift", "bTransformAutoCharge"}
COUNTERS = {"driftBoostTick", "speedSlotCapacity", "itemSlotCapacity", "specialSlotCapacity"}
ANCHOR = "Kart:401000012"  # 参考启动器的默认车型，249 辆实采表里有它


def norm(name):
    return name[0].lower() + name[1:]


def decode(hex_text, layout):
    raw = bytes.fromhex(hex_text)
    values = {}
    for field in layout:
        kind = field["type"]
        if kind == "struct":
            continue
        offset, size = field["offset"], field["size"]
        block = raw[offset:offset + size]
        name = norm(field["name"])
        if kind == "float32":
            values[name] = struct.unpack("<f", block)[0]
        elif kind == "uint32":
            values[name] = struct.unpack("<I", block)[0]
        elif kind == "bool":
            values[name] = 1 if block[0] else 0
    return values


def cumulative(per_level):
    """参考启动器给的是每档增量数组；线上按「到该档为止的累计值」写。"""
    acc, result = {}, {}
    for level, cell in enumerate(per_level, 1):
        for raw_name, value in cell.items():
            name = raw_name if raw_name in WIRE else (norm(raw_name) if norm(raw_name) in WIRE else None)
            if name is None:
                continue
            if isinstance(value, bool):
                acc[name] = value
            else:
                acc[name] = acc.get(name, 0) + float(value)
        result[str(level)] = {
            key: (round(value, 6) if isinstance(value, float) else value)
            for key, value in acc.items()
        }
    return result


def main():
    with open(SOURCE, encoding="utf-8") as handle:
        source = json.load(handle)
    with open(SAMPLED, encoding="utf-8") as handle:
        sampled = json.load(handle)
    with open(OLD, encoding="utf-8") as handle:
        old = json.load(handle)

    baseline = source["baseline"]
    if len(baseline) != len(WIRE) or any(field not in baseline for field in WIRE):
        raise SystemExit("Steam 基准字段与 55 字段线上顺序不一致")

    gears = {name: cumulative(levels) for name, levels in source["gearDeltas"].items()}

    layout = sampled["layout"]
    baselines = sampled["baselines"]
    vehicles = sampled["vehicles"]
    anchor_values = decode(baselines[vehicles[ANCHOR][0]], layout)

    karts = {}
    for kart, ids in vehicles.items():
        values = decode(baselines[ids[0]], layout)
        delta = {}
        for field in WIRE:
            # 布尔/槽位是结构性字段，逐车差异只发生在连续物理量上
            if field in BOOLS or field in COUNTERS:
                continue
            if field not in values or field not in anchor_values:
                continue
            diff = values[field] - anchor_values[field]
            if abs(diff) > 1e-9:
                delta[field] = round(diff, 6)
        karts[kart] = delta

    uncovered = sorted(set(old["karts"]) - set(karts))
    for kart in uncovered:
        karts[kart] = {}  # 没有实采基线的两辆车沿用锚点 + 通用齿轮增量

    output = {
        "format": 1,
        "note": "Steam 205 字节车身：参考启动器基准+逐档增量，249 辆实采重置基线提供逐车差异",
        "anchor": ANCHOR,
        "baseline": baseline,
        "gears": gears,
        "karts": karts,
        "uncovered": uncovered,
    }
    with open(OUT, "w", encoding="utf-8") as handle:
        json.dump(output, handle, ensure_ascii=False, separators=(",", ":"))
    print("written %s: %d karts (%d uncovered), %d gear tables" %
          (OUT, len(karts), len(uncovered), len(gears)))


if __name__ == "__main__":
    main()
