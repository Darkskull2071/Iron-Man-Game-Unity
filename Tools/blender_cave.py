# Iron Man Game cave sculpt (Blender headless, v0.1.16).
# Builds ONE cave model matching the v0.1.15 layout/anchors exactly:
# chamber x -22..22, z -19..19, vault ~15.5 m, skylight
# x -4..1.5 / z 6..11, tunnel z -19..-48 (10 wide, 9 tall),
# pad z=-44.5, spawn (0,0.1,15), bench (-11,-13).
# Coordinates are authored in Unity space (x, y-up, z) and converted
# to Blender space (x, -z, y); OBJ export forward -Z / up Y then
# returns exact Unity coordinates, 1 unit = 1 m, no rotation hack.
# Run: blender -b --python Tools/blender_cave.py
import bpy
import bmesh
import math
import os
import random
import json
from mathutils import Vector, noise

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT_OBJ = os.path.join(ROOT, "Assets", "Resources", "Models", "cave.obj.txt")
OUT_BLEND = os.path.join(os.path.dirname(ROOT), "iron-man-game-unity-cave.blend")
OUT_STATS = os.path.join(os.path.dirname(ROOT), "iron-man-game-unity-cave-stats.json")
random.seed(1516)

bpy.ops.wm.read_factory_settings(use_empty=True)

MATS = {}
# Reference art direction (Tucker, Dec 26): low-poly faceted
# warm tan/brown rock, darker grey at edges, warm floor.
for name, col in [("rock", (0.34, 0.29, 0.24, 1)),
                  ("rockDark", (0.22, 0.20, 0.18, 1)),
                  ("wetRock", (0.25, 0.21, 0.17, 1)),
                  ("floor", (0.32, 0.27, 0.22, 1))]:
    m = bpy.data.materials.new(name)
    m.diffuse_color = col
    MATS[name] = m

# v0.1.18: 10x10m chamber, ~5m vault, lamp tunnel to outside.
# Non-uniform scale of the authored layout: footprint shrinks
# more than height so the vault/tunnel stay human-usable.
SX, SZ, SY = 10.0 / 44.0, 10.0 / 38.0, 0.32
def B(p):
    """Unity (x,y,z) -> Blender (x,-z,y), scaled."""
    return (p[0] * SX, -p[2] * SZ, p[1] * SY)

def fbm(x, y, z, seed):
    v = Vector((x * 0.16 + seed, y * 0.16 + seed * 1.7, z * 0.16 - seed))
    return (noise.noise(v) * 0.62
            + noise.noise(v * 2.7) * 0.27
            + noise.noise(v * 6.1) * 0.11)  # ~-1..1

def ceiling_y(x, z):
    fx = max(0.0, 1.0 - (x / 22.0) ** 2)
    fz = 1.0 - 0.35 * min(1.0, (z / 19.0) ** 2)
    y = 10.8 + 4.7 * (fx ** 0.7) * fz
    dx = max(0.0, max(-4.0 - x, x - 1.5))
    dz = max(0.0, max(6.0 - z, z - 11.0))
    crack = min(1.0, math.hypot(dx, dz) / 2.0)
    crack = crack * crack * (3 - 2 * crack)
    edge = min(1.0, min(22 - abs(x), 19 - abs(z)) / 2.5)
    edge = edge * edge * (3 - 2 * edge)
    y -= (0.5 + 0.5 * fbm(x, 0, z, 71.7)) * 0.55 * crack * (0.25 + 0.75 * edge)
    return y

def floor_y(x, z):
    e = min(1.0, max(0.0, (max(abs(x) / 22.0, abs(z) / 19.0) - 0.5) / 0.45))
    e = e * e * (3 - 2 * e)
    return -0.03 + (0.5 + 0.5 * fbm(x, 0, z, 97.3)) * 0.13 * e

