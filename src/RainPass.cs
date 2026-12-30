using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace CanopyRain
{
    // Runs on the cockpit camera after its transparent objects, so the world and the cockpit (glass included) are
    // already drawn: draws the simulated drops into their water map, copies the frame (with blurred levels, for what
    // the drops see) and draws the canopy's glass meshes again with the rain shader, depth-tested against the cockpit
    // so the frame and pillars cover the water.
    internal sealed class RainPass : GraphPass
    {
        internal struct Glass
        {
            public Renderer Renderer;
            public Mesh Mesh;
            public UnitPart Part;       // what it is built into
            public int[] Submeshes;     // the glass ones: a mesh can hold paint or a whole cockpit besides
        }

        internal Material Material;
        internal RainSim Sim, Level;            // the water on the glass; that on glass lying nearly level, or none
        internal Wipers Wipers;
        internal readonly List<Glass> Panes = new List<Glass>(8);
        // Those of them on the aircraft now: a door can be taken off with its window. Drawing a part by hand, as here, draws
        // it whether its object is switched on or not. A part whose renderer alone is off still counts: the game hides the
        // outer glass that way in cockpit view. When every one is switched off they all count, as there is nothing else to go by.
        internal readonly List<Glass> Fitted = new List<Glass>(8);

        // Whether that is another set than before.
        internal bool Fit()
        {
            int on = 0;
            foreach (Glass g in Panes) if (On(g)) on++;
            int n = 0;
            bool same = true;
            foreach (Glass g in Panes)
            {
                if (g.Renderer == null || on > 0 && !On(g)) continue;
                if (same && (n >= Fitted.Count || Fitted[n].Renderer != g.Renderer || Fitted[n].Submeshes != g.Submeshes)) same = false;
                n++;
            }
            if (same && n == Fitted.Count) return false;
            Fitted.Clear();
            foreach (Glass g in Panes) if (g.Renderer != null && (on == 0 || On(g))) Fitted.Add(g);
            return true;
        }

        private bool Close(Vector3 eye)
        {
            foreach (Glass g in Fitted) if (g.Renderer != null && g.Renderer.bounds.SqrDistance(eye) < 3f * 3f) return true;
            return false;
        }

        private static bool On(Glass g) => g.Renderer != null && g.Renderer.gameObject.activeInHierarchy && (g.Part == null || !g.Part.IsDetached());     // or shot away with its part

        // A built-in canopy shape round the pilot (aircraft space), for aircraft whose glass cannot be found.
        internal Mesh Dome;
        internal Matrix4x4 DomeMatrix;
        // Or the window before a drone's camera, that far from it (m): nothing is ever in front of it.
        internal bool Lens;
        internal float LensAway;
        internal readonly GlassEdges Edges = new GlassEdges();       // where the glass ends, for the ice
        internal Transform Aircraft;

        private static readonly int SceneId = Shader.PropertyToID("_RainScene");
        private static readonly int ScreenId = Shader.PropertyToID("_RainScreen");
        private static readonly int FromOutId = Shader.PropertyToID("_RainFromOut");
        private const int RainPassIndex = 0, CopyPassIndex = 1, OutsidePassIndex = 34;
        // Seen from outside, on the world camera: the same water on the glass that shows there.
        private readonly bool outside;

        internal RainPass(bool outside = false) : base(outside ? "Canopy rain, outside" : "Canopy rain", RenderPassEvent.AfterRenderingTransparents) => this.outside = outside;

        protected override void Draw(CommandBuffer cmd, in Frame f)
        {
            if (Material == null || (Fitted.Count == 0 && Dome == null)) return;
            Camera cam = f.Camera;
            RenderTextureDescriptor desc = f.Descriptor;
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;
            desc.useMipMap = true;
            desc.autoGenerateMips = false;
            Vector4 screen = new Vector4(desc.width, desc.height, 1f / desc.width, 1f / desc.height);
            if (outside) { desc.width = Mathf.Max(desc.width / 2, 1); desc.height = Mathf.Max(desc.height / 2, 1); }     // the glass is a small part of that picture
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)) desc.colorFormat = RenderTextureFormat.ARGBHalf;

            Edges.Draw(cmd, Material, Fitted, Dome, Aircraft);
            // The simulated drops, into their water map.
            Sim?.Draw(cmd, Material);
            Level?.Draw(cmd, Material);
            Wipers?.Draw(cmd, Material);

            cmd.GetTemporaryRT(SceneId, desc, FilterMode.Trilinear);
            cmd.Blit(f.Color, SceneId, Material, CopyPassIndex);
            cmd.GenerateMips(SceneId);
            cmd.SetGlobalVector(ScreenId, screen);
            cmd.SetGlobalFloat(FromOutId, outside ? (Close(cam.transform.position) ? 2f : 4f) : 0f);

            cmd.SetRenderTarget(f.Color, f.Depth);
            cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
            for (int i = 0; i < Fitted.Count; i++)
            {
                Glass g = Fitted[i];
                if (g.Renderer == null || outside && (!g.Renderer.enabled || g.Renderer.forceRenderingOff || !g.Renderer.isVisible)) continue;
                foreach (int s in g.Submeshes) cmd.DrawRenderer(g.Renderer, Material, s, outside ? OutsidePassIndex : RainPassIndex);
            }
            if (Dome != null && Lens)
            {
                Matrix4x4 close = cam.projectionMatrix;                       // the same view, with its near end right before the window
                float near = LensAway * 0.9f, far = 1000f;
                close.m22 = -(far + near) / (far - near);
                close.m23 = -2f * far * near / (far - near);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, close);
            }
            if (Dome != null) cmd.DrawMesh(Dome, DomeMatrix, Material, 0, RainPassIndex);
            if (Lens) cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
            cmd.ReleaseTemporaryRT(SceneId);
        }
    }

    // Runs on the main (world) camera after its transparent objects: the rain in the air, drawn before the cockpit
    // (so it shows only through the glass): drops or flakes in three nested boxes round the camera, and the water off roofs and aircraft.
    internal sealed class WorldRainPass : GraphPass
    {
        internal Material Material;
        private static readonly float[] Sizes = { 8f, 24f, 72f };    // the boxes the rain repeats in, near, mid, far: 72 m is a multiple of both
        internal RainShelter Shelter;
        internal Drips Drips;             // off aircraft (passes "Drips" and "Hanging")
        internal Vector3 Moves;           // the camera's own motion (m/s)
        internal float Shutter, DripScale;
        internal Vector4 Run;             // strength, time, wind
        internal Vector4 Fall;            // the way the rain falls (m/s)
        internal bool Any;
        // The light way: flat streaks (pass 3) in place of round drops (pass 21).
        internal bool Flat;
        internal Vector3 Fallen1;                                 // how far they have fallen, all alike
        internal readonly Vector4[] Streaks = new Vector4[3];     // per box: how many, opacity, least width (pixels), nearest (m)
        internal readonly Vector3[] Fallen = new Vector3[RainPhysics.Speeds];     // how far each class of drops has fallen
        internal readonly Vector4[] Drops = new Vector4[3];      // per layer: how many, least size (mm), opacity, nearest (m)
        internal float Rarer, Scale;                              // how quickly big ones get rare (per mm); drawn so many times their size
        internal float Close, Clock;                              // the same for those close by; the time (s)
        internal bool Snow;                                       // flakes (pass 22) instead of drops
        internal Vector3 Home;                                    // the camera's place in the world, wrapped at 72 m
        internal Vector4 Blow;                                    // wind and lean (m/s), exposure (s)
        private readonly Vector4[] classes = new Vector4[RainPhysics.Speeds];

        private static readonly int ClassId = Shader.PropertyToID("_RainClass");
        private static readonly int DropsId = Shader.PropertyToID("_RainDropMany");
        private static readonly int DropLookId = Shader.PropertyToID("_RainDropLook");
        private static readonly int DropBlowId = Shader.PropertyToID("_RainDropBlow");
        private static readonly int DropSlowId = Shader.PropertyToID("_RainDropSlow");
        private static readonly int DropEyeId = Shader.PropertyToID("_RainDropEye");
        private static readonly int DropSceneId = Shader.PropertyToID("_RainDropScene");
        private static readonly int FlakeEyeId = Shader.PropertyToID("_RainFlakeEye");
        private const int DropPassIndex = 21, FlakePassIndex = 22;
        private static readonly int FallId = Shader.PropertyToID("_RainFall");
        private static readonly int RunId = Shader.PropertyToID("_RainRun");
        private static readonly int EdgeBufId = Shader.PropertyToID("_RainEdgeBuf");
        private static readonly int BoxId = Shader.PropertyToID("_RainBox");
        private static readonly int StreakId = Shader.PropertyToID("_RainStreak");
        private static readonly int EyeId = Shader.PropertyToID("_RainEye");
        private const int StreakPassIndex = 3, RunoffPassIndex = 7;

        internal WorldRainPass() : base("Falling rain", RenderPassEvent.AfterRenderingTransparents, readsDepthTexture: true) { }

        protected override void Draw(CommandBuffer cmd, in Frame f)
        {
            if (Material == null || !Any) return;
            Camera cam = f.Camera;
            Vector3 eye = cam.transform.position;
            cmd.SetRenderTarget(f.Color, f.Depth);
            cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);

            cmd.SetGlobalVector(FallId, Fall);
            bool dripping = Drips != null && Drips.Seen, scene = !Snow && !Flat || dripping;
            cmd.SetGlobalVector(DropEyeId, new Vector4(eye.x, eye.y, eye.z, SystemInfo.graphicsUVStartsAtTop ? 1f : 0f));
            if (scene) TakeScene(cmd, f);
            if (Flat) DrawStreaks(cmd, eye);
            else DrawDrops(cmd, f, eye);

            if (Shelter != null && Shelter.EdgeCount > 0 && Shelter.Buffer != null && Run.x > 0.01f)
            {
                Material.SetBuffer(EdgeBufId, Shelter.Buffer);
                cmd.SetGlobalVector(RunId, Run);
                cmd.DrawProcedural(Matrix4x4.identity, Material, RunoffPassIndex, MeshTopology.Triangles, Shelter.EdgeCount * 18 * 6);
            }

            if (dripping) Drips.Draw(cmd, Material, Moves, Shutter, DripScale);
            if (scene) cmd.ReleaseTemporaryRT(DropSceneId);
        }

        private void DrawStreaks(CommandBuffer cmd, Vector3 eye)
        {
            for (int k = 0; k < Sizes.Length; k++)
            {
                if (Streaks[k].x < 1f) continue;
                float size = Sizes[k];
                Vector3 box = Fallen1 - eye - RotorRain.EyeShift[6];
                cmd.SetGlobalVector(BoxId, new Vector4(Mathf.Repeat(box.x, size), Mathf.Repeat(box.y, size), Mathf.Repeat(box.z, size), size));
                cmd.SetGlobalVector(StreakId, Streaks[k]);
                cmd.SetGlobalVector(EyeId, new Vector4(eye.x, eye.y, eye.z, k * 5.17f));
                cmd.DrawProcedural(Matrix4x4.identity, Material, StreakPassIndex, MeshTopology.Triangles, (int)Streaks[k].x * 6);
            }
        }

        private void TakeScene(CommandBuffer cmd, in Frame f)
        {
            Camera cam = f.Camera;
            // What the drops show: the picture so far, at half size with a blurred level.
            RenderTextureDescriptor desc = f.Descriptor;
            desc.width = Mathf.Max(desc.width / 2, 1);
            desc.height = Mathf.Max(desc.height / 2, 1);
            desc.depthBufferBits = 0;
            desc.msaaSamples = 1;
            desc.useMipMap = true;
            desc.autoGenerateMips = false;
            cmd.GetTemporaryRT(DropSceneId, desc, FilterMode.Trilinear);
            cmd.Blit(f.Color, DropSceneId, Material, 1);
            cmd.GenerateMips(DropSceneId);
            cmd.SetRenderTarget(f.Color, f.Depth);
            cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
        }

        private void DrawDrops(CommandBuffer cmd, in Frame f, Vector3 eye)
        {
            cmd.SetGlobalVector(DropBlowId, Blow);
            cmd.SetGlobalVector(FlakeEyeId, Home);
            cmd.SetGlobalVector(DropSlowId, new Vector4(Close, Clock, Tuned.SnowBrightness, 0f));
            for (int k = Sizes.Length - 1; k >= 0; k--)             // the far ones first
            {
                float size = Sizes[k];
                if (Drops[k].x < 1f) continue;
                for (int c = 0; c < classes.Length; c++)
                {
                    Vector3 box = Fallen[c] - eye - (Snow ? Vector3.zero : RotorRain.EyeShift[c]);
                    classes[c] = new Vector4(Mathf.Repeat(box.x, size), Mathf.Repeat(box.y, size), Mathf.Repeat(box.z, size), Snow ? RainPhysics.SinkOf(c) : RainPhysics.SpeedOf(c));
                }
                cmd.SetGlobalVectorArray(ClassId, classes);
                cmd.SetGlobalVector(DropsId, new Vector4(Drops[k].x, Rarer, Drops[k].y, size));
                cmd.SetGlobalVector(DropLookId, new Vector4(Drops[k].z, Scale, Drops[k].w, k * 5.17f));
                cmd.DrawProcedural(Matrix4x4.identity, Material, Snow ? FlakePassIndex : DropPassIndex, MeshTopology.Triangles, (int)Drops[k].x * 6);
            }
        }
    }
}
