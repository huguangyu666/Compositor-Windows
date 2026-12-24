#!/usr/bin/env python3
"""Structural PSD scan for vector shapes.

Two failed approaches before this one, both recorded so nobody repeats them:
  * counting bare 4-byte keys ('vmsk') across the whole file counts byte runs inside merged
    pixel data and image-resource bodies -- it reported 48 blocks in a file that has 2;
  * walking the legacy layer record needs the mask/blending-range length convention
    ("includes the length field itself" only when nonzero) and that guess desynchronised the
    stream on the first real Adobe file.

So: anchor on the 8BIM+signature pair, then decode the block body itself. A vector mask body
that yields a sane subpath count and exactly that many 26-byte records is proof the offset was
real, which is what a bare key count could never give.
"""
import sys, struct, pathlib, re

SIGS = (b'vmsk', b'vsms', b'vstk', b'vogk', b'SoCo', b'vscs', b'vlmk', b'vlxx')
RECORDS = {0: 'closed subpath', 1: 'single node', 2: 'node linked to previous',
           3: 'open subpath', 4: 'linked node', 5: 'last node of subpath'}


def points(body, at):
    """Adobe stores each node as three (y, x) pairs in 16.16 fixed point: incoming, anchor, outgoing."""
    out = []
    for k in range(3):
        y = struct.unpack_from('>i', body, at + 8 * k)[0] / 0x1000000
        x = struct.unpack_from('>i', body, at + 8 * k + 4)[0] / 0x1000000
        out.append((round(x, 5), round(y, 5)))
    return out


def decode_mask(body, w, h):
    version = struct.unpack_from('>I', body, 0)[0]
    nsub = struct.unpack_from('>H', body, 4)[0]
    tail = struct.unpack_from('>H', body, 6)[0]
    recs = []
    p = 8
    while p + 26 <= len(body):
        ctrl = struct.unpack_from('>H', body, p)[0]
        sub = struct.unpack_from('>H', body, p + 2)[0] if ctrl in (0, 3) else None
        recs.append((ctrl, RECORDS.get(ctrl, '?%d' % ctrl), sub, points(body, p + 2 + (2 if sub is not None else 0))))
        p += 26
    return dict(version=version, nsub=nsub, word_at_6=tail, records=len(recs),
                closed=sum(1 for c, n, s, pts in recs if c == 0),
                open=sum(1 for c, n, s, pts in recs if c == 3),
                nodes=[r for r in recs if r[0] not in (0, 3)],
                trailing=len(body) - p,
                box=node_box(recs, w, h))


def node_box(recs, w, h):
    xs, ys = [], []
    for c, n, s, pts in recs:
        for (x, y) in pts:
            xs.append(x * w); ys.append(y * h)
    if not xs:
        return None
    return [round(min(xs), 2), round(min(ys), 2), round(max(xs), 2), round(max(ys), 2)]


TYPES = (b'UntF', b'bool', b'long', b'doub', b'TEXT', b'enum', b'Objc', b'Obje', b'GlbO',
         b'comp', b'list', b'inte', b'Dbl ', b'Unsn', b'stxt', b'null')


def descriptor_scan(body):
    """The Mac parser (PSDVector.unit/bool/int32/double) is a byte scan: find the key string, read
    the type os immediately after it, read the value after that. Rather than rebuild Adobe's
    keyvalue grammar (1-byte Pascal keys, class info, ...) and risk my own parser being wrong,
    mirror the same scan here and show every 4+ char ASCII run with the bytes that follow it.
    If the Mac scan works on this file, the same numbers must appear here."""
    runs = [(m.start(), m.group().decode('latin1')) for m in re.finditer(rb'[\x20-\x7e]{4,}', body)]
    out = []
    for off, text in runs:
        tail = body[off + len(text):off + len(text) + 20]
        hit = next((t.decode() for t in TYPES if tail.startswith(t)), None)
        value = None
        if hit == 'UntF':
            unit = body[off + len(text) + 4:off + len(text) + 8].decode('latin1')
            value = '%s %g' % (unit, struct.unpack_from('>d', body, off + len(text) + 8)[0])
        elif hit == 'bool':
            value = struct.unpack_from('>I', body, off + len(text) + 4)[0]
        elif hit == 'long':
            value = struct.unpack_from('>i', body, off + len(text) + 4)[0]
        elif hit == 'doub':
            value = struct.unpack_from('>d', body, off + len(text) + 4)[0]
        elif hit == 'TEXT':
            n = struct.unpack_from('>I', body, off + len(text) + 4)[0]
            value = repr(body[off + len(text) + 8:off + len(text) + 8 + n][:32].decode('latin1'))
        out.append((off, text, hit, value, tail[:8].hex()))
    return out


def scan(path):
    data = path.read_bytes()
    version, _, channels, h, w, depth, mode = struct.unpack_from('>H6sHIIHH', data, 4)
    print('== %s  %s  canvas %dx%d  depth %d  mode %d' % (path.name, 'PSB' if version == 2 else 'PSD', w, h, depth, mode))
    for m in re.finditer(b'8BIM(' + b'|'.join(SIGS) + b')', data):
        sig = m.group(1)
        p = m.start() + 8
        if p + 4 > len(data):
            continue
        (n,) = struct.unpack_from('>I', data, p)
        body = data[p + 4:p + 4 + n]
        nxt = data[p + 4 + n + (n & 1):p + 4 + n + (n & 1) + 8]
        print('   @%d %s len=%d  next=%r' % (m.start(), sig.decode(), n, nxt))
        if n > 4 * 1024 * 1024:
            print('      implausible length, skipping')
            continue
        if sig in (b'vmsk', b'vsms', b'vlmk'):
            d = decode_mask(body, w, h)
            print('      version=%d subpathCount=%d word@6=%d records=%d (closed %d / open %d) trailing=%d box=%s'
                  % (d['version'], d['nsub'], d['word_at_6'], d['records'], d['closed'], d['open'], d['trailing'], d['box']))
            for c, name, s, pts in d['nodes'][:6]:
                print('        %-22s %s' % (name, pts))
        else:
            print('      head=%s' % body[:48].hex())
            for off, text, hit, value, tailhex in descriptor_scan(body):
                print('      @%-5d %-28s %-5s %-14s tail=%s' % (off, repr(text), hit or '-', value if value is not None else '', tailhex))


for a in sys.argv[1:]:
    scan(pathlib.Path(a))