def wall_disp(u, y, seed, half):
    # Sculpted relief, kept in a 0.3..0.72 band so sconces/props
    # authored against the v0.1.15 shell stay seated.
    d = 0.52 + fbm(u, y, seed, seed) * 0.34
    d *= 0.55 + 0.45 * min(1.0, y / 1.8)
    d *= 0.45 + 0.55 * min(1.0, (half - abs(u)) / 2.0)
    return d

pieces = []

def make_piece(name, verts_u, faces, uvs, mat_name, weights):
    """verts_u/faces/uvs in Unity space; weights = sculpt weight/vert."""
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata([B(v) for v in verts_u], [], faces)
    mesh.update()
    uv_layer = mesh.uv_layers.new(name="UVMap")
    for loop in mesh.loops:
        uv_layer.data[loop.index].uv = uvs[loop.vertex_index]
    mesh.materials.append(MATS[mat_name])
    ob = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(ob)
    vg = ob.vertex_groups.new(name="sculpt")
    for i, w in enumerate(weights):
        vg.add([i], max(0.0, min(1.0, w)), 'REPLACE')
    pieces.append(ob)
    return ob

def grid(name, seg_u, seg_v, pos, uv, skip, flip, mat, weight=1.0):
    verts, uvs, weights, faces = [], [], [], []
    for j in range(seg_v + 1):
        for i in range(seg_u + 1):
            u, v = i / seg_u, j / seg_v
            verts.append(pos(u, v))
            uvs.append(uv(u, v))
            w = weight(u, v) if callable(weight) else weight
            weights.append(w)
    for j in range(seg_v):
        for i in range(seg_u):
            if skip and skip((i + 0.5) / seg_u, (j + 0.5) / seg_v):
                continue
            a = j * (seg_u + 1) + i
            b, c, d = a + 1, a + seg_u + 1, a + seg_u + 2
            faces += [(a, c, b), (b, c, d)] if flip else [(a, b, c), (b, d, c)]
    return make_piece(name, verts, faces, uvs, mat, weights)

L = lambda a, b, t: a + (b - a) * t
wall_uv = lambda u, v: (u * 44 / 12, v * 14 / 12)
side_uv = lambda u, v: (u * 38 / 12, v * 14 / 12)

# --- chamber walls (tops follow the vault) ---
grid("WallSouth", 64, 14,
     lambda u, v: (L(-22, 22, u), v * ceiling_y(L(-22, 22, u), 19),
                   19 - wall_disp(L(-22, 22, u), v * ceiling_y(L(-22, 22, u), 19), 11.3, 22)),
     wall_uv, None, True, "rock")
grid("WallNorth", 64, 14,
     lambda u, v: (L(-22, 22, u), v * ceiling_y(L(-22, 22, u), -19),
                   -19 + wall_disp(L(-22, 22, u), v * ceiling_y(L(-22, 22, u), -19), 23.7, 22)),
     wall_uv,
     lambda u, v: abs(L(-22, 22, u)) < 6.0 and v * ceiling_y(L(-22, 22, u), -19) < 9.4,
     False, "rock")
grid("WallWest", 52, 14,
     lambda u, v: (-22 + wall_disp(L(-19, 19, u), v * ceiling_y(-22, L(-19, 19, u)), 37.1, 19),
                   v * ceiling_y(-22, L(-19, 19, u)), L(-19, 19, u)),
     side_uv, None, True, "rock")
grid("WallEast", 52, 14,
     lambda u, v: (22 - wall_disp(L(-19, 19, u), v * ceiling_y(22, L(-19, 19, u)), 53.9, 19),
                   v * ceiling_y(22, L(-19, 19, u)), L(-19, 19, u)),
     side_uv, None, False, "rock")

