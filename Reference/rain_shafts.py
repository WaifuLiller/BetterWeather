# Rain shafts under a storm deck: the reference for the Canopy Rain shafts (shader pass 12).
# Run:  blender --background --factory-startup --python rain_shafts.py -- <out prefix> [samples]
#
# A cloud deck with its base at 1550 m (the game's), glowing grey and darker over the heavy cells, above brown ground, in the
# game's haze (6e-5 /m). Under it the same shafts as the shader puts there (same hash, same cells), each a leaning column
# of rain: extinction pi/2 * integral N(D) D^2 dD for Marshall-Palmer drops, 0.0043 /m at 50 mm/h and 0.0016 at 10;
# half of that is light bent by under a degree, which changes nothing seen from far off, so half counts. Rain absorbs
# nothing: the light is scattered, mostly forward. Cycles, path traced, 12 bounces.
# Writes <prefix>_<view>_rain and _dry as .png and as raw linear floats (.bin) for the Unity comparison.
import bpy, sys, math, numpy as np
from mathutils import Vector
a = sys.argv[sys.argv.index("--") + 1:]
OUT = a[0]; SAMPLES = int(a[1]) if len(a) > 1 else 160
W, H = 1600, 900
BASE, CELL, LEAN, HOME, DRIFT = 1550.0, 6000.0, (0.20, 0.08), (12345.0, -6789.0), (800.0, 300.0)
f = np.float32
def frac(x): return x - np.floor(x)
def hash12(x, y):
    p = frac(np.array([x, y, x], f) * f(0.1031)); p = p + np.dot(p, p[[1, 2, 0]] + f(33.33)); return float(frac((p[0] + p[1]) * p[2]))
shafts = []
gx, gy = HOME[0] - DRIFT[0], HOME[1] - DRIFT[1]          # local -> the clouds' own place
for i in range(math.floor((gx - 32000) / CELL), math.floor((gx + 32000) / CELL) + 1):
    for j in range(math.floor((gy - 32000) / CELL), math.floor((gy + 32000) / CELL) + 1):
        if hash12(i + 17.3, j + 17.3) > 0.5: continue
        r = 450 + 900 * hash12(i + 5.1, j + 5.1) ** 1.5
        s = 0.35 + 0.65 * hash12(i + 41.7, j + 41.7)
        jx, jy = hash12(i + 71.9, j + 71.9) - 0.5, hash12(i + 93.3, j + 93.3) - 0.5
        room = CELL - 3.8 * r
        shafts.append(((i + 0.5) * CELL + jx * room - gx, (j + 0.5) * CELL + jy * room - gy, r, s))
print("SHAFTS", len(shafts))

for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene; sc.render.engine = 'CYCLES'; c = sc.cycles
c.samples = SAMPLES; c.use_denoising = True; c.max_bounces = 12; c.volume_bounces = 12; c.diffuse_bounces = 4
try:
    pr = bpy.context.preferences.addons['cycles'].preferences; pr.compute_device_type = 'OPTIX'; pr.get_devices()
    for dv in pr.devices: dv.use = True
    c.device = 'GPU'
except Exception as e: print(e)
sc.render.resolution_x, sc.render.resolution_y = W, H
sc.view_settings.view_transform = 'Standard'
S = 0.001                                                  # 1 unit = 1 km
def node_mat(name):
    m = bpy.data.materials.new(name); m.use_nodes = True; m.node_tree.nodes.clear(); return m, m.node_tree.nodes, m.node_tree.links
def plane(z, half, m):
    bpy.ops.mesh.primitive_plane_add(size=2 * half, location=(0, 0, z)); o = bpy.context.object; o.data.materials.append(m); return o

m, n, l = node_mat("ground"); b = n.new('ShaderNodeBsdfDiffuse'); b.inputs[0].default_value = (0.10, 0.075, 0.05, 1); o = n.new('ShaderNodeOutputMaterial'); l.new(b.outputs[0], o.inputs['Surface'])
plane(0, 60, m)
# The deck's light: less where the cloud is deep enough to rain.
N = 1024; half = 60.0; g = (np.arange(N) + 0.5) / N * 2 * half - half; X, Y = np.meshgrid(g, g); D = np.ones((N, N))
for x, y, r, s in shafts: D -= 0.55 * s * np.exp(-((X - x * S) ** 2 + (Y - y * S) ** 2) / (1.7 * r * S) ** 2)
rng = np.random.default_rng(5); lump = np.zeros((N, N))
for k, w in ((40, 0.5), (90, 0.3), (200, 0.2)):
    v = rng.random((k, k)); u = (np.arange(N) / N * (k - 1)); u0 = u.astype(int); t = u - u0; t = t * t * (3 - 2 * t); u1 = np.minimum(u0 + 1, k - 1)
    A = v[u0][:, u0] * (1 - t) + v[u0][:, u1] * t; B = v[u1][:, u0] * (1 - t) + v[u1][:, u1] * t; lump += w * (A * (1 - t[:, None]) + B * t[:, None])
