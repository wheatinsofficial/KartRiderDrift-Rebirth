# -*- coding: utf-8 -*-
"""把「每台车的真实物理参数」和「齿轮每档增量」编译成一份紧凑资产。

数据来源（全部在本工程 assets/data 里，均为逆向/采样所得，不依赖第三方运行）：
  local-speed-bodies.json        每台车一份 rawBodyHex（客户端内存里的车身结构，260 字节，C++ 对齐布局）
  local-sampled-speed-gear-map.json  该结构的字段布局（name/offset/size/type）
  local-gear-effects.json        齿轮 → 每档 param 增量（字段名已是线上格式的 camelCase）

产物 assets/data/kart-bodies.json：
  fields        线上 205 字节包的字段顺序（55 个）
  karts         车型 → {body: {字段: 值}, gears: {齿轮名: 采样时的档位}}
  gearDeltas    齿轮名 → {档位: {字段: 增量}}，只保留线上包里存在的字段

为什么要「相对采样快照」求增量：
rawBodyHex 是采样那一刻（带着当时的齿轮）的真实车身，直接用它当基线最忠实；
用户后来改齿轮时，只要把「当前档位 - 采样档位」的差值叠上去，手感就随之变化。
"""

import json
import os
import struct

HERE = os.path.dirname(os.path.abspath(__file__))
DATA = os.path.join(HERE, "..", "assets", "data")

# 线上包（Steam 版 205 字节）的字段顺序，与客户端原生序列化逐字一致。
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
INTS = {"draftTick", "driftBoostTick", "speedSlotCapacity", "itemSlotCapacity", "specialSlotCapacity"}


def load(name):
    with open(os.path.join(DATA, name), "rb") as handle:
        return json.loads(handle.read().decode("utf-8"))


def read_field(body, item):
    raw = body[item["offset"]:item["offset"] + item["size"]]
    kind = item["type"]
    if kind == "float32":
        return struct.unpack("<f", raw)[0]
    if kind == "int32":
        return struct.unpack("<i", raw)[0]
    if kind == "uint32":
        return struct.unpack("<I", raw)[0]
    if kind == "bool":
        return raw != b"\x00"
    return raw[0]


def camel_to_wire(name):
    """布局里的名字（CamelCase）→ 线上包字段名。"""
    if name in WIRE:
        return name
    lowered = name[0].lower() + name[1:]
    return lowered if lowered in WIRE else None


def main():
    bodies = load("local-speed-bodies.json")["vehicles"]
    layout = {item["name"]: item for item in load("local-sampled-speed-gear-map.json")["layout"]}
    effects = load("local-gear-effects.json")

    # 布局名 → 线上名，只保留线上包真正有的字段。
    mapping = {}
    for name in layout:
        wire = camel_to_wire(name)
        if wire:
            mapping[name] = wire

    profile = next(iter(effects.values()))
    deltas = {}
    dropped = set()
    for entry in profile["kartGearDefVector"]:
        gear = entry["item"]
        levels = {}
        for point in entry["defaultParamVector"]:
            patch = {}
            for name, value in point["param"].items():
                wire = name if name in WIRE else None
                if wire is None:
                    dropped.add(name)
                    continue
                if not value:
                    continue
                patch[wire] = value
            if patch:
                levels[str(point["gear"])] = patch
        if levels:
            deltas[gear] = levels

    karts = {}
    for kart, record in bodies.items():
        raw = bytes.fromhex(record["rawBodyHex"])
        body = {}
        for name, item in layout.items():
            wire = mapping.get(name)
            if not wire:
                continue
            body[wire] = read_field(raw, item)
        gears = ((record.get("upgrade") or {}).get("gearInfo") or {}).get("gearSettings") or {}
        karts[kart] = {
            "body": body,
            "gears": {k: int(v) for k, v in gears.items() if isinstance(v, (int, float)) and int(v) > 0},
        }

    out = {
        "format": 1,
        "note": "由 tools/build-bodies.py 从 local-speed-bodies + local-gear-effects 编译；body 为采样快照，gears 为采样时档位。",
        "fields": WIRE,
        "karts": karts,
        "gearDeltas": deltas,
    }
    target = os.path.join(DATA, "kart-bodies.json")
    with open(target, "wb") as handle:
        handle.write(json.dumps(out, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))

    print("车型", len(karts), "齿轮", len(deltas), "→", target)
    if dropped:
        print("线上包没有、已丢弃的齿轮字段：", ", ".join(sorted(dropped)))
    sample = "Kart:401000258"
    if sample in karts:
        print(sample, "齿轮快照", karts[sample]["gears"])
        print("  driftEscapeForce", karts[sample]["body"]["driftEscapeForce"],
              "transAccelFactor", karts[sample]["body"]["transAccelFactor"])


if __name__ == "__main__":
    main()
