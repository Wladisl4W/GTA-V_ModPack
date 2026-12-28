using System;
using System.IO;
using GTA.Math;
using GTA.Native;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace ModPack.Core
{
    internal static class PluginStorage
    {
        internal static string Paths;
        internal static string CameraPaths() { return Paths; }
    }
}

namespace ModPack.Camera
{
    internal static class Logger
    {
        public static void Info(string text) { }
        public static void Warn(string text) { }
        public static void Error(Exception error, string text) { throw new Exception(text, error); }
    }
}

namespace ModPack.Camera.Services
{
    internal sealed class Prop
    {
        internal int Handle = 1;
        internal bool IsPositionFrozen = true;
        internal Vector3 Position = Vector3.Zero, Rotation = Vector3.Zero;
        internal Prop Model { get { return this; } }
        internal int Hash { get { return 73; } }
        internal bool Exists() { return true; }
    }

    internal static class World
    {
        internal static Prop[] Nearby;
        internal static Prop[] GetNearbyProps(Vector3 position, float radius) { return Nearby; }
    }

    internal static class Utils { internal static long NowMs() { return 1; } }

    // Shadows GTA.Native.Function only in this test assembly. Do not call GTA outside the game.
    internal static class Function
    {
        internal static bool Active;
        internal static int Starts, Saves;
        internal static T Call<T>(Hash hash, int handle)
        {
            if (hash != Hash.IS_ENTITY_ATTACHED) throw new Exception("Unexpected query " + hash);
            return (T)(object)false;
        }
        internal static T Call<T>(Hash hash)
        {
            if (hash != Hash.IS_REPLAY_RECORDING) throw new Exception("Unexpected query " + hash);
            return (T)(object)Active;
        }
        internal static void Call(Hash hash, params int[] args)
        {
            if (hash == Hash.START_REPLAY_RECORDING && !Active && args.Length == 1 && args[0] == 1) Starts++;
            else if (hash == Hash.STOP_REPLAY_RECORDING && Active && args.Length == 0) { Saves++; Active = false; }
            else throw new Exception("Unexpected native " + hash);
        }
    }

    public static class RockstarClipTests
    {
        // Off-game, Json.NET cannot reflect methods tied to ScriptHookVDotNet.asi.
        // Use the plugin's real vector converter without loading the game host.
        private sealed class OfflineContracts : DefaultContractResolver
        {
            protected override JsonContract CreateContract(Type type)
            {
                if (type == typeof(Vector3))
                    return new JsonObjectContract(type) { Converter = new Vector3JsonConverter() };
                return base.CreateContract(type);
            }
        }

        private static void Check(bool success, string message)
        {
            if (!success) throw new Exception(message);
        }

        private static void CheckRotation()
        {
            var prop = new Prop { Rotation = new Vector3(0, 0, 179) };
            var loose = new Prop { Handle = 2, IsPositionFrozen = false };
            World.Nearby = new[] { prop, loose };
            var sync = new RotatingPropSync();
            sync.Render(Vector3.Zero, 0);
            int calls = 0;
            for (int i = 0; i < 180; ++i)
            {
                for (int j = 0; j < (i == 52 ? 360 : 2 + i % 8); ++j)
                {
                    ++calls;
                    float yaw = prop.Rotation.Z + 1;
                    prop.Rotation = new Vector3(0, 0, yaw >= 180 ? yaw - 360 : yaw);
                    loose.Rotation += new Vector3(0, 0, 1);
                    sync.Render(Vector3.Zero, i);
                    Check(sync.ActiveCount == 1 && (prop.Rotation.Z - 179 - i) % 360 == 0,
                        "one Menyoo step per movie frame including long holds");
                }
            }
            Check(loose.Rotation.Z == calls, "unfrozen objects unaffected");
            prop.Rotation = new Vector3(0, 0, 92);
            sync.Render(Vector3.Zero, 179);
            Check(prop.Rotation.Z == 92, "manual reposition preserved");
            sync.Clear();
            sync.Update(Vector3.Zero, .25f);
            prop.Rotation += new Vector3(0, 0, 1);
            sync.Update(Vector3.Zero, .25f);
            Check(prop.Rotation.Z == 92.25f, "preview follows playback speed");

            var crowded = new Prop[301];
            for (int i = 0; i < 300; ++i) crowded[i] = new Prop { Handle = i + 2 };
            prop.Position = new Vector3(80, 0, 0);
            crowded[300] = prop;
            World.Nearby = crowded;
            sync.Clear();
            sync.Render(Vector3.Zero, 0);
            for (int tick = 0; tick < 10; ++tick)
            {
                prop.Rotation += new Vector3(0, 0, -1);
                sync.Render(Vector3.Zero, 1);
            }
            Check(sync.ActiveCount == 1 && prop.Rotation.Z == 91.25f, "dense scene, reverse rotation");
            sync.Render(new Vector3(830, 0, 0), 2);
            Check(sync.ActiveCount == 0, "discard props outside the new shot");
        }

