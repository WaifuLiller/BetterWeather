# Water running off a roof's edge, drop by drop: the reference for the Canopy Rain runoff (shader pass 7).
# Run:  blender --background --factory-startup --python runoff_drops.py -- <out.png> [litres/s per metre] [frames]
#
# (A FLIP liquid simulation was tried first and dropped: at any affordable cell size its thinnest film is 2-3 mm, ten
# times what runs off a roof, and it falls as a solid sheet.)
# The water at a lip gathers into jets about 2 pi sqrt(2) capillary lengths apart (24 mm; Rayleigh-Taylor), unevenly fed.
# Each breaks up at once (Plateau-Rayleigh: 12 sqrt(rho r^3 / sigma), some 5-15 cm) into drops of about 1.9 jet
# diameters with smaller satellites between them; these fall under gravity with quadratic drag (terminal speed from
# their size), knocked a little sideways, and merge or drift apart. Simulated at 1/240 s, rendered in Cycles with a 1/60 s
# shutter. The drops glow evenly in the pale colour the game gives rain (as clear water they nearly vanish against a dark
# hangar), so the picture shows where the water is and how it smears.
import bpy, sys, math, numpy as np
a = sys.argv[sys.argv.index("--") + 1:]
OUT = a[0]; Q = float(a[1]) if len(a) > 1 else 0.15; VS = float(a[2]) if len(a) > 2 else 1.0    # 0: no blur
L, TOP, G, SIG, DT = 6.0, 8.25, 9.81, 0.072, 1 / 240
rng = np.random.default_rng(5)
jets = []; x = 0.0
while x < L: x += rng.uniform(0.6, 1.4) * 0.024; jets.append(x)
jets = np.array(jets); J = len(jets)
feed = rng.lognormal(-0.5, 1.0, J); feed *= Q * 1e-3 * L / feed.sum()                   # m^3/s each
phase, speed = rng.uniform(0, 6.28, (J, 2)), rng.uniform(0.5, 3.0, (J, 2))
owed = rng.uniform(0, 1, J) * 6e-8; nextr = np.zeros(J)
P = np.zeros((0, 3)); V = np.zeros((0, 3)); R = np.zeros(0)
def size(q):                                                   # drop radius for a jet's flow: dripping -> jetting
    drip = 0.0024; r = 0.0017
    return np.where(q < 3e-6, drip, 1.9 * r) 
nextr = size(feed) * rng.uniform(0.7, 1.1, J)
t = 0.0
while t < 2.2:
    swell = np.clip(0.9 + 0.9 * np.sin(phase[:, 0] + speed[:, 0] * t * 2) * np.sin(phase[:, 1] + speed[:, 1] * t * 3), 0.0, 2.2)
    q = feed * swell; owed += q * DT
    vol = 4 / 3 * math.pi * nextr ** 3; go = np.where(owed > vol)[0]
    if len(go):
        r = nextr[go]; v0 = q[go] / (math.pi * 0.0017 ** 2)
        start = np.clip(v0, 0, 1.5) * 0.06                      # where the jet breaks
        p = np.stack([jets[go] + rng.normal(0, 0.004, len(go)), rng.normal(0, 0.003, len(go)), TOP - 0.004 - start * rng.uniform(0.4, 1, len(go))], 1)
        v = np.stack([rng.normal(0, 0.05, len(go)), rng.normal(0, 0.05, len(go)), -np.clip(v0, 0, 1.5)], 1)
        sat = rng.random(len(go)) < 0.5
        P = np.concatenate([P, p, p[sat] + [0, 0, 0.012]]); V = np.concatenate([V, v, v[sat] * 0.85 + rng.normal(0, 0.06, (sat.sum(), 3))]); R = np.concatenate([R, r, r[sat] * rng.uniform(0.25, 0.5, sat.sum())])
        owed[go] -= vol[go]; nextr[go] = size(q[go]) * rng.uniform(0.6, 1.15, len(go))
    d = R * 2000; vt = np.maximum(9.65 - 10.3 * np.exp(-0.6 * d), 0.8)                   # Atlas et al. (m/s, mm)
    sp = np.linalg.norm(V, axis=1, keepdims=True)
    V += DT * (np.array([0, 0, -G]) - G * V * sp / vt[:, None] ** 2); P += DT * V; t += DT
    k = P[:, 2] > 0; P, V, R = P[k], V[k], R[k]
