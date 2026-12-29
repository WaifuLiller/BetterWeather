# Rain on glass: a droplet simulation rendered in Blender (Cycles) as a reference for the Canopy Rain shader.
# Run:  blender --background --factory-startup --python rain_sim.py -- <scenario> <out.png> [seconds]
#   scenario: parked (gravity pulls drops down the glass) or flight (airflow drives them up the windscreen)
#
# The simulation is 2D on a 30 x 17 cm patch of glass (x across, y up the glass), in metres:
#  - raindrops land at random with an exponential size spread;
#  - a drop sticks (pinned by surface tension) until the force on it (gravity ~ r^3, air drag ~ r^2) beats the
#    pinning (~ r); then it runs, wandering a little sideways, leaving small beads behind as it goes;
#  - drops that touch merge (volumes add, position by mass), which is how big runners form and sweep paths clean.
import bpy, bmesh, math, random, sys
import numpy as np

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SCENARIO = argv[0] if len(argv) > 0 else "parked"
OUT = argv[1] if len(argv) > 1 else "//rain.png"
SECONDS = float(argv[2]) if len(argv) > 2 else (14.0 if SCENARIO == "parked" else 3.0)
rng = np.random.default_rng(7)
random.seed(7)

W, H = 0.30, 0.17
if SCENARIO == "parked":
    RATE, MEAN_R = 260.0, 0.00035       # impacts per second on the patch, mean equivalent radius
    DRIVE = np.array([0.0, -1.0])       # gravity, down the glass
    R_CRIT, SPEED = 0.0016, 0.06        # runs above ~1.6 mm; runner speed scale (m/s)
else:
    RATE, MEAN_R = 900.0, 0.00022       # far more hits at speed, smaller (broken up) drops
    DRIVE = np.array([0.0, 1.0])        # airflow, up the windscreen
    R_CRIT, SPEED = 0.00045, 0.9
DT = 1.0 / 90.0

# Drop state: position (x, y), equivalent radius r, moving flag, wander phase.
pos = np.zeros((0, 2)); rad = np.zeros(0); mov = np.zeros(0, bool); wan = np.zeros(0); dist = np.zeros(0)


def add(p, r, w=None):
    global pos, rad, mov, wan, dist
    pos = np.vstack([pos, p]); rad = np.concatenate([rad, r]); mov = np.concatenate([mov, np.zeros(len(r), bool)])
    wan = np.concatenate([wan, rng.uniform(0, 6.283, len(r)) if w is None else w]); dist = np.concatenate([dist, np.zeros(len(r))])


def contact(r):
    return r * 1.35          # a sessile drop spreads wider than its volume's sphere


def merge(cands):
    """Merge each candidate drop with any drop it touches."""
    global pos, rad, mov, wan, dist
    alive = np.ones(len(rad), bool)
    for i in cands:
        if i >= len(rad) or not alive[i]:
            continue
        d = np.hypot(pos[:, 0] - pos[i, 0], pos[:, 1] - pos[i, 1])
        hit = np.where(alive & (d < (contact(rad) + contact(rad[i])) * 0.85))[0]
        hit = hit[hit != i]
        if len(hit) == 0:
            continue
        group = np.concatenate([[i], hit])
        v = rad[group] ** 3
        keep = group[np.argmax(v)]
        pos[keep] = (pos[group] * v[:, None]).sum(0) / v.sum()
        rad[keep] = v.sum() ** (1.0 / 3.0)
        mov[keep] = mov[group].any()
        alive[group] = False
        alive[keep] = True
    pos, rad, mov, wan, dist = pos[alive], rad[alive], mov[alive], wan[alive], dist[alive]


