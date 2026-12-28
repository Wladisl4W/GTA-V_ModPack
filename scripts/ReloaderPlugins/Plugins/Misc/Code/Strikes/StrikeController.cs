using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI.Menus;
using ModPack.Core;

namespace ModPack.Misc
{
    internal sealed class StrikeController
    {
        public sealed class Settings
        {
            public bool Kick = true;
            public bool Punch = true;
            public Dictionary<string,int> Strength = new Dictionary<string,int>();
        }

        private const string Dict = "anim@veh@drivebybike@dirt@front@melee_kick";
        // The vehicle and passenger controls share the mouse buttons with the kick.
        private static readonly int[] RideControls = { 24, 25, 68, 69, 70, 91, 92 };
        private readonly string _path = PluginStorage.FilePath("Weapons", "Strikes.json");
        private Settings _settings = new Settings();
        private string _model;
        private NativeListItem<int> _strength;
        private int _held, _side, _until, _bike, _button, _punchUntil;
        private bool _idle, _swing, _sawW;
        private int _releaseUntil;
        private Vector3 _previous;
        private readonly System.Media.SoundPlayer _impact = new System.Media.SoundPlayer();

        private void LoadKickSound()
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(_path), "..", "Sounds", "STOMP_KICK_3.wav");
                if (File.Exists(path))
                {
                    _impact.Stream = new MemoryStream(File.ReadAllBytes(path), false);
                    _impact.Load();
                    return;
                }
            }
            catch (Exception ex) { PluginLog.Error("Kick sound load", ex); }
            _impact.Stream = CreateSound(false);
        }

        private readonly System.Media.SoundPlayer _magic = new System.Media.SoundPlayer(CreateSound(true));
        private readonly Dictionary<int, Impact> _restorePunch = new Dictionary<int, Impact>();
        private readonly Dictionary<int, int> _punched = new Dictionary<int, int>();
        private bool _fxRequested;
        private int _flashUntil;
        private Vector3 _flash;

        private static Stream CreateSound(bool magic)
        {
            const int rate = 22050;
            int samples = magic ? 14333 : 3308;
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(0x46464952); w.Write(36 + samples * 2); w.Write(0x45564157);
            w.Write(0x20746D66); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(0x61746164); w.Write(samples * 2);
            var noise = new Random(11);
            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / rate;
                double bass = Math.Sin(2 * Math.PI * (65 * t + 2 * (1 - Math.Exp(-70*t))));
                double wave = 16000 * bass * Math.Exp(-32*t) +
                    15000 * (noise.NextDouble()*2-1) * Math.Exp(-95*t);
                if (magic)
                {
                    double phase = 2 * Math.PI * (392*t + 5*(1-Math.Exp(-35*t)));
                    double ring = Math.Sin(phase) + .55*Math.Sin(phase*1.5) + .36*Math.Sin(phase*2.01);
                    wave = .72*wave + 5400*ring*(1-Math.Exp(-110*t))*Math.Exp(-7*t);
                }
                w.Write((short)Math.Max(-32767, Math.Min(32767, wave)));
            }
            stream.Position = 0;
            return stream;
        }
        private bool _kickLanded;
        private readonly Dictionary<int, Impact> _pending = new Dictionary<int, Impact>();
        private readonly List<int> _done = new List<int>();
        private sealed class Impact
        {
            public Ped Actor;
            public Vector3 Force;
            public int Start, Retry;
            public bool Restore, Sent;
        }

        private static Settings Parse(string json)
        {
            var s = new JavaScriptSerializer().Deserialize<Settings>(json);
            if (s == null || s.Strength == null) throw new InvalidDataException("Strikes.json");
            return s;
        }

        private void Save()
        {
            try { SafeFiles.Write(_path, new JavaScriptSerializer().Serialize(_settings), s => Parse(s)); }
            catch (Exception ex) { PluginLog.Error("Strikes save", ex); }
        }

        public void AddTo(NativeMenu menu)
        {
            LoadKickSound();
            try
            {
                if (SafeFiles.Exists(_path)) _settings = Parse(SafeFiles.Read(_path, s => Parse(s)));
                else
                {
                    string legacy = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SimplePowerPunchSettings", "ModelBank.txt");
                    if (File.Exists(legacy))
                        foreach (string line in File.ReadAllLines(legacy))
                        {
                            string[] parts = line.Split('=');
                            int value;
                            if (parts.Length == 2 && int.TryParse(parts[1], out value))
                                _settings.Strength[parts[0].Trim().ToUpperInvariant()] = value;
                        }
                    Save();
                }
            }
            catch (Exception ex) { PluginLog.Error("Strikes load", ex); }
            var kick = new NativeCheckboxItem("Удар ногой на транспорте", "Мотоциклы, квадроциклы и машины без двери со стороны удара. Удерживай X и отпусти ЛКМ или ПКМ.", _settings.Kick);
            var punch = new NativeCheckboxItem("Суперудар", "Усиливает попадания в ближнем бою. Удерживай E для отлёта по направлению камеры.", _settings.Punch);
            int[] values = new int[198];
            for (int i = 0; i < values.Length; i++) values[i] = 30 + i * 10;
            _strength = new NativeListItem<int>("Сила суперудара", "Сохраняется для текущей модели персонажа.", values);
            kick.CheckboxChanged += (s,e) => { _settings.Kick = kick.Checked; Save(); };
            punch.CheckboxChanged += (s,e) => { _settings.Punch = punch.Checked; Save(); };
            _strength.ItemChanged += (s,e) => {
                if (_model == null) return;
                _settings.Strength[_model] = _strength.SelectedItem;
                Save();
            };
            menu.Add(kick);
            menu.Add(punch);
            menu.Add(_strength);
        }

        private static bool Down(int key)
        {
            return Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, key) ||
                Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, key);
        }

        public void Tick(bool menu)
        {
            int now = Game.GameTime;
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;
            ProcessImpacts(now, player);
            _done.Clear();
            foreach (var pair in _punched)
                if (now - pair.Value >= 300) _done.Add(pair.Key);
            foreach (int id in _done) _punched.Remove(id);
            _done.Clear();
            foreach (var pair in _restorePunch)
                if (!pair.Value.Actor.Exists() || now - pair.Value.Start >= 2000 ||
                    (now - pair.Value.Start > 300 && !pair.Value.Actor.IsRagdoll))
                {
                    Restore(pair.Value);
                    _done.Add(pair.Key);
                }
            foreach (int id in _done) _restorePunch.Remove(id);
            string key = "0X" + player.Model.Hash.ToString("X");
            if (_model != key)
            {
                int value;
                if (!_settings.Strength.TryGetValue(key, out value)) value = 30;
                _model = null;
                _strength.SelectedIndex = (Math.Max(30, Math.Min(2000, value)) - 30) / 10;
                _model = key;
            }
            bool active = !menu && !player.IsDead && !Game.IsPaused;
            Vehicle bike = player.CurrentVehicle;
            bool ride = active && _settings.Kick && bike != null && bike.Exists() &&
                (bike.Model.IsBike || bike.Model.IsQuadBike || bike.Model.IsAmphibiousQuadBike || bike.Model.IsCar);
            if (!ride || bike.Handle != _bike)
            {
                if (_held != 0 || _side != 0) Cancel(player);
                _releaseUntil = 0;
                _sawW = false;
                _bike = bike == null ? 0 : bike.Handle;
            }
            if (ride)
                Ride(player, bike, now);
            if (active && _settings.Punch && bike == null && !player.IsInVehicle()) Punch(player, now);
            else _punchUntil = 0;
        }

        private void Cancel(Ped player)
        {
            if (_idle) Function.Call(Hash.STOP_ANIM_TASK, player.Handle, Dict, _held < 0 ? "melee_idle_l" : "melee_idle_r", 4f);
            if (_swing) Function.Call(Hash.STOP_ANIM_TASK, player.Handle, Dict, _side < 0 ? "melee_l" : "melee_r", 6f);
            _held = _side = 0;
            _idle = _swing = false;
            _kickLanded = false;
        }

        private static void Play(Ped player, string name, int time, int flags)
        {
            Function.Call(Hash.TASK_PLAY_ANIM, player.Handle, Dict, name, 8f, -8f, time, flags, 0f, false, false, false);
        }

        private static bool OpenSide(Vehicle vehicle, int door)
        {
            return !Function.Call<bool>(Hash.GET_IS_DOOR_VALID, vehicle.Handle, door) ||
                Function.Call<bool>(Hash.IS_VEHICLE_DOOR_DAMAGED, vehicle.Handle, door);
        }

        private void ReleaseThrottle(Ped player, Vehicle vehicle, bool mouse)
        {
            if (Function.Call<int>(Hash.GET_PED_IN_VEHICLE_SEAT, vehicle.Handle, -1, false) != player.Handle) return;
            bool w = mouse && Game.IsKeyPressed(System.Windows.Forms.Keys.W);
            if (w) _sawW = true;
            if (!mouse) _sawW = false;
            bool gas = Down(71);
            if (w || (gas && !_sawW) || Down(72)) return;
            // Cancel residual positive throttle only. Never change wheel speed or brake.
            if (vehicle.Throttle > 0f) vehicle.Throttle = 0f;
            if (vehicle.ThrottlePower > 0f) vehicle.ThrottlePower = 0f;
            if (_sawW && gas) Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 71, true);
        }

        private static Vector3 KickPoint(Ped player, Vehicle bike, Vector3 outward, bool car)
        {
            if (!car) return player.Position + outward * 1.05f;
            Vector3 delta = player.Position - bike.Position;
            float seat = delta.X * outward.X + delta.Y * outward.Y + delta.Z * outward.Z;
            var bounds = bike.Model.Dimensions;
            float edge = Vector3.Dot(outward, bike.RightVector) < 0f ? -bounds.Item1.X : bounds.Item2.X;
            return player.Position + outward * (edge + 0.55f - seat);
        }

        private void Ride(Ped player, Vehicle bike, int now)
        {
            bool modifier = Down(73);
            if (!modifier && _held == 0 && _side == 0 && now >= _releaseUntil)
            {
                _sawW = false;
                return;
            }
            bool car = bike.Model.IsCar && !bike.Model.IsQuadBike && !bike.Model.IsAmphibiousQuadBike;
            bool allowLeft = !car || OpenSide(bike, 0);
            bool allowRight = !car || OpenSide(bike, 1);
            int current = _held != 0 ? _held : _side;
            if ((!allowLeft && !allowRight) || (current < 0 && !allowLeft) || (current > 0 && !allowRight))
            {
                if (current != 0) Cancel(player);
                return;
            }
            bool mouse = Function.Call<bool>(Hash.IS_USING_KEYBOARD_AND_MOUSE, 0);
            if (modifier || _held != 0)
            {
                foreach (int control in RideControls)
                    Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, control, true);
                Function.Call(Hash.DISABLE_AIM_CAM_THIS_UPDATE);
            }
            if (modifier || current != 0) _releaseUntil = now + 180;
            ReleaseThrottle(player, bike, mouse);
            bool loaded = Function.Call<bool>(Hash.HAS_ANIM_DICT_LOADED, Dict);
            if (!loaded) Function.Call(Hash.REQUEST_ANIM_DICT, Dict);
            if (modifier || _held != 0)
            {
                int left = mouse ? 24 : 37, right = mouse ? 25 : 44;
                if (!mouse)
                {
                    if (allowLeft) Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, left, true);
                    if (allowRight) Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, right, true);
                }
                if (_held == 0 && _side == 0 && ((allowLeft && Down(left)) || (allowRight && Down(right))))
                {
                    _held = allowLeft && Down(left) ? -1 : 1;
                    _button = _held < 0 ? left : right;
                }
                if (_held != 0 && !Down(_button))
                {
                    if (_idle) Function.Call(Hash.STOP_ANIM_TASK, player.Handle, Dict, _held < 0 ? "melee_idle_l" : "melee_idle_r", 8f);
                    _side = _held;
                    _held = 0;
                    _idle = false;
                    _until = now + 380;
                    _previous = KickPoint(player, bike, bike.RightVector * _side, car);
                    _kickLanded = false;
                }
                else if (_held != 0 && loaded && !_idle)
                {
                    Play(player, _held < 0 ? "melee_idle_l" : "melee_idle_r", -1, 33);
                    _idle = true;
                }
            }
            if (_side == 0) return;
            if (now > _until) { Cancel(player); return; }
            if (!_swing && loaded)
            {
                Play(player, _side < 0 ? "melee_l" : "melee_r", 500, 32);
                _swing = true;
            }
            if (_kickLanded) return;
            Vector3 outward = bike.RightVector * _side;
            Vector3 end = KickPoint(player, bike, outward, car);
            Vector3 foot = Function.Call<Vector3>(Hash.GET_PED_BONE_COORDS, player.Handle,
                _side < 0 ? 14201 : 52301, 0f, 0f, 0f);
            Vector3 reach = foot - player.Position;
            if (!car && reach.Length() <= 2.2f && reach.X*outward.X + reach.Y*outward.Y >= 0.9f)
                end = (end + foot) * 0.5f;
            float travel = (end - _previous).Length();
            if (travel > 8f) _previous = end;
            Ped closest = null;
            float best = float.PositiveInfinity;
            foreach (Ped ped in World.GetNearbyPeds(end, 2.5f + Math.Min(8f, travel)))
            {
                if (!ped.Exists() || ped.Handle == player.Handle || ped.IsDead) continue;
                float score = KickScore(ped.Position, _previous, end);
                if (score >= best) continue;
                Vehicle other = ped.CurrentVehicle;
                if (other != null && (other.Handle == bike.Handle || (!other.Model.IsBike && !other.Model.IsBicycle))) continue;
                if (!Function.Call<bool>(Hash.HAS_ENTITY_CLEAR_LOS_TO_ENTITY, player.Handle, ped.Handle, 17)) continue;
                closest = ped;
                best = score;
            }
            _previous = end;
            if (closest == null) return;
            _kickLanded = true;
            QueueKick(closest, outward * 15f + new Vector3(0f, 0f, 3f), now);
            closest.Health -= 20;
            Function.Call(Hash.SHAKE_GAMEPLAY_CAM, "SMALL_EXPLOSION_SHAKE", 0.025f);
            try { _impact.Play(); }
            catch (Exception ex) { PluginLog.Error("Kick sound", ex); }
        }

        internal static float KickScore(Vector3 target, Vector3 start, Vector3 end)
        {
            Vector3 d = end - start, v = target - start;
            float length2 = d.X*d.X + d.Y*d.Y;
            float t = length2 < 0.0001f ? 1f : Math.Max(0f, Math.Min(1f, (v.X*d.X + v.Y*d.Y) / length2));
            Vector3 gap = v - d * t;
            float distance2 = gap.X*gap.X + gap.Y*gap.Y;
            if (Math.Abs(gap.Z) > 1f || distance2 > 0.72f * 0.72f) return float.PositiveInfinity;
            // Prefer a central contact, then the earliest one along the frame's travel.
            return distance2 + 0.12f * gap.Z * gap.Z + 0.0001f * t;
        }

        private void Punch(Ped player, int now)
        {
            if (!_fxRequested)
            {
                Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, "core");
                _fxRequested = true;
            }
            if (now < _flashUntil)
                Function.Call(Hash.DRAW_LIGHT_WITH_RANGE, _flash.X, _flash.Y, _flash.Z,
                    110, 180, 255, 3f, (_flashUntil - now) * 0.06f);

            bool swinging = Function.Call<bool>(Hash.IS_PED_PERFORMING_MELEE_ACTION, player.Handle);
            if (swinging || Down(140) || Down(141) || Down(142) || Down(24)) _punchUntil = now + 350;
            if (now >= _punchUntil) return;
            Vector3 force = (Down(51) ? GameplayCamera.Direction : player.ForwardVector) * _strength.SelectedItem;
            int target = swinging ? Function.Call<int>(Hash.GET_MELEE_TARGET_FOR_PED, player.Handle) : 0;
            foreach (Ped ped in World.GetNearbyPeds(player.Position, 4f))
            {
                if (ped.Handle == player.Handle || !ped.Exists() || ped.IsInVehicle()) continue;
                bool damaged = ConsumeHit(player, ped);
                int last;
                if (_punched.TryGetValue(ped.Handle, out last) && now - last < 300) continue;
                if (!damaged && (ped.Handle != target || !HandContact(player, ped))) continue;
                _punched[ped.Handle] = now;
                Vector3 point = BonePosition(ped, 24818);
                // Match the legacy script: start physics and apply force in the same tick.
                if (!ped.CanRagdoll)
                {
                    _restorePunch[ped.Handle] = new Impact { Actor = ped, Start = now, Restore = true };
                    ped.CanRagdoll = true;
                }
                if (!ped.IsRagdoll && !ped.IsDead)
                    Function.Call(Hash.SET_PED_TO_RAGDOLL, ped.Handle, 10, 10, 0, true, true, false);
                Push(ped, force);
                SuperFeedback(point, now);
            }
            foreach (Vehicle vehicle in World.GetNearbyVehicles(player.Position, 7f))
                if (vehicle.Exists() && ConsumeHit(player, vehicle))
                {
                    Push(vehicle, force);
                    SuperFeedback(BonePosition(player, 57005), now);
                }
        }

        private static Vector3 BonePosition(Ped actor, int bone)
        {
            return Function.Call<Vector3>(Hash.GET_PED_BONE_COORDS, actor.Handle, bone, 0f, 0f, 0f);
        }

        private static bool HandContact(Ped player, Ped target)
        {
            Vector3 left = BonePosition(player, 18905), right = BonePosition(player, 57005);
            Vector3 head = BonePosition(target, 31086), chest = BonePosition(target, 24818);
            return (left - head).Length() < .29f || (right - head).Length() < .29f ||
                (left - chest).Length() < .35f || (right - chest).Length() < .35f;
        }

        private static bool ConsumeHit(Ped player, Entity target)
        {
            if (!Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY, target.Handle, player.Handle, true) ||
                !Function.Call<bool>(Hash.HAS_ENTITY_BEEN_DAMAGED_BY_WEAPON, target.Handle, 0, 1)) return false;
            Function.Call(Hash.CLEAR_ENTITY_LAST_DAMAGE_ENTITY, target.Handle);
            Function.Call(Hash.CLEAR_ENTITY_LAST_WEAPON_DAMAGE, target.Handle);
            return true;
        }

        private void SuperFeedback(Vector3 point, int now)
        {
            _flash = point;
            _flashUntil = now + 110;
            if (Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, "core"))
            {
                Function.Call(Hash.USE_PARTICLE_FX_ASSET, "core");
                Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_AT_COORD, "ent_sht_electrical_box",
                    point.X, point.Y, point.Z, 0f, 0f, 0f, 0.8f, false, false, false);
            }
            Function.Call(Hash.SHAKE_GAMEPLAY_CAM, "SMALL_EXPLOSION_SHAKE", 0.13f);
            try { _magic.Play(); }
            catch (Exception ex) { PluginLog.Error("Super punch sound", ex); }
        }

        private static void Push(Entity target, Vector3 f)
        {
            Function.Call(Hash.APPLY_FORCE_TO_ENTITY, target.Handle, 3, f.X, f.Y, f.Z,
                0f, 0f, 0f, 0, false, true, true, false, true);
        }

        private void QueueKick(Ped ped, Vector3 force, int now)
        {
            Impact hit;
            if (!_pending.TryGetValue(ped.Handle, out hit))
            {
                hit = new Impact { Actor = ped, Restore = !ped.CanRagdoll };
                _pending.Add(ped.Handle, hit);
            }
            hit.Force = force;
            hit.Start = now;
            hit.Sent = false;
            Begin(hit, now);
        }

        private static void Begin(Impact hit, int now)
        {
            Ped ped = hit.Actor;
            hit.Retry = now + 60;
            if (!ped.CanRagdoll) ped.CanRagdoll = true;
            if (!ped.IsRagdoll && !ped.IsDead)
                Function.Call(Hash.SET_PED_TO_RAGDOLL, ped.Handle, 1000, 1500, 0, false, false, false);
        }

        private static void Restore(Impact hit)
        {
            if (hit.Restore && hit.Actor.Exists()) hit.Actor.CanRagdoll = false;
        }

        private void ProcessImpacts(int now, Ped player)
        {
            _done.Clear();
            foreach (var pair in _pending)
            {
                Impact hit = pair.Value;
                Ped ped = hit.Actor;
                int age = now - hit.Start;
                if (!ped.Exists() || ped.Handle == player.Handle || age > 4000 ||
                    (hit.Sent && age > 400 && !ped.IsRagdoll))
                {
                    _done.Add(pair.Key);
                    Restore(hit);
                    continue;
                }
                if (hit.Sent) continue;
                if (!ped.IsRagdoll && !ped.IsDead && age < 220)
                {
                    if (now >= hit.Retry) Begin(hit, now);
                    continue;
                }
                Push(ped, hit.Force);
                hit.Sent = true;
            }
            foreach (int id in _done) _pending.Remove(id);
        }

        public void Stop()
        {
            foreach (var hit in _restorePunch.Values) Restore(hit);
            _magic.Dispose();
            _impact.Dispose();
            foreach (var hit in _pending.Values) Restore(hit);
            _pending.Clear();
            if (_held != 0 || _side != 0) Cancel(Game.Player.Character);
            Function.Call(Hash.REMOVE_ANIM_DICT, Dict);
        }
    }
}