# --- wet lower band, 0.06 m proud of the wall ---
for nm, seg, pos, uvf, skip, flip in [
    ("WetSouth", 64, lambda u, v: (L(-22, 22, u), v * 2.4,
        19 - wall_disp(L(-22, 22, u), v * 2.4, 11.3, 22) - 0.06),
     lambda u, v: (u * 44 / 12, v * 2.4 / 12), None, True),
    ("WetNorth", 64, lambda u, v: (L(-22, 22, u), v * 2.4,
        -19 + wall_disp(L(-22, 22, u), v * 2.4, 23.7, 22) + 0.06),
     lambda u, v: (u * 44 / 12, v * 2.4 / 12),
     lambda u, v: abs(L(-22, 22, u)) < 6.0, False),
    ("WetWest", 52, lambda u, v: (-22 + wall_disp(L(-19, 19, u), v * 2.4, 37.1, 19) + 0.06,
        v * 2.4, L(-19, 19, u)),
     lambda u, v: (u * 38 / 12, v * 2.4 / 12), None, True),
    ("WetEast", 52, lambda u, v: (22 - wall_disp(L(-19, 19, u), v * 2.4, 53.9, 19) - 0.06,
        v * 2.4, L(-19, 19, u)),
     lambda u, v: (u * 38 / 12, v * 2.4 / 12), None, False)]:
    grid(nm, seg, 3, pos, uvf, skip, flip, "wetRock", weight=0.85)

# --- vaulted ceiling with skylight hole (low sculpt weight at rim) ---
def ceil_weight(u, v):
    x, z = L(-22, 22, u), L(-19, 19, v)
    dx = max(0.0, max(-4.0 - x, x - 1.5))
    dz = max(0.0, max(6.0 - z, z - 11.0))
    return 0.15 + 0.85 * min(1.0, math.hypot(dx, dz) / 1.6)
grid("Ceiling", 48, 40,
     lambda u, v: (L(-22, 22, u), ceiling_y(L(-22, 22, u), L(-19, 19, v)), L(-19, 19, v)),
     lambda u, v: (u * 44 / 12, v * 38 / 12),
     lambda u, v: -4.05 < L(-22, 22, u) < 1.55 and 5.95 < L(-19, 19, v) < 11.05,
     False, "rockDark", weight=ceil_weight)

# --- floor (near-flat on routes: low sculpt weight) ---
grid("Floor", 40, 32,
     lambda u, v: (L(-22, 22, u), floor_y(L(-22, 22, u), L(-19, 19, v)), L(-19, 19, v)),
     lambda u, v: (u * 44 / 12, v * 38 / 12), None, True, "floor", weight=0.12)

# --- tunnel z -19..-48 ---
tun_uv = lambda u, v: (u * 29 / 12, v * 9 / 12)
grid("TunnelWest", 40, 10,
     lambda u, v: (-7 + wall_disp(L(-19, -48, u), v * 10.5, 41.1, 29) * 0.8, v * 10.5, L(-19, -48, u)),
     tun_uv, None, True, "rock")
grid("TunnelEast", 40, 10,
     lambda u, v: (7 - wall_disp(L(-19, -48, u), v * 10.5, 57.9, 29) * 0.8, v * 10.5, L(-19, -48, u)),
     tun_uv, None, False, "rock")
grid("TunnelWetWest", 40, 3,
     lambda u, v: (-7 + wall_disp(L(-19, -48, u), v * 2.2, 41.1, 29) * 0.8 + 0.06, v * 2.2, L(-19, -48, u)),
     tun_uv, None, True, "wetRock", weight=0.85)
grid("TunnelWetEast", 40, 3,
     lambda u, v: (7 - wall_disp(L(-19, -48, u), v * 2.2, 57.9, 29) * 0.8 - 0.06, v * 2.2, L(-19, -48, u)),
     tun_uv, None, False, "wetRock", weight=0.85)
grid("TunnelCeiling", 12, 40,
     lambda u, v: (L(-7, 7, u),
                   10.5 - (L(-7, 7, u) / 7) ** 2 * 1.3 - (0.5 + 0.5 * fbm(L(-5, 5, u), 0, L(-19, -48, v), 83.1)) * 0.35,
                   L(-19, -48, v)),
     lambda u, v: (u * 10 / 12, v * 29 / 12), None, False, "rockDark")
