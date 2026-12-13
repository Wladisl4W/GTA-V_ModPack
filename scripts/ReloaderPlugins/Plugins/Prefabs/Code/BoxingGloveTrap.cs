using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using ModPack.Core;

namespace ModPack.Prefabs
{
    public sealed partial class PrefabsPlugin
    {
        // The YDR is two metres long along its local +X axis. Place its cuff at
        // the wall surface and point +X towards the lane.
        private const string BoxingGloveModel = "prop_boxing_glove_wall";
        private const float GloveStroke = 1.35f;
        private const int GloveCycleMs = 3000;
        private const int GloveScanMs = 500;
        private readonly Dictionary<int, BoxingGloveState> _boxingGloves = new Dictionary<int, BoxingGloveState>();
        private int _boxingGloveHash;
        private int _boxingGloveNextScan;

        private sealed class BoxingGloveState
        {
            public Prop Prop;
            public Vector3 Anchor;
            public Vector3 Direction;
            public bool WasFrozen;
            public float PreviousExtension;
            public int Cycle;
            public readonly HashSet<int> HitPeds = new HashSet<int>();
        }

        private void InitializeBoxingGloves()
        {
            _boxingGloveHash = unchecked((int)StringHash.AtStringHash(BoxingGloveModel));
            _boxingGloveNextScan = 0;
            _boxingGloves.Clear();
        }

        private void UpdateBoxingGloves()
        {
            if (Game.GameTime >= _boxingGloveNextScan)
            {
                _boxingGloveNextScan = Game.GameTime + GloveScanMs;
                ScanBoxingGloves();
            }
            foreach (BoxingGloveState glove in _boxingGloves.Values)
            {
                Prop prop = glove.Prop;
                if (prop == null || !prop.Exists()) continue;
                int shiftedTime = Game.GameTime + (prop.Handle & 0x7fff) % GloveCycleMs;
                int cycle = shiftedTime / GloveCycleMs;
                int phase = shiftedTime % GloveCycleMs;
                if (cycle != glove.Cycle)
                {
                    glove.Cycle = cycle;
                    glove.HitPeds.Clear();
                }
                float extension = BoxingGloveExtension(phase);
                Vector3 target = glove.Anchor - glove.Direction * (GloveStroke - extension);
                if ((prop.Position - target).LengthSquared() > 0.00001f)
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, prop.Handle,
                        target.X, target.Y, target.Z, false, false, false);

                // Collision on the YDR blocks bodies. A swept contact check adds
                // the knockback that teleporting an object cannot guarantee.
                if (phase >= 1000 && phase <= 1220 && extension > glove.PreviousExtension)
                    HitPedsWithBoxingGlove(glove, glove.PreviousExtension, extension);
                glove.PreviousExtension = extension;
            }
        }

        private void ScanBoxingGloves()
        {
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;
            foreach (Prop prop in World.GetNearbyProps(player.Position, 130f))
            {
                if (prop == null || !prop.Exists() || prop.Model.Hash != _boxingGloveHash) continue;
                if (_boxingGloves.ContainsKey(prop.Handle)) continue;
                Vector3 forwardPoint = Function.Call<Vector3>(Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS,
                    prop.Handle, 1f, 0f, 0f);
                Vector3 direction = forwardPoint - prop.Position;
                direction.Z = 0f;
                if (direction.LengthSquared() < 0.1f) continue;
                direction.Normalize();
                bool wasFrozen = prop.IsPositionFrozen;
                Function.Call(Hash.FREEZE_ENTITY_POSITION, prop.Handle, true);
                Function.Call(Hash.SET_ENTITY_COLLISION, prop.Handle, true, true);
                int phase = (Game.GameTime + (prop.Handle & 0x7fff) % GloveCycleMs) % GloveCycleMs;
                _boxingGloves.Add(prop.Handle, new BoxingGloveState
                {
                    Prop = prop,
                    Anchor = prop.Position,
                    Direction = direction,
                    WasFrozen = wasFrozen,
                    PreviousExtension = BoxingGloveExtension(phase),
                    Cycle = (Game.GameTime + (prop.Handle & 0x7fff) % GloveCycleMs) / GloveCycleMs
                });
            }
            var stale = new List<int>();
            foreach (KeyValuePair<int, BoxingGloveState> pair in _boxingGloves)
                if (pair.Value.Prop == null || !pair.Value.Prop.Exists()) stale.Add(pair.Key);
            foreach (int handle in stale) _boxingGloves.Remove(handle);
        }

        private static float BoxingGloveExtension(int phase)
        {
            if (phase < 1000 || phase >= 1900) return 0f;
            if (phase < 1220) return GloveStroke * SmoothPunch((phase - 1000) / 220f);
            if (phase < 1370) return GloveStroke;
            return GloveStroke * (1f - SmoothPunch((phase - 1370) / 530f));
        }

        private static float SmoothPunch(float value)
        {
            value = Math.Max(0f, Math.Min(1f, value));
            return value * value * (3f - 2f * value);
        }

        private static float SegmentDistanceSquared(Vector3 point, Vector3 start, Vector3 end)
        {
            Vector3 segment = end - start;
            float lengthSq = segment.LengthSquared();
            if (lengthSq < 0.00001f) return (point - end).LengthSquared();
            Vector3 delta = point - start;
            float dot = delta.X * segment.X + delta.Y * segment.Y + delta.Z * segment.Z;
            float t = Math.Max(0f, Math.Min(1f, dot / lengthSq));
            return (point - (start + segment * t)).LengthSquared();
        }

        private static void HitPedsWithBoxingGlove(BoxingGloveState glove, float previous, float current)
        {
            Vector3 start = glove.Anchor + glove.Direction * (0.65f + previous);
            Vector3 end = glove.Anchor + glove.Direction * (0.65f + current);
            Vector3 midpoint = (start + end) * 0.5f;
            Ped[] nearby = World.GetNearbyPeds(midpoint, 2.5f);
            Ped player = Game.Player.Character;
            var candidates = new List<Ped>(nearby ?? new Ped[0]);
            if (player != null && player.Exists()) candidates.Add(player);
            foreach (Ped ped in candidates)
            {
                if (ped == null || !ped.Exists() || ped.IsDead || ped.IsInVehicle() ||
                    glove.HitPeds.Contains(ped.Handle)) continue;
                Vector3 torso = ped.Position + new Vector3(0f, 0f, 0.9f);
                if (SegmentDistanceSquared(torso, start, end) > 0.75f * 0.75f) continue;
                glove.HitPeds.Add(ped.Handle);
                Function.Call(Hash.SET_PED_TO_RAGDOLL, ped.Handle, 1600, 2500, 0, true, true, false);
                Function.Call(Hash.SET_ENTITY_VELOCITY, ped.Handle,
                    glove.Direction.X * 13f, glove.Direction.Y * 13f, 3.5f);
                Function.Call(Hash.APPLY_FORCE_TO_ENTITY, ped.Handle, 1,
                    glove.Direction.X * 18f, glove.Direction.Y * 18f, 4f,
                    0f, 0f, 0f, 0, false, true, true, false, true);
            }
        }

        private void StopBoxingGloves()
        {
            foreach (BoxingGloveState glove in _boxingGloves.Values)
                if (glove.Prop != null && glove.Prop.Exists())
                {
                    Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, glove.Prop.Handle,
                        glove.Anchor.X, glove.Anchor.Y, glove.Anchor.Z, false, false, false);
                    Function.Call(Hash.FREEZE_ENTITY_POSITION, glove.Prop.Handle, glove.WasFrozen);
                }
            _boxingGloves.Clear();
        }
    }
}
