#!/usr/bin/env python3
"""Writes the gallery's sample files: small, valid, deterministic examples of each format.

Standard library only, fixed inputs and no clock, so running it again gives the same bytes (apart from
what Python's zlib and sqlite3 write about themselves). The files are committed under
Ksyrt.Tests/Gallery/samples/<format>/; this script is how they are made, not part of any build.

    python3 make-samples.py <samples folder>
"""
import gzip
import io
import os
import sqlite3
import struct
import sys
import tempfile
import zipfile
import zlib


def u8(n): return struct.pack("<B", n)
def u16(n): return struct.pack("<H", n)
def u32(n): return struct.pack("<I", n)
def u64(n): return struct.pack("<Q", n)
def be16(n): return struct.pack(">H", n)
def be32(n): return struct.pack(">I", n)


def text(n):
    """Fixed, compressible, not-too-regular text of about n bytes."""
    words = ["alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "iota", "kappa"]
    out, i = [], 7
    while sum(len(w) + 1 for w in out) < n:
        i = (i * 31 + 11) % 1009
        out.append(words[i % len(words)])
    return " ".join(out).encode()[:n]


def make_zip():
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        archive.comment = b"gallery sample"
        for name, data, method in [("a.txt", text(900), zipfile.ZIP_DEFLATED), ("dir/b.txt", text(300), zipfile.ZIP_STORED), ("dir/c.bin", bytes(range(256)) * 2, zipfile.ZIP_DEFLATED)]:
            info = zipfile.ZipInfo(name, date_time=(2020, 1, 2, 3, 4, 6))
            info.compress_type = method
            info.external_attr = 0o644 << 16
            archive.writestr(info, data)
    return {"sample.zip": buffer.getvalue()}


def make_gzip():
    buffer = io.BytesIO()
    with gzip.GzipFile(filename="a.txt", mode="wb", fileobj=buffer, mtime=0) as stream:
        stream.write(text(2000))
    return {"sample.gz": buffer.getvalue()}


def chunk(kind, body):
    return be32(len(body)) + kind + body + be32(zlib.crc32(kind + body))


def make_png():
    width, height = 16, 12
    rows = b"".join(b"\0" + bytes((x * 16 + y * 5) % 256 if c == 0 else (x * 3 + c * y) % 256 for x in range(width) for c in range(3)) for y in range(height))
    return {"sample.png": b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", be32(width) + be32(height) + bytes([8, 2, 0, 0, 0]))
            + chunk(b"tEXt", b"Comment\0gallery sample")
            + chunk(b"IDAT", zlib.compress(rows, 9))
            + chunk(b"IEND", b"")}


def make_gif():
    palette = bytes([0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255])
    data = bytes([2]) + bytes([5, 0x84, 0x1F, 0x35, 0x16, 0x07]) + b"\0"
    return {"sample.gif": b"GIF89a" + u16(8) + u16(8) + bytes([0xF1, 0, 0]) + palette
            + b"\x21\xF9\x04\x00" + u16(10) + b"\x00\x00"
            + b"\x21\xFE" + bytes([5]) + b"hello" + b"\x00"
            + b"\x2C" + u16(0) + u16(0) + u16(8) + u16(8) + b"\x00" + data
            + b"\x3B"}


def make_bmp():
    width, height = 16, 16
    row = lambda y: b"".join(bytes([(x * 16) % 256, (y * 16) % 256, 128]) for x in range(width))
    pixels = b"".join(row(y) for y in range(height))
    header = u32(40) + struct.pack("<ii", width, height) + u16(1) + u16(24) + u32(0) + u32(len(pixels)) + u32(2835) + u32(2835) + u32(0) + u32(0)
    return {"sample.bmp": b"BM" + u32(14 + len(header) + len(pixels)) + u32(0) + u32(14 + len(header)) + header + pixels}


def make_ico():
    def image(size, shade):
        header = u32(40) + struct.pack("<ii", size, size * 2) + u16(1) + u16(32) + u32(0) + u32(size * size * 4) + u32(0) * 4
        pixels = b"".join(bytes([shade, (x * 8) % 256, (y * 8) % 256, 255]) for y in range(size) for x in range(size))
        mask = b"\0" * (((size + 31) // 32) * 4 * size)
        return header + pixels + mask
    first, second = image(16, 40), image(32, 200)
    directory = b"\0\0" + u16(1) + u16(2)
    offset = 6 + 16 * 2
    entries = bytes([16, 16, 0, 0]) + u16(1) + u16(32) + u32(len(first)) + u32(offset)
    entries += bytes([32, 32, 0, 0]) + u16(1) + u16(32) + u32(len(second)) + u32(offset + len(first))
    return {"sample.ico": directory + entries + first + second}


def riff(kind, body):
    return b"RIFF" + u32(len(body) + 4) + kind + body


def sub(tag, body):
    return tag + u32(len(body)) + body + (b"\0" if len(body) % 2 else b"")


def make_wav():
    samples = b"".join(struct.pack("<h", int(12000 * ((i % 40) / 20 - 1))) for i in range(800))
    fmt = u16(1) + u16(1) + u32(8000) + u32(16000) + u16(2) + u16(16)
    info = b"INFO" + sub(b"ISFT", b"ksyrt gallery\0")
    return {"sample.wav": riff(b"WAVE", sub(b"fmt ", fmt) + sub(b"LIST", info) + sub(b"data", samples))}


def make_avi():
    frames = [bytes((i * 7 + j) % 256 for j in range(96)) for i in range(4)]
    avih = u32(66667) + u32(0) + u32(0) + u32(0x10) + u32(len(frames)) + u32(0) + u32(1) + u32(96) + u32(8) + u32(8) + u32(0) * 4
    strh = b"vids" + b"MJPG" + u32(0) + u16(0) + u16(0) + u32(0) + u32(1) + u32(15) + u32(0) + u32(len(frames)) + u32(96) + u32(0xFFFFFFFF) + u32(0) + struct.pack("<hhhh", 0, 0, 8, 8)
    strf = u32(40) + struct.pack("<ii", 8, 8) + u16(1) + u16(24) + b"MJPG" + u32(192) + u32(0) * 4
    hdrl = b"hdrl" + sub(b"avih", avih) + sub(b"LIST", b"strl" + sub(b"strh", strh) + sub(b"strf", strf))
    movi = b"movi" + b"".join(sub(b"00dc", f) for f in frames)
    index, offset = b"", 4
    for f in frames:
        index += b"00dc" + u32(0x10) + u32(offset) + u32(len(f))
        offset += 8 + len(f)
    return {"sample.avi": riff(b"AVI ", sub(b"LIST", hdrl) + sub(b"LIST", movi) + sub(b"idx1", index))}


def ogg_crc(data):
    table = []
    for i in range(256):
        r = i << 24
        for _ in range(8):
            r = ((r << 1) ^ 0x04C11DB7) if r & 0x80000000 else r << 1
            r &= 0xFFFFFFFF
        table.append(r)
    crc = 0
    for b in data:
        crc = ((crc << 8) & 0xFFFFFFFF) ^ table[((crc >> 24) & 0xFF) ^ b]
    return crc


def ogg_page(flags, granule, serial, sequence, packets):
    segments = bytearray()
    for packet in packets:
        n = len(packet)
        while n >= 255:
            segments.append(255)
            n -= 255
        segments.append(n)
    header = b"OggS" + bytes([0, flags]) + u64(granule) + u32(serial) + u32(sequence) + u32(0) + bytes([len(segments)]) + bytes(segments)
    page = header + b"".join(packets)
    return page[:22] + u32(ogg_crc(page)) + page[26:]


def make_ogg():
    head = b"\x01vorbis" + u32(0) + u8(1) + u32(8000) + u32(0) * 3 + b"\xb8\x01"
    pages = ogg_page(2, 0, 7, 0, [head])
    pages += ogg_page(0, 0, 7, 1, [b"\x03vorbis" + u32(7) + b"ksyrt  " + u32(0) + b"\x01", bytes(range(200)) * 2])
    pages += ogg_page(0, 400, 7, 2, [bytes((i * 3) % 256 for i in range(120)) for _ in range(3)])
    pages += ogg_page(4, 800, 7, 3, [bytes((i * 5) % 256 for i in range(60))])
    return {"sample.ogg": pages}


def make_sqlite3():
    path = os.path.join(tempfile.mkdtemp(), "sample.db")
    db = sqlite3.connect(path)
    db.execute("PRAGMA page_size = 1024")
    db.execute("PRAGMA journal_mode = DELETE")
    db.execute("CREATE TABLE people (id INTEGER PRIMARY KEY, name TEXT NOT NULL, score REAL)")
    db.execute("CREATE INDEX people_name ON people (name)")
    db.executemany("INSERT INTO people (name, score) VALUES (?, ?)", [("person %03d" % i, i * 1.5) for i in range(60)])
    db.commit()
    db.close()
    return {"sample.db": open(path, "rb").read()}


def make_elf():
    shstrtab = b"\0.text\0.symtab\0.strtab\0.shstrtab\0"
    names = {n: shstrtab.index(b"\0" + n + b"\0") + 1 for n in (b".text", b".symtab", b".strtab", b".shstrtab")}
    code = bytes([0x55, 0x48, 0x89, 0xE5, 0xB8, 0x2A, 0, 0, 0, 0x5D, 0xC3]) + b"\x90" * 5
    strtab = b"\0main\0_start\0"
    symtab = b"\0" * 24 + u32(1) + bytes([0x12, 0]) + u16(1) + u64(0x401000) + u64(len(code)) + u32(6) + bytes([0x12, 0]) + u16(1) + u64(0x401000) + u64(len(code))
    ofs_code = 0x40 + 56
    ofs_symtab = ofs_code + len(code)
    ofs_strtab = ofs_symtab + len(symtab)
    ofs_shstr = ofs_strtab + len(strtab)
    ofs_sections = (ofs_shstr + len(shstrtab) + 7) // 8 * 8
    ident = b"\x7fELF" + bytes([2, 1, 1, 0]) + b"\0" * 8
    header = ident + u16(2) + u16(0x3E) + u32(1) + u64(0x401000) + u64(0x40) + u64(ofs_sections) + u32(0) + u16(64) + u16(56) + u16(1) + u16(64) + u16(5) + u16(4)
    program = u32(1) + u32(5) + u64(ofs_code) + u64(0x401000) + u64(0x401000) + u64(len(code)) + u64(len(code)) + u64(0x1000)

    def section(name, kind, flags, addr, ofs, size, link, info, align, entsize):
        return u32(name) + u32(kind) + u64(flags) + u64(addr) + u64(ofs) + u64(size) + u32(link) + u32(info) + u64(align) + u64(entsize)
    sections = (b"\0" * 64
                + section(names[b".text"], 1, 6, 0x401000, ofs_code, len(code), 0, 0, 16, 0)
                + section(names[b".symtab"], 2, 0, 0, ofs_symtab, len(symtab), 3, 1, 8, 24)
                + section(names[b".strtab"], 3, 0, 0, ofs_strtab, len(strtab), 0, 0, 1, 0)
                + section(names[b".shstrtab"], 3, 0, 0, ofs_shstr, len(shstrtab), 0, 0, 1, 0))
    body = header + program + code + symtab + strtab + shstrtab
    return {"sample.elf": body + b"\0" * (ofs_sections - len(body)) + sections}


def make_pe():
    dos = b"MZ" + b"\0" * 58 + u32(0x80)
    dos += b"\0" * (0x80 - len(dos))
    optional = (u16(0x20B) + bytes([14, 0]) + u32(0x200) + u32(0x200) + u32(0) + u32(0x1000) + u32(0x1000)
                + u64(0x140000000) + u32(0x1000) + u32(0x200) + u16(6) + u16(0) + u16(0) + u16(0) + u16(6) + u16(0)
                + u32(0) + u32(0x3000) + u32(0x200) + u32(0) + u16(3) + u16(0x8160) + u64(0x100000) + u64(0x1000) + u64(0x100000) + u64(0x1000)
                + u32(0) + u32(16))
    optional += b"\0" * (16 * 8)  # sixteen empty data directories
    coff = b"PE\0\0" + u16(0x8664) + u16(2) + u32(0x5F000000) + u32(0) + u32(0) + u16(len(optional)) + u16(0x22)
    section = lambda n, vs, va, rs, ro, ch: n.ljust(8, b"\0") + u32(vs) + u32(va) + u32(rs) + u32(ro) + u32(0) * 3 + u32(ch)
    sections = section(b".text", 16, 0x1000, 0x200, 0x200, 0x60000020) + section(b".data", 8, 0x2000, 0x200, 0x400, 0xC0000040)
    headers = dos + coff + optional + sections
    headers += b"\0" * (0x200 - len(headers))
    text_section = (bytes([0x48, 0x31, 0xC0, 0xC3]) + b"\x90" * 12).ljust(0x200, b"\0")
    data_section = b"gallery\0".ljust(0x200, b"\0")
    return {"sample.exe": headers + text_section + data_section}


def make_macho():
    text = bytes([0x55, 0x48, 0x89, 0xE5, 0x5D, 0xC3]) + b"\x90" * 10
    strtab = b"\0_main\0"
    nlist = u32(1) + bytes([0x0F, 1]) + u16(0) + u64(0x100000F00)
    uuid = u32(0x1B) + u32(24) + bytes(range(16))
    section = b"__text".ljust(16, b"\0") + b"__TEXT".ljust(16, b"\0") + u64(0x100000F00) + u64(len(text)) + u32(0xF00) + u32(4) + u32(0) + u32(0) + u32(0x80000400) + u32(0) * 3
    segment = u32(0x19) + u32(72 + 80) + b"__TEXT".ljust(16, b"\0") + u64(0x100000000) + u64(0x1000) + u64(0) + u64(0x1000) + u32(7) + u32(5) + u32(1) + u32(0) + section
    symtab_ofs = 0x1000 + len(text)
    symtab = u32(2) + u32(24) + u32(symtab_ofs) + u32(1) + u32(symtab_ofs + 16) + u32(len(strtab))
    commands = segment + symtab + uuid
    header = u32(0xFEEDFACF) + u32(0x01000007) + u32(3) + u32(2) + u32(3) + u32(len(commands)) + u32(0x200085) + u32(0)
    body = header + commands
    body += b"\0" * (0xF00 - len(body)) + text
    body += b"\0" * (0x1000 + len(text) - len(body))
    return {"sample.macho": body + nlist + strtab}


def make_mov():
    def atom(kind, body): return be32(8 + len(body)) + kind + body
    ftyp = atom(b"ftyp", b"qt  " + be32(0x200) + b"qt  ")
    mvhd = atom(b"mvhd", b"\0" * 4 + be32(0) * 2 + be32(600) + be32(1200) + be32(0x10000) + be16(0x100) + b"\0" * 10
                + be32(0x10000) + be32(0) * 3 + be32(0x10000) + be32(0) * 3 + be32(0x40000000) + be32(0) * 6 + be32(2))
    mdat_body = bytes((i * 11) % 256 for i in range(512))
    return {"sample.mov": ftyp + atom(b"moov", mvhd) + atom(b"mdat", mdat_body)}


MAKERS = {"zip": make_zip, "gzip": make_gzip, "png": make_png, "gif": make_gif, "bmp": make_bmp, "ico": make_ico,
          "wav": make_wav, "avi": make_avi, "ogg": make_ogg, "sqlite3": make_sqlite3, "elf": make_elf,
          "microsoft_pe": make_pe, "mach_o": make_macho, "quicktime_mov": make_mov}


def main(folder):
    for name, maker in MAKERS.items():
        os.makedirs(os.path.join(folder, name), exist_ok=True)
        for file, data in maker().items():
            with open(os.path.join(folder, name, file), "wb") as out:
                out.write(data)
            print(f"{name}/{file}: {len(data)} bytes")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "samples")
