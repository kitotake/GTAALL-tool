#!/usr/bin/env python3
"""Génère les AWC synthétiques des tests (awc_*.awc) et awc_manifest.json.

Aucune dépendance : Python 3 seul. Les paquets Opus viennent de opus_stereo.opus et opus_mono.opus (encodés par libopus via libsndfile
par make_fixtures.py) : ce sont de vrais paquets, relus ici par un séparateur Ogg écrit dans ce script, sans rapport avec le code C#.

La disposition suit les notes de AWC_from_RPF9_Extractor (docs/FORMAT.md, MIT) : en-tête ADAT, table de chunks (u64 : tag 8 bits | taille 28 bits |
décalage 28 bits), chunk 0x48 (format), 0x55 (blocs de données), 0xA3 (table de recherche), 0xBD (repères). Ces notes sont déduites d'échantillons
par leurs auteurs : ces fichiers vérifient que le code relit ce que la doc décrit, pas que la doc corresponde au jeu (aucun fichier du jeu ici).

Usage : python3 make_awc_fixtures.py   (écrit à côté du script ; ne modifie aucune autre fixture)
"""
import hashlib
import json
import os
import struct

HERE = os.path.dirname(os.path.abspath(__file__))
UNIT = 0x800


def joaat(name):
    h = 0
    for c in name.lower().encode():
        h = (h + c) & 0xFFFFFFFF
        h = (h + (h << 10)) & 0xFFFFFFFF
        h ^= h >> 6
    h = (h + (h << 3)) & 0xFFFFFFFF
    h ^= h >> 11
    h = (h + (h << 15)) & 0xFFFFFFFF
    return h


def ogg_crc(data):
    """CRC32 d'Ogg (polynôme 0x04C11DB7, non réfléchi, init 0), version bit à bit : volontairement différente de la version à table du C#."""
    c = 0
    for byte in data:
        c ^= byte << 24
        for _ in range(8):
            c = ((c << 1) ^ 0x04C11DB7) & 0xFFFFFFFF if c & 0x80000000 else (c << 1) & 0xFFFFFFFF
    return c


def ogg_packets(path):
    """Paquets d'un fichier Ogg Opus, sans OpusHead ni OpusTags."""
    d = open(path, "rb").read()
    pos, packets, cur = 0, [], b""
    while pos + 27 <= len(d):
        assert d[pos:pos + 4] == b"OggS", "page Ogg attendue"
        nseg = d[pos + 26]
        lace = d[pos + 27:pos + 27 + nseg]
        p = pos + 27 + nseg
        for l in lace:
            cur += d[p:p + l]
            p += l
            if l < 255:
                packets.append(cur)
                cur = b""
        pos = pos + 27 + nseg + sum(lace)
    assert packets[0].startswith(b"OpusHead") and packets[1].startswith(b"OpusTags")
    return packets[2:]


def toc_samples(pkt):
    """Échantillons à 48 kHz d'un paquet Opus (RFC 6716 §3.1)."""
    cfg = pkt[0] >> 3
    if cfg < 12:
        fs = (480, 960, 1920, 2880)[cfg & 3]
    elif cfg < 16:
        fs = (480, 960)[cfg & 1]
    else:
        fs = (120, 240, 480, 960)[cfg & 3]
    code = pkt[0] & 3
    frames = 1 if code == 0 else 2 if code < 3 else (pkt[1] & 0x3F)
    return fs * frames


def make_units(pkts, channels):
    """Range les paquets (u16 longueur + paquet) dans des unités de 0x800 octets ; renvoie (unités, échantillons entrelacés par unité)."""
    units, samples, cur, cur_s = [], [], b"", 0
    for p in pkts:
        rec = struct.pack("<H", len(p)) + p
        assert len(rec) <= UNIT
        if len(cur) + len(rec) > UNIT:
            units.append(cur.ljust(UNIT, b"\0")); samples.append(cur_s)
            cur, cur_s = b"", 0
        cur += rec
        cur_s += toc_samples(p) * channels
    if cur:
        units.append(cur.ljust(UNIT, b"\0")); samples.append(cur_s)
    return units, samples


def align(v, a):
    return (v + a - 1) & ~(a - 1)