        private static void CheckWorldClock()
        {
            Check(WorldStepClock.FrameCount(1) == 1 && WorldStepClock.FrameCount(2000) == 120 &&
                WorldStepClock.FrameCount(96250) == 5775 && WorldStepClock.FrameCount(600000) == 36000, "frame counts");
            Check(WorldStepClock.Target(60) == 1000 && WorldStepClock.Target(5775) == 96250, "absolute grid");
            var clock = new WorldStepClock();
            bool rejected = false;
            try { clock.Release(); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "no early acknowledgement");
            clock.Tick(0);
            for (int i = 0; i < 5775; i++)
            {
                Check(clock.Holding && clock.Index == i, "each frame held once");
                double sample = clock.ElapsedMs;
                for (int hold = 0; hold < 3 + i % 43; hold++) clock.Tick(0);
                Check(clock.Index == i && clock.Holding && clock.ElapsedMs == sample, "variable encoder delay");
                clock.Release();
                for (int j = 0; !clock.Holding && j < 80; j++)
                {
                    float scale = clock.NextScale();
                    Check(scale > 0 && scale <= 1f, "safe time scale");
                    double unscaled = 9 + Math.Sin((i * 3 + j) / 17.0);
                    clock.Tick(Math.Max(1 / 3.0, unscaled * scale));
                }
            }
            Check(clock.Holding && Math.Abs(clock.ElapsedMs - 96250) < 0.25, "no accumulated timing error");
            rejected = false;
            try { clock.Tick(0.5); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "simulation cannot advance while held");

            var cuts = WorldStepClock.Cuts(new[] { 2001, 0, 0, 500, 0 }, 160);
            Check(!cuts[120] && cuts[121] && !cuts[122] && !cuts[151], "cut lands on first valid sample");
            Check(!WorldStepClock.Distant(11.99f * 11.99f) && WorldStepClock.Distant(144f) &&
                WorldStepClock.Distant(836f * 836f), "fast travel without an explicit cut");
            var late = new WorldStepClock();
            late.Tick(0);
            late.Release();
            late.Tick(62);
            Check(!late.Holding, "let the pose settle after a streaming stall");
            late.Tick(1 / 3.0);
            late.Tick(1 / 3.0);
            Check(late.Holding && late.Recoveries == 1, "late update accepted");
            for (int i = 1; i < 180; ++i)
            {
                Check(late.Index == i && late.Holding, "no skipped frame after streaming stall");
                double start = late.ElapsedMs;
                late.Release();
                if (i == 2) late.GuardCut();
                for (int j = 0; j < 80 && !late.Holding; ++j)
                {
                    float scale = late.NextScale();
                    if (i == 2 && j < 10) Check(scale <= .12f, "slow first ticks after cut");
                    late.Tick(Math.Max(1 / 3.0, 8 * scale));
                }
                Check(late.ElapsedMs - start > 15.5, "no repeated world frame during recovery");
            }
            Check(Math.Abs(late.ErrorMs) < 0.25, "recovered absolute clock");

            // Recorded GTA timings: a short tick on resume, followed by
            // substantially longer regular ticks. Keep the two estimates apart.
            var paced = new WorldStepClock();
            paced.Tick(0);
            int calls = 0;
            for (int i = 1; i <= 600; i++)
            {
                paced.Release();
                for (int j = 0; j < 20 && !paced.Holding; ++j)
                {
                    double unscaled = (j == 0 ? 5.0 : 12.3) + .4 * Math.Sin(i * .15 + j);
                    paced.Tick(Math.Max(1 / 3.0, unscaled * paced.NextScale()));
                    calls++;
                }
                Check(paced.Holding && paced.Index == i, "adaptive advance");
                Check(Math.Abs(paced.ErrorMs) < .25, "phase during adaptive advance");
                Check(paced.PeakStepMs <= 7 && paced.PeakStepMs >= paced.LastStepMs, "bounded steady step");
            }
            Check(calls <= 5 * 600 + 12, "four steps plus pose tick after estimator warmup");
            paced.Release();
            paced.Tick(paced.NextScale() * 24);
            Check(!paced.Holding && paced.ErrorMs < 0, "a long first tick must leave time for correction");
        }

