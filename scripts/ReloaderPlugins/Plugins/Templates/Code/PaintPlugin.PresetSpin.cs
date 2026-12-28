using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI.Menus;
using ModPack.Core;

namespace ModPack.Paint
{
    public partial class PaintPlugin
    {
        private static readonly int[] SpinSpeeds = { 1, 5, 10, 15, 30, 45, 60, 90, 120, 180, 270, 360, 540, 720 };
        private void AddSpinSettings(NativeMenu menu)
        {
            var speed = new ClampedSpeedList("Скорость", "Для всех списков вращения",
                Array.ConvertAll(SpinSpeeds, degrees => degrees + "°/с"));
            speed.SelectedIndex = Math.Max(0, Array.IndexOf(SpinSpeeds, _draftPreset.SpinDegrees));
            speed.ItemChanged += (s, e) =>
            {
                _draftPreset.SpinDegrees = SpinSpeeds[speed.SelectedIndex];
                CommitPresetEdit();
            };
            menu.Add(speed);
            var direction = new NativeListItem<string>("Направление", new[] { "По часовой", "Против часовой" });
            direction.SelectedIndex = _draftPreset.SpinCounterclockwise ? 1 : 0;
            direction.ItemChanged += (s, e) =>
            {
                _draftPreset.SpinCounterclockwise = direction.SelectedIndex == 1;
                CommitPresetEdit();
            };
            menu.Add(direction);
        }

        private readonly List<ShuffleParticipant> _rotating = new List<ShuffleParticipant>();
        private readonly List<PresetShuffleGroup> _spinPending = new List<PresetShuffleGroup>();
        private float _spinRate;
        private int _spinScan;

        private void StopPresetSpin()
        {
            _rotating.Clear();
            _spinPending.Clear();
        }

        private void StartPresetSpin(PaintPreset preset)
        {
            _spinRate = preset.SpinDegrees * (preset.SpinCounterclockwise ? 1 : -1);
            foreach (var group in preset.SpinGroups)
                if (group.Members.Count > 0)
                    _spinPending.Add(new PresetShuffleGroup { Kind = group.Kind,
                        Members = new List<PresetShuffleMember>(group.Members) });
            // Bind before shuffle so the selected instance keeps spinning at its destination.
            ResolvePendingSpin();
        }

        private void ResolvePendingSpin()
        {
            _spinScan = Game.GameTime;
            var used = new HashSet<int>();
            foreach (var target in _rotating) used.Add(target.Entity.Handle);
            var byKind = new Dictionary<string, Entity[]>();
            foreach (var group in _spinPending)
            {
                Entity[] candidates;
                if (!byKind.TryGetValue(group.Kind, out candidates))
                    byKind[group.Kind] = candidates = GetShuffleWorldEntities(group.Kind);
                foreach (var target in ResolveShuffleParticipants(group, candidates, used))
                {
                    _rotating.Add(target);
                    group.Members.Remove(target.Member);
                }
            }
            _spinPending.RemoveAll(group => group.Members.Count == 0);
        }

        private void RememberSpinPositions()
        {
            if (_rotating.Count == 0) return;
            var saved = _presets.Find(p => p.Id == _presetRun.Id);
            if (saved == null) return;
            var targets = new Dictionary<string, ShuffleParticipant>();
            foreach (var item in _rotating) targets[item.Member.Id] = item;
            foreach (var group in saved.SpinGroups)
                foreach (var member in group.Members)
                {
                    ShuffleParticipant item;
                    if (!targets.TryGetValue(member.Id, out item) || !item.Entity.Exists()) continue;
                    var pos = item.Entity.Position;
                    item.Member.LastX = member.LastX = pos.X;
                    item.Member.LastY = member.LastY = pos.Y;
                    item.Member.LastZ = member.LastZ = pos.Z;
                    member.RuntimeHandle = item.Entity.Handle;
                }
        }

        private void TickPresetSpin()
        {
            if ((_rotating.Count == 0 && _spinPending.Count == 0) || Game.IsPaused) return;
            try
            {
                if (_spinPending.Count > 0 && unchecked((uint)(Game.GameTime - _spinScan)) >= 2000u)
                    ResolvePendingSpin();
                float degrees = _spinRate * Game.LastFrameTime;
                var step = Quaternion.RotationAxis(Vector3.WorldUp, degrees * (float)Math.PI / 180f);
                for (int i = _rotating.Count - 1; i >= 0; i--)
                {
                    var target = _rotating[i];
                    var entity = target.Entity;
                    if (!entity.Exists() || entity.Model.Hash != target.Member.ModelHash)
                    {
                        // The original instance may stream back with a new handle.
                        string kind = entity is Ped ? "Ped" : entity is Vehicle ? "Vehicle" : "Prop";
                        var pending = _spinPending.Find(group => group.Kind == kind);
                        if (pending == null)
                        {
                            pending = new PresetShuffleGroup { Kind = kind, Members = new List<PresetShuffleMember>() };
                            _spinPending.Add(pending);
                        }
                        target.Member.RuntimeHandle = 0;
                        pending.Members.Add(target.Member);
                        _rotating.RemoveAt(i);
                        continue;
                    }
                    if (Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, entity.Handle)) continue;
                    var ped = entity as Ped;
                    if (ped != null)
                    {
                        if (ped.Handle != Game.Player.Character.Handle && !ped.IsInVehicle() && !ped.IsRagdoll)
                            ped.Heading += degrees;
                        continue;
                    }
                    var car = entity as Vehicle;
                    if (car != null && (!Function.Call<bool>(Hash.IS_VEHICLE_SEAT_FREE, car.Handle, -1, false) ||
                        Function.Call<int>(Hash.GET_VEHICLE_NUMBER_OF_PASSENGERS, car.Handle, false, true) > 0)) continue;
                    // Postmultiply to turn about local Z even on a tilted prop.
                    entity.Quaternion = entity.Quaternion * step;
                }
            }
            catch (Exception ex)
            {
                StopPresetSpin();
                PluginLog.Error("RainbowPaint: TickPresetSpin", ex);
            }
        }
    }
}