def build_awc(streams, block_size, markers=(), flags=0xFF02):
    """streams : liste de dict(id, rate, codec, units, unit_samples, header_samples)."""
    n = len(streams)
    idx = [0] * n
    blocks = []
    while any(idx[i] < len(streams[i]["units"]) for i in range(n)):
        take = [0] * n
        progress = True
        while progress:
            progress = False
            for i in range(n):
                if idx[i] + take[i] >= len(streams[i]["units"]):
                    continue
                t2 = take[:]
                t2[i] += 1
                size = align(0x18 * n + 4 * sum(t2), UNIT) + sum(t2) * UNIT
                if size <= block_size:
                    take = t2
                    progress = True
        assert sum(take) > 0, "bloc trop petit"
        hdr = b""
        for i in range(n):
            s = sum(streams[i]["unit_samples"][idx[i]:idx[i] + take[i]])
            hdr += struct.pack("<iiii8x", -1, take[i], 0, s)
        for i in range(n):
            acc = 0
            for u in range(take[i]):
                acc += streams[i]["unit_samples"][idx[i] + u]
                hdr += struct.pack("<I", acc)
        hdr = hdr.ljust(align(len(hdr), UNIT), b"\0")
        body = b"".join(b"".join(streams[i]["units"][idx[i]:idx[i] + take[i]]) for i in range(n))
        blocks.append(hdr + body)
        for i in range(n):
            idx[i] += take[i]
    data = b"".join(b.ljust(block_size, b"\0") for b in blocks[:-1]) + blocks[-1]   # le dernier bloc peut être plus court

    fmt = struct.pack("<III", len(blocks), block_size, n)
    for s in streams:
        fmt += struct.pack("<IIhHB3s", s["id"], s["header_samples"], 0, s["rate"], s["codec"], b"\x02\xff\xff")
    seek = b"".join(struct.pack("<I", i) for i in range(len(blocks)))
    bd = b"".join(struct.pack("<IfII", t, v, ts, fl) for (t, v, ts, fl) in markers)

    tags = [0x48, 0xA3] + ([0xBD] if bd else []) + [0x55]
    header_len = 0x18 + 8 * len(tags)            # fixe 0x10 + u16 d'index + remplissage + u32 d'info = 0x18, puis les u64
    off = {}
    cursor = header_len
    for tag, blob in ((0x48, fmt), (0xA3, seek), (0xBD, bd)):
        if tag in tags:
            off[tag] = cursor
            cursor = align(cursor + len(blob), 4)
    off[0x55] = align(cursor, UNIT)
    sizes = {0x48: len(fmt), 0xA3: len(seek), 0xBD: len(bd), 0x55: len(data)}

    out = b"ADAT" + struct.pack("<HHII", 1, flags, 1, header_len)
    out += struct.pack("<HH", 0, 0)              # index du premier chunk du flux + remplissage d'alignement
    out += struct.pack("<I", 0x00ABCDEF | (len(tags) << 29))   # identifiant 29 bits | nombre de chunks
    for tag in tags:
        out += struct.pack("<Q", (tag << 56) | (sizes[tag] << 28) | off[tag])
    assert len(out) == header_len
    out = out.ljust(off[0x48], b"\0")
    for tag, blob in ((0x48, fmt), (0xA3, seek), (0xBD, bd)):
        if tag in tags:
            out = out.ljust(off[tag], b"\0") + blob
    out = out.ljust(off[0x55], b"\0") + data
    return out, len(blocks), off[0x55], len(data)


def opus_stream(path, sid, rate=48000):
    pkts = ogg_packets(os.path.join(HERE, path))
    channels = 2 if (pkts[0][0] & 4) else 1
    units, us = make_units(pkts, channels)
    return dict(id=sid, rate=rate, codec=0x0B, units=units, unit_samples=us, header_samples=sum(us)), pkts, channels


def describe(stream, pkts, channels, index):
    return dict(index=index, id=stream["id"], codec=stream["codec"], rate=stream["rate"], channels=channels,
                packets=len(pkts), packets_sha1=hashlib.sha1(b"".join(pkts)).hexdigest(),
                header_samples=stream["header_samples"], source=None)