grid("TunnelFloor", 12, 36,
     lambda u, v: (L(-7, 7, u),
                   -0.03 + (0.5 + 0.5 * fbm(L(-5, 5, u), 0, L(-19, -48, v), 97.3)) * 0.12 *
                   min(1.0, max(0.0, (abs(L(-7, 7, u)) / 7 - 0.45) / 0.5)),
                   L(-19, -48, v)),
     lambda u, v: (u * 10 / 12, v * 29 / 12), None, True, "floor", weight=0.12)
# --- exterior: tunnel opens to an outside ledge (v0.1.18) ---
grid("ExtFloor", 14, 10,
     lambda u, v: (L(-11, 11, u),
                   -0.03 - max(0.0, (L(-48, -62, v) + 58) / -4) ** 2 * 1.2
                   + (0.5 + 0.5 * fbm(L(-11, 11, u), 0, L(-48, -62, v), 97.3)) * 0.10
                   * min(1.0, max(0.0, (abs(L(-11, 11, u)) / 11 - 0.4) / 0.55)),
                   L(-48, -62, v)),
     lambda u, v: (u * 22 / 12, v * 14 / 12), None, True, "floor", weight=0.12)
grid("ExtWest", 12, 8,
     lambda u, v: (L(-7, -11.5, u) + wall_disp(L(-48, -62, u), v * 12, 41.1, 29) * 0.8,
                   v * L(13, 5, u), L(-48, -62, u)),
     tun_uv, None, True, "rock")
grid("ExtEast", 12, 8,
     lambda u, v: (L(7, 11.5, u) - wall_disp(L(-48, -62, u), v * 12, 57.9, 29) * 0.8,
                   v * L(13, 5, u), L(-48, -62, u)),
     tun_uv, None, False, "rock")

# --- stalactites / stalagmites (displaced cones, merged in) ---
def cone(name, cx, cy, cz, radius, height, point_down, mat, seed):
    seg, rings = 8, 4
    verts, uvs, weights, faces = [], [], [], []
    for r in range(rings + 1):
        t = r / rings
        y = cy + ((0.5 - t) if point_down else (t - 0.5)) * height
        ring_r = radius * (1 - t * 0.92) * (1 + math.sin(t * 9 + seed) * 0.12)
        wx = math.sin(t * 5 + seed * 2) * radius * 0.18 * t
        wz = math.cos(t * 4 + seed) * radius * 0.18 * t
        for i in range(seg + 1):
            a = i / seg * math.pi * 2
            rr = ring_r * (0.82 + (0.5 + 0.5 * fbm(math.cos(a) * 1.5 + seed, t * 3, seed, seed)) * 0.36)
            verts.append((cx + wx + math.cos(a) * rr, y, cz + wz + math.sin(a) * rr))
            uvs.append((i / seg * radius * 2 / 12, t * height / 12))
            weights.append(0.7)
    for r in range(rings):
        for i in range(seg):
            a = r * (seg + 1) + i
            b, c, d = a + 1, a + seg + 1, a + seg + 2
            faces += [(a, b, c), (b, d, c)] if point_down else [(a, c, b), (b, c, d)]
    make_piece(name, verts, faces, uvs, mat, weights)

n_tite = 0
for i in range(72):
    x, z = random.uniform(-20.5, 20.5), random.uniform(-17.5, 17.5)
    if -5 < x < 2.5 and 5 < z < 12:
        continue
    h = random.uniform(1.2, 3.2)
    cone("Stalactite", x, ceiling_y(x, z) - 0.15 - h / 2, z,
         random.uniform(0.35, 0.8), h, True, "rockDark", i * 1.37)
    n_tite += 1