steps = int(SECONDS / DT)
for step in range(steps):
    # Impacts.
    n = rng.poisson(RATE * DT)
    if n:
        r = np.clip(rng.exponential(MEAN_R, n), 0.00008, 0.0022)
        add(np.column_stack([rng.uniform(0, W, n), rng.uniform(0, H, n)]), r)
        merge(range(len(rad) - n, len(rad)))
    # Which drops run: force beats pinning. Gravity/drag grow faster with size than pinning, so big drops go.
    excess = rad / R_CRIT - 1.0
    mov = excess > 0.0
    idx = np.where(mov)[0]
    if len(idx):
        wan[idx] += rng.normal(0.0, 0.35, len(idx))
        side = np.array([DRIVE[1], -DRIVE[0]])
        lateral = np.sin(wan[idx]) * 0.35
        v = SPEED * np.clip(excess[idx], 0, 4.0) ** 0.8 * (0.6 + 0.8 * rng.random(len(idx)))
        step_len = v * DT
        pos[idx] += (DRIVE[None, :] + side[None, :] * lateral[:, None]) * step_len[:, None]
        dist[idx] += step_len
        # Leave beads behind: a runner sheds small drops every few of its own widths.
        shed = idx[dist[idx] > rad[idx] * rng.uniform(3.0, 7.0, len(idx))]
        if len(shed):
            br = rad[shed] * rng.uniform(0.18, 0.4, len(shed))
            rad[shed] = np.maximum(rad[shed] ** 3 - br ** 3, 1e-15) ** (1.0 / 3.0)
            dist[shed] = 0.0
            back = pos[shed] - DRIVE[None, :] * contact(rad[shed])[:, None] * 1.6
            add(back, br)
        merge(idx)
    # Off the glass.
    keep = (pos[:, 0] > -0.01) & (pos[:, 0] < W + 0.01) & (pos[:, 1] > -0.01) & (pos[:, 1] < H + 0.01)
    pos, rad, mov, wan, dist = pos[keep], rad[keep], mov[keep], wan[keep], dist[keep]

print(f"[rain_sim] {SCENARIO}: {len(rad)} drops, {mov.sum()} running, radius mm: median {np.median(rad)*1000:.2f}, "
      f"p90 {np.percentile(rad, 90)*1000:.2f}, max {rad.max()*1000:.2f}")

# ---- Scene -----------------------------------------------------------------------------------------------------
for o in list(bpy.data.objects):
    bpy.data.objects.remove(o, do_unlink=True)
scene = bpy.context.scene

# Drops: flattened caps on the glass (the plane y = 0, the outside towards +y), stretched along the run when moving.
bm = bmesh.new()
RINGS, SEGS = 6, 18
for (x, y), r, m in zip(pos, rad, mov):
    a = contact(r)
    h = r * (0.75 if not m else 0.6)
    stretch = 1.0 + (1.2 if m else 0.0)
    ang = math.atan2(DRIVE[1], DRIVE[0]) - math.pi / 2
    ca, sa = math.cos(ang), math.sin(ang)
    top = bm.verts.new((x - W / 2, -h, y - H / 2))
    rings = []
    for i in range(1, RINGS + 1):
        t = (i / RINGS) * (math.pi / 2)
        ring = []
        for j in range(SEGS):
            p = j / SEGS * 2 * math.pi
            u, v = math.cos(p) * math.sin(t) * a, math.sin(p) * math.sin(t) * a
            if v < 0:
                v *= stretch            # a tail behind the runner (the drive points to +v)
            rx, ry = u * ca - v * sa, u * sa + v * ca
            ring.append(bm.verts.new((x - W / 2 + rx, -h * math.cos(t), y - H / 2 + ry)))
        rings.append(ring)
    for j in range(SEGS):
        bm.faces.new((top, rings[0][j], rings[0][(j + 1) % SEGS]))
    for i in range(RINGS - 1):
        for j in range(SEGS):
            k = (j + 1) % SEGS
            bm.faces.new((rings[i][j], rings[i + 1][j], rings[i + 1][k], rings[i][k]))
    bm.faces.new(list(reversed(rings[-1])))
bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
mesh = bpy.data.meshes.new("drops")
bm.to_mesh(mesh)
bm.free()
for f in mesh.polygons:
    f.use_smooth = True
drops = bpy.data.objects.new("drops", mesh)
scene.collection.objects.link(drops)
water = bpy.data.materials.new("water")
water.use_nodes = True
nt = water.node_tree
nt.nodes.clear()
out = nt.nodes.new("ShaderNodeOutputMaterial")
glass = nt.nodes.new("ShaderNodeBsdfGlass")
glass.inputs["IOR"].default_value = 1.333
glass.inputs["Roughness"].default_value = 0.0
nt.links.new(glass.outputs[0], out.inputs[0])
drops.data.materials.append(water)

