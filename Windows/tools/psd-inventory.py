#!/usr/bin/env python3
"""Inventory of every 8BIM-tagged block in a PSD, to answer "do these files have vector data at
all" before trusting any parse. Anchored on the literal pair 8BIM+signature, which bare 4-byte
key counting is not (that method claimed vsms/vstk in files that have none)."""
import sys, struct, pathlib, re

KNOWN = [b'vmsk', b'vsms', b'vstk', b'vogk', b'SoCo', b'vscs', b'layr', b'luni', b'lyid',
         b'lyur', b'lsbk', b'mulg', b'pngr', b'blwh', b'mask', b'Lr16', b'Lr32', b'PlLd',
         b'Anno', b'link', b'FMsk', b'pxrp', b'LMfd', b'lfxe', b'lgos', b'tySh', b'usi',
         b'svgn', b'cmja', b'sclt', b'mete', b'8lib', b'8lfb', b'8lcp', b'8lbc', b'8lbb',
         b'8lbe', b'8lbr', b'8lbn', b'8lsv', b'8lrg', b'8bld', b'8bit', b'8tsi', b'8ell',
         b'8op3', b'8patt', b'Algn', b'8lay', b'8lmy', b'8lsr', b'8luy']

for a in sys.argv[1:]:
    p = pathlib.Path(a)
    data = p.read_bytes()
    version = struct.unpack_from('>H', data, 4)[0] if data[:4] in (b'8BPS', b'8BP6') else 0
    hits = {}
    for m in re.finditer(rb'8BIM([\x20-\x7e]{4})', data):
        sig = m.group(1)
        hits[sig] = hits.get(sig, 0) + 1
    bare = {}
    for sig in KNOWN:
        n = len(re.findall(re.escape(sig), data))
        if n:
            bare[sig] = n
    vec = {k.decode(): v for k, v in hits.items() if k in (b'vmsk', b'vsms', b'vstk', b'vogk', b'SoCo', b'vscs')}
    print('%-34s %s %9d B  anchored-8BIM sigs=%d  vector=%s' % (p.name, 'PSB' if version == 2 else 'PSD', len(data), len(hits), vec or 'NONE'))
    top = sorted(hits.items(), key=lambda kv: -kv[1])[:8]
    print('      top anchored:', {k.decode(errors="replace"): v for k, v in top})
    print('      bare-key counts (the misleading method):', {k.decode(): v for k, v in bare.items()})
