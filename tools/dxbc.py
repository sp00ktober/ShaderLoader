#!/usr/bin/env python3
"""Compares rebuilt DXBC with the game's: signatures, resource bindings and cbuffer layout.

Usage: dxbc.py <variants dir>... ; per dir reads variants.tsv, <blob>.dxbc and <blob>.<tag>.dxbc, writes compare.tsv.
"""
import glob
import os
import struct
import sys


def chunks(data):
    assert data[:4] == b"DXBC"
    count = struct.unpack_from("<I", data, 28)[0]
    out = {}
    for i in range(count):
        off = struct.unpack_from("<I", data, 32 + 4 * i)[0]
        tag, size = struct.unpack_from("<4sI", data, off)
        out[tag.decode()] = data[off + 8:off + 8 + size]
    return out


def cstr(buf, off):
    return buf[off:buf.index(b"\0", off)].decode()


def signature(buf):
    """(semantic, index, sysvalue, type, register, mask) per element, and the used masks."""
    count = struct.unpack_from("<I", buf, 0)[0]
    elems, used = [], []
    for i in range(count):
        name, index, sv, ctype, reg = struct.unpack_from("<5I", buf, 8 + 24 * i)
        mask, rw = struct.unpack_from("<BB", buf, 8 + 24 * i + 20)
        elems.append((cstr(buf, name).upper(), index, sv, ctype, reg, mask))
        used.append(rw)
    return elems, used


# Declaration opcodes whose first operand names a binding slot or an input register: what the rest of the pipeline sees.
CB, RESOURCE, SAMPLER, INPUT_PS, RAW, STRUCTURED = 89, 88, 90, 98, 161, 162
CUSTOMDATA = 53


def decls(body):
    """{(opcode, register type, slot): detail} for cbuffers, samplers, resources and pixel shader inputs."""
    tokens = struct.unpack_from(f"<{len(body) // 4}I", body)
    out = {}
    i = 2
    while i < len(tokens):
        t = tokens[i]
        op = t & 0x7FF
        length = tokens[i + 1] if op == CUSTOMDATA else (t >> 24) & 0x7F
        if op in (CB, RESOURCE, SAMPLER, INPUT_PS, RAW, STRUCTURED):
            operand = tokens[i + 1]
            j = i + 2 + (operand >> 31)
            reg_type = (operand >> 12) & 0xFF
            mask = (operand >> 4) & 0xF if operand & 3 == 2 else 0
            slot = tokens[j]
            if op == CB:
                detail = ("size", tokens[j + 1])
            elif op == RESOURCE:
                detail = ((t >> 11) & 0x1F, tokens[j + 1])
            elif op == STRUCTURED:
                detail = ("stride", tokens[j + 1])
            elif op == INPUT_PS:
                detail = ((t >> 11) & 0xF, mask)
            else:
                detail = (t >> 11) & 0xF
            out[(op, reg_type, slot)] = detail
        i += max(length, 1)
    return out


def code(c):
    return c.get("SHEX") or c["SHDR"]


def code_tokens(c):
    return struct.unpack_from("<I", code(c), 4)[0]


def compare(orig, new):
    """Differences that matter for binding; empty when the rebuilt program plugs in where the game's did."""
    a, b = chunks(orig), chunks(new)
    diffs = []
    for tag in ("ISGN", "OSGN"):
        sa, _ = signature(a[tag])
        sb, _ = signature(b[tag])
        if sa != sb:
            diffs.append(f"{tag} {sa} -> {sb}")
    da, db = decls(code(a)), decls(code(b))
    for key, detail in db.items():
        if key not in da:
            diffs.append(f"dcl {key} {detail} not in the game's")
        elif key[0] == CB and detail[1] > da[key][1]:
            diffs.append(f"cb{key[2]} size {detail[1]}, game {da[key][1]}")
        elif key[0] != CB and detail != da[key]:
            diffs.append(f"dcl {key} {detail}, game {da[key]}")
    return diffs


def main(dirs):
    for d in dirs:
        rows = [l.rstrip("\n").split("\t") for l in open(os.path.join(d, "variants.tsv"))][1:]
        tags = sorted({os.path.basename(p).split(".")[1] for p in glob.glob(os.path.join(d, "*.*.dxbc"))})
        with open(os.path.join(d, "compare.tsv"), "w") as out:
            out.write("blob\tstage\ttag\tgame_tokens\ttokens\tstatus\n")
            bad = 0
            for r in rows:
                blob, stage = r[0], r[5]
                orig = open(os.path.join(d, f"{blob}.dxbc"), "rb").read()
                for t in tags:
                    p = os.path.join(d, f"{blob}.{t}.dxbc")
                    if not os.path.exists(p):
                        out.write(f"{blob}\t{stage}\t{t}\t\t\tmissing\n")
                        bad += 1
                        continue
                    new = open(p, "rb").read()
                    diffs = compare(orig, new)
                    bad += bool(diffs)
                    status = "; ".join(diffs) if diffs else "ok"
                    out.write(f"{blob}\t{stage}\t{t}\t{code_tokens(chunks(orig))}\t{code_tokens(chunks(new))}\t{status}\n")
        print(f"{os.path.basename(d)}: {len(rows)} variants x {tags}, {bad} differ")


if __name__ == "__main__":
    main(sys.argv[1:])
