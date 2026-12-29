# Rain on an aircraft's painted skin, simulated and rendered. Run in Blender (it brings numpy):
#   blender --background --factory-startup --python Reference/wet_skin.py -- <out prefix> <panel 0|1|2> [samples] [degrees above the panel, 28]
# one panel each (nearly flat, 35 degrees, upright), which can run side by side; each fills its own layer of the table.
# Paint is smooth and does not soak: water stands on it in beads. A panel is rained on (50 mm/h, drops by Marshall and
# Palmer) lying nearly flat, sloping and upright. A drop that lands joins the water it touches, or makes a bead of its
# own. The edge of a bead sticks: it spreads when there is too much water for it and never draws back. Once its weight
# beats the grip of the edge (Furmidge) it runs down, takes up what it meets and leaves small beads behind it.
# The shape of the water comes from surface tension against gravity, h - a^2 lap h = const inside each edge.
# Writes Assets/skin.bin, 3 x 512 x 512 x RGBA8 over 0.4 m (flat, 35 degrees, upright; v runs uphill): the water's slope
# across and along (-2..2), its square (0..4), and when it shows as the skin gets wet (1 first, 0 dry), and renders
# <prefix>_flat/_slope/_side.exr of the panels for the shader to be compared with.
import bpy, math, os, sys
import numpy as np

args = sys.argv[sys.argv.index("--") + 1:]
PREFIX, SAMPLES = args[0], int(args[2]) if len(args) > 2 else 64
WHICH = int(args[1])
ABOVE = float(args[3]) if len(args) > 3 else 28.0
ASSETS = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "Assets")
TILE, N, FINE = 0.4, 512, 1024
RAIN, SECONDS = 50.0, 75.0
RHO_G, SIGMA, A = 9810.0, 0.0728, 0.00273                      # A: capillary length (m)
ADV, REC = math.radians(78), math.radians(18)                   # contact angles of paint in service: not fresh wax
rng = np.random.default_rng(5)


def cap(theta):
    c, s = math.cos(theta), math.sin(theta)
    return math.pi * (2 - 3 * c + c ** 3) / (3 * s ** 3)


def holds(r):
    """The most water a round bead of radius r keeps before its edge moves (m3): a cap, or a flat pool when wide."""
    return 1.0 / (1.0 / (cap(ADV) * r ** 3) + 1.0 / (math.pi * r * r * 2 * A * math.sin(ADV / 2)))


RADII = np.geomspace(1e-4, 0.2, 400)
VOLUMES = holds(RADII)
def radius(v): return float(np.interp(v, VOLUMES, RADII))


