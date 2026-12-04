#!/usr/bin/env python3
"""
Fichiers 3D de référence des tests, produits par trimesh (outil indépendant du code C#) + cas limites écrits à la main.
Usage : pip install trimesh numpy scipy ; python3 make_model_fixtures.py
Écrit les fichiers dans ce dossier et model_manifest.json : nom -> triangles, bornes, surface, volume (calculés par trimesh sur le maillage source).
"""
import json, os, struct
import numpy as np
import trimesh

HERE = os.path.dirname(os.path.abspath(__file__))
manifest = {}

def metrics(m, closed=True):
    b = m.bounds
    return {"tris": int(len(m.faces)), "bmin": [float(x) for x in b[0]], "bmax": [float(x) for x in b[1]],
            "area": float(m.area), "volume": float(m.volume) if closed else None}

def save(name, data, m_or_metrics):
    mode = "wb" if isinstance(data, (bytes, bytearray)) else "w"
    with open(os.path.join(HERE, name), mode) as f: f.write(data)
    manifest[name] = m_or_metrics if isinstance(m_or_metrics, dict) else metrics(m_or_metrics)

box = trimesh.creation.box(extents=[1.0, 2.0, 3.0]); box.apply_translation([0.5, -1.0, 2.0])
sphere = trimesh.creation.icosphere(subdivisions=2, radius=1.5)
torus = trimesh.creation.torus(major_radius=1.0, minor_radius=0.3, major_sections=24, minor_sections=12)
squashed = sphere.copy(); squashed.apply_scale([1.0, 0.4, 2.5]); squashed.apply_translation([3, 0, -2])

for tag, m in (("box", box), ("sphere", sphere), ("torus", torus), ("squashed", squashed)):
    save(f"mesh_{tag}.obj", trimesh.exchange.obj.export_obj(m), m)
    save(f"mesh_{tag}.stl", trimesh.exchange.stl.export_stl(m), m)                 # binaire
    save(f"mesh_{tag}_ascii.stl", trimesh.exchange.stl.export_stl_ascii(m), m)
    save(f"mesh_{tag}.ply", trimesh.exchange.ply.export_ply(m, encoding="binary"), m)
    save(f"mesh_{tag}_ascii.ply", trimesh.exchange.ply.export_ply(m, encoding="ascii"), m)
    save(f"mesh_{tag}.glb", trimesh.exchange.gltf.export_glb(m), m)

# avec normales explicites (trimesh n'en écrit pas par défaut) : pour tester le chemin « normales fournies par le fichier »
sn = trimesh.creation.icosphere(subdivisions=2, radius=1.5)
save("mesh_sphere_normals.obj", trimesh.exchange.obj.export_obj(sn, include_normals=True), sn)
save("mesh_sphere_normals.glb", trimesh.exchange.gltf.export_glb(sn, include_normals=True), sn)
save("mesh_sphere_normals.ply", trimesh.exchange.ply.export_ply(sn, vertex_normal=True, encoding="binary"), sn)
save("mesh_sphere_normals_ascii.ply", trimesh.exchange.ply.export_ply(sn, vertex_normal=True, encoding="ascii"), sn)

# glTF intégré (tampon en base64) : seul cas lisible hors conteneur
files = trimesh.exchange.gltf.export_gltf(sphere, embed_buffers=True) if "embed_buffers" in trimesh.exchange.gltf.export_gltf.__code__.co_varnames else None
if files:
    k = [x for x in files if x.endswith(".gltf")][0]
    save("mesh_sphere_embedded.gltf", files[k].decode() if isinstance(files[k], bytes) else files[k], sphere)
# glTF avec tampon externe (.bin séparé) : doit être refusé avec un message clair
ext = trimesh.exchange.gltf.export_gltf(box)
k = [x for x in ext if x.endswith(".gltf")][0]
save("mesh_box_external.gltf", ext[k], box)
for name, content in ext.items():            # les tampons « .bin » voisins, référencés par le .gltf
    if name.endswith(".bin"): open(os.path.join(HERE, name), "wb").write(content)

# scène avec hiérarchie de nœuds et transformations (le résultat attendu est la scène aplatie en repère monde)
scene = trimesh.Scene()
b1 = trimesh.creation.box(extents=[1, 1, 1]); b2 = trimesh.creation.box(extents=[0.5, 2, 0.5])
T1 = trimesh.transformations.translation_matrix([2, 0, 0]); T2 = trimesh.transformations.rotation_matrix(np.pi / 3, [0, 0, 1], [0, 0, 0]) @ trimesh.transformations.translation_matrix([0, 3, 1])
scene.add_geometry(b1, node_name="a", transform=T1); scene.add_geometry(b2, node_name="b", transform=T2)
flat = scene.dump(concatenate=True)
m = metrics(flat); m["volume"] = float(b1.volume + b2.volume)   # deux solides disjoints : volume = somme
save("scene_nodes.glb", trimesh.exchange.gltf.export_glb(scene), m)

