#!/usr/bin/env python3
"""
Génère les fichiers de référence des tests (images et audio) avec des outils INDÉPENDANTS du code C# :
 - un encodeur PNG écrit ici (tous types de couleur, profondeurs, filtres 0-4, entrelacement Adam7), recoupé avec Pillow ;
 - BMP / TGA / DDS écrits par Pillow, décodés par Pillow pour obtenir les pixels attendus ;
 - WAV / OGG Vorbis / OGG Opus écrits par libsndfile, avec le décodage de référence de libvorbis / libopus.
Usage : pip install pillow numpy soundfile ; python3 make_fixtures.py
Produit les fichiers dans ce dossier et manifest.json (nom -> dimensions + SHA-1 des pixels RGBA attendus).
"""
import hashlib, json, os, random, struct, zlib
import numpy as np
from PIL import Image
import soundfile as sf

HERE = os.path.dirname(os.path.abspath(__file__))
manifest = {"images": {}, "audio": {}}
rng = random.Random(1234)

def chunk(t, d): return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)

def paeth(a, b, c):
    p = a + b - c; pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
    return a if pa <= pb and pa <= pc else (b if pb <= pc else c)

def filt(ftype, cur, prev, bpp):
    out = bytearray(len(cur))
    for i in range(len(cur)):
        a = cur[i - bpp] if i >= bpp else 0
        b = prev[i]; c = prev[i - bpp] if i >= bpp else 0
        x = cur[i]
        if ftype == 0: v = x
        elif ftype == 1: v = x - a
        elif ftype == 2: v = x - b
        elif ftype == 3: v = x - ((a + b) >> 1)
        else: v = x - paeth(a, b, c)
        out[i] = v & 255
    return bytes(out)

def pack_row(samples, depth):
    # samples: liste d'entiers (déjà entrelacés par canal) -> octets
    if depth == 8: return bytes(samples)
    if depth == 16: return b"".join(struct.pack(">H", s) for s in samples)
    per = 8 // depth; out = bytearray((len(samples) + per - 1) // per)
    for i, s in enumerate(samples): out[i // per] |= s << (8 - depth * (i % per + 1))
    return bytes(out)

def write_png(path, w, h, ctype, depth, px, palette=None, trns=None, interlace=False):
    """px[y][x] = tuple d'échantillons (nb de canaux selon ctype)."""
    ch = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[ctype]
    bpp = max(1, ch * depth // 8)
    passes = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)] if interlace else [(0, 0, 1, 1)]
    raw = bytearray(); fi = 0
    for (x0, y0, dx, dy) in passes:
        xs = list(range(x0, w, dx)); ys = list(range(y0, h, dy))
        if not xs or not ys: continue
        prev = bytes((len(xs) * ch * depth + 7) // 8)
        for y in ys:
            samples = [s for x in xs for s in px[y][x]]
            cur = pack_row(samples, depth)
            ft = fi % 5; fi += 1
            raw.append(ft); raw += filt(ft, cur, prev, bpp); prev = cur
    data = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, depth, ctype, 0, 0, 1 if interlace else 0))
    if palette: data += chunk(b"PLTE", bytes(c for rgb in palette for c in rgb))
    if trns is not None: data += chunk(b"tRNS", trns)
    z = zlib.compress(bytes(raw), 9)
    half = len(z) // 2
    data += chunk(b"IDAT", z[:half]) + chunk(b"IDAT", z[half:]) + chunk(b"IEND", b"")   # IDAT en 2 blocs : cas réel courant
    open(path, "wb").write(data)