print("DROPS %.0f in flight per metre, %.0f a second per metre; radius mm p10/50/90 %s" % (len(P) / L, len(P) / L / 1.45, np.round(np.percentile(R, [10, 50, 90]) * 1000, 2)))
for z in (0.1, 0.5, 1, 2, 4, 7):
    s = np.abs(P[:, 2] - (TOP - z)) < 0.1; print("  %.1f m down: %4.0f drops per m^2, %.1f m/s" % (z, s.sum() / L / 0.2, -V[s, 2].mean()))
for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene; sc.render.fps = 60
me = bpy.data.meshes.new("drops"); me.vertices.add(len(P)); me.vertices.foreach_set("co", (P - [L / 2, 0, 0]).ravel())
me.attributes.new("velocity", 'FLOAT_VECTOR', 'POINT').data.foreach_set("vector", (V * VS).ravel()); me.attributes.new("rad", 'FLOAT', 'POINT').data.foreach_set("value", R)
ob = bpy.data.objects.new("drops", me); sc.collection.objects.link(ob)
ng = bpy.data.node_groups.new("g", 'GeometryNodeTree'); ng.interface.new_socket("G", in_out='INPUT', socket_type='NodeSocketGeometry'); ng.interface.new_socket("G", in_out='OUTPUT', socket_type='NodeSocketGeometry')
i, o = ng.nodes.new('NodeGroupInput'), ng.nodes.new('NodeGroupOutput'); mp = ng.nodes.new('GeometryNodeMeshToPoints'); at = ng.nodes.new('GeometryNodeInputNamedAttribute'); at.data_type = 'FLOAT'; at.inputs[0].default_value = "rad"; sm = ng.nodes.new('GeometryNodeSetMaterial')
def mat(n, **k):
    m = bpy.data.materials.new(n); m.use_nodes = True; b = m.node_tree.nodes["Principled BSDF"]
    for q_, v_ in k.items(): b.inputs[q_.replace('_', ' ')].default_value = v_
    return m
sm.inputs["Material"].default_value = mat("water", Base_Color=(0, 0, 0, 1), Emission_Color=(0.55, 0.58, 0.62, 1), Emission_Strength=1.0 if VS == 0 else 4.0)
ng.links.new(i.outputs[0], mp.inputs["Mesh"]); ng.links.new(at.outputs[0], mp.inputs["Radius"]); ng.links.new(mp.outputs[0], sm.inputs["Geometry"]); ng.links.new(sm.outputs[0], o.inputs[0])
ob.modifiers.new("g", 'NODES').node_group = ng
def box(c, s, g):
    bpy.ops.mesh.primitive_cube_add(size=1, location=c); b = bpy.context.object; b.scale = s; b.data.materials.append(mat("m", Base_Color=(g, g, g, 1), Roughness=0.9))
box((0, 0, -0.5), (200, 200, 1), 0.12); box((0, 12.02, 8.0), (30, 24, 0.5), 0.03); box((0, 24, 4), (30, 0.5, 8), 0.08); box((-14.75, 12, 4), (0.5, 24, 8), 0.06); box((14.75, 12, 4), (0.5, 24, 8), 0.06)
w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True; w.node_tree.nodes["Background"].inputs[0].default_value = (0.075, 0.08, 0.09, 1); w.node_tree.nodes["Background"].inputs[1].default_value = 1.6
sc.render.engine = 'CYCLES'; sc.cycles.samples = 256; sc.cycles.use_denoising = False
try:
    pr = bpy.context.preferences.addons['cycles'].preferences; pr.compute_device_type = 'OPTIX'; pr.get_devices()
    for dv in pr.devices: dv.use = True
    sc.cycles.device = 'GPU'
except Exception as e: print(e)
sc.render.use_motion_blur = True; sc.render.motion_blur_shutter = 1.0; sc.view_settings.view_transform = 'Standard'
sc.render.resolution_x, sc.render.resolution_y = 1600, 900
def shot(name, loc, look, fov):
    from mathutils import Vector
    c = bpy.data.objects.new("c", bpy.data.cameras.new("c")); sc.collection.objects.link(c); c.location = loc; c.rotation_euler = (Vector(look) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler(); c.data.sensor_fit = 'VERTICAL'; c.data.angle = math.radians(fov); sc.camera = c
    sc.render.filepath = name; bpy.ops.render.render(write_still=True)
shot(OUT.replace(".png", "_near.png"), (0, -2.2, 7.6), (0, 0, 7.6), 60); shot(OUT.replace(".png", "_far.png"), (0, -10, 2), (0, 0, 5), 50)
