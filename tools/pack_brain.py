# Copyright (c) 2026 fr3nchh - Tous droits réservés. Logiciel propriétaire, voir LICENSE.
"""Convertit le modèle NIH 3D (brain_human-nih3d.glb) en brain-data.js, compact et lisible hors serveur.

Usage : python tools/pack_brain.py chemin/vers/brain_human-nih3d.glb brain-data.js

Format binaire (little-endian), encodé en base64 dans window.BRAIN_B64 :
  float32 min[3], float32 max[3], uint32 nbMeshes
  par mesh : uint32 nbSommets, uint32 nbIndices
  par mesh : int16 positions[nbSommets*4] (x,y,z,0 quantifiés dans la boîte min/max),
             int8 normales[nbSommets*4] (x,y,z,0), uint32 indices[nbIndices]
Le modèle est tourné pour avoir l'axe Y vers le haut (le fichier d'origine a Z vers le haut).
"""
import array, base64, json, struct, sys

COMP = {5126: 'f', 5125: 'I', 5123: 'H', 5121: 'B'}
SIZE = {'VEC3': 3, 'SCALAR': 1, 'VEC4': 4}


def read_accessor(glb, gltf, bin_start, index):
    acc = gltf['accessors'][index]
    view = gltf['bufferViews'][acc['bufferView']]
    assert 'byteStride' not in view, 'données entrelacées non gérées'
    a = array.array(COMP[acc['componentType']])
    start = bin_start + view.get('byteOffset', 0) + acc.get('byteOffset', 0)
    a.frombytes(glb[start:start + acc['count'] * SIZE[acc['type']] * a.itemsize])
    return a


def main(src, dst):
    glb = open(src, 'rb').read()
    magic, _, _ = struct.unpack('<4sII', glb[:12])
    assert magic == b'glTF', 'pas un fichier GLB'
    json_len, = struct.unpack('<I', glb[12:16])
    gltf = json.loads(glb[20:20 + json_len])
    bin_start = 20 + json_len + 8

    meshes = []
    for mesh in gltf['meshes']:
        for prim in mesh['primitives']:
            pos = read_accessor(glb, gltf, bin_start, prim['attributes']['POSITION'])
            nor = read_accessor(glb, gltf, bin_start, prim['attributes']['NORMAL'])
            idx = read_accessor(glb, gltf, bin_start, prim['indices'])
            # Z vers le haut -> Y vers le haut : (x, y, z) -> (x, z, -y)
            for v in (pos, nor):
                for i in range(0, len(v), 3):
                    v[i + 1], v[i + 2] = v[i + 2], -v[i + 1]
            meshes.append((pos, nor, idx))

    lo = [min(min(m[0][i::3]) for m in meshes) for i in range(3)]
    hi = [max(max(m[0][i::3]) for m in meshes) for i in range(3)]
    out = bytearray(struct.pack('<6fI', *lo, *hi, len(meshes)))
    for pos, _, idx in meshes:
        out += struct.pack('<II', len(pos) // 3, len(idx))
    for pos, nor, idx in meshes:
        q = array.array('h')
        for i in range(0, len(pos), 3):
            for k in range(3):
                q.append(round((pos[i + k] - lo[k]) / (hi[k] - lo[k]) * 65534 - 32767))
            q.append(0)
        n = array.array('b')
        for i in range(0, len(nor), 3):
            for k in range(3):
                n.append(max(-127, min(127, round(nor[i + k] * 127))))
            n.append(0)
        out += q.tobytes() + n.tobytes() + array.array('I', idx).tobytes()
        out += b'\0' * (-len(out) % 4)

    with open(dst, 'w', encoding='utf-8') as f:
        f.write('// Modèle : "Detailed Human Brain Model (3D)", Johnson J, NIH 3D (3DPX-021161), CC BY 4.0\n')
        f.write('window.BRAIN_B64="' + base64.b64encode(bytes(out)).decode() + '";\n')
    print(f'{len(meshes)} meshes, {sum(len(m[0]) // 3 for m in meshes)} sommets, '
          f'{sum(len(m[2]) // 3 for m in meshes)} triangles, {len(out) / 1e6:.1f} Mo -> {dst}')


if __name__ == '__main__':
    main(*sys.argv[1:3])
