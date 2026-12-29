# Rain under the mod's own storms, path traced: the reference for the rain shafts (shader pass 12). 1 unit = 1 km, y north, z up.
# blender -b --factory-startup -P shafts2.py -- <rain.bin> <out> <view> <light> <samples>
import bpy, sys, math, numpy as np
from mathutils import Vector
a=sys.argv[sys.argv.index("--")+1:]; MAP,OUT,VIEW,LIGHT,SPP=a[0],a[1],a[2],a[3],int(a[4])
W,H=640,360; P=84.62; BASE=1.55; N=512; LEAN=(0.5,0.15)      # km the rain is carried by the time it lands (curved: wind falls behind with height)
rain=np.fromfile(MAP,np.float32).reshape(N,N)
for o in list(bpy.data.objects): bpy.data.objects.remove(o,do_unlink=True)
sc=bpy.context.scene; sc.render.engine='CYCLES'; c=sc.cycles; c.device='CPU'; sc.render.threads_mode='FIXED'; sc.render.threads=int(a[5]) if len(a)>5 else 4
c.samples=SPP; c.use_denoising=True; c.max_bounces=24; c.volume_bounces=24; c.diffuse_bounces=2; c.sample_clamp_indirect=10
sc.render.resolution_x,sc.render.resolution_y=W,H
def mat(name):
    m=bpy.data.materials.new(name); m.use_nodes=True; m.node_tree.nodes.clear(); return m,m.node_tree.nodes,m.node_tree.links
def img(name,v):
    i=bpy.data.images.new(name,N,N,float_buffer=True,alpha=False); i.colorspace_settings.name='Non-Color'; i.pixels.foreach_set(np.stack([v,v,v,np.ones_like(v)],-1).astype(np.float32).ravel()); i.update(); i.pack(); return i
R=img("rain",rain)
# land
bpy.ops.mesh.primitive_plane_add(size=160); m,n,l=mat("land"); d=n.new('ShaderNodeBsdfDiffuse'); d.inputs[0].default_value=(.07,.075,.045,1); o=n.new('ShaderNodeOutputMaterial'); l.new(d.outputs[0],o.inputs[0]); bpy.context.object.data.materials.append(m)
# the cloud: a dark lid where the storms are, holding back the light; a little comes through, less where it is deepest
def blur(v,k):
    f=np.fft.rfft2(v); y=np.fft.fftfreq(N)[:,None]; x=np.fft.rfftfreq(N)[None]; return np.fft.irfft2(f*np.exp(-2*(math.pi*k)**2*(x*x+y*y)),s=v.shape)
lid=np.clip(blur((rain>0.02).astype(float),5)*2.2-.25,0,1); L=img("lid",lid)
bpy.ops.mesh.primitive_plane_add(size=P,location=(0,0,BASE)); m,n,l=mat("lid"); t=n.new('ShaderNodeTexImage'); t.image=L; e=n.new('ShaderNodeEmission'); rm=n.new('ShaderNodeMapRange'); rm.inputs['To Min'].default_value=.30; rm.inputs['To Max'].default_value=.11
tr=n.new('ShaderNodeBsdfTransparent'); mx=n.new('ShaderNodeMixShader'); o=n.new('ShaderNodeOutputMaterial'); l.new(t.outputs[0],rm.inputs[0]); l.new(rm.outputs[0],e.inputs[1]); e.inputs[0].default_value=(.93,.98,1.08,1); l.new(t.outputs[0],mx.inputs[0]); l.new(tr.outputs[0],mx.inputs[1]); l.new(e.outputs[0],mx.inputs[2]); l.new(mx.outputs[0],o.inputs[0]); bpy.context.object.data.materials.append(m)
# sky: brighter at the horizon
w=bpy.data.worlds.new("w"); sc.world=w; w.use_nodes=True; n,l=w.node_tree.nodes,w.node_tree.links; g=n.new('ShaderNodeTexCoord'); s=n.new('ShaderNodeSeparateXYZ'); r=n.new('ShaderNodeValToRGB'); l.new(g.outputs['Generated'],s.inputs[0]); l.new(s.outputs[2],r.inputs[0]); l.new(r.outputs[0],n['Background'].inputs[0])
r.color_ramp.elements[0].color=(.80,.84,.88,1); r.color_ramp.elements[1].color=(.13,.24,.46,1); r.color_ramp.elements[1].position=.8; e=r.color_ramp.elements.new(.18); e.color=(.48,.60,.76,1)
# sun: front = behind the viewer, back = behind the rain, high
az,el={'front':(200,22),'back':(20,22),'high':(120,55)}[LIGHT]; S=bpy.data.lights.new("s",'SUN'); S.energy=3.0*(.75 if el<30 else 1); S.angle=.0093; S.color=(1,.9,.76) if el<30 else (1,.96,.9); so=bpy.data.objects.new("s",S); sc.collection.objects.link(so)
v=Vector((math.sin(math.radians(az))*math.cos(math.radians(el)),math.cos(math.radians(az))*math.cos(math.radians(el)),math.sin(math.radians(el)))); so.rotation_euler=v.to_track_quat('Z','Y').to_euler()
# air
def box(name,x0,x1,y0,y1,z0,z1):
    bpy.ops.mesh.primitive_cube_add(size=1,location=((x0+x1)/2,(y0+y1)/2,(z0+z1)/2)); o=bpy.context.object; o.scale=(x1-x0,y1-y0,z1-z0); bpy.ops.object.transform_apply(location=True,scale=True); return o
