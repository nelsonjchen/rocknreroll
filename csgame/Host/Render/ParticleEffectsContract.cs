// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// The shipped effects' own settings, over seconds of play: glows that must
/// never go out, the angels' ring, restarts, and speeds. Every check runs, so one
/// log lists all that fail.
public partial class ParticleEffectsContract : Node
{
    int checks, failures;
    Rid scenario;

    void Check(bool ok, string what)
    {
        checks++;
        if (ok) return;
        failures++;
        GD.Print($"[particle-effects] FAIL {what}");
    }

    static void Step(float dt, params ParticleBridge[] bridges)
    {
        U.PlayerLoop.deltaTime = U.PlayerLoop.unscaledDeltaTime = dt;
        foreach (var bridge in bridges) bridge.PreparePlayback();
        foreach (var bridge in bridges) bridge.Flush(1);
    }

    static U.ParticleSystem Make(string name, float duration, float lifetime, int max, float rate = 0, bool loop = true, string source = null, U.Transform parent = null)
    {
        var go = new U.GameObject(name);
        if (parent != null) go.transform.SetParent(parent, false);
        var system = go.AddComponent<U.ParticleSystem>();
        go.AddComponent<U.ParticleSystemRenderer>();
        var main = system.main;
        main.duration = duration; main.loop = loop; main.startLifetime = lifetime; main.startSpeed = 0; main.maxParticles = max;
        var emission = system.emission;
        emission.rateOverTime = rate;
        if (source != null) system.source = JsonDocument.Parse(source).RootElement.Clone();
        return system;
    }

    static U.ParticleSystem.Particle[] Live(U.ParticleSystem system)
    {
        var particles = new U.ParticleSystem.Particle[system.particleCount];
        system.GetParticles(particles);
        return particles;
    }

    static string Burst(float time, int count, int cycles, float interval) => FormattableString.Invariant(
        $$$"""{"EmissionModule":{"m_Bursts":[{"time":{{{time}}},"countCurve":{"scalar":{{{count}}}},"cycleCount":{{{cycles}}},"repeatInterval":{{{interval}}}}]}}""");

