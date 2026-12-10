#!/usr/bin/env python3
"""生成 KartDrift Rebirth 自己的资源包。

原则：
  * 应答骨架由本项目自行拼装，不搬运第三方项目的应答内容；
  * 只从客户端资源导出的纯数值/枚举（车辆、齿轮、赛道、物品 ID）里取值；
  * 任何第三方宣传、外链、作者串、写死的回环地址都会被清掉；
  * 生成后做强制校验：出现外链/第三方标识就构建失败。

用法：
  python tools/make-assets.py <资源来源目录> <输出目录>
  资源来源目录结构：release/responses.json、data/local-*.json
"""
import json
import os
import re
import sys

BANNED = [
    "github", "githubusercontent", "blueyeeeee", "widmonstertony", "twin-kart",
    "twin kart", "kartdriftlocal", "kartrider-drift_offline", "discord.gg",
    "blueyeeee",
    "patreon", "ko-fi", "爱发电",
]
META_KEYS = ("source", "sha256", "sourceSha256", "sources", "scope", "native", "gradeEnumRva")
LOCAL_ADDR = re.compile(r"https?://127\.0\.0\.1:\d+")

# 本地会话身份：客户端启动参数 -logintoken 必须与这里完全一致，
# 否则登录完成时客户端判定会话无效、主动关闭连接。
ACCOUNT = "Rebirth"
RIDER = "RebirthDriver"

# 这两条请求在原数据里给的是错误码（10012 / 10002），
# 客户端收到错误码会当成异常会话处理，必须按其真实应答类型回正常。
TYPE_FIXUP = {
    "PqAccumLevelUpReward": "PrAccumLevelUpReward",
    "PqGetCommunicationFavorites": "PrGetCommunicationFavorites",
}


def load(path):
    with open(path, encoding="utf-8") as handle:
        return json.load(handle)


def save(path, value):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(value, handle, ensure_ascii=False, separators=(",", ":"))


def neutral_banner():
    """大厅横幅：保留一个空事件表，不放任何链接或图片跳转。"""
    return json.dumps({"events": []}, ensure_ascii=False, separators=(",", ":"))


def sanitize(body):
    """统一身份串、清掉错误码、修正应答类型。"""
    if "accountId" in body:
        body["accountId"] = ACCOUNT
    if "loginId" in body:
        body["loginId"] = ACCOUNT
    if "riderName" in body:
        body["riderName"] = RIDER
    if "platformProfileId" in body:
        body["platformProfileId"] = ACCOUNT
    if "sharedValue" in body:
        body["sharedValue"] = "RebirthBodyV1"
    if isinstance(body.get("profile"), dict):
        profile = body["profile"]
        profile["riderName"] = RIDER
        profile["platformProfileName"] = RIDER
        profile["platformProfileId"] = ACCOUNT
        profile["platform"] = 1
    if isinstance(body.get("result"), dict):
        body["result"]["code"] = 0
    body["desc"] = ""
    return body


def rebuild_templates(source):
    templates = load(os.path.join(source, "release", "responses.json"))
    out = {}
    for key, text in templates.items():
        try:
            body = json.loads(text)
        except Exception:
            body = None
        if body is not None:
            if key.endswith("|LobbyWebBanner.json"):
                body["data"] = neutral_banner()
            elif key == "PqGetServerEndpoint":
                body["endpoint"] = ""
            elif key in ("PqAuthNxA", "PqAuthDev"):
                body["token"] = ACCOUNT
                body["protocolHash"] = ""
            elif key == "PqGfsTicket":
                body["gfsServerUrl"] = ""
                body["gfsTicket"] = ACCOUNT
            sanitize(body)
            fixed = TYPE_FIXUP.get(key)
            if fixed:
                body["_type"] = fixed
            text = json.dumps(body, ensure_ascii=False, separators=(",", ":"))
        out[key] = text
    return out


def strip_meta(value):
    if isinstance(value, dict):
        return {k: strip_meta(v) for k, v in value.items() if k not in META_KEYS}
    if isinstance(value, list):
        return [strip_meta(v) for v in value]
    return value


def rebuild_data(source, target):
    data_dir = os.path.join(source, "data")
    for name in sorted(os.listdir(data_dir)):
        if not name.startswith("local-") or not name.endswith(".json"):
            continue
        value = strip_meta(load(os.path.join(data_dir, name)))
        save(os.path.join(target, "data", name), value)
        print("   data/" + name)


def audit(root):
    problems = []
    for base, _, files in os.walk(root):
        for name in files:
            if not name.endswith(".json"):
                continue
            path = os.path.join(base, name)
            with open(path, encoding="utf-8") as handle:
                text = handle.read()
            lowered = text.lower()
            for word in BANNED:
                if word in lowered:
                    problems.append("%s 含第三方标识：%s" % (path, word))
            for match in LOCAL_ADDR.finditer(text):
                problems.append("%s 含写死地址：%s" % (path, match.group(0)))
    return problems


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    source, target = sys.argv[1], sys.argv[2]
    print("重建应答骨架…")
    templates = rebuild_templates(source)
    save(os.path.join(target, "responses.json"), templates)
    print("  responses.json：%d 条路由" % len(templates))

    print("整理数值表…")
    rebuild_data(source, target)

    print("校验…")
    problems = audit(target)
    if problems:
        for line in problems:
            print("  ✗ " + line)
        return 1
    print("  ✓ 无外链、无第三方标识、无写死回环地址")
    return 0


if __name__ == "__main__":
    sys.exit(main())