def main():
    manifest = {}

    stereo, sp, sc = opus_stream("opus_stereo.opus", 0x1A2B3C4D)
    mono, mp, mc = opus_stream("opus_mono.opus", 0x5E6F7081)
    markers = [
        (joaat("trackid"), 7.0, 0, 0),
        (joaat("beat"), 0.0, 12000, 0),
        (joaat("beat"), 0.0, 24000, 0),
        (joaat("intro"), 0.0, 0, 0),
        (0x12345678, 1.5, 36000, 0),
    ]

    # A : deux flux Opus (stéréo + mono), blocs de 0x2800 octets (plusieurs blocs, dernier bloc plus court), repères
    blob, blocks, data_off, data_size = build_awc([stereo, mono], 0x2800, markers)
    open(os.path.join(HERE, "awc_music_2streams.awc"), "wb").write(blob)
    a = [describe(stereo, sp, sc, 0), describe(mono, mp, mc, 1)]
    a[0]["source"], a[1]["source"] = "opus_stereo.opus", "opus_mono.opus"
    manifest["awc_music_2streams.awc"] = dict(streams=a, blocks=blocks, block_size=0x2800, data_offset=data_off, data_size=data_size,
                                              markers=[dict(type=t, value=v, time=ts) for (t, v, ts, _) in markers], length=len(blob))

    # B : un flux stéréo, taille de bloc réelle (0x80000) avec un seul bloc court
    blob, blocks, data_off, data_size = build_awc([stereo], 0x80000)
    open(os.path.join(HERE, "awc_music_bigblock.awc"), "wb").write(blob)
    b = [describe(stereo, sp, sc, 0)]
    b[0]["source"] = "opus_stereo.opus"
    manifest["awc_music_bigblock.awc"] = dict(streams=b, blocks=blocks, block_size=0x80000, data_offset=data_off, data_size=data_size,
                                              markers=[], length=len(blob))

    # C : flux 0 = PCM (non pris en charge), flux 1 = Opus mono : teste le saut des unités d'un flux précédent
    pcm = dict(id=0x0BADF00D, rate=48000, codec=0x01, units=[b"\x11" * UNIT, b"\x22" * UNIT], unit_samples=[1000, 1000], header_samples=2000)
    mono2, mp2, mc2 = opus_stream("opus_mono.opus", 0x5E6F7082)
    blob, blocks, data_off, data_size = build_awc([pcm, mono2], 0x2800)
    open(os.path.join(HERE, "awc_mixed_codecs.awc"), "wb").write(blob)
    c = [dict(index=0, id=pcm["id"], codec=0x01, rate=48000, channels=0, packets=0, packets_sha1="", header_samples=2000, source=None),
         describe(mono2, mp2, mc2, 1)]
    c[1]["source"] = "opus_mono.opus"
    manifest["awc_mixed_codecs.awc"] = dict(streams=c, blocks=blocks, block_size=0x2800, data_offset=data_off, data_size=data_size,
                                            markers=[], length=len(blob))

    # D : AWC valide mais pas « musique » (chunk 0xFA « sfx header » et 0x55, pas de 0x48)
    tags = [0xFA, 0x55]
    header_len = 0x18 + 8 * len(tags)
    sfx_off, data_off2 = header_len, 0x800
    out = b"ADAT" + struct.pack("<HHII", 1, 0xFF02, 1, header_len) + struct.pack("<HH", 0, 0) + struct.pack("<I", 0x00123456 | (2 << 29))
    out += struct.pack("<Q", (0xFA << 56) | (20 << 28) | sfx_off) + struct.pack("<Q", (0x55 << 56) | (0x800 << 28) | data_off2)
    out = out.ljust(sfx_off, b"\0") + struct.pack("<IIHHHHHBB", 4800, 0, 48000, 0, 0, 0, 0, 0, 0)
    out = out.ljust(data_off2, b"\0") + bytes(0x800)
    open(os.path.join(HERE, "awc_not_music.awc"), "wb").write(out)
    manifest["awc_not_music.awc"] = dict(streams=[], length=len(out))

    manifest["_crc"] = {"crc_123456789": ogg_crc(b"123456789"), "crc_0_255": ogg_crc(bytes(range(256)))}
    manifest["_joaat"] = {n: joaat(n) for n in ("beat", "trackid", "dj", "intro", "outro", "low", "high")}
    json.dump(manifest, open(os.path.join(HERE, "awc_manifest.json"), "w"), indent=1)
    for f in sorted(os.listdir(HERE)):
        if f.startswith("awc_"):
            print(f, os.path.getsize(os.path.join(HERE, f)))


if __name__ == "__main__":
    main()