        private static void CheckAnimationClock()
        {
            var clock = new WorldStepClock();
            clock.Tick(0);
            int calls = 0;
            double previousPose = 0;
            for (int i = 1; i < 5715; ++i)
            {
                clock.Release();
                if (i == 1080 || i == 2160 || i == 2925 || i == 3585 ||
                    i == 4290 || i == 4695 || i == 5205) clock.GuardCut();
                for (int j = 0; !clock.Holding && j < 80; ++j)
                {
                    float scale = clock.NextScale();
                    double unscaled = (j == 0 ? 5.5 : 10.2) + .5 * Math.Sin(.23 * i + j);
                    if (j == 1 && (i == 1134 || i == 1707 || i == 1944)) unscaled = 24;
                    if (i == 2925 && j == 0) unscaled = 130;
                    clock.Tick(Math.Max(1 / 3.0, unscaled * scale));
                    calls++;
                }
                Check(clock.Holding && clock.Steps >= 3, "no premature pause at " + i);
                Check(clock.LastStepMs > 0 && clock.LastStepMs <= 1, "pose publication tick at " + i);
                double pose = clock.ElapsedMs - clock.LastStepMs;
                Check(pose > previousPose && Math.Abs(clock.ErrorMs) < 1, "animation phase at " + i);
                Check(Math.Abs(pose - previousPose - WorldStepClock.Target(1)) < .5,
                    "uneven animation interval at " + i);
                previousPose = pose;
                double elapsed = clock.ElapsedMs;
                for (int j = 0; j < i % 12; ++j) clock.Tick(0);
                Check(clock.ElapsedMs == elapsed && clock.Index == i, "pose held for encoder");
            }
            Check(calls < 6 * 5715, "avoid unnecessary extra ticks");
            Console.WriteLine("Simulated animation sampling: {0:F2} ticks/frame, max phase {1:F3} ms.",
                calls / 5714.0, clock.MaxErrorMs);

            var spike = new WorldStepClock();
            spike.Tick(0);
            spike.Release();
            spike.NextScale();
            spike.Tick(26);
            Check(!spike.Holding, "no large final step on resume");
            for (int j = 0; j < 2; ++j)
            {
                Check(spike.NextScale() <= .011f, "small step after stall");
                spike.Tick(1 / 3.0);
            }
            Check(spike.Holding, "can recover from resume stall");

            var slow = new WorldStepClock();
            slow.Tick(0);
            for (int i = 1; i <= 80; i++)
            {
                slow.Release();
                if (i == 1) slow.GuardCut();
                for (int j = 0; j < 20 && !slow.Holding; ++j)
                    slow.Tick(Math.Max(1 / 3.0, 125 * slow.NextScale()));
                Check(slow.Holding && slow.LastStepMs <= 1, "pose resolves even at 8 fps");
            }
            Check(Math.Abs(slow.ErrorMs) < .5, "slow scene recovered phase");
        }

