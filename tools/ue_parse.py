# -*- coding: utf-8 -*-
"""UE4 cooked .uasset / .uexp parser: PackageFileSummary + NameMap + Import/Export tables
+ DataTable row deserialization (tagged property list)."""
import struct, sys, json
from pathlib import Path


class R:
    def __init__(self, b, o=0):
        self.b = b
        self.o = o

    def take(self, n):
        v = self.b[self.o:self.o + n]
        if len(v) != n:
            raise EOFError('want %d at 0x%X, got %d' % (n, self.o, len(v)))
        self.o += n
        return v

    def u8(self):  return self.take(1)[0]
    def i32(self): return struct.unpack('<i', self.take(4))[0]
    def u32(self): return struct.unpack('<I', self.take(4))[0]
    def i64(self): return struct.unpack('<q', self.take(8))[0]
    def u64(self): return struct.unpack('<Q', self.take(8))[0]
    def f32(self): return struct.unpack('<f', self.take(4))[0]
    def f64(self): return struct.unpack('<d', self.take(8))[0]

    def fstring(self):
        n = self.i32()
        if n == 0:
            return ''
        if n < 0:
            return self.take(-n * 2).decode('utf-16le', 'replace').rstrip('\0')
        return self.take(n).decode('utf-8', 'replace').rstrip('\0')

    def fname(self):
        idx = self.i32()
        num = self.i32()
        return (idx, num)


class Package:
    def __init__(self, uasset_bytes, uexp_bytes=None):
        self.b = uasset_bytes
        self.r = R(uasset_bytes)
        self._summary()
        self._names()
        self._imports()
        self._exports()
        self.uexp = uexp_bytes

    def _summary(self):
        r = self.r
        self.tag = r.u32()
        assert self.tag == 0x9E2A83C1, hex(self.tag)
        self.legacy = r.i32()
        self.ue3 = r.i32()
        self.filever_ue4 = r.i32()
        self.filever_lic = r.i32()
        # custom versions array (count then entries) - parse defensively
        save = r.o
        cv_count = r.i32()
        cvs = []
        if 0 <= cv_count <= 64:
            try:
                for _ in range(cv_count):
                    g = r.take(16).hex()
                    ver = r.i32()
                    name = r.fstring()
                    cvs.append((g, ver, name))
                self.custom_versions = cvs
            except Exception:
                r.o = save
                self.custom_versions = []
        self.total_header_size = r.u32()
        self.folder = r.fstring()
        self.pkg_flags = r.u32()
        self.name_count = r.i32()
        self.name_offset = r.i32()

    def _names(self):
        r = R(self.b, self.name_offset)
        self.names = []
        for _ in range(self.name_count):
            n = r.i32()
            if n < 0:
                s = r.take(-n * 2).decode('utf-16le', 'replace').rstrip('\0')
            else:
                s = r.take(n).decode('utf-8', 'replace').rstrip('\0')
            r.u32()  # FNameEntry hash (present in cooked non-editor packages)
            self.names.append(s)
        # need back in main reader
        self._after_names_off = r.o

    def name(self, idx, num=0):
        if idx < 0 or idx >= len(self.names):
            return '<%d>' % idx
        s = self.names[idx]
        return s if num == 0 else '%s_%d' % (s, num - 1)

    def _imports(self):
        # rewind main reader past names
        r = R(self.b, self._after_names_off)
        self.r = r
        self.import_count = r.i32()
        self.import_offset = r.i32()
        # parse imports from stored offset
        q = R(self.b, self.import_offset)
        self.imports = []
        for _ in range(self.import_count):
            cp = q.fname()
            cn = q.fname()
            outer = q.i32()
            on = q.fname()
            self.imports.append((cp, cn, outer, on))

    def _exports(self):
        r = self.r
        self.export_count = r.i32()
        self.export_offset = r.i32()
        q = R(self.b, self.export_offset)
        self.exports = []
        for _ in range(self.export_count):
            cls = q.i32()
            sup = q.i32()
            tmpl = q.i32()
            outer = q.i32()
            name = q.fname()
            flags = q.u32()
            serial_size = q.i64()
            serial_offset = q.i64()
            self.exports.append(dict(cls=cls, sup=sup, tmpl=tmpl, outer=outer, name=name,
                                     flags=flags, size=serial_size, offset=serial_offset))