def to8(v, depth): return v >> 8 if depth == 16 else (v if depth == 8 else v * 255 // ((1 << depth) - 1))

def expected_rgba(w, h, ctype, depth, px, palette, trns):
    out = bytearray()
    for y in range(h):
        for x in range(w):
            s = px[y][x]
            if ctype == 0:
                g = to8(s[0], depth); a = 0 if trns is not None and (trns[0] << 8 | trns[1]) == s[0] else 255
                out += bytes((g, g, g, a))
            elif ctype == 2:
                key = trns is not None and (trns[0] << 8 | trns[1], trns[2] << 8 | trns[3], trns[4] << 8 | trns[5]) == tuple(s)
                out += bytes((to8(s[0], depth), to8(s[1], depth), to8(s[2], depth), 0 if key else 255))
            elif ctype == 3:
                r, g, b = palette[s[0]]; a = trns[s[0]] if trns is not None and s[0] < len(trns) else 255
                out += bytes((r, g, b, a))
            elif ctype == 4:
                g = to8(s[0], depth); out += bytes((g, g, g, to8(s[1], depth)))
            else:
                out += bytes(to8(c, depth) for c in s)
    return bytes(out)

def add_image(name, w, h, rgba):
    manifest["images"][name] = {"w": w, "h": h, "sha1": hashlib.sha1(rgba).hexdigest()}

def rand_px(w, h, ch, depth):
    mx = (1 << depth) - 1
    return [[tuple(rng.randint(0, mx) for _ in range(ch)) for _ in range(w)] for _ in range(h)]

# ---------- PNG ----------
cases = [
    ("gray1", 0, 1, False), ("gray2", 0, 2, False), ("gray4", 0, 4, False), ("gray8", 0, 8, False), ("gray16", 0, 16, False),
    ("rgb8", 2, 8, False), ("rgb16", 2, 16, False), ("graya8", 4, 8, False), ("graya16", 4, 16, False),
    ("rgba8", 6, 8, False), ("rgba16", 6, 16, False),
    ("pal1", 3, 1, False), ("pal2", 3, 2, False), ("pal4", 3, 4, False), ("pal8", 3, 8, False),
    ("rgb8_adam7", 2, 8, True), ("rgba8_adam7", 6, 8, True), ("pal4_adam7", 3, 4, True), ("gray2_adam7", 0, 2, True),
]
for (name, ctype, depth, inter) in cases:
    w, h = (13, 9) if not inter else (19, 11)
    ch = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[ctype]
    pal = None
    if ctype == 3:
        pal = [(rng.randint(0, 255), rng.randint(0, 255), rng.randint(0, 255)) for _ in range(1 << depth)]
        mx = (1 << depth) - 1
        px = [[(rng.randint(0, mx),) for _ in range(w)] for _ in range(h)]
    else: px = rand_px(w, h, ch, depth)
    trns = bytes(rng.randint(0, 255) for _ in range(min(len(pal), 5))) if ctype == 3 and name in ("pal8", "pal4") else None
    path = f"png_{name}.png"
    write_png(os.path.join(HERE, path), w, h, ctype, depth, px, pal, trns, inter)
    exp = expected_rgba(w, h, ctype, depth, px, pal, trns)
    add_image(path, w, h, exp)
# couleurs-clés tRNS
px = rand_px(8, 6, 1, 8); key = px[2][3][0]
write_png(os.path.join(HERE, "png_gray8_key.png"), 8, 6, 0, 8, px, trns=struct.pack(">H", key)); add_image("png_gray8_key.png", 8, 6, expected_rgba(8, 6, 0, 8, px, None, struct.pack(">H", key)))
px = rand_px(8, 6, 3, 8); k = px[1][1]
tr = struct.pack(">HHH", *k)
write_png(os.path.join(HERE, "png_rgb8_key.png"), 8, 6, 2, 8, px, trns=tr); add_image("png_rgb8_key.png", 8, 6, expected_rgba(8, 6, 2, 8, px, None, tr))

# vérification croisée de mon encodeur avec Pillow (formats que Pillow lit sans transformation)
for n in ("png_rgb8.png", "png_rgba8.png", "png_gray8.png", "png_rgb8_adam7.png", "png_rgba8_adam7.png"):
    im = Image.open(os.path.join(HERE, n)).convert("RGBA")
    assert hashlib.sha1(im.tobytes()).hexdigest() == manifest["images"][n]["sha1"], "encodeur PNG incohérent avec Pillow : " + n

# ---------- BMP / TGA par Pillow ----------
def pil_fixture(name, im, fmt, **kw):
    p = os.path.join(HERE, name); im.save(p, fmt, **kw)
    r = Image.open(p).convert("RGBA")
    add_image(name, r.width, r.height, r.tobytes())

grad = Image.new("RGB", (21, 13))
for y in range(13):
    for x in range(21): grad.putpixel((x, y), ((x * 12) % 256, (y * 20) % 256, (x * y) % 256))
pil_fixture("bmp_rgb24.bmp", grad, "BMP")
pil_fixture("bmp_pal8.bmp", grad.convert("P", palette=Image.ADAPTIVE, colors=64), "BMP")
pil_fixture("bmp_1bit.bmp", grad.convert("1"), "BMP")
rgba = grad.convert("RGBA")
for y in range(13):
    for x in range(21): rgba.putpixel((x, y), rgba.getpixel((x, y))[:3] + ((x * 12 + 10) % 256,))
pil_fixture("bmp_rgba32.bmp", rgba, "BMP")
pil_fixture("tga_rgb24.tga", grad, "TGA")
pil_fixture("tga_rgba32.tga", rgba, "TGA")
pil_fixture("tga_rle.tga", grad, "TGA", compression="tga_rle")
pil_fixture("tga_gray.tga", grad.convert("L"), "TGA")
pil_fixture("tga_pal.tga", grad.convert("P", palette=Image.ADAPTIVE, colors=32), "TGA")

# ---------- DDS ----------
tex = Image.new("RGBA", (32, 20))     # dimensions non multiples de 4 en hauteur : 20 est multiple, 32 aussi ; on teste aussi 30x18
for y in range(20):
    for x in range(32): tex.putpixel((x, y), ((x * 8) % 256, (y * 12) % 256, 128 if (x // 4 + y // 4) % 2 else 40, 255 if x < 16 else 160))
odd = tex.crop((0, 0, 30, 18))
dds_cases = [("dds_dxt1.dds", tex, "DXT1"), ("dds_dxt3.dds", tex, "DXT3"), ("dds_dxt5.dds", tex, "DXT5"), ("dds_dxt5_30x18.dds", odd, "DXT5")]
for name, im, pf in dds_cases:
    p = os.path.join(HERE, name)
    try:
        im.save(p, pixel_format=pf)
    except Exception as e:
        print("Pillow ne sait pas écrire", pf, e); continue
    try:
        r = Image.open(p).convert("RGBA"); add_image(name, r.width, r.height, r.tobytes())
        open(p + ".exp.rgba", "wb").write(r.tobytes())   # pixels attendus (décodeur de référence de Pillow), comparés avec tolérance
    except Exception as e:
        print("Pillow ne sait pas relire", name, e); os.remove(p)
# DDS non compressés écrits à la main (en-têtes DDS officiels) ; pixels attendus calculés ici
def dds_header(w, h, flags_pf, fourcc, bits, rm, gm, bm, am, dx10=None, mips=1):
    hdr = struct.pack("<4sIIIIIII", b"DDS ", 124, 0x1007 | (0x20000 if mips > 1 else 0), h, w, 0, 0, mips) + b"\0" * 44
    hdr += struct.pack("<II4sIIIII", 32, flags_pf, fourcc, bits, rm, gm, bm, am) + struct.pack("<IIIII", 0x1000, 0, 0, 0, 0)
    if dx10 is not None: hdr += struct.pack("<IIIII", dx10, 3, 0, 1, 0)
    return hdr
W, H = 9, 5
rg = [[(rng.randint(0, 255), rng.randint(0, 255), rng.randint(0, 255), rng.randint(0, 255)) for _ in range(W)] for _ in range(H)]
def save_dds(name, data, exp):
    open(os.path.join(HERE, name), "wb").write(data); add_image(name, W, H, bytes(c for row in exp for px in row for c in px))
# A8R8G8B8 (masques)
d = dds_header(W, H, 0x41, b"\0\0\0\0", 32, 0xFF0000, 0xFF00, 0xFF, 0xFF000000) + b"".join(bytes((b, g, r, a)) for row in rg for (r, g, b, a) in row)
save_dds("dds_argb8.dds", d, rg)
# R8G8B8A8 DX10 (28)
d = dds_header(W, H, 4, b"DX10", 0, 0, 0, 0, 0, dx10=28) + b"".join(bytes(px) for row in rg for px in row)
save_dds("dds_rgba8_dx10.dds", d, rg)
# B8G8R8A8 DX10 (87)
d = dds_header(W, H, 4, b"DX10", 0, 0, 0, 0, 0, dx10=87) + b"".join(bytes((b, g, r, a)) for row in rg for (r, g, b, a) in row)
save_dds("dds_bgra8_dx10.dds", d, rg)
# R5G6B5
def e565(r, g, b): return (r >> 3) << 11 | (g >> 2) << 5 | (b >> 3)
def d565(v): 
    r, g, b = (v >> 11) & 31, (v >> 5) & 63, v & 31
    return ((r * 255 + 15) // 31, (g * 255 + 31) // 63, (b * 255 + 15) // 31, 255)
vals = [[e565(*rg[y][x][:3]) for x in range(W)] for y in range(H)]
# lignes DDS non rembourrées (pitch = w*2)
d = dds_header(W, H, 0x40, b"\0\0\0\0", 16, 0xF800, 0x07E0, 0x001F, 0) + b"".join(struct.pack("<H", v) for row in vals for v in row)
save_dds("dds_r5g6b5.dds", d, [[d565(v) for v in row] for row in vals])
# L8
lum = [[rg[y][x][0] for x in range(W)] for y in range(H)]
d = dds_header(W, H, 0x20000, b"\0\0\0\0", 8, 0xFF, 0, 0, 0) + bytes(v for row in lum for v in row)
save_dds("dds_l8.dds", d, [[(v, v, v, 255) for v in row] for row in lum])

# ---------- AUDIO ----------
def tone(n, sr, ch, f=440.0, amp=0.5):
    t = np.arange(n) / sr
    s = amp * np.sin(2 * np.pi * f * t)
    if ch == 2: s = np.stack([s, 0.5 * amp * np.sin(2 * np.pi * 2 * f * t)], axis=1)
    return s.astype(np.float32)

def add_audio(name, data, sr, ch, subtype, fmt, ref_decode=True):
    p = os.path.join(HERE, name)
    sf.write(p, data, sr, format=fmt, subtype=subtype)
    if subtype in ("FLOAT", "DOUBLE"):
        # libsndfile relit le flottant en int16 sans mise à l'échelle (que des zéros) : référence = flottant x 32767 arrondi
        f, rsr = sf.read(p, dtype="float64", always_2d=True)
        ref = np.clip(np.round(f * 32767.0), -32768, 32767).astype("<i2")
    else:
        ref, rsr = sf.read(p, dtype="int16", always_2d=True)
    entry = {"sr": rsr, "ch": int(ref.shape[1]), "frames": int(ref.shape[0])}
    if ref_decode:
        refname = name + ".ref.pcm"; ref.astype("<i2").tofile(os.path.join(HERE, refname)); entry["ref"] = refname
    manifest["audio"][name] = entry

add_audio("wav_pcm16_mono.wav", tone(4410, 44100, 1), 44100, 1, "PCM_16", "WAV")
add_audio("wav_pcm16_stereo.wav", tone(4410, 22050, 2), 22050, 2, "PCM_16", "WAV")
add_audio("wav_pcm24.wav", tone(2205, 44100, 1), 44100, 1, "PCM_24", "WAV")
add_audio("wav_pcm32.wav", tone(2205, 44100, 1), 44100, 1, "PCM_32", "WAV")
add_audio("wav_float32.wav", tone(2205, 44100, 2), 44100, 2, "FLOAT", "WAV")
add_audio("wav_u8.wav", tone(2205, 8000, 1), 8000, 1, "PCM_U8", "WAV")
add_audio("wav_alaw.wav", tone(2205, 8000, 1), 8000, 1, "ALAW", "WAV")
add_audio("wav_ulaw.wav", tone(2205, 8000, 1), 8000, 1, "ULAW", "WAV")
add_audio("ogg_vorbis_stereo.ogg", tone(11025, 44100, 2), 44100, 2, "VORBIS", "OGG")
add_audio("ogg_vorbis_mono.ogg", tone(5512, 22050, 1), 22050, 1, "VORBIS", "OGG")
try:
    add_audio("opus_stereo.opus", tone(24000, 48000, 2), 48000, 2, "OPUS", "OGG")
    add_audio("opus_mono.opus", tone(12000, 48000, 1), 48000, 1, "OPUS", "OGG")
except Exception as e:
    print("Opus non disponible :", e)

json.dump(manifest, open(os.path.join(HERE, "manifest.json"), "w"), indent=1)
print("images:", len(manifest["images"]), "audio:", len(manifest["audio"]))
