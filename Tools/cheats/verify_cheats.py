#!/usr/bin/env python3
"""Verify an etaHEN-style cheat JSON against a decrypted PS5 eboot.bin (ELF64).

Usage: verify_cheats.py <cheat.json> <eboot.bin>
Offsets in the JSON are relative to the lowest PT_LOAD vaddr (module base).
"""
import json
import struct
import sys

PT_LOAD = 1


def load_segments(f):
    f.seek(0)
    head = f.read(0x2000)
    # Plain ELF64, or a PS4/PS5 SELF wrapper (magic 54 14 F5 EE) with the ELF embedded after the
    # SELF header + segment table. In a SELF the ELF p_offset values are NOT file offsets: the
    # data of PT_LOAD #i lives at the offset given by the SELF segment entry with flag 0x800 set and
    # id (flags >> 20) == i.
    elf0 = 0
    selfseg = {}
    if head[:4] != b"\x7fELF":
        elf0 = head.find(b"\x7fELF")
        if head[:4] != b"\x54\x14\xf5\xee" or elf0 < 0:
            raise SystemExit("ERROR: not an ELF64 or SELF file")
        nent, = struct.unpack_from("<H", head, 0x18)
        for e in range(nent):
            fl, eo, efs, ems = struct.unpack_from("<QQQQ", head, 0x20 + 32 * e)
            if fl & 0x800:
                selfseg[(fl >> 20) & 0xFFF] = eo
        print("SELF wrapper detected, embedded ELF at file offset 0x%X, %d data segments" % (elf0, len(selfseg)))
    h = head[elf0:elf0 + 64]
    if h[4] != 2:
        raise SystemExit("ERROR: not an ELF64 file")
    phoff, = struct.unpack_from("<Q", h, 0x20)
    phentsize, phnum = struct.unpack_from("<HH", h, 0x36)
    phoff += elf0
    segs = []
    for i in range(phnum):
        f.seek(phoff + i * phentsize)
        p_type, p_flags, p_off, p_vaddr, p_paddr, p_filesz, p_memsz, p_align = struct.unpack(
            "<IIQQQQQQ", f.read(56))
        if p_type == PT_LOAD:
            if selfseg:
                if i not in selfseg:
                    raise SystemExit("ERROR: PT_LOAD %d has no SELF data segment" % i)
                p_off = selfseg[i]
            segs.append((p_vaddr, p_off, p_filesz, p_memsz))
    if not segs:
        raise SystemExit("ERROR: no PT_LOAD segments")
    base = min(s[0] for s in segs)
    return base, segs