# ---------------------------------------------------------------- uexp rows
def read_prop(r, pkg, depth=0):
    """Read one tagged property. Returns (name, type, value) or None at 'None'."""
    save = r.o
    name_idx, num = r.fname()
    nm = pkg.name(name_idx, num)
    if nm == 'None' and num == 0:
        return None
    t_idx, t_num = r.fname()
    typ = pkg.name(t_idx, t_num)
    size = r.i32()
    arr_idx = r.i32()  # array index
    has_guid = r.u8()
    if has_guid:
        r.take(16)
    start = r.o
    val = read_value(r, pkg, typ, size)
    # property may have padding; trust size
    if size > 0:
        end = start + size
        if end > r.o:
            r.o = end
    return (nm, typ, val, size)


def read_value(r, pkg, typ, size):
    if typ == 'BoolProperty':
        return bool(r.u8())
    if typ == 'IntProperty' or typ == 'UInt16Property' or typ == 'Int16Property':
        return r.i32() if typ == 'IntProperty' else struct.unpack('<h', r.take(2))[0]
    if typ == 'Int64Property':
        return r.i64()
    if typ == 'ByteProperty':
        # name or byte
        save = r.o
        try:
            a, b_ = r.fname()
            return pkg.name(a, b_)
        except Exception:
            r.o = save
            return r.u8()
    if typ in ('FloatProperty',):
        return r.f32()
    if typ in ('DoubleProperty',):
        return r.f64()
    if typ == 'NameProperty':
        a, b_ = r.fname()
        return pkg.name(a, b_)
    if typ in ('StrProperty', 'TextProperty'):
        if typ == 'StrProperty':
            return r.fstring()
        # text: flags u32 then history
        return '<text:%d>' % size
    if typ == 'ObjectProperty' or typ == 'ClassProperty' or typ == 'WeakObjectProperty':
        return ('obj', r.i32())
    if typ == 'EnumProperty':
        et, en = r.fname()
        v, vn = r.fname()
        return pkg.name(v, vn)
    if typ == 'ArrayProperty':
        inner_idx, inner_num = r.fname()
        inner = pkg.name(inner_idx, inner_num)
        n = r.i32()
        out = []
        if inner == 'StructProperty':
            sn_idx, sn_num = r.fname()
            sname = pkg.name(sn_idx, sn_num)
            for _ in range(n):
                out.append(read_struct(r, pkg))
            return dict(struct=sname, rows=out)
        for _ in range(n):
            out.append(read_value(r, pkg, inner, 0))
        return out
    if typ == 'StructProperty':
        sn_idx, sn_num = r.fname()
        sname = pkg.name(sn_idx, sn_num)
        r.take(16)  # struct guid
        return dict(struct=sname, **read_struct(r, pkg))
    if typ == 'MapProperty':
        kt = r.fname(); vt = r.fname()
        r.i32()  # num keys to remove
        n = r.i32()
        return {'map_n': n, 'raw_off': r.o}
    if typ == 'SetProperty':
        it = r.fname(); n = r.i32()
        return {'set_n': n}
    if typ == 'SoftObjectProperty':
        return '<soft>'
    return '<%s:%d>' % (typ, size)


def read_struct(r, pkg):
    d = {}
    while True:
        p = read_prop(r, pkg)
        if p is None:
            return d
        d[p[0]] = p[2]


def parse_datatable(uasset_path, uexp_path):
    pkg = Package(Path(uasset_path).read_bytes(), Path(uexp_path).read_bytes())
    return pkg


if __name__ == '__main__':
    ua = sys.argv[1]
    ue = sys.argv[2]
    pkg = Package(Path(ua).read_bytes(), Path(ue).read_bytes())
    print('legacy', pkg.legacy, 'ue4ver', pkg.filever_ue4, 'hdr', pkg.total_header_size,
          'folder', pkg.folder, 'flags', hex(pkg.pkg_flags))
    print('names', pkg.name_count, '@', pkg.name_offset)
    for i, n in enumerate(pkg.names):
        print('  [%d] %s' % (i, n))
    print('imports', pkg.import_count, pkg.imports)
    print('exports', pkg.export_count)
    for e in pkg.exports:
        print('  ', e)