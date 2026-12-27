# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 WineExplorer contributors
"""check_precompiled.py DIR [ORIGINAL]: every managed library in DIR holds precompiled code (ReadyToRun), but those that have resources only; and
the library in DIR with ORIGINAL's file name was made from ORIGINAL: both have the same module version id. Exit code 1 otherwise."""
import os
import struct
import sys


def managed(data):
    """(precompiled, methods, mvid) of a managed library, or None for another file"""
    if data[:2] != b'MZ':
        return None
    pe = struct.unpack_from('<I', data, 0x3C)[0]
    if data[pe:pe + 4] != b'PE\0\0':
        return None
    sections, optional_size = struct.unpack_from('<H', data, pe + 6)[0], struct.unpack_from('<H', data, pe + 20)[0]
    optional = pe + 24
    directories = optional + (112 if struct.unpack_from('<H', data, optional)[0] == 0x20B else 96)
    table = [struct.unpack_from('<4I', data, optional + optional_size + 40 * i + 8) for i in range(sections)]

    def offset(rva):
        for size, address, raw_size, raw in table:
            if address <= rva < address + max(size, raw_size):
                return raw + rva - address
        raise ValueError('an address outside the sections')

    cli = struct.unpack_from('<I', data, directories + 14 * 8)[0]
    if not cli:
        return None
    cli = offset(cli)
    meta = offset(struct.unpack_from('<I', data, cli + 8)[0])
    native = struct.unpack_from('<I', data, cli + 64 + 4)[0]
    streams = {}
    at = meta + 16 + struct.unpack_from('<I', data, meta + 12)[0]
    count = struct.unpack_from('<H', data, at + 2)[0]
    at += 4
    for _ in range(count):
        start, size = struct.unpack_from('<2I', data, at)
        end = data.index(b'\0', at + 8)
        streams[data[at + 8:end].decode()] = meta + start
        at += 8 + (end - at - 8) // 4 * 4 + 4
    tables = streams['#~']
    heap, present = data[tables + 6], struct.unpack_from('<Q', data, tables + 8)[0]
    rows, at = {}, tables + 24
    for i in range(64):
        if present >> i & 1:
            rows[i] = struct.unpack_from('<I', data, at)[0]
            at += 4
    # the first table is Module: generation, name, mvid
    index = at + 2 + (4 if heap & 1 else 2)
    number = struct.unpack_from('<I' if heap & 2 else '<H', data, index)[0]
    mvid = data[streams['#GUID'] + 16 * (number - 1):][:16]
    return bool(native), rows.get(6, 0), mvid


def main():
    folder, original = sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else None
    done, plain = 0, []
    for path, _, names in os.walk(folder):
        for name in names:
            if not name.lower().endswith('.dll'):
                continue
            with open(os.path.join(path, name), 'rb') as f:
                found = managed(f.read())
            if found is None or not found[1]:
                continue
            if found[0]:
                done += 1
            else:
                plain.append(name)
    print('%d libraries precompiled%s' % (done, ', not: ' + ' '.join(sorted(plain)) if plain else ''))
    if plain or not done:
        return 1
    if original:
        with open(original, 'rb') as f:
            want = managed(f.read())
        with open(os.path.join(folder, os.path.basename(original)), 'rb') as f:
            have = managed(f.read())
        if want[2] != have[2]:
            print('%s was not made from %s' % (os.path.basename(original), original))
            return 1
    return 0


sys.exit(main())
