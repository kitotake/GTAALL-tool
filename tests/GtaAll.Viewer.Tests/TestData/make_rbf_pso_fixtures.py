#!/usr/bin/env python3
"""Génère rbf_tree.rbf, pso_container.pso, pso_fragment.pso et structured_manifest.json.

Python 3 seul, aucune dépendance. Ce script *écrit* les formats d'après la grammaire décrite par gta6-explorer (MIT : gta6x/rbf.py et psin.py,
observations locales) ; il ne lit rien du C#. Les valeurs attendues (nombre de nœuds, noms, tailles de sections, somme de contrôle JOOAT…)
sont comptées ici pendant l'écriture. Ce sont des fichiers synthétiques : ils vérifient que le code relit ce que la grammaire décrit,
pas que la grammaire corresponde aux fichiers du jeu (aucun fichier du jeu n'est utilisé).
"""
import json
import os
import struct

HERE = os.path.dirname(os.path.abspath(__file__))


# ---------------------------------------------------------------- RBF0
class RbfWriter:
    def __init__(self):
        self.out = bytearray(b"RBF0\xfb\xff\x01\x00")
        self.descs = []      # (nom, genre)
        self.nodes = 0
        self.depth = 0
        self.max_depth = 0

    def _enter(self, d):
        self.nodes += 1
        self.max_depth = max(self.max_depth, d)

    def _token(self, name, kind):
        if (name, kind) in self.descs:
            i = self.descs.index((name, kind))
            self.out += struct.pack("<H", (kind << 12) | i)
        else:
            i = len(self.descs)
            self.descs.append((name, kind))
            raw = name.encode("utf-8")
            self.out += struct.pack("<H", (kind << 12) | i) + struct.pack("<H", len(raw)) + raw

    def text(self, name, value, d):
        self._enter(d)
        self._token(name, 6)
        raw = value.encode("utf-8")
        self.out += struct.pack("<H", len(raw)) + raw

    def raw64(self, name, value, d):
        self._enter(d)
        self._token(name, 1)
        self.out += struct.pack("<Q", value)

    def bytes_leaf(self, data, d):
        self._enter(d)
        self.out += struct.pack("<HI", 0xFFFD, len(data)) + data

    def obj_open(self, name, attrs, d):
        """attrs : liste de fonctions qui écrivent un attribut (texte ou brut) à la profondeur d+1."""
        self._enter(d)
        self._token(name, 0)
        self.out += struct.pack("<IH", 0, len(attrs))
        for a in attrs:
            a(d + 1)

    def close(self):
        self.out += struct.pack("<H", 0xFFFF)


def make_rbf():
    w = RbfWriter()
    w.obj_open("root", [lambda d: w.text("name", "hello", d), lambda d: w.raw64("seed", 0x0123456789ABCDEF, d)], 0)
    # enfant 1 : objet « item » avec un attribut texte (UTF-8 non ASCII) et une feuille d'octets qui se lit comme du texte
    w.obj_open("item", [lambda d: w.text("name", "é€ \"q\"\n", d)], 1)
    w.bytes_leaf(b"abc\x00", 2)
    w.close()
    # enfant 2 : objet « item » sans attribut, un enfant brut et un enfant texte
    w.obj_open("item", [], 1)
    w.raw64("seed", 0xFFFFFFFFFFFFFFFF, 2)
    w.text("name", "x", 2)
    w.close()
    # enfant 3 : feuille d'octets quelconque
    w.bytes_leaf(bytes([0, 1, 2, 0xFF]), 1)
    w.close()   # fermeture de la racine
    return bytes(w.out), dict(
        tree_nodes=w.nodes, descriptors=[n for n, _ in w.descs], max_depth=w.max_depth,
        root_attributes=2, root_children=3,
    )


# ---------------------------------------------------------------- PSIN
def jooat_signed(data, seed=0x3FAC7125):
    v = seed
    for b in data:
        v = (v + (b - 256 if b >= 128 else b)) & 0xFFFFFFFF
        v = (v + (v << 10)) & 0xFFFFFFFF
        v ^= v >> 6
    v = (v + (v << 3)) & 0xFFFFFFFF
    v ^= v >> 11
    v = (v + (v << 15)) & 0xFFFFFFFF
    return v


def section(tag, payload):
    return tag + struct.pack(">I", len(payload) + 8) + payload


def make_pso():
    # corps « PSIN » : table de blocs (type u32 LE, taille u32 LE, 8 × 0xAA), terminateur « pppppppp », charges utiles complétées à 16 octets
    blocks = [(0x00000011, bytes(range(20))), (0x000000A2, b"hello")]
    table = b"".join(struct.pack("<II", t, len(p)) + b"\xaa" * 8 for t, p in blocks) + b"p" * 8
    payload = table
    offsets = []
    base = 8 + len(table)
    pos = base
    for t, p in blocks:
        offsets.append(pos)
        padded = p + b"\0" * ((-len(p)) % 16)
        payload += padded
        pos += len(padded)
    psin = section(b"PSIN", payload)
    assert (len(psin)) == pos
    secs = [psin,
            section(b"LSCH", bytes(range(16))),
            section(b"LENM", b"\x01" * 8),
            section(b"LSNS", b"\x02" * 24),
            section(b"LGID", b""),
            section(b"LRSC", b"0DRP" + bytes(12))]
    total = sum(len(s) for s in secs) + 20
    platform = 0x00000003
    chks_zero = b"CHKS" + struct.pack(">I", 20) + struct.pack(">II", 0, 0) + struct.pack(">I", platform)
    # NB : la longueur totale reste dans le pied ; seuls les 8 octets (longueur totale + somme) sont mis à zéro pour le calcul
    body_zero = b"".join(secs) + chks_zero
    checksum = jooat_signed(body_zero)
    chks = b"CHKS" + struct.pack(">I", 20) + struct.pack(">I", total) + struct.pack(">I", checksum) + struct.pack(">I", platform)
    data = b"".join(secs) + chks
    assert len(data) == total
    off = 0
    sections = []
    for s in secs + [chks]:
        sections.append(dict(tag=s[:4].decode(), offset=off, length=len(s)))
        off += len(s)
    exp = dict(length=len(data), sections=sections, checksum=checksum, platform=platform,
               blocks=[dict(index=i, type=t, size=len(p), payload_offset=o) for i, ((t, p), o) in enumerate(zip(blocks, offsets))],
               logical_payload=sum(len(p) for _, p in blocks), body_length=len(psin))
    return data, exp


def main():
    rbf, rexp = make_rbf()
    open(os.path.join(HERE, "rbf_tree.rbf"), "wb").write(rbf)
    pso, pexp = make_pso()
    open(os.path.join(HERE, "pso_container.pso"), "wb").write(pso)
    frag = pso[:64]    # la section PSIN annonce plus d'octets (96 + 8) que ce que contient ce morceau
    open(os.path.join(HERE, "pso_fragment.pso"), "wb").write(frag)
    pexp["fragment_available"] = len(frag)
    pexp["fragment_declared"] = struct.unpack(">I", pso[4:8])[0]
    jooat = dict(digits=jooat_signed(b"123456789"), signed_bytes=jooat_signed(bytes([0x00, 0xFF, 0x80, 0x7F, 0x01])), empty=jooat_signed(b""))
    json.dump(dict(rbf=dict(rexp, length=len(rbf)), pso=pexp, jooat=jooat), open(os.path.join(HERE, "structured_manifest.json"), "w"), indent=1)
    print("rbf_tree.rbf", len(rbf), "pso_container.pso", len(pso), "pso_fragment.pso", len(frag))


if __name__ == "__main__":
    main()
