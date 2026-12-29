using System;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.Effects.VolumetricClouds;
using UnityEngine;

namespace LocalWeather
{
    // The clouds' shadows, moving with the clouds. The game draws them a few times a second into a picture laid over the ground, which stays where it is in
    // between, on a grid that is fixed to the ground: fine for clouds that hardly move, but ours then jump. Here the picture is carried along on every frame,
    // and its grid goes with the clouds, so that each dot of it keeps seeing the same bit of cloud.
    internal static class Shadows
    {
        internal static bool On;
        internal static ManualLogSource Log;

        private static bool held, drawn, ready, told, failed;
        private static Light lamp;
        private static Vector3 pin;            // where the picture's middle meets the sea, on the clouds' own map
        private static Vector2 place;          // that, for this frame, as the light sees it
        private static Vector4 hole;           // the gap around the camera, as last drawn by the game's full redraw

        internal static void Forget() { held = drawn = ready = false; lamp = null; }

        private static Vector3 Clouds(Vector2 drift) => Datum.originPosition + new Vector3(drift.x, 0f, drift.y);

        private static Vector2 Seen(Light light, Vector3 world) { Vector3 v = light.transform.InverseTransformPoint(world); return new Vector2(v.x, v.y); }

        // The game's place for the picture, moved to ours; the gap around the camera stays put over the ground.
        private static void Move(ref Vector2 offset, ref Vector4 gap, Vector2 size)
        {
            gap.x += (offset.x - place.x) / size.x;
            gap.y += (offset.y - place.y) / size.y;
            offset = place;
            ready = true;
        }

        private static bool Low(VolumetricCloudFeature f, Vector3 toLight) => toLight.y <= f.MinShadowLightY;     // sun on the horizon: one even shade, nothing to move

        private static void Fail(Exception e)
        {
            Forget(); On = false;
            if (!failed) { failed = true; Log?.LogError("cloud shadows left to the game: " + e); }
        }

        [HarmonyPatch(typeof(VolumetricCloudFeature), "DispatchShadow")]
        internal static class Redraw
        {
            private static void Prefix(VolumetricCloudFeature __instance, Light directLight, Vector3 lightDirection, Vector2 advectionOffset, ref Vector2 cookieOffset, Vector2 cookieSize, ref Vector4 shadowCameraHole)
            {
                ready = false;
                if (!On || Low(__instance, lightDirection)) { Forget(); return; }
                try
                {
                    int dots = __instance.qualitySettings.shadowResolution;
                    Vector3 clouds = Clouds(advectionOffset);
                    place = cookieOffset;
                    if (held && lamp == directLight)
                    {
                        // whole dots away from where the clouds have carried it
                        Vector2 dot = cookieSize / dots, was = Seen(directLight, clouds + pin), off = cookieOffset - was;
                        place = was + new Vector2(Mathf.Round(off.x / dot.x) * dot.x, Mathf.Round(off.y / dot.y) * dot.y);
                    }
                    Vector3 sea = directLight.transform.TransformPoint(new Vector3(place.x, place.y, 0f));
                    sea -= lightDirection * ((sea.y - Datum.LocalSeaY) / lightDirection.y);
                    pin = sea - clouds;
                    lamp = directLight; held = drawn = true;
                    Move(ref cookieOffset, ref shadowCameraHole, cookieSize);
                    hole = shadowCameraHole;
                    if (!told)
                    {
                        told = true;
                        Log?.LogInfo($"cloud shadows: {dots} dots over {cookieSize.x / 1000f:0} km ({cookieSize.x / dots:0} m each), redrawn every {__instance.qualitySettings.shadowUpdateInterval:0.00} s; now carried along with the clouds");
                    }
                }
                catch (Exception e) { Fail(e); }
            }
        }

        [HarmonyPatch(typeof(VolumetricCloudFeature), "RefreshShadowCameraHole")]
        internal static class Between
        {
            private static void Prefix(VolumetricCloudFeature __instance, Light directLight, Vector3 lightDirection, Vector2 advectionOffset, ref Vector2 cookieOffset, Vector2 cookieSize, ref Vector4 shadowCameraHole)
            {
                ready = false;
                if (!On || !held || lamp != directLight || Low(__instance, lightDirection)) return;
                try
                {
                    place = Seen(directLight, Clouds(advectionOffset) + pin);
                    Move(ref cookieOffset, ref shadowCameraHole, cookieSize);
                    if (drawn && __instance.lastShadowCameraHole.z > 0f) __instance.lastShadowCameraHole = hole;     // the game noted the gap where it would have been
                    drawn = false;
                }
                catch (Exception e) { Fail(e); }
            }
        }

        [HarmonyPatch(typeof(VolumetricCloudFeature), "ApplyShadowCookie")]
        internal static class Lay
        {
            private static void Prefix(ref Vector2 cookieOffset) { if (ready) cookieOffset = place; ready = false; }
        }
    }
}