class Panel:
    def __init__(self, tilt):
        self.pull = RHO_G * math.sin(math.radians(tilt))
        self.x, self.y, self.r, self.v = (np.zeros(60000) for _ in range(4))
        self.group = np.zeros(60000, int)
        self.n, self.next, self.runs, self.left = 0, 0, 0, 0.0

    def near(self, x, y, r):
        n = self.n
        dx, dy = np.abs(self.x[:n] - x), np.abs(self.y[:n] - y)
        dx, dy = np.minimum(dx, TILE - dx), np.minimum(dy, TILE - dy)
        return np.flatnonzero((self.r[:n] > 0) & (dx * dx + dy * dy < (self.r[:n] + r) ** 2 * 0.9))

    def add(self, x, y, r, v, group=None):
        i = self.n
        self.n += 1
        if group is None:
            group = self.next
            self.next += 1
        self.x[i], self.y[i], self.r[i], self.v[i], self.group[i] = x % TILE, y % TILE, r, v, group
        return i

    def land(self, x, y, v):
        touch = self.near(x, y, radius(v))
        if len(touch) == 0:
            i = self.add(x, y, radius(v), v)
        else:
            d = np.hypot((self.x[touch] - x + TILE / 2) % TILE - TILE / 2, (self.y[touch] - y + TILE / 2) % TILE - TILE / 2)
            i = touch[np.argmin(d - self.r[touch])]
            self.v[i] += v
        self.settle(i)

    def settle(self, i):
        for _ in range(12):
            grown = max(self.r[i], radius(self.v[i]))
            self.r[i] = grown
            others = [j for j in self.near(self.x[i], self.y[i], grown) if j != i and self.group[j] != self.group[i]]
            if not others: break
            for j in others:
                if self.r[j] == 0: continue
                if min(self.r[j], self.r[i]) < 0.0022 or min(self.r[j], self.r[i]) < 0.4 * max(self.r[j], self.r[i]):
                    # A small one is drawn into the larger.
                    big, small = (i, j) if self.r[i] >= self.r[j] else (j, i)
                    share = self.v[small] / (self.v[small] + self.v[big])
                    self.x[big] = (self.x[big] + share * ((self.x[small] - self.x[big] + TILE / 2) % TILE - TILE / 2)) % TILE
                    self.y[big] = (self.y[big] + share * ((self.y[small] - self.y[big] + TILE / 2) % TILE - TILE / 2)) % TILE
                    self.v[big] += self.v[small]
                    self.r[small] = 0
                    if small == i: i = big; break
                else:
                    self.group[self.group == self.group[j]] = self.group[i]      # two pinned beads become one ragged pool
        # Does the pool still hold on?
        mine = np.flatnonzero((self.group[:self.n] == self.group[i]) & (self.r[:self.n] > 0))
        off = (self.x[mine] - self.x[i] + TILE / 2) % TILE - TILE / 2
        wide = (off + self.r[mine]).max() - (off - self.r[mine]).min()
        if self.pull * self.v[mine].sum() > 0.75 * SIGMA * wide * (math.cos(REC) - math.cos(ADV)) or len(mine) > 400: self.run(mine)

    def run(self, mine):
        self.runs += 1
        low = mine[np.argmin((self.y[mine] - self.y[mine[0]] + TILE / 2) % TILE - TILE / 2)]
        x, y, v = self.x[low], self.y[low], self.v[mine].sum()
        self.r[mine] = 0
        far, shed, sway = 0.0, 0.0, 0.0
        while far < TILE * 1.5:
            r = min(radius(v), 0.006)
            step = 0.5 * r
            far += step
            shed += step
            sway = 0.92 * sway + rng.normal(0, 0.10)
            x, y = (x + sway * step) % TILE, (y - step) % TILE
            for j in self.near(x, y, r):
                v += self.v[j]
                self.r[j] = 0
            if shed > 3.4 * r:                                  # the tail pinches off
                shed = 0.0
                b = r * rng.uniform(0.16, 0.42)
                self.add(x + rng.normal(0, 0.2) * r, y + 1.8 * r, b, cap(1.0) * b ** 3)
                v -= cap(1.0) * b ** 3
            if self.pull * v < 0.45 * SIGMA * 2 * r * (math.cos(REC) - math.cos(ADV)):
                self.add(x, y, r, v)
                return
        self.left += v

    def rain(self):
        sizes = np.arange(0.45, 5.5, 0.1)
        slope = 4.1 * RAIN ** -0.21
        rate = 8000 * np.exp(-slope * sizes) * 0.1 * (9.65 - 10.3 * np.exp(-0.6 * sizes)) * TILE * TILE
        count = rng.poisson(rate.sum() * SECONDS)
        for D in rng.choice(sizes, count, p=rate / rate.sum()):
            self.land(rng.uniform(0, TILE), rng.uniform(0, TILE), math.pi / 6 * (D * 1e-3) ** 3)
            if self.n > 50000: self.pack()
        self.pack()
        return count

    def pack(self):
        keep = np.flatnonzero(self.r[:self.n] > 0)
        for a in (self.x, self.y, self.r, self.v, self.group): a[:len(keep)] = a[keep]
        self.n = len(keep)