for i in range(26):
    x, z = random.uniform(-6.0, 6.0), random.uniform(-47, -20.5)
    h = random.uniform(1.0, 3.0)
    top = 10.35 - (x / 7) ** 2 * 1.3
    cone("TunnelStalactite", x, top - h / 2, z,
         random.uniform(0.3, 0.6), h, True, "rockDark", i * 1.91)
    n_tite += 1
n_mite = 0
for i in range(40):
    x, z = random.uniform(-20.5, 20.5), random.uniform(-17.5, 17.5)
    if abs(x) < 4.5 and z < 16:
        continue
    if -16 < x < -4 and z < -8:
        continue
    if abs(x) < 3 and z > 11:
        continue
    h = random.uniform(0.7, 2.6)
    cone("Stalagmite", x, h / 2 - 0.05, z,
         random.uniform(0.4, 0.85), h, False, "rock", i * 2.11)
    n_mite += 1

# --- columns floor-to-vault ---
def column(cx, cz, seed):
    seg, rings = 10, 7
    top = ceiling_y(cx, cz) + 0.3
    verts, uvs, weights, faces = [], [], [], []
    for r in range(rings + 1):
        t = r / rings
        y = t * top
        base_r = 1.45 - abs(t - 0.5) * 0.55
        for i in range(seg + 1):
            a = i / seg * math.pi * 2
            rr = base_r * (0.85 + (0.5 + 0.5 * fbm(math.cos(a) * 2 + seed, y * 0.4, math.sin(a) * 2, seed)) * 0.34)
            verts.append((cx + math.cos(a) * rr, y, cz + math.sin(a) * rr))
            uvs.append((i / seg * 9 / 12, y / 12))
            weights.append(0.8)
    for r in range(rings):
        for i in range(seg):
            a = r * (seg + 1) + i
            b, c, d = a + 1, a + seg + 1, a + seg + 2
            faces += [(a, c, b), (b, c, d)]
    make_piece("Column", verts, faces, uvs, "rock", weights)

for i, (cx, cz) in enumerate([(-8, 10), (12, 2), (-16, 6), (16, -10)]):
    column(cx, cz, 3.1 + i * 7.7)

# --- arch over tunnel mouth: displaced rock lumps merged in ---
for i in range(9):
    t = i / 8
    ang = L(math.pi, 0, t)
    cx, cy, cz = math.cos(ang) * 6.4, 8.6 + math.sin(ang) * 1.6, -18.55
    rad = random.uniform(0.7, 1.05)
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2, radius=rad * 0.28,
                                          location=B((cx, cy, cz)))
    ob = bpy.context.active_object
    ob.name = "ArchRock"
    for v in ob.data.vertices:
        n = fbm(v.co.x, v.co.y, v.co.z, i * 3.3)
        v.co *= (1 + n * 0.16)
        v.co.z *= 0.85
    # world-scale UVs from Unity-space coords
    uv_layer = ob.data.uv_layers.active or ob.data.uv_layers.new(name="UVMap")
    for loop in ob.data.loops:
        co = ob.data.vertices[loop.vertex_index].co
        uv_layer.data[loop.index].uv = ((co.x + cx) / 12, (co.z + cy) / 12)
    ob.data.materials.append(MATS["rock" if i % 2 == 0 else "rockDark"])
    vg = ob.vertex_groups.new(name="sculpt")
    vg.add(list(range(len(ob.data.vertices))), 0.7, 'REPLACE')
    pieces.append(ob)

# --- exterior mouth arch + boulders (outside the tunnel) ---
for i in range(11):
    t = i / 10
    ang = L(math.pi, 0, t)
    cx, cy, cz = math.cos(ang) * 7.6, 8.4 + math.sin(ang) * 2.4, -48.6
    rad = random.uniform(0.9, 1.4)
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2, radius=rad * 0.28,
                                          location=B((cx, cy, cz)))
    ob = bpy.context.active_object
    ob.name = "ExtArchRock"
    for v in ob.data.vertices:
        v.co *= (1 + fbm(v.co.x, v.co.y, v.co.z, i * 2.9) * 0.16)
    uv_layer = ob.data.uv_layers.active or ob.data.uv_layers.new(name="UVMap")
    for loop in ob.data.loops:
        co = ob.data.vertices[loop.vertex_index].co
        uv_layer.data[loop.index].uv = ((co.x + cx) / 12, (co.z + cy) / 12)
    ob.data.materials.append(MATS["rock" if i % 2 == 0 else "rockDark"])
    vg = ob.vertex_groups.new(name="sculpt")
    vg.add(list(range(len(ob.data.vertices))), 0.7, 'REPLACE')
    pieces.append(ob)