        private static void CheckLinearSegments()
        {
            var path = new CameraPath();
            path.Positions.AddRange(new[] { Vector3.Zero, new Vector3(10, 0, 0),
                new Vector3(11, 6, 0), new Vector3(850, 0, 0), new Vector3(851, 0, 0) });
            path.Rotations.AddRange(new[] { new Vector3(0, 0, 179), new Vector3(0, 0, -179),
                new Vector3(15, 5, -175), Vector3.Zero, new Vector3(0, 0, 90) });
            path.NodeFovs.AddRange(new[] { 40, 50, 45, 70, 60 });
            path.Durations.AddRange(new[] { 1000, 500, 0, 1000, 500 });
            path.NodeInterpolationModes.AddRange(new[] { 0, 0, 0, 0, 0 });
            for (int i = 0; i < 5; i++)
                path.NodeStopTimings.Add(new LinearStopTiming { EntryPercent = 80, ExitPercent = 100 });
            var cam = StartPath(path);
            Vector3 p, r;
            float fov;
            // Unequal speeds, a turn, a cut and the last hold must not ease linear nodes.
            for (int i = 0; i < 3000; ++i)
            {
                cam.SampleClip(i, out p, out r, out fov);
                if (i < 1000)
                {
                    float t = i / 1000f;
                    Check(Math.Abs(p.X - 10*t) < .00001 && p.Y == 0 &&
                        Math.Abs(r.Z - (179 + 2*t)) < .00002 && Math.Abs(fov - (40 + 10*t)) < .00001,
                        "linear approach " + i);
                }
                else if (i < 1500)
                {
                    float t = (i - 1000) / 500f;
                    Check(Math.Abs(p.X - (10 + t)) < .00001 && Math.Abs(p.Y - 6*t) < .00001 &&
                        Math.Abs(r.X - 15*t) < .00001 && Math.Abs(r.Z - (-179 + 4*t)) < .00002 &&
                        Math.Abs(fov - (50 - 5*t)) < .00001, "linear departure " + i);
                }
                else
                {
                    float t = Math.Min(1, (i - 1500) / 1000f);
                    Check(Math.Abs(p.X - (850 + t)) < .0001 && Math.Abs(r.Z - 90*t) < .00002 &&
                        Math.Abs(fov - (70 - 10*t)) < .00001, "linear to final hold " + i);
                }
            }

            // Preview at quarter speed and full-speed MP4 use the same path.
            path.NodeInterpolationModes[0] = path.NodeInterpolationModes[1] = 3;
            path.NodeStopTimings[0] = new LinearStopTiming { ExitPercent = 10 };
            path.NodeStopTimings[1] = new LinearStopTiming { EntryPercent = 35 };
            cam = StartPath(path);
            Vector3 a, ra;
            float fa;
            cam.SampleClip(800, out a, out ra, out fa);
            path.Durations = path.Durations.ConvertAll(ms => 4 * ms);
            cam = StartPath(path);
            cam.SampleClip(3200, out p, out r, out fov);
            Check((a - p).Length() < .0001f && (ra - r).Length() < .0001f &&
                Math.Abs(fa - fov) < .0001f, "slow preview framing");
            path.Positions[2] = path.Positions[1];
            path.Rotations[2] = path.Rotations[1];
            path.NodeFovs[2] = path.NodeFovs[1];
            path.Durations[2] = 1200;
            cam = StartPath(path);
            for (int i = 240; i <= 360; ++i)
            {
                cam.SampleClip(WorldStepClock.Target(i), out p, out r, out fov);
                Check(p.X == 10 && p.Y == 0 && r.Z == -179 && fov == 50, "drift during hold");
            }
        }

        private static CameraInterpolator StartPath(CameraPath path)
        {
            var cam = new CameraInterpolator();
            cam.SetPath(path.Positions, path.Rotations, path.Durations, path.NodeInterpolationModes,
                path.NodeFovs, path.NodeStopTimings);
            cam.Start();
            return cam;
        }

        private static float StopPosition(CameraInterpolator camera, double time)
        {
            Vector3 p, r;
            float fov;
            camera.SampleClip(time, out p, out r, out fov);
            Check(Math.Abs(p.X - (r.Z - 170)) < .00004 && Math.Abs(p.X - (fov - 20)) < .00004,
                "camera, yaw across 180 degrees and FOV stay in sync at " + time);
            return p.X;
        }

