# Prints the module version id of a compiled .NET file: the first entry of its #GUID heap.
import struct, sys
b = open(sys.argv[1], 'rb').read(); m = b.index(b'BSJB'); at = m + 16 + struct.unpack_from('<I', b, m + 12)[0] + 2
count = struct.unpack_from('<H', b, at)[0]; at += 2
for _ in range(count):
    offset, size = struct.unpack_from('<II', b, at); end = b.index(b'\0', at + 8); name = b[at + 8:end]
    if name == b'#GUID':
        g = b[m + offset:m + offset + 16]; print('%08x%04x%04x' % struct.unpack('<IHH', g[:8]) + g[8:].hex()); break
    at += 8 + (len(name) // 4 + 1) * 4