hz=box("air",-60,60,-60,60,.001,1.549); m,n,l=mat("air"); q=n.new('ShaderNodeVolumeScatter'); q.inputs['Density'].default_value=.03; q.inputs['Anisotropy'].default_value=.5; o=n.new('ShaderNodeOutputMaterial'); l.new(q.outputs[0],o.inputs['Volume']); hz.data.materials.append(m)
# rain
if VIEW[-3:]!='dry':
    bx=box("rain",-20,24,5,32,.002,1.548); m,n,l=mat("rain"); geo=n.new('ShaderNodeNewGeometry'); s=n.new('ShaderNodeSeparateXYZ'); l.new(geo.outputs['Position'],s.inputs[0])
    def op(k,p,q=None):
        z=n.new('ShaderNodeMath'); z.operation=k
        for i,u in enumerate((p,q)):
            if u is None: continue
            if isinstance(u,(int,float)): z.inputs[i].default_value=u
            else: l.new(u,z.inputs[i])
        return z.outputs[0]
    f=op('SUBTRACT',1,op('DIVIDE',s.outputs[2],BASE)); f2=op('MULTIPLY',f,f)
    x=op('SUBTRACT',s.outputs[0],op('MULTIPLY',f2,LEAN[0])); y=op('SUBTRACT',s.outputs[1],op('MULTIPLY',f2,LEAN[1]))
    uv=n.new('ShaderNodeCombineXYZ'); l.new(op('ADD',op('DIVIDE',x,P),.5),uv.inputs[0]); l.new(op('ADD',op('DIVIDE',y,P),.5),uv.inputs[1]); t=n.new('ShaderNodeTexImage'); t.image=R; l.new(uv.outputs[0],t.inputs[0])
    def noise(k,seed):
        cc=n.new('ShaderNodeCombineXYZ'); l.new(x,cc.inputs[0]); l.new(y,cc.inputs[1]); l.new(op('ADD',op('MULTIPLY',s.outputs[2],.10),seed),cc.inputs[2]); z=n.new('ShaderNodeTexNoise'); z.inputs['Scale'].default_value=k; z.inputs['Detail'].default_value=2; l.new(cc.outputs[0],z.inputs['Vector']); return z.outputs[0]
    # It falls in patches: cores a kilometre or two across with veils between, streaked finer still.
    big,mid,fine=noise(.42,3),noise(1.3,9),noise(5.5,21)
    core=op('POWER',op('MAXIMUM',op('SUBTRACT',op('ADD',op('MULTIPLY',big,1.5),op('MULTIPLY',mid,.9)),.98),0.0),1.6)
    st=op('MULTIPLY',core,op('EXPONENT',op('MULTIPLY',op('SUBTRACT',fine,.5),3.0)))
    edge=op('MULTIPLY',t.outputs[0],t.outputs[0])
    rate=op('MULTIPLY',op('MULTIPLY',edge,60.0),st)            # mm/h
    sig=op('MULTIPLY',op('POWER',op('MAXIMUM',rate,1e-5),.63),.5*.365)          # /km: Marshall-Palmer, the half that is not bent by under a degree
    q=n.new('ShaderNodeVolumeScatter'); q.inputs['Anisotropy'].default_value=.7; l.new(op('MULTIPLY',sig,op('GREATER_THAN',t.outputs[0],.003)),q.inputs['Density']); o=n.new('ShaderNodeOutputMaterial'); l.new(q.outputs[0],o.inputs['Volume']); bx.data.materials.append(m)
E={'ground':((0,1,.03),(0,15,2.6)),'near':((2,6,.03),(6,15,1.6)),'game':((0,2,.9),(0,15,.75)),'side':((-6,7,.9),(6,16,.75)),'air':((-3,-3,1.0),(1,15,.75)),'high':((-4,-6,3.6),(0,14,.4))}[VIEW.replace('dry','')]
cam=bpy.data.objects.new("c",bpy.data.cameras.new("c")); sc.collection.objects.link(cam); cam.data.sensor_fit='VERTICAL'; cam.data.angle=math.radians(50); cam.data.clip_start=1e-3; cam.data.clip_end=500; sc.camera=cam
cam.location=E[0]; cam.rotation_euler=(Vector(E[1])-Vector(E[0])).to_track_quat('-Z','Y').to_euler()
sc.render.image_settings.file_format='OPEN_EXR'; sc.render.image_settings.color_depth='32'; sc.render.filepath=f"{OUT}/{VIEW}_{LIGHT}.exr"; bpy.ops.render.render(write_still=True)
i=bpy.data.images.load(sc.render.filepath); p=np.empty(W*H*4,np.float32); i.pixels.foreach_get(p); p.tofile(f"{OUT}/{VIEW}_{LIGHT}.bin")
b=bpy.data.images.new("o",W,H); p=p.reshape(H,W,4); g=np.clip(p[...,:3]*1.0,0,None); g=np.where(g<=.0031308,g*12.92,1.055*np.clip(g,1e-6,None)**(1/2.4)-.055); p[...,:3]=np.clip(g,0,1); p[...,3]=1; b.pixels.foreach_set(p.ravel()); b.filepath_raw=f"{OUT}/{VIEW}_{LIGHT}.png"; b.file_format='PNG'; b.save(); print("DONE",VIEW,LIGHT)