        private static void CheckLinearStop()
        {
            var path = new CameraPath();
            path.Positions.AddRange(new[] { Vector3.Zero, new Vector3(100, 0, 0) });
            path.Rotations.AddRange(new[] { new Vector3(0, 0, 170), new Vector3(0, 0, -90) });
            path.Durations.AddRange(new[] { 1000, 250 });
            path.NodeFovs.AddRange(new[] { 20, 120 });
            path.NodeInterpolationModes.AddRange(new[] { 3, 3 });
            var cam = StartPath(path);
            Check(StopPosition(cam, 1) < .00001 && StopPosition(cam, 999) > 99.99998, "rest at both ends");
            for (int ms = 150; ms <= 850; ms += 5)
                Check(Math.Abs(StopPosition(cam, ms) - (ms - 75) / 8.5) < .00002, "15/70/15 cruise");

            path.NodeStopTimings.Add(new LinearStopTiming { EntryPercent = 85, ExitPercent = 10 });
            path.NodeStopTimings.Add(new LinearStopTiming { EntryPercent = 30, ExitPercent = 70 });
            var json = JsonConvert.SerializeObject(path, new Vector3JsonConverter());
            var copy = JsonConvert.DeserializeObject<CameraPath>(json, new Vector3JsonConverter());
            Check(copy.Version == 3 && copy.GetStopTiming(0).EntryPercent == 85 &&
                copy.GetStopTiming(1).ExitPercent == 70, "timings survive JSON round trip");
            var mixed = CameraPath.Mix(new[] { copy, path }, new Random(7));
            cam = StartPath(mixed);
            mixed.NodeStopTimings[1] = new LinearStopTiming();
            for (int ms = 100; ms <= 700; ms += 5)
                Check(Math.Abs(StopPosition(cam, ms) - (ms - 50) / 8.0) < .00002, "exit A and entry B");
            Check(StopPosition(cam, 50) < 2 && StopPosition(cam, 850) > 96, "short ramps");

            foreach (int percent in new[] { 0, 1, 25, 50, 80, 100 })
            {
                path.NodeStopTimings[0] = new LinearStopTiming { ExitPercent = percent };
                path.NodeStopTimings[1] = new LinearStopTiming { EntryPercent = percent };
                cam = StartPath(path);
                float last = 0;
                for (int ms = 0; ms < 1000; ++ms)
                {
                    float x = StopPosition(cam, ms);
                    Check(x >= last && x <= 100, "monotone stop including overlap");
                    if (percent == 0) Check(Math.Abs(x - .1 * ms) < .00002, "zero ramp");
                    last = x;
                }
                Check(StopPosition(cam, 500) == 50, "symmetric stop");
            }
            path.NodeInterpolationModes[0] = path.NodeInterpolationModes[1] = 1;
            Check(StopPosition(StartPath(path), 250) == 15.625f, "classic stop unchanged");
            path.NodeInterpolationModes[0] = path.NodeInterpolationModes[1] = 0;
            Check(StopPosition(StartPath(path), 250) == 25, "linear ignores stop percentages");

            path.Positions.Add(new Vector3(200, 0, 0));
            path.Rotations.Add(new Vector3(0, 0, 10));
            path.Durations[1] = 1000;
            path.Durations.Add(250);
            path.NodeFovs.Add(70);
            path.NodeInterpolationModes.Add(3);
            path.NodeInterpolationModes[0] = 3;
            path.NodeStopTimings[0] = new LinearStopTiming { ExitPercent = 35 };
            path.NodeStopTimings.Add(new LinearStopTiming { EntryPercent = 20 });
            foreach (int mode in new[] { 0, 1, 2, 3 })
            {
                path.NodeInterpolationModes[1] = mode;
                cam = StartPath(path);
                Vector3 p, r, a, b;
                float fov;
                cam.SampleClip(999, out a, out r, out fov);
                cam.SampleClip(1000, out p, out r, out fov);
                cam.SampleClip(1001, out b, out r, out fov);
                if (mode == 0)
                    Check(Math.Abs(100 - a.X - .1 / .825) < .0001 && Math.Abs(b.X - 100 - .1 / .9) < .0001,
                        "a linear node cannot add an extra ramp between two linear stops");
                else
                    Check(Math.Abs(p.X - 100) < .0001 && Math.Abs(b.X - 2 * p.X + a.X) < .001,
                        "continuous join to mode " + mode);
                cam.SampleClip(2200, out p, out r, out fov);
                Check(p.X == 200 && fov == 70, "new stop holds final node");
            }
        }