def read_orig(f, base, segs, off, n):
    """Return (bytes, region) where region is 'file', 'bss' (beyond filesz), 'page-tail'
    (past memsz but within the segment's last page; treated as zero) or 'unmapped'.
    Mixed ranges are reported as the weakest region found."""
    out = bytearray()
    kinds = set()
    for a in range(off, off + n):
        va = base + a
        for (v, o, fs, ms) in segs:
            if v <= va < v + ms:
                if va < v + fs:
                    f.seek(o + (va - v))
                    out += f.read(1)
                    kinds.add("file")
                else:
                    out.append(0)
                    kinds.add("bss")
                break
        else:
            out.append(0)
            # past a segment's memsz but inside its last 0x4000 page: page padding, not a PT_LOAD byte
            tail = any(v + ms <= va < ((v + ms + 0x3FFF) & ~0x3FFF) for (v, o, fs, ms) in segs)
            kinds.add("page-tail" if tail else "unmapped")
    if len(kinds) == 1:
        region = kinds.pop()
    else:
        region = "mixed(" + "+".join(sorted(kinds)) + ")"
    return bytes(out), region


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    with open(sys.argv[1], encoding="utf-8-sig") as jf:
        data = json.load(jf)
    errors = []
    warns = []

    def err(m):
        errors.append(m)
        print("  ERROR: " + m)

    def warn(m):
        warns.append(m)
        print("  NOTE: " + m)

    with open(sys.argv[2], "rb") as f:
        base, segs = load_segments(f)
        print("module base (lowest PT_LOAD vaddr): 0x%X" % base)
        for v, o, fs, ms in segs:
            print("  PT_LOAD rel 0x%X..0x%X file-backed 0x%X (memsz 0x%X)" % (v - base, v - base + ms, fs, ms))
        all_ranges = []  # (start, end, mod, kind)
        for mod in data.get("mods", []):
            name = mod.get("name", "?")
            print("MOD %s" % name)
            writes = []
            for w in mod.get("memory", []):
                try:
                    off = int(w["offset"], 16)
                    on = bytes.fromhex(w["on"])
                    offb = bytes.fromhex(w["off"])
                except Exception as e:
                    err("bad write %r: %s" % (w, e))
                    continue
                if len(on) != len(offb):
                    err("0x%X: on/off length differ (%d vs %d)" % (off, len(on), len(offb)))
                    continue
                writes.append((off, on, offb))
            # classify: cave = write whose original is all zero and not a hook target
            orig = {}
            for off, on, offb in writes:
                orig[off] = read_orig(f, base, segs, off, len(on))
            hooks = []
            caves = []
            for off, on, offb in writes:
                ob, region = orig[off]
                if any(ob):
                    hooks.append((off, on, offb))
                else:
                    # zero original: cave if "off" is all zero and a jmp back exists, else treat as hook-like check
                    (caves if not any(offb) else hooks).append((off, on, offb))
            # hooks with non-zero off must equal eboot bytes
            for off, on, offb in hooks:
                ob, region = orig[off]
                if ob != offb:
                    err("hook 0x%X: 'off' %s != eboot %s" % (off, offb.hex().upper(), ob.hex().upper()))
            cave_ranges = sorted((off, off + len(on)) for off, on, _ in caves)
            for (a0, a1), (b0, b1) in zip(cave_ranges, cave_ranges[1:]):
                if b0 < a1:
                    err("caves overlap: 0x%X..0x%X and 0x%X..0x%X" % (a0, a1, b0, b1))
            cave_starts = {off: (on, offb) for off, on, offb in caves}
            used_caves = set()
            for off, on, offb in hooks:
                if on[:1] == b"\xE9" and len(on) >= 5:
                    rel = struct.unpack_from("<i", on, 1)[0]
                    tgt = off + 5 + rel
                    if tgt in cave_starts:
                        used_caves.add(tgt)
                        con = cave_starts[tgt][0]
                        ok = "cave start in same mod"
                    else:
                        con = None
                        ok = "NOT a cave start in this mod"
                        err("hook 0x%X jumps to 0x%X which is %s" % (off, tgt, ok))
                    line = "  hook 0x%X len %d -> jmp 0x%X (%s)" % (off, len(on), tgt, ok)
                    if con is not None:
                        if con[-5:-4] != b"\xE9":
                            err("cave 0x%X does not end with E9 jmp" % tgt)
                        else:
                            r2 = struct.unpack_from("<i", con, len(con) - 4)[0]
                            back = tgt + len(con) + r2
                            exp = off + len(on)
                            line += "; cave returns to 0x%X (expected 0x%X)" % (back, exp)
                            if back != exp:
                                err("cave 0x%X returns to 0x%X but hook+len = 0x%X" % (tgt, back, exp))
                    print(line)
                else:
                    print("  patch 0x%X len %d (no jmp): %s -> %s" % (off, len(on), offb.hex().upper(), on.hex().upper()))
            for off, on, offb in caves:
                if off not in used_caves:
                    if not any(on):
                        # A data slot (all zero, e.g. the give code's request pointer, filled in by the engine).
                        print("  data slot 0x%X len %d (all zero, not a jump target)" % (off, len(on)))
                    else:
                        err("cave 0x%X not targeted by any hook in this mod" % off)
                ob, region = orig[off]
                if any(ob):
                    err("cave 0x%X region not zero in eboot" % off)
                print("  cave 0x%X len %d: eboot region = %s, zero=%s" % (off, len(on), region, not any(ob)))
                if region in ("page-tail", "unmapped") or region.startswith("mixed"):
                    warn("cave 0x%X is %s, not in a PT_LOAD memsz: zero assumed, cannot be proven from the file" % (off, region))
            for off, on, _ in writes:
                kind = "cave" if off in cave_starts else "hook"
                all_ranges.append((off, off + len(on), name, kind))
            print("  summary: %d hook(s), %d cave(s)" % (len(hooks), len(caves)))
        all_ranges.sort()
        for (a0, a1, an, _), (b0, b1, bn, _) in zip(all_ranges, all_ranges[1:]):
            if b0 < a1:
                err("overlap: 0x%X..0x%X [%s] and 0x%X..0x%X [%s]" % (a0, a1, an, b0, b1, bn))
    if errors:
        print("FAIL: %d error(s)" % len(errors))
        return 1
    print("OK: all checks passed (%d note(s))" % len(warns))
    return 0


if __name__ == "__main__":
    sys.exit(main())
