using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;

namespace ModPack.Camera.Services
{
    // Menyoo's relative Snap To Rotation uses real-time script ticks, so GTA's
    // time scale does not slow it. Correct observed rotation steps of static props.
    internal sealed class RotatingPropSync
    {
        private const float Radius = 120f;
        private const int MaxProps = 256;
        private const int RescanMs = 1000;
        private readonly Dictionary<int, Snapshot> _props = new Dictionary<int, Snapshot>();
        private readonly List<int> _invalid = new List<int>();
        private int _scanFrame = -1;
        private Vector3 _scanPosition;
        internal int ActiveCount { get; private set; }
        internal float SampleYaw { get; private set; }
        private long _lastScan;

        private sealed class Snapshot
        {
            public Prop Prop;
            public int Model;
            public Vector3 Position;
            public Vector3 AppliedRotation;
            public int LastFrame;
            public int ProbeTicks;
            public bool Rotating;
        }

        public void Clear()
        {
            _props.Clear();
            _scanFrame = -1;
            _lastScan = 0;
        }

        public void Update(Vector3 cameraPosition, float speed)
        {
            if (speed >= 1f || speed <= 0f) { Clear(); return; }
            long now = Utils.NowMs();
            if (_lastScan == 0 || now - _lastScan >= RescanMs)
            {
                Scan(cameraPosition, -1);
                _lastScan = now;
            }
            Apply(cameraPosition, speed, -1);
        }

        // Relative Menyoo tasks add a fixed angle on each script tick.
        // Let exactly one such increment through per 60 Hz movie sample.
        // Repeated simulation, streaming and encoder ticks hold the same pose.
        internal void Render(Vector3 cameraPosition, int frame)
        {
            if (_scanFrame < 0 || frame - _scanFrame >= 60 ||
                (cameraPosition - _scanPosition).LengthSquared() >= 40f * 40f)
            {
                Scan(cameraPosition, frame);
                _scanFrame = frame;
                _scanPosition = cameraPosition;
            }
            Apply(cameraPosition, 1f, frame);
        }

        private void Apply(Vector3 cameraPosition, float speed, int frame)
        {
            _invalid.Clear();
            ActiveCount = 0;
            SampleYaw = 0f;
            foreach (KeyValuePair<int, Snapshot> entry in _props)
            {
                Snapshot state = entry.Value;
                Prop prop = state.Prop;
                if (prop == null || !prop.Exists() || prop.Model.Hash != state.Model ||
                    !prop.IsPositionFrozen || Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, prop.Handle) ||
                    (prop.Position - state.Position).LengthSquared() > 0.01f ||
                    (prop.Position - cameraPosition).LengthSquared() > Radius * Radius)
                {
                    _invalid.Add(entry.Key);
                    continue;
                }

                Vector3 actual = prop.Rotation;
                float pitchStep = SignedAngle(actual.X - state.AppliedRotation.X);
                float rollStep = SignedAngle(actual.Y - state.AppliedRotation.Y);
                float yawStep = SignedAngle(actual.Z - state.AppliedRotation.Z);
                // Ignore abrupt manual changes instead of pulling the prop back.
                if (Math.Abs(pitchStep) > 12f || Math.Abs(rollStep) > 12f ||
                    Math.Abs(yawStep) > 12f)
                {
                    state.AppliedRotation = actual;
                    state.LastFrame = frame;
                    continue;
                }
                if (Math.Abs(pitchStep) < 0.001f && Math.Abs(rollStep) < 0.001f &&
                    Math.Abs(yawStep) < 0.001f)
                {
                    // Discard static scenery after probing it, then rescan periodically.
                    if (frame >= 0 && !state.Rotating && ++state.ProbeTicks >= 4) _invalid.Add(entry.Key);
                }
                else
                {
                    state.Rotating = true;
                    float fraction = frame < 0 ? speed : (state.LastFrame == frame ? 0f : 1f);
                    state.LastFrame = frame;
                    if (fraction < 1f)
                    {
                        actual.X = state.AppliedRotation.X + pitchStep * fraction;
                        actual.Y = state.AppliedRotation.Y + rollStep * fraction;
                        actual.Z = state.AppliedRotation.Z + yawStep * fraction;
                        prop.Rotation = actual;
                        actual = prop.Rotation;
                    }
                    state.AppliedRotation = actual;
                }
                if (state.Rotating && ++ActiveCount == 1) SampleYaw = state.AppliedRotation.Z;
            }
            foreach (int handle in _invalid) _props.Remove(handle);
        }

        private void Scan(Vector3 cameraPosition, int frame)
        {
            var nearby = new List<Prop>(World.GetNearbyProps(cameraPosition, Radius));
            // During export most props are discarded after four ticks. Probe
            // the entire nearby set so dense rows do not hide rotating props
            // or evict them as their distance ranking changes.
            if (frame < 0 && nearby.Count > MaxProps)
                nearby.Sort((a, b) =>
                    (a.Position - cameraPosition).LengthSquared().CompareTo(
                        (b.Position - cameraPosition).LengthSquared()));
            var seen = new HashSet<int>();
            foreach (Prop prop in nearby)
            {
                if (frame < 0 && seen.Count >= MaxProps) break;
                if (prop == null || !prop.Exists() || !prop.IsPositionFrozen ||
                    Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, prop.Handle)) continue;
                seen.Add(prop.Handle);
                if (_props.ContainsKey(prop.Handle)) continue;
                _props.Add(prop.Handle, new Snapshot
                {
                    Prop = prop, Model = prop.Model.Hash,
                    Position = prop.Position, AppliedRotation = prop.Rotation, LastFrame = frame
                });
            }
            var stale = new List<int>();
            foreach (int handle in _props.Keys)
                if (!seen.Contains(handle)) stale.Add(handle);
            foreach (int handle in stale) _props.Remove(handle);
        }

        private static float SignedAngle(float angle)
        {
            angle %= 360f;
            if (angle > 180f) angle -= 360f;
            if (angle < -180f) angle += 360f;
            return angle;
        }
    }
}