# matériau coloré (glTF baseColorFactor) : couleur attendue rouge pur
red = trimesh.creation.box(extents=[1, 1, 1])
red.visual = trimesh.visual.TextureVisuals(material=trimesh.visual.material.PBRMaterial(baseColorFactor=[255, 0, 0, 255]))
mm = metrics(red); mm["color"] = [255, 0, 0]
save("mesh_red.glb", trimesh.exchange.gltf.export_glb(red), mm)

# ---------- cas limites écrits à la main : cube unité [0,1]^3 ----------
cube = trimesh.creation.box(extents=[1, 1, 1]); cube.apply_translation([0.5, 0.5, 0.5]); cm = metrics(cube)
V = [(0,0,0),(1,0,0),(1,1,0),(0,1,0),(0,0,1),(1,0,1),(1,1,1),(0,1,1)]
QUADS = [(1,4,3,2),(5,6,7,8),(1,2,6,5),(2,3,7,6),(3,4,8,7),(4,1,5,8)]   # faces vers l'extérieur, indices à partir de 1
obj = "# cube en quadrilatères\r\nmtllib x.mtl\r\no cube\r\n" + "".join(f"v {x:.1f} {y:.1f} {z:.1f}\r\n" for x,y,z in V)
obj += "vt 0 0\r\nvt 1 0\r\nvt 1 1\r\nvt 0 1\r\nvn 0 0 1\r\nusemtl m\r\ng top\r\n"
obj += "".join(f"f {a}/{1}/{1} {b}/{2}/{1} {c}/{3}/{1} {d}/{4}/{1}\r\n" for a,b,c,d in QUADS)
save("hand_quads.obj", obj, cm)
# indices négatifs (relatifs) + « v//vn » + notation scientifique + commentaire en fin de ligne
obj = "v 0 0 0\nv 1e0 0 0\nv 1 1 0\nv 0 1 0\nv 0 0 1\nv 1 0 1\nv 1 1 1\nv 0 1 1\nvn 0 0 1\n"
obj += "".join("f " + " ".join(f"{i-9}//1" for i in q) + "  # commentaire\n" for q in QUADS)
save("hand_negative.obj", obj, cm)
# polygone à 5 sommets (éventail) : pentagone régulier plat -> 3 triangles
pent = [(np.cos(2*np.pi*k/5), np.sin(2*np.pi*k/5), 0.0) for k in range(5)]
obj = "".join(f"v {x:.9f} {y:.9f} {z}\n" for x,y,z in pent) + "f 1 2 3 4 5\n"
area = 0.5 * 5 * np.sin(2*np.pi/5)
save("hand_pentagon.obj", obj, {"tris": 3, "bmin": [min(p[0] for p in pent), min(p[1] for p in pent), 0.0], "bmax": [max(p[0] for p in pent), max(p[1] for p in pent), 0.0], "area": float(area), "volume": None})

# PLY big-endian binaire, propriétés inconnues (s, t), liste d'indices en uchar/int, élément inconnu « edge » après les faces
def ply_cube(endian):
    e = ">" if endian == "big" else "<"
    hdr = f"ply\nformat binary_{endian}_endian 1.0\ncomment fait main\nelement vertex 8\nproperty float x\nproperty float y\nproperty float z\nproperty float s\nproperty float t\nproperty uchar red\n"
    hdr += "element face 6\nproperty list uchar int vertex_indices\nproperty int flags\nelement edge 2\nproperty int a\nproperty int b\nend_header\n"
    body = b"".join(struct.pack(e + "fffffB", x, y, z, 0.25, 0.75, 200) for x, y, z in V)
    body += b"".join(struct.pack(e + "B4ii", 4, a-1, b-1, c-1, d-1, 7) if False else struct.pack(e + "B", 4) + struct.pack(e + "4i", a-1, b-1, c-1, d-1) + struct.pack(e + "i", 7) for a,b,c,d in QUADS)
    body += struct.pack(e + "ii", 0, 1) + struct.pack(e + "ii", 1, 2)
    return hdr.encode() + body
save("hand_big_endian.ply", ply_cube("big"), cm)
save("hand_little_endian.ply", ply_cube("little"), cm)

# STL binaire dont l'en-tête commence par « solid » (piège classique de détection ASCII/binaire)
tris = cube.triangles; normals = cube.face_normals
data = b"solid ceci est en fait du binaire".ljust(80, b" ") + struct.pack("<I", len(tris))
for n, t in zip(normals, tris): data += struct.pack("<12fH", *n, *t.reshape(-1), 0)
save("hand_solid_header.stl", data, cm)

json.dump(manifest, open(os.path.join(HERE, "model_manifest.json"), "w"), indent=1)
print(len(manifest), "fichiers 3D ;", sum(os.path.getsize(os.path.join(HERE, k)) for k in manifest) // 1024, "Ko")
