"""定位参考模块里某个字符串的引用点，并打印其所在函数的调用序列。

目的：看清"收到进图请求 -> 调用游戏"的完整路径，只提取地址与参数形态。
"""
import sys

import capstone
import pefile

CAP = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)
CAP.detail = True


def load(path):
    pe = pefile.PE(path)
    base = pe.OPTIONAL_HEADER.ImageBase
    raw = open(path, 'rb').read()
    text = [s for s in pe.sections if s.Name.startswith(b'.text')][0]
    code = text.get_data()
    insns = list(CAP.disasm(code, base + text.VirtualAddress))
    return pe, base, raw, text, insns


def find_str_ref(pe, raw, insns, needle):
    """找到引用了 needle 字符串的指令索引（RIP 相对寻址）。"""
    off = raw.find(needle)
    if off < 0:
        print('  字符串未找到:', needle)
        return []
    rva = pe.get_rva_from_offset(off)
    target = pe.OPTIONAL_HEADER.ImageBase + rva
    print('  %r 文件偏移=%x rva=%x' % (needle, off, rva))
    idxs = []
    for i, ins in enumerate(insns):
        for op in ins.operands:
            if op.type == capstone.x86.X86_OP_MEM and op.mem.base == capstone.x86.X86_REG_RIP:
                v = ins.address + ins.size + op.mem.disp
                if v == target:
                    idxs.append(i)
                    print('    ref @%x  %s %s' % (ins.address, ins.mnemonic, ins.op_str))
    return idxs


def func_bounds(insns, idx):
    """粗略找函数边界：往前找 ret/int3 后的第一条指令，往后找 ret。"""
    start = 0
    for j in range(idx, 0, -1):
        m = insns[j - 1].mnemonic
        if m in ('ret', 'int3', 'jmp'):
            start = j
            break
    end = len(insns) - 1
    for j in range(idx, min(len(insns), idx + 4000)):
        if insns[j].mnemonic in ('ret', 'int3'):
            end = j
            break
    return start, end


def dump_calls(path, needles):
    pe, base, raw, text, insns = load(path)
    print('module base=%x insns=%d' % (base, len(insns)))
    for n in needles:
        print('--- %r' % n)
        idxs = find_str_ref(pe, raw, insns, n)
        for i in idxs[:2]:
            s, e = func_bounds(insns, i)
            print('    函数范围 @%x .. @%x  (%d 条指令)' % (insns[s].address, insns[e].address, e - s))
            n_call = 0
            for j in range(s, e + 1):
                ins = insns[j]
                if ins.mnemonic == 'call':
                    n_call += 1
                    if n_call <= 40:
                        print('      %x  call %s' % (ins.address, ins.op_str))


if __name__ == '__main__':
    dump_calls(sys.argv[1], [x.encode() for x in sys.argv[2:]])
