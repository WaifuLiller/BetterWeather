# Falling rain: the reference for the Canopy Rain streaks, and the source of the rain that lands on the canopy.
# Run:  blender --background --factory-startup --python world_rain.py -- <out prefix> [mm per hour] [brightness]
#
# Marshall-Palmer drop sizes: N(D) = 8000 exp(-L D) per m^3 per mm, L = 4.1 R^-0.21 per mm (R in mm/h), each drop at
# its terminal speed, 9.65 - 10.3 exp(-0.6 D) m/s (Atlas et al.), filling the camera's view: every drop over 0.6 mm
# within 10 m and over 1.5 mm out to 25 m. Cycles, 1/60 s shutter; parked, and flying at 40 and 150 m/s.
# It also prints what lands on glass: drops per m^2 and second, and their mean size, by airspeed.
import bpy, sys, math, numpy as np
from mathutils import Vector, Matrix
a = sys.argv[sys.argv.index("--") + 1:]
OUT = a[0]; R = float(a[1]) if len(a) > 1 else 50.0; GLOW = float(a[2]) if len(a) > 2 else 0.085
rng = np.random.default_rng(2); LAM = 4.1 * R ** -0.21
term = lambda d: np.maximum(9.65 - 10.3 * np.exp(-0.6 * d), 0.5)
D = np.linspace(0.3, 7, 4000); n = 8000 * np.exp(-LAM * D); dD = D[1] - D[0]
print("RAIN %.0f mm/h: slope %.2f /mm; per m^3 over 0.6 mm %.0f, 1 mm %.0f, 2 mm %.0f, 3 mm %.0f" % (R, LAM, *[8000 / LAM * math.exp(-LAM * d) for d in (0.6, 1, 2, 3)]))
for slope in (0.25, 0.5, 1.0):                     # sine of the glass's tilt up from level, facing forward
    for u in (0, 20, 60, 150):
        hit = n * (term(D) * math.sqrt(1 - slope * slope) + u * slope) * dD
        print("GLASS tilt %.2f, %3d m/s: %6.0f hits a second per m^2, mean diameter %.2f mm, water %.3f mm/s" % (slope, u, hit.sum(), (hit * D).sum() / hit.sum(), (hit * math.pi / 6 * D ** 3).sum() * 1e-6))

for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene; sc.render.fps = 60
def mat(name, g):
    m = bpy.data.materials.new(name); m.use_nodes = True; b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (0, 0, 0, 1); b.inputs["Specular IOR Level"].default_value = 0; b.inputs["Emission Color"].default_value = (g, g, g * 1.05, 1); b.inputs["Emission Strength"].default_value = 1; return m
def box(c, s, g):                                  # as in the Unity test scene (x, height, z) -> (x, z, height)
    bpy.ops.mesh.primitive_cube_add(size=1, location=(c[0], c[2], c[1])); o = bpy.context.object; o.scale = (s[0], s[2], s[1]); o.data.materials.append(mat("m", g ** 2.2))