    public override void _Ready()
    {
        scenario = RenderingServer.ScenarioCreate();
        try
        {
            EndlessBursts();
            CustomSpace();
            LoadedSpace();
            BirthRates();
            Reactivation();
            LeftoverSplashes();
            SpeedModifier();
            SplashAim();
            Tumbling();
            GD.Print($"[particle-effects] {checks} checks, {failures} failed");
            if (failures == 0) GD.Print($"PARTICLE_EFFECTS_CONTRACT_PASS {checks}");
            GetTree().Quit(failures == 0 ? 0 : 1);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { RenderingServer.FreeRid(scenario); }
    }

    // The combo confetti's corners, as Unity 2018.1.9f2's own routine turned them
    // (half sides 1 and 2, turned .5, .9 and .3 radians about X, Y and Z).
    void Tumbling()
    {
        var basis = ParticleBridge.TumblingBasis(new U.Vector3(.5f, .9f, .3f) * U.Mathf.Rad2Deg, new U.Vector3(2, 4, 1));
        foreach (var (x, y, expected) in new[] { (-.5f, .5f, new Vector3(.602f, 1.936f, -.943f)), (.5f, .5f, new Vector3(1.568f, 1.417f, .73f)), (.5f, -.5f, new Vector3(-.602f, -1.936f, .943f)) })
            Check(basis * new Vector3(x, y, 0) is var seen && (seen - expected).Length() < .002f, $"a tumbling piece's corner {x},{y} is {seen}, not {expected}");
    }

    // A burst with no cycle count repeats without end: the Prince's antenna shine,
    // the HUD glow, lamps and the nose bubble hold one particle that lives as long
    // as the loop, and get the next one as soon as it dies.
    void EndlessBursts()
    {
        foreach (var (name, length) in new[] { ("Ef_Highlight", 5f), ("Ef_Snotbubble", 1.5f), ("Ef_Angel", 3f), ("Ef_Shoot", 10f) })
            foreach (var fps in new[] { 30, 60, 120, 0 })
            {
                var jitter = new Random(7);
                var system = Make(name, length, length, 1, source: Burst(0, 1, 0, .01f));
                system.Play(false);
                using var bridge = new ParticleBridge(system, scenario);
                int dark = 0;
                for (float t = 0; t < 40;)
                {
                    float dt = fps > 0 ? 1f / fps : (.6f + .8f * (float)jitter.NextDouble()) / 60;
                    Step(dt, bridge);
                    t += dt;
                    if (system.particleCount != 1) dark++;
                }
                Check(dark == 0, $"{name} at {(fps > 0 ? fps : "uneven 60")} fps never goes out ({dark} dark frames in 40 s)");
            }
        // It ends with the loop's active time, and counted bursts keep their count.
        var once = Make("finite", 1, .05f, 4, loop: false, source: Burst(0, 1, 0, .1f));
        once.Play(false);
        using var onceBridge = new ParticleBridge(once, scenario);
        int births = 0;
        for (int i = 0; i < 90; i++) { int before = once.particleCount; Step(1f / 60, onceBridge); if (once.particleCount > before) births++; }
        Check(births == 10, $"An endless burst stops with a system that does not loop ({births} births, 10 expected)");
        var counted = Make("RainSplash", 1, 10, 100, source: Burst(0, 2, 5, .01f));
        counted.Play(false);
        using var countedBridge = new ParticleBridge(counted, scenario);
        for (int i = 0; i < 30; i++) Step(1f / 60, countedBridge);
        Check(counted.particleCount == 10, $"A burst of five cycles still fires five times ({counted.particleCount} particles, 10 expected)");
    }

    // The angels of a big katamari: the star emitters ride the turning Parent, but
    // their simulation space is the still Center beside it.
    (U.GameObject Root, U.Transform Center, U.Transform Spin, U.ParticleSystem Angel, U.ParticleSystem Trail) Angels(float angelLife)
    {
        var root = new U.GameObject("PrefabAngel");
        root.transform.position = new U.Vector3(3, 4, 5);
        root.transform.localScale = U.Vector3.one * 2;
        U.Transform Child(string name, U.Transform parent) { var t = new U.GameObject(name).transform; t.SetParent(parent, false); return t; }
        var center = Child("Center", root.transform);
        var spin = Child("Parent", root.transform);
        var arm = Child("A1", spin);
        arm.localPosition = new U.Vector3(1, 0, 0);
        var angel = Make("Ef_Angel1", 5, angelLife, 1, parent: arm,
            source: """{"EmissionModule":{"m_Bursts":[]},"SubModule":{"enabled":true,"subEmitters":[{"type":0,"properties":0}]}}""");
        var trail = Make("Ef_Angel_trail", 1, 1, 1000, rate: 10, parent: angel.transform, source: """{"EmissionModule":{"m_Bursts":[]}}""");
        foreach (var system in new[] { angel, trail }) { var main = system.main; main.scalingMode = U.ParticleSystemScalingMode.Hierarchy; }
        var space = trail.main;
        space.simulationSpace = U.ParticleSystemSimulationSpace.Custom;
        space.customSimulationSpace = center;
        angel.m_SubEmitters = new[] { new U.ParticleSystem.SubEmitterBinding { emitter = trail, type = 0, properties = 0 } };
        return (root, center, spin, angel, trail);
    }

    void CustomSpace()
    {
        var (root, center, spin, angel, trail) = Angels(1000);
        using var trailBridge = new ParticleBridge(trail, scenario);
        using var angelBridge = new ParticleBridge(angel, scenario);
        angel.Play(false); trail.Play(false);
        angel.Emit(1);
        for (int i = 1; i <= 120; i++)
        {
            spin.localRotation = U.Quaternion.Euler(0, i * 6, 0);
            Step(1f / 60, angelBridge, trailBridge);
        }
        U.Vector3[] Drawn() => Live(trail).Select(p => trailBridge.SimulationTransform().MultiplyPoint3x4(p.position)).ToArray();
        var drawn = Drawn();
        var angles = drawn.Select(p => (int)MathF.Round(MathF.Atan2(p.z - 5, p.x - 3) * U.Mathf.Rad2Deg)).Distinct().Count();
        Check(drawn.Length is 9 or 10 && angles == drawn.Length, $"An angel leaves its stars round the ring ({drawn.Length} stars at {angles} angles)");
        Check(drawn.All(p => Math.Abs((p - root.transform.position).magnitude - 2) < .001f), "Every star lies on the angels' circle, at the katamari's scale");
        root.transform.position += new U.Vector3(10, 0, 0);
        var moved = Drawn();
        Check(moved.Zip(drawn).All(pair => (pair.First - pair.Second - new U.Vector3(10, 0, 0)).sqrMagnitude < 1e-5f), "The ring follows the katamari");
        var copy = U.Object.Instantiate(root);
        var copied = copy.GetComponentsInChildren<U.ParticleSystem>().First(s => s.name == "Ef_Angel_trail");
        Check(copied.main.customSimulationSpace == copy.transform.GetChild(0) && copied.main.customSimulationSpace != center, "A copied effect uses its own Center");

        // Speed and shape go through the emitter's own turn and scale, once.
        var emitter = Make("shaped", 1, 100, 4, source: """{"ShapeModule":{"enabled":true,"type":0,"radius":{"value":0,"mode":0},"m_Position":{"x":0,"y":0,"z":2}},"ForceModule":{"enabled":false}}""");
        var space = new U.GameObject("space").transform;
        space.position = new U.Vector3(0, 7, 0); space.localScale = U.Vector3.one * 4;
        emitter.transform.position = new U.Vector3(1, 0, 0); emitter.transform.rotation = U.Quaternion.Euler(0, 90, 0);
        var settings = emitter.main;
        settings.simulationSpace = U.ParticleSystemSimulationSpace.Custom; settings.customSimulationSpace = space; settings.scalingMode = U.ParticleSystemScalingMode.Hierarchy;
        using var shaped = new ParticleBridge(emitter, scenario);
        emitter.Emit(1);
        var born = shaped.SimulationTransform().MultiplyPoint3x4(Live(emitter)[0].position);
        Check((born - new U.Vector3(3, 0, 0)).magnitude < .001f, $"A shape places births by the emitter, not by the space ({born})");
        U.Object.DestroyImmediate(space.gameObject);
        Step(1f / 60, shaped);
        Check(emitter.particleCount == 1, "A space that is gone leaves the emitter's own");
    }

    // The shipped data names the space by object: the loader must hand it on.
    void LoadedSpace()
    {
        using var file = JsonDocument.Parse("""{"externals":[],"objects":[]}""");
        var context = new LoadContext(new SerializedFileData("effects", "", file), false);
        var center = new U.GameObject("Center").transform;
        context.Objects[7] = center;
        U.ParticleSystem Load(int space)
        {
            var system = Make("Ef_Angel_trail", 1, 1, 10);
            using var data = JsonDocument.Parse($$$"""{"lengthInSec":1,"simulationSpeed":1,"looping":true,"scalingMode":0,"moveWithTransform":{{{space}}},"moveWithCustomTransform":{"m_FileID":0,"m_PathID":7}}""");
            ParticleLoader.Fill(system, data.RootElement, new UnityLoader(null), context);
            return system;
        }
        var trail = Load(2);
        Check(trail.main.simulationSpace == U.ParticleSystemSimulationSpace.Custom && trail.main.customSimulationSpace == center, "A loaded effect gets the space its data names");
        trail.transform.position = new U.Vector3(9, 0, 0);
        center.position = new U.Vector3(0, 5, 0);
        using var bridge = new ParticleBridge(trail, scenario);
        Check((bridge.SimulationTransform().MultiplyPoint3x4(U.Vector3.zero) - center.position).magnitude < .001f, "Its particles are held by that space");
        Check(Load(0).main.customSimulationSpace == null, "A Local effect ignores a space its data still names");
    }

    // The angels live for 300000 s; a single-precision remaining life moves in
    // steps of 1/32 s there, or not at all.
    void BirthRates()
    {
        foreach (int fps in new[] { 30, 60, 120, 240 })
        {
            var (_, _, _, angel, trail) = Angels(300000);
            var life = trail.main;
            life.startLifetime = 100;
            using var trailBridge = new ParticleBridge(trail, scenario);
            using var angelBridge = new ParticleBridge(angel, scenario);
            angel.Play(false); trail.Play(false);
            angel.Emit(1);
            for (int i = 0; i < 10 * fps; i++) Step(1f / fps, angelBridge, trailBridge);
            Check(trail.particleCount is >= 99 and <= 101, $"An angel drops 10 stars a second at {fps} fps ({trail.particleCount} in 10 s)");
        }
    }

    // Switching an object off clears its effects; switching it on starts the ones
    // that play on awake from the beginning (measured in Unity 2018.1.9f2).
    void Reactivation()
    {
        var hop = Make("mainmenuUI_particle", 5, 1, 1000, rate: 10, loop: false, source: Burst(0, 3, 1, .01f));
        using var bridge = new ParticleBridge(hop, scenario);
        hop.Play(false);
        for (int i = 0; i < 180; i++) Step(1f / 60, bridge);
        Check(hop.particleCount > 0, "The effect plays before it is switched off");
        hop.gameObject.SetActive(false);
        Check(hop.particleCount == 0 && !hop.isPlaying && !hop.IsAlive(false), "Switching an effect off clears and stops it");
        hop.gameObject.SetActive(true);
        Check(hop.time == 0 && hop.isPlaying && hop.particleCount == 0, "Switching it on again starts it from the beginning");
        Step(1f / 60, bridge);
        Check(hop.particleCount == 3, $"Its opening burst fires again ({hop.particleCount} particles, 3 expected)");
        for (int i = 0; i < 285; i++) Step(1f / 60, bridge);
        Check(hop.particleCount >= 9 && hop.isPlaying, $"It then plays its whole length ({hop.particleCount} particles after 4.8 s)");

        var silent = Make("silent", 5, 1, 10, rate: 10);
        var main = silent.main; main.playOnAwake = false;
        using var silentBridge = new ParticleBridge(silent, scenario);
        silent.Play(false);
        Step(.5f, silentBridge);
        silent.gameObject.SetActive(false); silent.gameObject.SetActive(true);
        Step(.5f, silentBridge);
        Check(!silent.isPlaying && silent.particleCount == 0, "An effect that does not play on awake stays off");
    }

    // Raindrops order their splashes for the next step. Splashes still to come must not
    // carry over when the rain is switched off and on.
    void LeftoverSplashes()
    {
        var splash = Make("RainSplash", 1, 1, 100, source: Burst(.2f, 3, 1, .01f));
        var rain = Make("Rain", 1, 1, 10, source: """{"EmissionModule":{"m_Bursts":[]},"SubModule":{"enabled":true,"subEmitters":[{"type":1,"properties":0}]}}""");
        rain.m_SubEmitters = new[] { new U.ParticleSystem.SubEmitterBinding { emitter = splash, type = 1, properties = 0 } };
        using var splashBridge = new ParticleBridge(splash, scenario);
        using var rainBridge = new ParticleBridge(rain, scenario);
        splash.Play(false);
        void Run(int frames) { for (int i = 0; i < frames; i++) Step(1f / 60, splashBridge); }
        Run(2);
        splashBridge.Schedule(U.Vector3.zero, U.Vector3.up);
        Run(1);
        Check(splash.particleCount == 3, $"A raindrop's splash comes at once, whatever its burst's time ({splash.particleCount} particles, 3 expected)");
        splashBridge.Schedule(U.Vector3.zero, U.Vector3.up);
        splash.gameObject.SetActive(false); splash.gameObject.SetActive(true);
        int late = 0;
        for (int i = 0; i < 60; i++) { Run(1); late = Math.Max(late, splash.particleCount); }
        Check(splash.isPlaying && late == 0, $"No splash is left over from before a restart ({late} particles)");
    }

    // The credits' star field: 500 stars drift along x at 1 to 12, each slowed to
    // between a tenth and the whole of that.
    void SpeedModifier()
    {
        var stars = Make("pre_starParticle (1)", 1, 1000, 500, source: """
            {"EmissionModule":{"m_Bursts":[]},"VelocityModule":{"enabled":true,"inWorldSpace":false,
             "x":{"minMaxState":3,"minScalar":12,"scalar":1},"y":{"minMaxState":3,"minScalar":0,"scalar":0},"z":{"minMaxState":3,"minScalar":0,"scalar":0},
             "speedModifier":{"minMaxState":3,"minScalar":0.1,"scalar":1}}}
            """);
        using var bridge = new ParticleBridge(stars, scenario);
        stars.Emit(500);
        for (int i = 0; i < 60; i++) Step(1f / 60, bridge);
        var drift = Live(stars).Select(p => p.position.x).ToArray();
        float mean = drift.Average();
        Check(drift.Length == 500 && drift.All(x => x is > .09f and < 12.01f), "Every star drifts within the authored speeds");
        Check(drift.Count(x => x < 1) > 20 && mean is > 3 and < 4.2f, $"The stars are slowed, each by its own share (mean {mean:0.00} a second, 3.6 expected; slowest {drift.Min():0.00})");

        // Which stars draw trails (stream 8, see ParticleTrails) must not depend on their speed.
        var even = Make("even", 1, 1000, 500, source: """
            {"EmissionModule":{"m_Bursts":[]},"VelocityModule":{"enabled":true,"inWorldSpace":false,
             "x":{"scalar":1},"y":{"scalar":0},"z":{"scalar":0},"speedModifier":{"minMaxState":3,"minScalar":0,"scalar":1}}}
            """);
        using var evenBridge = new ParticleBridge(even, scenario);
        even.Emit(500);
        for (int i = 0; i < 60; i++) Step(1f / 60, evenBridge);
        float trailed = Live(even).Where(p => ParticleBridge.ParticleRandom(p.randomSeed, 8) <= .5f).Average(p => p.position.x);
        Check(trailed is > .4f and < .6f, $"The half that would draw trails is as fast as the rest (mean {trailed:0.00}, 0.50 expected)");
    }

    // Game Over's rain: a drop falls 300 a second and dies on the road. Its
    // splash is a sub-emitter that Unity aims along the drop's velocity after
    // the bounce, so it goes up, from where the bounce carried the drop.
    void SplashAim()
    {
        U.Physics.backend ??= new KatamariReroll.HostPhysics.QueryWorld();
        var road = new U.GameObject("road");
        road.transform.position = new U.Vector3(0, -1, 0);
        road.AddComponent<U.BoxCollider>().size = new U.Vector3(20, 2, 20);
        var rain = Make("Rain_front", 1, 5, 10, source: """
            {"EmissionModule":{"m_Bursts":[]},
             "CollisionModule":{"enabled":true,"type":1,"collisionMode":0,"colliderForce":0,"radiusScale":0.01,"m_Bounce":{"scalar":1},"m_Dampen":{"scalar":0},"m_EnergyLossOnCollision":{"scalar":1}},
             "SubModule":{"enabled":true,"subEmitters":[{"type":1,"properties":0}]}}
            """);
        rain.transform.SetPositionAndRotation(new U.Vector3(0, 3, 0), U.Quaternion.Euler(90, 0, 0));
        var fall = rain.main; fall.startSpeed = 300;
        var splash = Make("RainSplash", 1, 5, 10, source: Burst(0, 2, 5, .01f), parent: rain.transform);
        splash.transform.localRotation = U.Quaternion.Euler(180, 0, 0);
        var spray = splash.main; spray.startSpeed = -60;
        rain.m_SubEmitters = new[] { new U.ParticleSystem.SubEmitterBinding { emitter = splash, type = 1, properties = 0 } };
        using var splashBridge = new ParticleBridge(splash, scenario);
        using var rainBridge = new ParticleBridge(rain, scenario);
        rain.Play(false); splash.Play(false);
        rain.Emit(1);
        Step(1f / 60, rainBridge, splashBridge);
        var drops = Live(splash);
        Check(drops.Length == 2, $"A drop that hits the road splashes ({drops.Length} drops, 2 expected)");
        if (drops.Length > 0)
        {
            var simulation = splashBridge.SimulationTransform();
            var velocity = simulation.MultiplyVector(drops[0].velocity);
            Check((velocity - new U.Vector3(0, 60, 0)).magnitude < .01f, $"The splash goes up from the road ({velocity})");
            float height = simulation.MultiplyPoint3x4(drops[0].position).y;
            Check(Math.Abs(height - 3) < .05f, $"It starts where the bounce carried the drop, 2 up, and has flown for this step ({height:0.00} up, 3 expected)");
        }
        for (int i = 0; i < 6; i++) Step(1f / 60, rainBridge, splashBridge);
        Check(splash.particleCount == 2, $"A collision fires the first burst once, whatever its cycles ({splash.particleCount} drops, 2 expected)");
        U.Object.DestroyImmediate(road);
    }
}