for i in range(14):
    side = -1 if i % 2 == 0 else 1
    x, z = side * random.uniform(7.5, 10.5), random.uniform(-61, -49)
    h = random.uniform(0.8, 2.4)
    cone("ExtBoulder", x, h / 2 - 0.05, z,
         random.uniform(0.5, 1.0), h, False, "rock", i * 3.7)

# --- ledges + ramps (traversable, tops stay near-flat) ---
def box_piece(name, center, size, rot_deg, top_mat="floor", side_mat="rock"):
    # subdivided box in Unity space, rotated about one axis
    sx, sy, sz = size
    nx, ny, nz = 4, 2, 4
    verts, faces, mats_idx = [], [], []
    # build 6 faces as grids
    def add_face(origin, du, dv, nu, nv, flip, mat):
        base = len(verts)
        for j in range(nv + 1):
            for i in range(nu + 1):
                p = [origin[k] + du[k] * i / nu + dv[k] * j / nv for k in range(3)]
                verts.append(p)
        for j in range(nv):
            for i in range(nu):
                a = base + j * (nu + 1) + i
                b, c, d = a + 1, a + nu + 1, a + nu + 2
                tris = [(a, c, b), (b, c, d)] if flip else [(a, b, c), (b, d, c)]
                faces.extend(tris)
                mats_idx.extend([mat, mat])
    hx, hy, hz = sx / 2, sy / 2, sz / 2
    add_face((-hx, hy, -hz), (sx, 0, 0), (0, 0, sz), nx, nz, True, top_mat)      # top +y
    add_face((-hx, -hy, hz), (sx, 0, 0), (0, 0, -sz), nx, nz, True, side_mat)   # bottom
    add_face((-hx, -hy, hz), (sx, 0, 0), (0, sy, 0), nx, ny, False, side_mat)   # south +z
    add_face((hx, -hy, -hz), (-sx, 0, 0), (0, sy, 0), nx, ny, False, side_mat)  # north -z
    add_face((hx, -hy, hz), (0, 0, -sz), (0, sy, 0), nz, ny, False, side_mat)   # east +x
    add_face((-hx, -hy, -hz), (0, 0, sz), (0, sy, 0), nz, ny, False, side_mat)  # west -x
    ax, ang = rot_deg
    th = math.radians(ang)
    out = []
    for p in verts:
        x, y, z = p
        if ax == 'z':
            x, y = x * math.cos(th) - y * math.sin(th), x * math.sin(th) + y * math.cos(th)
        elif ax == 'x':
            y, z = y * math.cos(th) - z * math.sin(th), y * math.sin(th) + z * math.cos(th)
        out.append((x + center[0], y + center[1], z + center[2]))
    uvs = [((p[0] + p[2]) / 12, p[1] / 12) for p in out]
    weights = [0.25 if p[1] > center[1] + hy * 0.6 else 0.65 for p in out]
    ob = make_piece(name, out, faces, uvs, side_mat, weights)
    # second material slot for tops
    ob.data.materials.append(MATS[top_mat])
    for poly, mname in zip(ob.data.polygons, mats_idx):
        poly.material_index = 0 if mname == side_mat else 1
    return ob

