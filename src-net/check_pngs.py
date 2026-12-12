import os, struct, glob

base = os.path.expandvars(r'M:/Users/Seve Epoch/AppData/Roaming/AMCL/skins')
print('=== cached skins ===')
for p in sorted(glob.glob(os.path.join(base, '*.png'))):
    d = open(p, 'rb').read()
    magic = d[:8] == b'\x89PNG\r\n\x1a\n'
    w, h = (0, 0)
    if magic and len(d) >= 24:
        w, h = struct.unpack('>II', d[16:24])
    name = os.path.basename(p)
    if magic:
        print(f'{name}: PNG-OK {w}x{h} {len(d)}B')
    else:
        print(f'{name}: !!! NOT-PNG !!! {len(d)}B  head={d[:60]!r}')

print('=== assets ===')
for n in ['Steve.png', 'Alex.png']:
    p = os.path.join(r'D:/Users/Seve Epoch/Desktop/Agent_Desktop/AMCL/src-net/AMCL/Assets/Skins', n)
    if os.path.exists(p):
        d = open(p, 'rb').read()
        magic = d[:8] == b'\x89PNG\r\n\x1a\n'
        w, h = struct.unpack('>II', d[16:24]) if magic and len(d) >= 24 else (0, 0)
        print(f'{n}: {"PNG-OK" if magic else "BAD"} {w}x{h} {len(d)}B')
    else:
        print(f'{n}: MISSING')