lit = (0.75 + 0.5 * lump) * 0.10; D = np.clip(D, 0.2, 1) * lit
img = bpy.data.images.new("deck", N, N, float_buffer=True); img.colorspace_settings.name = 'Non-Color'
def light(D): img.pixels.foreach_set(np.stack([D * 0.97, D, D * 1.05, np.ones_like(D)], -1).astype(f).ravel()); img.update()
light(D)
m, n, l = node_mat("deck"); t = n.new('ShaderNodeTexImage'); t.image = img; e = n.new('ShaderNodeEmission'); o = n.new('ShaderNodeOutputMaterial'); l.new(t.outputs[0], e.inputs[0]); l.new(e.outputs[0], o.inputs['Surface'])
plane(BASE * S, half, m)
w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True; w.node_tree.nodes["Background"].inputs[0].default_value = (0.11, 0.113, 0.118, 1)
# The haze.
bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, BASE * S / 2)); hz = bpy.context.object; hz.scale = (118, 118, BASE * S - 0.002)
m, n, l = node_mat("haze"); v = n.new('ShaderNodeVolumeScatter'); v.inputs['Density'].default_value = 6e-5 / S; v.inputs['Anisotropy'].default_value = 0.5; o = n.new('ShaderNodeOutputMaterial'); l.new(v.outputs[0], o.inputs['Volume']); hz.data.materials.append(m)

columns = []
for k, (x, y, r, s) in enumerate(shafts):
    if math.hypot(x, y) < 1500: continue
    bpy.ops.mesh.primitive_cylinder_add(radius=1, depth=1, vertices=48, location=(0, 0, 0.5)); ob = bpy.context.object
    R = 2.4 * r * S; top = BASE * S - 0.004
    for vt in ob.data.vertices:                             # leaning: its top under the cloud it falls from
        z = vt.co.z + 0.5; vt.co = Vector((vt.co.x * R - LEAN[0] * top * (1 - z), vt.co.y * R - LEAN[1] * top * (1 - z), z * top))
    ob.location = (x * S, y * S, 0.002)
    m, n, l = node_mat("rain%d" % k); tc = n.new('ShaderNodeTexCoord'); xy = n.new('ShaderNodeSeparateXYZ'); l.new(tc.outputs['Object'], xy.inputs[0])
    def math2(op, p, q):
        mm = n.new('ShaderNodeMath'); mm.operation = op
        for i, z in enumerate((p, q)):
            if z is None: continue
            if isinstance(z, (int, float)): mm.inputs[i].default_value = z
            else: l.new(z, mm.inputs[i])
        return mm.outputs[0]
    up = math2('SUBTRACT', top, xy.outputs[2])
    qx = math2('ADD', xy.outputs[0], math2('MULTIPLY', up, LEAN[0])); qy = math2('ADD', xy.outputs[1], math2('MULTIPLY', up, LEAN[1]))
    rr = math2('DIVIDE', math2('ADD', math2('MULTIPLY', qx, qx), math2('MULTIPLY', qy, qy)), (r * S) ** 2)
    gauss = math2('EXPONENT', math2('MULTIPLY', rr, -1.0), None)
    co = n.new('ShaderNodeCombineXYZ'); l.new(qx, co.inputs[0]); l.new(qy, co.inputs[1]); l.new(math2('MULTIPLY', xy.outputs[2], 0.06), co.inputs[2])
    no = n.new('ShaderNodeTexNoise'); no.inputs['Scale'].default_value = 3.2; no.inputs['Detail'].default_value = 3.0; l.new(co.outputs[0], no.inputs['Vector'])
    strand = math2('MAXIMUM', math2('MULTIPLY', math2('SUBTRACT', no.outputs[0], 0.30), 5.0), 0.05)
    rate = 10 + 40 * s; sigma = 0.5 * math.pi / 2 * 8000 * 2 / (4.1 * rate ** -0.21) ** 3 * 1e-6
    v = n.new('ShaderNodeVolumeScatter'); v.inputs['Anisotropy'].default_value = 0.7; l.new(math2('MULTIPLY', math2('MULTIPLY', gauss, strand), sigma / S), v.inputs['Density'])
    o = n.new('ShaderNodeOutputMaterial'); l.new(v.outputs[0], o.inputs['Volume']); ob.data.materials.append(m); columns.append(ob)
c.volume_biased = True if hasattr(c, 'volume_biased') else None
if hasattr(c, 'volume_step_rate'): c.volume_step_rate = 0.5
if hasattr(c, 'volume_max_steps'): c.volume_max_steps = 256

cam = bpy.data.objects.new("c", bpy.data.cameras.new("c")); sc.collection.objects.link(cam); cam.data.sensor_fit = 'VERTICAL'; cam.data.angle = math.radians(55); cam.data.clip_start = 1e-4; cam.data.clip_end = 1000; sc.camera = cam
VIEWS = {"ground": ((2, 13, -8), (4002, 1013, 6992)), "air": ((0, 700, 0), (-3000, 800, 9000))}
for name, (eye, look) in VIEWS.items():
    e, t = (Vector((p[0], p[2], p[1])) * S for p in (eye, look)); cam.location = e; cam.rotation_euler = (t - e).to_track_quat('-Z', 'Y').to_euler()
    for kind in ("dry", "rain"):
        for ob in columns: ob.hide_render = kind == "dry"
        light(lit if kind == "dry" else D)                   # dry: an even deck, as if no cloud were deep enough to rain
        sc.render.image_settings.file_format = 'OPEN_EXR'; sc.render.image_settings.color_depth = '32'; sc.render.filepath = OUT + "_%s_%s.exr" % (name, kind); bpy.ops.render.render(write_still=True)
        im = bpy.data.images.load(sc.render.filepath); p = np.empty(W * H * 4, f); im.pixels.foreach_get(p); p.tofile(OUT + "_%s_%s.bin" % (name, kind)); print("VIEW", name, kind, "mean %.4f" % p.reshape(H, W, 4)[..., 1].mean())