        // Check a live render independently of its self-reported frame count.
        // The script logs the final camera returned by GTA after each capture.
        public static void CheckRender(string pathJson, string timing, bool shortTest)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            JObject json = JObject.Parse(File.ReadAllText(pathJson));
            var path = JsonConvert.DeserializeObject<CameraPath>((json["Path"] ?? json).ToString(),
                new Vector3JsonConverter());
            long duration = 0;
            foreach (int d in path.Durations) duration += Math.Max(0, d);
            int count = WorldStepClock.FrameCount(shortTest ? 2000 : duration);
            bool[] cuts = WorldStepClock.Cuts(path.Durations, count);
            var cam = StartPath(path);
            var rows = File.ReadAllLines(timing);
            Check(rows.Length == count + 1, "wrong sample count");
            double previous = -1;
            Vector3 lastPosition = Vector3.Zero;
            bool hasSceneTrace = rows[0].Contains(",settle,");
            int lastStepColumn = Array.IndexOf(rows[0].Split(','), "last_step_ms");
            int peakColumn = Array.IndexOf(rows[0].Split(','), "peak_step_ms");
            var verifiedScenes = new System.Collections.Generic.HashSet<int>();
            if (hasSceneTrace)
            {
                foreach (string line in File.ReadLines(Path.Combine(Path.GetDirectoryName(timing), "capture.log")))
                {
                    if (!line.StartsWith("Scene ")) continue;
                    string[] parts = line.Split(' ');
                    Check(parts[2] == "stable" && long.Parse(parts[4], inv) >= 150 &&
                        int.Parse(parts[6], inv) >= 5 && int.Parse(parts[9], inv) % 2 == 0, "unstable WGC sample");
                    Check(verifiedScenes.Add(int.Parse(parts[1], inv)), "duplicate scene probe");
                }
            }
            float worst = 0;
            for (int i = 0; i < count; ++i)
            {
                string[] cells = rows[i+1].Split(',');
                if (lastStepColumn >= 0 && i > 0)
                {
                    double lastStep = double.Parse(cells[lastStepColumn], inv);
                    Check(int.Parse(cells[9], inv) >= 3 && lastStep > 0 && lastStep <= 1.000001,
                        "animation tail at " + i);
                    if (peakColumn >= 0)
                    {
                        double peak = double.Parse(cells[peakColumn], inv);
                        Check(peak >= lastStep && peak <= double.Parse(cells[2], inv) - previous + .000002,
                            "invalid peak step at " + i);
                    }
                }
                Check(int.Parse(cells[0], inv) == i, "frame order at " + i);
                double target = WorldStepClock.Target(i);
                Check(Math.Abs(double.Parse(cells[1], inv) - target) < .00001, "camera clock at " + i);
                double actual = double.Parse(cells[2], inv);
                Check(actual > previous, "world did not advance at " + i);
                previous = actual;
                Vector3 p, rotation;
                float fov;
                cam.SampleClip(target, out p, out rotation, out fov);
                var measured = new Vector3(float.Parse(cells[6], inv), float.Parse(cells[7], inv), float.Parse(cells[8], inv));
                worst = Math.Max(worst, (measured - p).Length());
                Check(worst < .02f, "camera position at " + i);
                Check((cells[12] == "1") == cuts[i], "cut at " + i);
                if (hasSceneTrace)
                {
                    bool settle = i == 0 || cuts[i] || WorldStepClock.Distant((p - lastPosition).LengthSquared());
                    Check((cells[14] == "1") == settle && verifiedScenes.Remove(i) == settle,
                        "missing or unexpected scene validation at " + i);
                    lastPosition = p;
                }
                Check(Math.Abs(float.Parse(cells[13], inv) - fov) < .05f, "FOV at " + i);
            }
            Check(verifiedScenes.Count == 0, "scene probe outside the clip");
            Console.WriteLine("PASS: {0} camera poses, cuts and FOV samples. Max position deviation {1:F5} m.", count, worst);
        }