box_piece("LedgeWest", (-18.5, 0.55, 10), (6, 1.1, 7), ('z', 0))
box_piece("RampWest", (-14.9, 0.42, 10), (3.4, 0.24, 3), ('z', -17))
box_piece("LedgeEast", (18.5, 0.7, 2), (6, 1.4, 6), ('z', 0))
box_piece("RampEast", (14.9, 0.55, 2), (3.4, 0.24, 3), ('z', 21))
box_piece("WakePlatform", (7, 0.25, 16), (11, 0.5, 5), ('z', 0))
box_piece("WakeRamp", (7, 0.18, 12.9), (4, 0.22, 2.6), ('x', 11))

# --- join everything into ONE model ---
bpy.ops.object.select_all(action='DESELECT')
for ob in pieces:
    ob.select_set(True)
bpy.context.view_layer.objects.active = pieces[0]
bpy.ops.object.join()
cave = bpy.context.active_object
cave.name = "CaveModel"
cave.data.name = "CaveModel"

# --- sculpt pass: noise displacement + corrective smooth + decimate ---
tex = bpy.data.textures.new("CaveSculptNoise", type='CLOUDS')
tex.noise_scale = 0.45
tex.noise_depth = 3
disp = cave.modifiers.new("SculptDisplace", 'DISPLACE')
disp.texture = tex
disp.texture_coords = 'GLOBAL'
disp.direction = 'NORMAL'
disp.strength = 0.24
disp.mid_level = 0.5
disp.vertex_group = "sculpt"
smooth = cave.modifiers.new("SculptSmooth", 'CORRECTIVE_SMOOTH')
smooth.factor = 0.35
smooth.iterations = 6
smooth.vertex_group = "sculpt"
bpy.context.view_layer.objects.active = cave
bpy.ops.object.modifier_apply(modifier=disp.name)
bpy.ops.object.modifier_apply(modifier=smooth.name)

tris = sum(len(p.vertices) - 2 for p in cave.data.polygons)
if tris > 29000:
    dec = cave.modifiers.new("GameDecimate", 'DECIMATE')
    dec.ratio = 28500 / tris
    bpy.ops.object.modifier_apply(modifier=dec.name)

# Flat/faceted shading per reference: split normals per face.
for p in cave.data.polygons:
    p.use_smooth = False
cave.data.update()

verts = len(cave.data.vertices)
tris = sum(len(p.vertices) - 2 for p in cave.data.polygons)
mat_names = [m.name if m else "none" for m in cave.data.materials]
print(f"CAVE_STATS verts={verts} tris={tris} mats={mat_names} "
      f"stalactites={n_tite} stalagmites={n_mite}")

os.makedirs(os.path.dirname(OUT_OBJ), exist_ok=True)
bpy.ops.wm.obj_export(filepath=OUT_OBJ, export_selected_objects=False,
                      forward_axis='NEGATIVE_Z', up_axis='Y',
                      export_triangulated_mesh=True,
                      export_normals=True, export_uv=True,
                      export_materials=True, export_object_groups=False,
                      export_material_groups=True, global_scale=1.0)
# Prepend #mat fallback colours for the runtime OBJ loader
# (WorldBuilder overrides with its own cave materials).
with open(OUT_OBJ) as f:
    obj_text = f.read()
header = ("# cave - Blender-sculpted faceted dark cave model (v0.1.18, 10x10 chamber, tunnel to outside)\n"
          "#mat rock 0.3400 0.2900 0.2400 0\n"
          "#mat rockDark 0.2200 0.2000 0.1800 0\n"
          "#mat wetRock 0.2500 0.2100 0.1700 0\n"
          "#mat floor 0.3200 0.2700 0.2200 0\n")
with open(OUT_OBJ, "w") as f:
    f.write(header + obj_text)
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
with open(OUT_STATS, "w") as f:
    json.dump({"verts": verts, "tris": tris, "materials": mat_names,
               "stalactites": n_tite, "stalagmites": n_mite,
               "obj": OUT_OBJ, "blend": OUT_BLEND}, f, indent=1)
print("CAVE_EXPORTED", OUT_OBJ)