box((0, -0.5, 0), (300, 1, 300), 0.16); box((0, 8.25, 0), (30, 0.5, 24), 0.10); box((-14.75, 4, 0), (0.5, 8, 24), 0.20); box((14.75, 4, 0), (0.5, 8, 24), 0.20); box((0, 4, -11.75), (30, 8, 0.5), 0.22)
w = bpy.data.worlds.new("w"); sc.world = w; w.use_nodes = True; w.node_tree.nodes["Background"].inputs[0].default_value = (0.3 ** 2.2, 0.31 ** 2.2, 0.33 ** 2.2, 1)
water = mat("water", GLOW)
ng = bpy.data.node_groups.new("g", 'GeometryNodeTree'); ng.interface.new_socket("G", in_out='INPUT', socket_type='NodeSocketGeometry'); ng.interface.new_socket("G", in_out='OUTPUT', socket_type='NodeSocketGeometry')
i, o = ng.nodes.new('NodeGroupInput'), ng.nodes.new('NodeGroupOutput'); mp = ng.nodes.new('GeometryNodeMeshToPoints'); at = ng.nodes.new('GeometryNodeInputNamedAttribute'); at.data_type = 'FLOAT'; at.inputs[0].default_value = "rad"; sm = ng.nodes.new('GeometryNodeSetMaterial'); sm.inputs["Material"].default_value = water
ng.links.new(i.outputs[0], mp.inputs["Mesh"]); ng.links.new(at.outputs[0], mp.inputs["Radius"]); ng.links.new(mp.outputs[0], sm.inputs["Geometry"]); ng.links.new(sm.outputs[0], o.inputs[0])
sc.render.engine = 'CYCLES'; sc.cycles.samples = 400; sc.cycles.use_denoising = False; sc.cycles.max_bounces = 1
try:
    pr = bpy.context.preferences.addons['cycles'].preferences; pr.compute_device_type = 'OPTIX'; pr.get_devices()
    for dv in pr.devices: dv.use = True
    sc.cycles.device = 'GPU'
except Exception as e: print(e)
sc.render.use_motion_blur = True; sc.render.motion_blur_shutter = 1.0; sc.view_settings.view_transform = 'Standard'
sc.render.resolution_x, sc.render.resolution_y = 1600, 900
eye, look = Vector((-8, 24, 2)), Vector((8, 0, 4)); fwd = (look - eye).normalized(); rot = fwd.to_track_quat('-Z', 'Y')
cam = bpy.data.objects.new("c", bpy.data.cameras.new("c")); sc.collection.objects.link(cam); cam.location = eye; cam.rotation_euler = rot.to_euler(); cam.data.sensor_fit = 'VERTICAL'; cam.data.angle = math.radians(60); cam.data.clip_start = 0.1; sc.camera = cam
M = np.array(rot.to_matrix())
def fill(z0, z1, dmin):
    ty = math.tan(math.radians(30)) * 1.06; tx = ty * 16 / 9; vol = 4 * tx * ty * (z1 ** 3 - z0 ** 3) / 3
    c = int(vol * 8000 / LAM * math.exp(-LAM * dmin)); z = (z0 ** 3 + rng.random(c) * (z1 ** 3 - z0 ** 3)) ** (1 / 3)
    p = np.stack([(rng.random(c) * 2 - 1) * tx * z, (rng.random(c) * 2 - 1) * ty * z, -z], 1) @ M.T + np.array(eye)
    return p, dmin + rng.exponential(1 / LAM, c)
for u in (0, 40, 150):
    q = [fill(0.5, 10, 0.6), fill(10, 25, 1.5)]
    P = np.concatenate([x[0] for x in q]); d = np.concatenate([x[1] for x in q]); k = P[:, 2] > 0; P, d = P[k], d[k]
    dry = (np.abs(P[:, 0]) < 15) & (P[:, 1] < 12) & (P[:, 2] < 8.5); P, d = P[~dry], d[~dry]
    V = np.zeros_like(P); V[:, 2] = -term(d); V -= np.array(fwd) * u
    me = bpy.data.meshes.new("r"); me.vertices.add(len(P)); me.vertices.foreach_set("co", P.ravel())
    me.attributes.new("velocity", 'FLOAT_VECTOR', 'POINT').data.foreach_set("vector", V.ravel()); me.attributes.new("rad", 'FLOAT', 'POINT').data.foreach_set("value", d / 2000)
    ob = bpy.data.objects.new("r", me); sc.collection.objects.link(ob); ob.modifiers.new("g", 'NODES').node_group = ng
    print("VIEW %d m/s: %d drops" % (u, len(P))); sc.render.filepath = OUT + "_%d.png" % u; bpy.ops.render.render(write_still=True); bpy.data.objects.remove(ob, do_unlink=True)