# The world behind: a far backdrop (grey sky, dark horizon and ground, a few lights) seen through the glass.
back = bpy.data.objects.new("back", bpy.data.meshes.new("back"))
bm = bmesh.new()
bmesh.ops.create_grid(bm, x_segments=1, y_segments=1, size=60.0)
bm.to_mesh(back.data)
bm.free()
back.rotation_euler = (math.pi / 2, 0, 0)
back.location = (0, -40.0, 0)
scene.collection.objects.link(back)
bmat = bpy.data.materials.new("backdrop")
bmat.use_nodes = True
nt = bmat.node_tree
nt.nodes.clear()
out = nt.nodes.new("ShaderNodeOutputMaterial")
em = nt.nodes.new("ShaderNodeEmission")
tc = nt.nodes.new("ShaderNodeTexCoord")
sep = nt.nodes.new("ShaderNodeSeparateXYZ")
ramp = nt.nodes.new("ShaderNodeValToRGB")
noise = nt.nodes.new("ShaderNodeTexNoise")
noise.inputs["Scale"].default_value = 3.0
mix = nt.nodes.new("ShaderNodeMix")
mix.data_type = "RGBA"
mix.blend_type = "MULTIPLY"
mix.inputs[0].default_value = 0.35
nt.links.new(tc.outputs["Generated"], sep.inputs[0])
nt.links.new(sep.outputs["Y"], ramp.inputs["Fac"])
ramp.color_ramp.elements[0].position = 0.45
ramp.color_ramp.elements[0].color = (0.05, 0.06, 0.05, 1)
ramp.color_ramp.elements[1].position = 0.52
ramp.color_ramp.elements[1].color = (0.55, 0.58, 0.62, 1)
nt.links.new(ramp.outputs[0], mix.inputs[6])
nt.links.new(tc.outputs["Generated"], noise.inputs["Vector"])
nt.links.new(noise.outputs["Color"], mix.inputs[7])
nt.links.new(mix.outputs[2], em.inputs["Color"])
em.inputs["Strength"].default_value = 1.0
nt.links.new(em.outputs[0], out.inputs[0])
back.data.materials.append(bmat)
for k in range(14):                     # distant lights: each drop shows them, small and upside down
    bpy.ops.mesh.primitive_uv_sphere_add(radius=0.25, location=(random.uniform(-14, 14), -39.0, random.uniform(-6, -1)))
    lamp = bpy.context.active_object
    lm = bpy.data.materials.new(f"lamp{k}")
    lm.use_nodes = True
    e = lm.node_tree.nodes.new("ShaderNodeEmission")
    e.inputs["Color"].default_value = (1.0, random.uniform(0.6, 0.9), 0.5, 1)
    e.inputs["Strength"].default_value = 25.0
    lm.node_tree.links.new(e.outputs[0], lm.node_tree.nodes["Material Output"].inputs[0])
    lamp.data.materials.append(lm)

# Camera behind the glass, focused on the water, the world beyond out of focus.
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
cam.location = (0, 0.32, 0)
cam.rotation_euler = (math.pi / 2, 0, math.pi)
cam.data.lens = 50
cam.data.sensor_width = 36
cam.data.dof.use_dof = True
cam.data.dof.focus_distance = 0.32
cam.data.dof.aperture_fstop = 4.0
scene.collection.objects.link(cam)
scene.camera = cam

world = bpy.data.worlds.new("w")
world.use_nodes = True
world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.5, 0.52, 0.55, 1)
world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.6
scene.world = world

scene.render.engine = "CYCLES"
scene.cycles.samples = 96
scene.cycles.use_denoising = True
scene.cycles.max_bounces = 12
scene.cycles.transmission_bounces = 12
scene.cycles.glossy_bounces = 8
try:
    prefs = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA", "HIP", "ONEAPI"):
        try:
            prefs.compute_device_type = kind
            prefs.get_devices()
            if any(d.type == kind for d in prefs.devices):
                for d in prefs.devices:
                    d.use = d.type == kind
                scene.cycles.device = "GPU"
                print(f"[rain_sim] rendering on {kind}")
                break
        except Exception:
            pass
except Exception:
    pass
scene.render.resolution_x, scene.render.resolution_y = 1600, 900
scene.render.film_transparent = False
scene.view_settings.view_transform = "AgX"
scene.render.filepath = OUT
bpy.ops.render.render(write_still=True)
print(f"[rain_sim] wrote {OUT}")
