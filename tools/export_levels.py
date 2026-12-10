"""导出 22 档升级奖励 + 从 KtStockCommonDef 解析奖励包内容 -> assets/data/level-rewards.json"""
import json, os, re, struct
from pathlib import Path
import ue_parse as U

# 仓库根目录：默认当前目录，可用 REBIRTH_ROOT 覆盖
REBIRTH = Path(os.environ.get('REBIRTH_ROOT', '.')).resolve()

ua = Path('extract2/KtClientLevelUpRewardSetDef.uasset')
ue = Path('extract2/KtClientLevelUpRewardSetDef.uexp')
pkg = U.Package(ua.read_bytes(), ue.read_bytes())
data = ue.read_bytes()
names = pkg.names
pat = struct.pack('<ii', names.index('level'), 0) + struct.pack('<ii', names.index('IntProperty'), 0)
first = data.find(pat)
r = U.R(data, first)
rows = []
while r.o + 8 < len(data) - 4:
    start = r.o
    try:
        d = U.read_struct(r, pkg)
    except Exception:
        break
    if not d:
        break
    rows.append(d)

milestones = []
for d in rows:
    lv = d.get('level')
    stock = d.get('rewardStockId')
    if lv is None:
        continue
    milestones.append({'level': int(lv), 'stockId': (stock or '')})
print('milestones', len(milestones))

stock = Path('extract2/KtStockCommonDef.uexp').read_bytes()
ITEM = re.compile(rb'((?:RC|Cash|Kart|Costume|emoticon|Item|Pet|Decal|Emblem|Stat|Consumption|Kcoin|Racingpass)[A-Za-z]*:[0-9]{6,12})-([0-9]{1,6})')


def resolve(sid):
    """st_Cash:<id>_<n> 这类 id 自带物品与数量；st_LevelUp_reawrdN 这类去库存表里扫到下一个行名之前。"""
    m = re.match(r'st_([A-Za-z]+:[0-9]+)_([0-9]+)$', sid)
    if m:
        return [{'itemId': m.group(1), 'count': int(m.group(2))}]
    key = sid.encode()
    hits = []
    i = 0
    while True:
        i = stock.find(key, i)
        if i < 0:
            break
        hits.append(i)
        i += len(key)
    for pos in hits:
        tail = stock[pos + len(key): pos + len(key) + 400]
        nxt = tail.find(b'st_')
        if nxt >= 0:
            tail = tail[:nxt]
        items = []
        for m2 in ITEM.finditer(tail):
            items.append({'itemId': m2.group(1).decode(), 'count': int(m2.group(2))})
        if items:
            return items[:8]
    return []


for m in milestones:
    items = resolve(m['stockId']) if m['stockId'] else []
    m['items'] = items
    print('Lv%-4d %-28s %s' % (m['level'], m['stockId'], items))

curve = json.load(open('level-set.json', encoding='utf-8'))
out = {
    'source': 'KartDrift pak: KtLevelSetDef / KtClientLevelUpRewardSetDef / KtStockCommonDef',
    'formula': 'accumExp(L) = round(12.5 * L * (L-1))',
    'maxLevel': max(x['level'] for x in curve),
    'levels': curve,
    'milestones': milestones,
}
(REBIRTH / 'assets' / 'data' / 'level-rewards.json').write_text(
    json.dumps({'source': out['source'], 'milestones': milestones}, ensure_ascii=False, indent=1), encoding='utf-8')
(REBIRTH / 'assets' / 'data' / 'level-curve.json').write_text(
    json.dumps({'source': out['source'], 'formula': out['formula'], 'maxLevel': out['maxLevel'],
                'levels': curve}, ensure_ascii=False, indent=1), encoding='utf-8')
print('written; maxLevel', out['maxLevel'], 'curve rows', len(curve))