def surface(p):
    """The water's height (m) on the fine grid, and each pool's number."""
    cell = TILE / FINE
    mask, owner = np.zeros((FINE, FINE), bool), np.full((FINE, FINE), -1)
    groups, slot = np.unique(p.group[:p.n], return_inverse=True)
    volume = np.bincount(slot, p.v[:p.n])
    for i in range(p.n):
        r = p.r[i] / cell
        # Not quite round: the edge caught where it could.
        k = int(r * 1.3) + 2
        cx, cy = p.x[i] / cell, p.y[i] / cell
        xs, ys = np.arange(int(cx) - k, int(cx) + k + 1), np.arange(int(cy) - k, int(cy) + k + 1)
        dx, dy = np.meshgrid(xs + 0.5 - cx, ys + 0.5 - cy)
        a, ph = np.arctan2(dy, dx), rng.uniform(0, 6.283, 3)
        edge = r * (1 + 0.09 * np.cos(2 * a + ph[0]) + 0.05 * np.cos(3 * a + ph[1]) + 0.03 * np.cos(5 * a + ph[2]))
        inside = dx * dx + dy * dy < edge * edge
        gx, gy = np.meshgrid(xs % FINE, ys % FINE)
        mask[gy[inside], gx[inside]] = True
        owner[gy[inside], gx[inside]] = slot[i]
    h, k = np.zeros((FINE, FINE)), (A / cell) ** 2
    for _ in range(300):
        around = np.roll(h, 1, 0) + np.roll(h, -1, 0) + np.roll(h, 1, 1) + np.roll(h, -1, 1)
        h = np.where(mask, (1.0 + k * around) / (1.0 + 4 * k), 0.0)
    have = np.bincount(owner[mask], h[mask], len(groups)) * cell * cell
    scale = np.where(have > 0, volume / np.maximum(have, 1e-15), 0)
    scale = np.minimum(scale, 2 * A * math.sin(ADV / 2) * 1.15 / 1.0)      # no pool stands higher than its edge allows
    # A small bead's cap is as steep as its volume says; the plate equation is linear, so only its height is scaled.
    out = np.zeros_like(h)
    small = scale[owner[mask]]
    peak = np.zeros(len(groups))
    np.maximum.at(peak, owner[mask], h[mask])
    wide = np.sqrt(np.bincount(owner[mask], minlength=len(groups)) * cell * cell / math.pi)
    tall = np.where(have > 0, volume / np.maximum(have, 1e-15), 0) * peak
    limit = np.minimum(wide * math.tan(ADV / 2), 2 * A * math.sin(ADV / 2))
    fit = np.where(peak > 0, np.minimum(tall, limit) / np.maximum(peak, 1e-15), 0)
    out[mask] = h[mask] * fit[owner[mask]]
    return out, owner, volume


layers, heights = [], []
for name, tilt in [(("flat", 1.0), ("slope", 35.0), ("side", 88.0))[WHICH]]:
    p = Panel(tilt)
    fell = p.rain()
    h, owner, volume = surface(p)
    cell = TILE / FINE
    sx, sy = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) / (2 * cell), (np.roll(h, -1, 0) - np.roll(h, 1, 0)) / (2 * cell)
    wet = owner >= 0
    rank = np.argsort(np.argsort(np.log(volume) + rng.normal(0, 1.0, len(volume)))) / max(len(volume) - 1, 1)      # small ones first, roughly
    shows = np.where(wet, 1.0 - 0.8 * rank[owner], 0.0)
    square = np.minimum(sx * sx + sy * sy, 4.0)
    print("SKIN %-5s %d drops fell, %d beads stand, %d ran (%.0f a second per metre), covers %.0f%%, %.2f mm on average, slope rms %.2f, tallest %.1f mm" % (
        name, fell, p.n, p.runs, p.runs / SECONDS / TILE, wet.mean() * 100, h.mean() * 1000, math.sqrt(square[wet].mean()), h.max() * 1000))
    def small(a): return a.reshape(N, 2, N, 2).mean((1, 3))
    rgba = np.stack([small(np.clip(sx, -2, 2)) / 4 + 0.5, small(np.clip(sy, -2, 2)) / 4 + 0.5, small(square) / 4, small(shows)], -1)
    layers.append(np.round(np.clip(rgba, 0, 1) * 255).astype(np.uint8))
    heights.append((name, tilt, h))
path = os.path.join(ASSETS, "skin.bin")
if not os.path.exists(path): open(path, "wb").write(bytes(3 * N * N * 4))
with open(path, "r+b") as f:
    f.seek(WHICH * N * N * 4)
    f.write(layers[0].tobytes())

