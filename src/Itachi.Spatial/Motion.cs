using System.Numerics;
using System.Text.Json;
using Itachi.Core;

namespace Itachi.Spatial;

/// <summary>The moments sound and picture share. Both are made from this one file, so a part is heard on the frame it seats.</summary>
public static class Cue
{
    static readonly JsonElement R = JsonDocument.Parse(File.ReadAllText(Path.Combine(Assets.Root, "cues.json"))).RootElement;
    static float F(string a, string b) => R.GetProperty(a).GetProperty(b).GetSingle(); static float[] L(string a, string b) => [.. R.GetProperty(a).GetProperty(b).EnumerateArray().Select(x => x.GetSingle())];
    public static readonly float[] Cage = L("boot", "cage"), Gimbal = L("boot", "gimbal"), DeepCage = L("deepen", "cage");
    public static readonly float Lens = F("boot", "lens"), Ignite = F("boot", "ignite"), Travel = F("boot", "travel"), Dock = F("boot", "dock"), Unlock = F("deepen", "unlock"), Spin = F("deepen", "spin"), Peak = F("deepen", "peak"), DeepEnd = F("deepen", "end"), RelaxLock = F("relax", "lock"), RelaxEnd = F("relax", "end"), Lock = F("panel", "lock"), Glass = F("panel", "glass"), PanelEnd = F("panel", "end");
}

public static class Assets
{
    public static string Root { get; } = Find();
    static string Find() { for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) { var p = Path.Combine(d.FullName, "assets"); if (File.Exists(Path.Combine(p, "cues.json"))) return p; } throw new FileNotFoundException("The assets folder is missing next to NEURA."); }
}

public static class Mo
{
    public static float Sat(float t) => Math.Clamp(t, 0, 1);
    public static float Ease(float t) { t = Sat(t); return t * t * t * (t * (6 * t - 15) + 10); }
    public static float Out(float t) { t = Sat(t); return 1 - MathF.Pow(1 - t, 4); }
    /// <summary>A heavy part on a rail: it accelerates, arrives at speed and stops dead, because it has met something solid.</summary>
    public static float Seat(float t, float at, float travel) { var u = Sat((t - at + travel) / travel); return u * u * (2.2f - 1.2f * u); }
    /// <summary>What the structure does when a part hits it: a few milliseconds of ringing.</summary>
    public static float Knock(float t, float at, float f = 26, float d = .055f) { var u = t - at; return u < 0 || u > .5f ? 0 : MathF.Exp(-u / d) * MathF.Sin(u * f * MathF.Tau); }
    /// <summary>Smooth spring-like overshoot arrival curve for tactile UI elements.</summary>
    public static float Back(float t, float overshoot = 1.25f) { t = Sat(t); var c3 = overshoot + 1; var u = t - 1; return 1 + c3 * u * u * u + overshoot * u * u; }
    /// <summary>Sweeping specular highlight factor (0..1) moving across a card during entry or refresh.</summary>
    public static float Shimmer(float age, float start, float duration = .75f) { var u = (age - start) / Math.Max(.05f, duration); return u <= 0 || u >= 1 ? 0 : MathF.Sin(u * MathF.PI); }
    /// <summary>Gentle breathing pulse (0..1) for live indicators.</summary>
    public static float Pulse(float t, float freq = 1.2f) => .5f + .5f * MathF.Sin(t * freq * MathF.Tau);
    public static float Mix(float a, float b, float t) => a + (b - a) * t;
}

/// <summary>Follows a target like something with mass. <see cref="Still"/> lets the renderer stop when nothing moves.</summary>
public struct Spring(float v, float speed = 9, float damping = .86f)
{
    public float V = v, To = v, Vel = 0; readonly float _w = speed, _z = damping; public readonly bool Still => MathF.Abs(To - V) < .0015f * Math.Max(1, MathF.Abs(To)) && MathF.Abs(Vel) < .01f * Math.Max(1, MathF.Abs(To));
    public void Step(float dt) { for (int n = Math.Max(1, (int)(dt / .006f)), i = 0; i < n; i++) { var h = dt / n; Vel += (_w * _w * (To - V) - 2 * _z * _w * Vel) * h; V += Vel * h; } if (Still) { V = To; Vel = 0; } }
    public void Jump(float v) { V = To = v; Vel = 0; }
}

public static class Tone
{
    // Dark-red light on obsidian glass by default. Apply() switches accents cleanly without restarting.
    public static Vector4 Ice = new(.97f, .94f, .95f, 1), Mist = new(.86f, .78f, .80f, .88f), Faint = new(.70f, .58f, .61f, .80f), Cyan = new(.82f, .10f, .14f, 1), Ink = new(.96f, .42f, .46f, 1), Crimson = new(1, .16f, .20f, 1), Amber = new(1, .76f, .34f, 1), Good = new(.46f, .92f, .72f, 1), Black = new(.032f, .008f, .012f, 1);
    public static string Current { get; private set; } = "crimson";
    public static void Apply(string? theme)
    {
        Current = (theme ?? "crimson").ToLowerInvariant();
        switch (Current)
        {
            case "amber":
                Cyan = new(.92f, .52f, .08f, 1); Ink = new(1f, .76f, .38f, 1); Crimson = new(1f, .62f, .12f, 1); Black = new(.032f, .018f, .006f, 1); break;
            case "violet":
                Cyan = new(.58f, .16f, .92f, 1); Ink = new(.80f, .56f, 1f, 1); Crimson = new(.76f, .22f, 1f, 1); Black = new(.020f, .008f, .036f, 1); break;
            case "emerald":
                Cyan = new(.06f, .72f, .50f, 1); Ink = new(.45f, .94f, .76f, 1); Crimson = new(.10f, .86f, .60f, 1); Black = new(.006f, .028f, .020f, 1); break;
            case "cobalt":
                Cyan = new(.20f, .46f, .96f, 1); Ink = new(.56f, .78f, 1f, 1); Crimson = new(.26f, .58f, 1f, 1); Black = new(.008f, .016f, .038f, 1); break;
            case "ghost":
                Cyan = new(.78f, .82f, .88f, 1); Ink = new(.95f, .97f, 1f, 1); Crimson = new(1f, .24f, .28f, 1); Black = new(.016f, .018f, .022f, 1); break;
            default:
                Current = "crimson";
                Cyan = new(.82f, .10f, .14f, 1); Ink = new(.96f, .42f, .46f, 1); Crimson = new(1f, .16f, .20f, 1); Black = new(.032f, .008f, .012f, 1); break;
        }
    }
    public static Vector4 Al(this Vector4 c, float a) => c with { W = c.W * a };
}
