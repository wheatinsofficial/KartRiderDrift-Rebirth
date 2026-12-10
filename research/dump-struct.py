"""从运行时 GObjects 里读出指定 UStruct 的字段链（UE4.27 FField）。

用法：python dump-struct.py <pid> <类名子串> [<类名子串> ...]

build 15490952 布局：
    UObjectBase  +0x08 Flags / +0x0C InternalIndex / +0x10 Class / +0x18 Name / +0x20 Outer
    UField       +0x28 Next
    UStruct      +0x30 Super / +0x38 Children / +0x40 ChildProperties / +0x48 PropertiesSize
    FField       +0x08 Class / +0x10 Next / +0x18 Name / +0x20 Flags
"""
import ctypes
import struct
import sys
from ctypes import wintypes

import probe_stage_core as core

PER = 65536
ITEM = 0x18

UOBJECT_CLASS = 0x10
UOBJECT_NAME = 0x18
UOBJECT_OUTER = 0x20

USTRUCT_SUPER = 0x30
USTRUCT_CHILDREN = 0x38
USTRUCT_CHILDPROPS = 0x40
USTRUCT_SIZE = 0x48

FFIELD_CLASS = 0x08
FFIELD_NEXT = 0x10
FFIELD_NAME = 0x18


def iter_objects(m):
    g = m.base + core.GOBJECTS_RVA
    num = m.u32(g + 0x24)
    arr = m.u64(g + 0x10)
    cur = 0
    for i in range(num):
        if i % PER == 0:
            cur = m.u64(arr + (i // PER) * 8)
        if not cur:
            continue
        obj = m.u64(cur + (i % PER) * ITEM)
        if obj:
            yield i, obj


def obj_name(pool, m, obj):
    ni = m.u32(obj + UOBJECT_NAME)
    return pool.name(ni) if ni is not None else ''


def class_name(pool, m, obj):
    cls = m.u64(obj + UOBJECT_CLASS)
    if not cls:
        return ''
    return obj_name(pool, m, cls)


def walk_ffield(pool, m, head, limit=120):
    out = []
    p = head
    seen = set()
    while p and p not in seen and len(out) < limit:
        seen.add(p)
        fname = pool.name(m.u32(p + FFIELD_NAME))
        fcls = m.u64(p + FFIELD_CLASS)
        ftype = ''
        if fcls:
            ftype = obj_name(pool, m, fcls)
        # FField 的 Name 之后紧跟 Flags(4B)，再往后是各子类自己的字段。
        # 常见顺序：ArrayDim(int32) @+0x24, ElementSize(int32) @+0x28, Offset(int32) @+0x2C
        arraydim = m.u32(p + 0x24)
        elemsize = m.u32(p + 0x28)
        offset = m.u32(p + 0x2C)
        out.append((fname, ftype, arraydim, elemsize, offset, p))
        p = m.u64(p + FFIELD_NEXT)
    return out


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return
    pid = int(sys.argv[1])
    pats = [a.lower() for a in sys.argv[2:]]

    m = core.Mem(pid)
    pool = core.NamePool(m)

    targets = []
    for idx, obj in iter_objects(m):
        nm = obj_name(pool, m, obj)
        if not nm:
            continue
        low = nm.lower()
        if not any(p in low for p in pats):
            continue
        cls = class_name(pool, m, obj)
        targets.append((idx, obj, nm, cls))

    print('命中对象 %d 个' % len(targets))
    for idx, obj, nm, cls in targets[:40]:
        print('  [%6d] %-46s class=%s' % (idx, nm[:46], cls))
    print()

    structs = [(i, o, n, c) for i, o, n, c in targets
               if c in ('ScriptStruct', 'Class', 'UserDefinedStruct')]
    for idx, obj, nm, cls in structs[:8]:
        print('=' * 70)
        print('STRUCT %s  (class=%s, index=%d)' % (nm, cls, idx))
        size = m.u32(obj + USTRUCT_SIZE)
        sup = m.u64(obj + USTRUCT_SUPER)
        supname = obj_name(pool, m, sup) if sup else ''
        print('  PropertiesSize=%s  Super=%s' % (size, supname))
        head = m.u64(obj + USTRUCT_CHILDPROPS)
        fields = walk_ffield(pool, m, head)
        print('  ChildProperties (%d):' % len(fields))
        print('    %-34s %-22s %5s %5s %6s' % ('name', 'fftype', 'dim', 'esize', 'offset'))
        for fname, ftype, ad, es, off, p in fields:
            print('    %-34s %-22s %5s %5s %6s' % (fname[:34], ftype[:22], ad, es, off))
        # Children（UField 链，通常是函数参数）
        ch = m.u64(obj + USTRUCT_CHILDREN)
        if ch:
            names = []
            q = ch
            seen = set()
            while q and q not in seen and len(names) < 40:
                seen.add(q)
                names.append(pool.name(m.u32(q + UOBJECT_NAME)))
                q = m.u64(q + 0x28)
            print('  Children: %s' % ', '.join(n for n in names if n))
        print()


if __name__ == '__main__':
    main()
