"""从参考模块里提取"游戏 exe 内的地址常量"，并判断它是否被用作函数调用。

只在分析阶段用；输出的只是地址与调用形态这类事实，供我们自己重写实现。
"""
import collections
import os
import re
import sys

import capstone
import pefile

# 客户端 exe 路径从环境变量读：
#   set KARTRIFT_EXE=E:\...\KartDrift-Binaries\Win64\KartDrift-Win64-Shipping.exe
EXE = os.environ.get('KARTRIFT_EXE', 'KartDrift-Win64-Shipping.exe')
IMAGE_LO = 0x1000
IMAGE_HI = pefile.PE(EXE, fast_load=True).OPTIONAL_HEADER.SizeOfImage

RVA_LIKE = re.compile(r'^(0x)?[0-9a-f]{5,8}$')


def scan(path):
    pe = pefile.PE(path)
    base = pe.OPTIONAL_HEADER.ImageBase
    text = [s for s in pe.sections if s.Name.startswith(b'.text')]
    if not text:
        print('no .text')
        return
    text = text[0]
    code = text.get_data()
    md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
    md.detail = True

    insns = list(md.disasm(code, base + text.VirtualAddress))
    print('%-28s insns=%d image=%x..%x' % (path.rsplit('/', 1)[-1], len(insns), IMAGE_LO, IMAGE_HI))

    # 收集 imm 落在 exe RVA 区间的指令
    hits = collections.defaultdict(list)   # rva -> [(index, 形态)]
    for i, ins in enumerate(insns):
        for op in ins.operands:
            v = None
            kind = ''
            if op.type == capstone.x86.X86_OP_IMM:
                v = op.imm
                kind = 'imm:' + ins.mnemonic
            elif op.type == capstone.x86.X86_OP_MEM and op.mem.base == capstone.x86.X86_REG_RIP:
                v = ins.address + ins.size + op.mem.disp
                kind = 'rip'
            if v is None:
                continue
            if not (IMAGE_LO <= v < IMAGE_HI):
                continue
            hits[v].append((i, kind))

    # 看每条命中后 8 条指令内有没有 call/jmp 到相关寄存器
    result = []
    for rva, places in hits.items():
        best = None
        for idx, kind in places:
            for j in range(idx, min(len(insns), idx + 9)):
                ins = insns[j]
                if ins.mnemonic in ('call', 'jmp'):
                    # 距离越近越像"取地址后调用"
                    d = j - idx
                    if best is None or d < best['dist']:
                        best = {'dist': d, 'idx': idx, 'call_idx': j,
                                'kind': kind, 'call': ins.mnemonic + ' ' + ins.op_str,
                                'site': insns[idx].address}
                    break
        if best:
            result.append((rva, best))

    result.sort(key=lambda x: x[1]['dist'])
    print('  候选调用点 %d 个（按贴近度排序，前 40）：' % len(result))
    for rva, b in result[:40]:
        print('   rva=%08x  d=%d  %-14s @%x   -> %s' % (rva, b['dist'], b['kind'], b['site'], b['call']))
    return result


if __name__ == '__main__':
    for p in sys.argv[1:]:
        scan(p)
        print()