        public static void Run(string root)
        {
            CheckRotation();
            CheckWorldClock();
            CheckAnimationClock();
            CheckLinearSegments();
            JsonConvert.DefaultSettings = () => new JsonSerializerSettings { ContractResolver = new OfflineContracts() };
            CheckLinearStop();
            var path = new CameraPath();
            path.Positions.Add(new Vector3(0, 0, 0));
            path.Positions.Add(new Vector3(100, 0, 0));
            path.Rotations.Add(new Vector3(0, 0, 0));
            path.Rotations.Add(new Vector3(10, -5, 90));
            path.NodeFovs.AddRange(new[] { 40, 60 });
            path.Durations.AddRange(new[] { 5000, 0 });
            path.NodeInterpolationModes.AddRange(new[] { 0, 0 });
            var cam = new CameraInterpolator();
            cam.SetPath(path.Positions, path.Rotations, path.Durations, path.NodeInterpolationModes, path.NodeFovs);
            cam.Start();
            Vector3 p, r;
            float fov;
            cam.SampleClip(2500, out p, out r, out fov);
            Check(p.X == 50 && fov == 50, "nominal clock");
            cam.SampleClip(2500 + WorldStepClock.Target(1), out p, out r, out fov);
            float fractional = p.X;
            cam.SampleClip(2516, out p, out r, out fov);
            Check(p.X < fractional, "sub-millisecond sampling");
            cam.SampleClip(2517, out p, out r, out fov);
            Check(p.X > fractional, "sub-millisecond sampling upper bound");
            cam.SampleClip(5000, out p, out r, out fov);
            Check(p.X == 100 && r.Y == -5 && fov == 60, "hold last node even with zero duration");
            cam.UpdateAt(5000, out p, out r, out fov);
            Check(p.X == 0 && fov == 40, "preview still loops");

            var other = new RockstarClip(path, 0);
            other.Update(0, true);
            Function.Active = true;
            Check(!other.Update(1000, true) && other.Error != null, "F1 during fade");
            other.Close();
            Check(Function.Active && Function.Saves == 0 && Function.Starts == 0, "existing recording left alone");
            Function.Active = false;
            var timeout = new RockstarClip(path, 50);
            Check(!timeout.Update(16000, false), "activation timeout");
            timeout.Close();
            var refused = new RockstarClip(path, 0);
            refused.Update(0, true);
            refused.Update(1000, true);
            Check(!refused.Update(4000, true) && refused.Error != null, "recording timeout");
            refused.Close();
            Check(Function.Saves == 0, "no empty save");

            var manual = new RockstarClip(path, 0);
            manual.Update(0, true);
            manual.Update(1000, true);
            Function.Active = true;
            manual.Update(1020, true);
            Function.Active = false;
            Check(!manual.Update(1040, true) && !manual.Complete, "manual stop");
            Function.Active = true;
            manual.Close();
            Check(Function.Active && Function.Saves == 0, "no stop after interrupted take");
            Function.Active = false;

            var cancel = new RockstarClip(path, 0);
            cancel.Update(0, true);
            cancel.Update(1000, true);
            Function.Active = true;
            cancel.Update(1050, true);
            cancel.Close();
            cancel.Close();
            Check(!cancel.Complete && Function.Saves == 1 && !Function.Active, "cleanup once");

            var take = new RockstarClip(path, 0);
            take.Update(1000, false);
            take.Update(2000, true);
            take.Update(2999, true);
            Check(Function.Starts == 3, "warm-up before recorder start");
            take.Update(3000, true);
            Check(take.Update(3400, true) && take.TimeMs == 0, "wait for recorder");
            Function.Active = true;
            take.Update(3500, true);
            Check(take.StartDelayMs == 500 && take.TimeMs == 0, "start at confirmation");
            Check(take.Update(13499, true) && take.TimeMs == 9999, "no early stop");
            Check(!take.Update(13500, true) && take.Complete, "ten seconds");
            take.Close();
            Check(Function.Starts == 4 && Function.Saves == 2 && !Function.Active, "save once");

            string dir = Path.Combine(root, "clips");
            Directory.CreateDirectory(dir);
            ModPack.Core.PluginStorage.Paths = Path.Combine(root, "Paths");
            File.WriteAllText(Path.Combine(dir, "old.clip"), "old");
            var files = new RockstarClipFiles(dir);
            files.WaitForSave(take, 0);
            Check(files.Poll(500) == null, "skip old clip");
            string file = Path.Combine(dir, "Тест.clip");
            File.WriteAllText(file, "");
            Check(files.Poll(1000) == null, "skip empty clip");
            File.WriteAllText(file, "first");
            Check(files.Poll(1500) == null, "first size");
            File.AppendAllText(file, " more");
            Check(files.Poll(2000) == null, "growing clip");
            Check(files.Poll(2500).StartsWith("~g~"), "stable clip");
            string json = File.ReadAllText(Path.Combine(root, "RockstarEditor", "Тест.json"));
            JObject saved = JObject.Parse(json);
            Check((int)saved["DurationMs"] == 10000 && (int)saved["RecorderAckMs"] == 500, "timing metadata");
            Check((int)saved["Path"]["NodeFovs"][1] == 60 && (float)saved["Path"]["Positions"][1]["X"] == 100, "path metadata");
            var missing = new RockstarClipFiles(dir);
            missing.WaitForSave(take, 0);
            Check(missing.Poll(15000).StartsWith("~y~"), "missing clip not confirmed");
            var ambiguous = new RockstarClipFiles(dir);
            ambiguous.WaitForSave(take, 0);
            File.WriteAllText(Path.Combine(dir, "a.clip"), "a");
            File.WriteAllText(Path.Combine(dir, "b.clip"), "b");
            Check(ambiguous.Poll(500).StartsWith("~y~"), "ambiguous take not linked");
        }
    }
}
