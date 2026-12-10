# -*- coding: utf-8 -*-
"""Dump a UE4 cooked DataTable (.uasset + .uexp) to JSON, using ue_parse."""
import struct, sys, json
from pathlib import Path
import ue_parse as U


def parse_rows(pkg, uexp, verbose=False):
    r = U.R(uexp, 0)
    n = r.i32()
    if verbose:
        print('row count =', n, 'uexp len', len(uexp))
    rows = []
    for i in range(n):
        name_idx, num = r.fname()
        row_name = pkg.name(name_idx, num)
        before = r.o
        props = {}
        try:
            while True:
                p = U.read_prop(r, pkg, 0)
                if p is None:
                    break
                props[p[0]] = p[2]
                if verbose:
                    print('   row %-28s %-18s %-18s size=%d' % (row_name, p[0], p[1], p[3]))
        except Exception as ex:
            print('!! row %d (%s) parse error at 0x%X: %s' % (i, row_name, r.o, ex))
            print('   props so far', list(props))
            break
        rows.append({'name': row_name, **props})
        if verbose:
            print('row %d %s : %s (0x%X -> 0x%X)' % (i, row_name, props, before, r.o))
    if verbose:
        print('end cursor 0x%X of %d' % (r.o, len(uexp)))
    return rows


def main():
    ua, ue = sys.argv[1], sys.argv[2]
    pkg = U.Package(Path(ua).read_bytes(), Path(ue).read_bytes())
    rows = parse_rows(pkg, Path(ue).read_bytes(), verbose=('-v' in sys.argv))
    print(json.dumps(rows[:3], indent=1, ensure_ascii=False)[:4000])
    if len(sys.argv) > 3:
        Path(sys.argv[3]).write_text(json.dumps(rows, indent=1, ensure_ascii=False), encoding='utf-8')
        print('wrote', sys.argv[3], len(rows), 'rows')


if __name__ == '__main__':
    main()