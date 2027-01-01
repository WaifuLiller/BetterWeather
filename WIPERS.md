# Adding windscreen wipers to an aircraft

For makers of aircraft mods. Better Weather can let your wipers clear the rain off the glass, and it can tell your mod how wet
the glass is, so that the wipers start by themselves.

Your mod needs no reference to Better Weather. The two find each other by name, so your aircraft also works without it: the
wipers just have no rain to clear.

| You make | Better Weather does |
|---|---|
| the wiper models | clears the water where the blades pass |
| the movement (script, animation or bones) | lets new drops land behind them |
| two markers on each blade | tells you how wet the glass is |
| a switch and sounds, if you want them | |

## 1. Mark the blades

Better Weather cannot tell which part of your model is a wiper. You show it with empty GameObjects, one set for each blade:

```
CanopyRain wiper L
  inner      at one end of the rubber
  outer      at the other end
```

Better Weather wipes along the straight line between `inner` and `outer`. As the blade swings, that line goes over the glass and
takes the water with it. The visible wiper does nothing to the rain by itself.

- **Names:** the parent's name must start with `CanopyRain wiper`. What follows is up to you, such as `L` and `R`. The children
  must be called exactly `inner` and `outer`, and sit directly under it. (Canopy Rain is the mod's old name.) Give the names
  when you create the objects: a later change of name alone is not noticed.
- **Place:** put the parent on whatever moves the blade, anywhere under the aircraft or one of its parts. The markers must move
  with the rubber.
- **Accuracy:** put both markers on the edge of the rubber that touches the glass, and keep them within about 5 mm of the glass
  for the whole sweep.

## 2. Move the blades

Move them any way you like. Better Weather only looks at where the markers are in each frame, so a blade may swing round a pivot
or be carried by a parallel arm. Move them in `Update` or `LateUpdate`, or with an Animator.

A blade that stands still clears nothing. To stop one from wiping, for instance when it has been shot off, switch its
`CanopyRain wiper` object off.

## 3. Start them when it rains (optional)

Read this number whenever you need it:

```csharp
float wetness = Shader.GetGlobalFloat("_CanopyRainOnGlass");
```

| Value | Meaning |
|---|---|
| 0 | no rain reaches the glass, the aircraft is under a roof, or Better Weather is not installed |
| about 0.5 | a thunderstorm |
| 1 | the most there is |

It says how much is landing on the glass now, melting snow included, not how much water is still lying on it. Starting the wipers
above 0.05 works well.

## Example

A wiper that swings round one pivot, starts in the rain and parks when it is dry:

```csharp
using UnityEngine;

public sealed class SimpleWiper : MonoBehaviour
{
    public Transform Arm;                       // its origin is the pivot; the blade hangs under it
    public Vector3 Axis = Vector3.forward;      // what it turns round, in the arm's own space
    public float Sweep = 70f;                   // degrees
    public float PerMinute = 60f;               // there and back

    private static readonly int Wetness = Shader.PropertyToID("_CanopyRainOnGlass");
    private Quaternion parked;
    private float cycle;                        // 0 parked, 0.5 far end, 1 back again

    // inner and outer: the two ends of the rubber, in the arm's own space.
    public static void AddMarkers(Transform arm, string side, Vector3 inner, Vector3 outer)
    {
        Transform blade = New("CanopyRain wiper " + side, arm, Vector3.zero);
        New("inner", blade, inner);
        New("outer", blade, outer);
    }

    private static Transform New(string name, Transform parent, Vector3 at)
    {
        Transform t = new GameObject(name).transform;
        t.SetParent(parent, false);
        t.localPosition = at;
        return t;
    }

    private void Start() { parked = Arm.localRotation; }

    private void LateUpdate()
    {
        bool wanted = Shader.GetGlobalFloat(Wetness) > 0.05f;
        if (cycle <= 0f && !wanted) return;

        cycle += Time.deltaTime * PerMinute / 60f;
        if (cycle >= 1f) cycle = wanted ? cycle % 1f : 0f;      // dry again: finish the stroke, then park

        float angle = Sweep * 0.5f * (1f - Mathf.Cos(cycle * 2f * Mathf.PI));
        Arm.localRotation = parked * Quaternion.AngleAxis(angle, Axis);
    }
}
```

Call `SimpleWiper.AddMarkers` once for each blade, when you set up the aircraft.

On curved glass a single pivot may lift the blade off or push it through. The
[MH-60L Black Hawk](https://github.com/WaifuLiller/MH-60L-BlackHawk) uses a table of positions instead, worked out on its own
windscreen: see `HeliKit/src/Wipers.cs` there.

## Limits

- At most four blades on an aircraft.
- Only the aircraft you are flying.
- The line between the markers is straight, however much the rubber bends.

## When it does not work

Look in `BepInEx\LogOutput.log` after getting into the aircraft in the game:

- `Wiper on <aircraft>: CanopyRain wiper L.` The blade was found. If it still clears nothing, check that the markers move, and
  that they lie on the glass.
- `CanopyRain wiper L has no "inner" and "outer"...` A child is missing, has another name, or is not directly under the parent.
- Neither line: the parent's name is wrong, or it is not under the aircraft.