# ---- the pictures: grey paint under an overcast sky, a wall of cloud light with a dark ground
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.engine = "CYCLES"
scene.cycles.samples = SAMPLES
scene.cycles.use_denoising = False
scene.view_settings.view_transform = "Raw"
scene.render.resolution_x, scene.render.resolution_y = 1000, 700
scene.render.image_settings.file_format = "OPEN_EXR"
scene.render.image_settings.color_depth = "32"
world = bpy.data.worlds.new("sky")
scene.world = world
world.use_nodes = True
nt = world.node_tree
coord, sep, ramp = nt.nodes.new("ShaderNodeTexCoord"), nt.nodes.new("ShaderNodeSeparateXYZ"), nt.nodes.new("ShaderNodeValToRGB")
nt.links.new(coord.outputs["Generated"], sep.inputs[0])
nt.links.new(sep.outputs["Z"], ramp.inputs[0])
ramp.color_ramp.elements[0].position, ramp.color_ramp.elements[0].color = 0.0, (0.24, 0.24, 0.24, 1)
ramp.color_ramp.elements[1].position, ramp.color_ramp.elements[1].color = 1.0, (0.36, 0.36, 0.36, 1)
below = nt.nodes.new("ShaderNodeMix")
less = nt.nodes.new("ShaderNodeMath")
less.operation, less.inputs[1].default_value = "LESS_THAN", 0.0
nt.links.new(sep.outputs["Z"], less.inputs[0])
nt.links.new(less.outputs[0], below.inputs[0])
below.data_type = "FLOAT"
nt.links.new(ramp.outputs[0], below.inputs[2])
below.inputs[3].default_value = 0.07
nt.links.new(below.outputs[0], nt.nodes["Background"].inputs[0])


def paint():
    m = bpy.data.materials.new("paint")
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (0.22, 0.22, 0.22, 1)
    b.inputs["Roughness"].default_value = 0.5
    return m


def water():
    m = bpy.data.materials.new("water")
    m.use_nodes = True
    t = m.node_tree
    t.nodes.clear()
    glass, out, lit, mix, path = (t.nodes.new("ShaderNode" + k) for k in ("BsdfGlass", "OutputMaterial", "BsdfTransparent", "MixShader", "LightPath"))
    glass.inputs["Roughness"].default_value, glass.inputs["IOR"].default_value = 0.0, 1.333
    t.links.new(path.outputs["Is Diffuse Ray"], mix.inputs[0])                # light reaches the paint through it
    t.links.new(glass.outputs[0], mix.inputs[1])
    t.links.new(lit.outputs[0], mix.inputs[2])
    t.links.new(mix.outputs[0], out.inputs[0])
    return m


grey, clear = paint(), water()
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
cam.data.angle = math.radians(32)
scene.collection.objects.link(cam)
scene.camera = cam
for name, tilt, h in heights:
    made = []
    m = FINE
    c = (np.arange(m) + 0.5) / m * TILE - TILE / 2
    X, Y = np.meshgrid(c, c)
    for z, mat, keep in ((np.zeros_like(h), grey, None), (h + 2e-5, clear, h > 1e-6)):
        t = math.radians(tilt)
        verts = np.stack([X, Y * math.cos(t) - z * math.sin(t), Y * math.sin(t) + z * math.cos(t)], -1).reshape(-1, 3)
        i = (np.arange(m - 1)[:, None] * m + np.arange(m - 1)[None]).ravel()
        quads = np.stack([i, i + 1, i + m + 1, i + m], -1)
        if keep is None: quads = np.array([[0, m - 1, m * m - 1, m * m - m]])
        else: quads = quads[keep.ravel()[quads].any(1)]
        mesh = bpy.data.meshes.new(name)
        mesh.vertices.add(len(verts))
        mesh.vertices.foreach_set("co", verts.astype(np.float32).ravel())
        mesh.loops.add(quads.size)
        mesh.loops.foreach_set("vertex_index", quads.astype(np.int32).ravel())
        mesh.polygons.add(len(quads))
        mesh.polygons.foreach_set("loop_start", np.arange(0, quads.size, 4, dtype=np.int32))
        mesh.update(calc_edges=True)
        mesh.polygons.foreach_set("use_smooth", np.ones(len(quads), bool))
        mesh.materials.append(mat)
        o = bpy.data.objects.new(name, mesh)
        scene.collection.objects.link(o)
        made.append(o)
    # Seen from downhill (-y), 0.62 m off.
    t, up = math.radians(tilt), math.radians(ABOVE)
    from mathutils import Vector
    at = Vector((0, -math.cos(up) * math.cos(t) - math.sin(up) * math.sin(t), -math.cos(up) * math.sin(t) + math.sin(up) * math.cos(t))) * 0.62
    cam.location = at
    cam.rotation_euler = (-at).to_track_quat("-Z", "Y").to_euler()
    scene.render.filepath = "%s_%s.exr" % (PREFIX, name)
    bpy.ops.render.render(write_still=True)
    for o in made: bpy.data.objects.remove(o)
print("SKIN done")
