using System;
using System.Collections.Generic;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;
using ModPack.Core;

namespace ModPack.Weapons
{
    public class WeaponsPlugin : IGtaPlugin
    {
        private ObjectPool _pool;
        private NativeMenu _menu;
        private NativeCheckboxItem _giveWeaponsCheckbox;
        private NativeCheckboxItem _vehiclePedKnockdownCheckbox;
        private NativeCheckboxItem _slipperyRagdollCheckbox;
        private bool _weaponsEnabled = false;
        private bool _vehiclePedKnockdownEnabled = false;
        private bool _slipperyRagdollEnabled;
        private Ped _frictionPed;
        private bool _slipperyCancelledForCurrentFall;
        private bool _slipperyForwardReleased;
        private Vector3 _lastVehicleVelocity = Vector3.Zero;
        private Vector3 _preservedVehicleVelocity = Vector3.Zero;
        private int _keepVehicleMovingUntil = 0;
        private int _activeVehicleHandle = 0;
        private readonly Dictionary<int, int> _lastVehicleHitByPed = new Dictionary<int, int>();

        private const float MinVehicleSpeed = 4.0f;
        private const float NearbyPedSearchRadius = 10.0f;
        private const float PreservedVehicleSpeedFactor = 0.87f;
        private const float PedLaunchSpeed = 28.0f;
        private const float PedLaunchUpSpeed = 3.0f;
        private const int PedLaunchCooldownMs = 850;
        private const int KeepVehicleMovingMs = 220;

        internal static WeaponsPlugin CurrentCoupling { get; private set; }
        private bool _portalSuspended;

        internal Vehicle PortalTrailer(Vehicle truck)
        {
            if (truck == _tractor && ValidRigPart(_trailer) && _trailer.AttachedEntity == truck)
                return _trailer;
            return null;
        }

        internal void SuspendPortalCoupling(bool suspended)
        {
            _portalSuspended = suspended;
        }

        internal void RestorePortalCoupling(Vehicle truck, Vehicle trailer, bool physical)
        {
            _tractor = truck;
            _trailer = trailer;
            _attemptAt = Game.GameTime;
            if (physical)
            {
                _link = CouplingState.PhysicalPending;
                AttachPhysical();
            }
            else
            {
                _link = CouplingState.NativePending;
                Function.Call(Hash.SET_TRAILER_ATTACHMENT_ENABLED, trailer.Handle, true);
                Function.Call(Hash.ATTACH_VEHICLE_TO_TRAILER, truck.Handle, trailer.Handle, 2.5f);
            }
        }

        public void OnStart()
        {
            CurrentCoupling = this;
            try
            {
                _pool = new ObjectPool();
                _menu = new NativeMenu("Оружие и физика", "Настройки персонажа");
                _pool.Add(_menu);

                _giveWeaponsCheckbox = new NativeCheckboxItem(
                    "Выдать оружие",
                    "Включить — всё оружие появится. Выключить — всё исчезнет.",
                    false);
                _giveWeaponsCheckbox.CheckboxChanged += OnToggleWeapons;
                _menu.Add(_giveWeaponsCheckbox);

                _vehiclePedKnockdownCheckbox = new NativeCheckboxItem(
                    "Сбивать педов на транспорте",
                    "Включить — пешеходы легко отлетают от машины, а транспорт почти не тормозится об них.",
                    false);
                _vehiclePedKnockdownCheckbox.CheckboxChanged += OnToggleVehiclePedKnockdown;
                _menu.Add(_vehiclePedKnockdownCheckbox);
                InitUnfreezeOnEntry();
                InitCoupling();
                InitKeepSteering();
                InitFlip();
                InitWallGrip();
                _ballCamera = VehicleOption("BallCamera", "Камера не отдаляется",
                    "Камера игнорирует мячи и шары для боулинга, чтобы они не приближали её к персонажу.");
                _unstoppable = VehicleOption("Unstoppable", "Unstoppable",
                    "Защита транспорта и водителя от выброса. Сохраняет ход при таране подвижных препятствий.");
                _gearKey = VehicleOption("FlightGear", "Шасси самолёта на H",
                    "В полёте H убирает или выпускает шасси самолёта.");
                _flightArrows = VehicleOption("FlightArrows", "Полёт на стрелках",
                    "Самолёт и вертолёт. Вверх — нос вниз, вниз — нос вверх, влево и вправо — крен.");

                _slipperyRagdollCheckbox = new NativeCheckboxItem(
                    "Скользкое падение",
                    "Во время ragdoll персонаж легче скользит по поверхности.",
                    false);
                _slipperyRagdollCheckbox.CheckboxChanged += OnToggleSlipperyRagdoll;
                _menu.Add(_slipperyRagdollCheckbox);
                InitLooseFalls();
                MenuRegistry.Register("Weapons", _menu);

                PluginLog.Error("WeaponManager", "Loaded");
            }
            catch (Exception ex)
            {
                PluginLog.Error("WeaponManager", "OnStart: " + ex.Message);
            }
        }

        public void OnTick()
        {
            try
            {
                if (_pool != null) _pool.Process();
                UpdateVehiclePedKnockdown();
                UpdateSlipperyRagdoll();
            }
            catch { }
            try { UpdateUnfreezeOnEntry(); }
            catch (Exception ex) { PluginLog.Error("UnfreezeOnEntry", ex); }
            try { if (!_portalSuspended) UpdateCoupling(); }
            catch (Exception ex) { PluginLog.Error("Coupling", ex); StopCoupling(); }
            try { UpdateSteering(); }
            catch (Exception ex) { PluginLog.Error("KeepSteering", ex); }
            try { UpdateBallCamera(); }
            catch (Exception ex) { PluginLog.Error("BallCamera", ex); }
            try { UpdateRam(); }
            catch (Exception ex) { PluginLog.Error("Unstoppable", ex); ReleaseRam(); }
            try { UpdateFlip(); }
            catch (Exception ex) { _rolling = null; PluginLog.Error("VehicleFlip", ex); }
            try { UpdateWallGrip(); }
            catch (Exception ex) { PluginLog.Error("WallGrip", ex); }
            try { UpdateFlightKeys(); }
            catch (Exception ex) { PluginLog.Error("FlightKeys", ex); }
            try { UpdateLooseFalls(); }
            catch (Exception ex) { PluginLog.Error("FunnyFalls scan", ex); }
        }

        public void OnKeyDown(Keys key)
        {
            if (_portalSuspended || !_coupling || key != Keys.J || Game.IsPaused || MenuTextInput.Active || _menu.Visible) return;
            Ped player = Game.Player.Character;
            Vehicle truck = player == null || !player.Exists() ? null : player.CurrentVehicle;
            if (ValidRigPart(truck) && truck.Driver == player) Unhitch(truck);
        }

        public void OnAbort()
        {
            ReleaseRam();
            StopCoupling();
            EndAllFalls();
            MenuRegistry.Unregister("Weapons", _menu);
            RestoreRagdollFriction();
            try
            {
                if (_menu != null)
                    _menu.Visible = false;
            }
            catch { }
        }

        private NativeCheckboxItem _gearKey, _flightArrows;
        private bool _gearHeld;

        private NativeCheckboxItem _ballCamera;
        // Match the two Prefabs ball models without requiring the Prefabs plugin.
        private static readonly Model[] CameraBalls = {
            new Model(unchecked((int)0xC00C3530)), new Model(0x53724BB0), new Model("prop_bowling_ball")
        };
        private Prop[] _nearBalls;
        private int _ballScan;
        private Vector3 _ballCenter;

        private void UpdateBallCamera()
        {
            if (!_ballCamera.Checked || Game.IsPaused) { _nearBalls = null; return; }
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;
            Vector3 start = player.Position;
            Vector3 line = GameplayCamera.Position - start;
            float lengthSq = Vector3.Dot(line, line);
            int now = Game.GameTime;
            if (_nearBalls == null || unchecked(now - _ballScan) >= 100 || (start - _ballCenter).Length() > 8f)
            {
                _nearBalls = World.GetNearbyProps(start, 45f, CameraBalls);
                _ballCenter = start;
                _ballScan = now;
            }
            foreach (Prop ball in _nearBalls)
            {
                if (ball == null || !ball.Exists()) continue;
                Vector3 offset = ball.Position - start;
                float t = Math.Max(0f, Math.Min(1f, Vector3.Dot(offset, line) / Math.Max(lengthSq, 0.01f)));
                Vector3 gap = offset - line * t;
                if (Vector3.Dot(gap, gap) <= 100f)
                    Function.Call(Hash.DISABLE_CAM_COLLISION_FOR_OBJECT, ball.Handle);
            }
        }

        private NativeCheckboxItem _unstoppable;
        private Vehicle _ram;
        private Ped _ramDriver;
        private bool _invulnerable, _collisionProof, _burst, _breakWheels, _windscreen, _recording;
        private KnockOffVehicleType _knock;
        private Vector3 _priorVelocity, _priorSpin;
        private Quaternion _priorRotation;
        private int _priorTick;

        private void ReleaseRam()
        {
            var car = _ram;
            var driver = _ramDriver;
            _ram = null;
            _ramDriver = null;
            try
            {
                if (driver != null && driver.Exists())
                {
                    driver.KnockOffVehicleType = _knock;
                    driver.CanFlyThroughWindscreen = _windscreen;
                }
                if (car != null && car.Exists())
                {
                    car.IsInvincible = _invulnerable;
                    car.IsCollisionProof = _collisionProof;
                    car.CanTiresBurst = _burst;
                    car.CanWheelsBreak = _breakWheels;
                    if (!_recording) car.IsRecordingCollisions = false;
                }
            }
            catch (Exception ex) { PluginLog.Error("Unstoppable restore", ex); }
        }

        private void UpdateRam()
        {
            if (!_unstoppable.Checked)
            {
                if (_ram != null) ReleaseRam();
                return;
            }
            Ped driver = Game.Player.Character;
            Vehicle car = driver == null || !driver.Exists() || driver.IsDead ? null : driver.CurrentVehicle;
            if (car == null || !car.Exists() || car.IsDead || car.Driver != driver)
            {
                if (_ram != null) ReleaseRam();
                return;
            }
            int now = Game.GameTime;
            if (car != _ram || driver != _ramDriver)
            {
                ReleaseRam();
                _invulnerable = car.IsInvincible;
                _collisionProof = car.IsCollisionProof;
                _burst = car.CanTiresBurst;
                _breakWheels = car.CanWheelsBreak;
                _recording = car.IsRecordingCollisions;
                _knock = driver.KnockOffVehicleType;
                _windscreen = driver.CanFlyThroughWindscreen;
                _ram = car;
                _ramDriver = driver;
                car.IsInvincible = true;
                car.IsCollisionProof = true;
                car.CanTiresBurst = false;
                car.CanWheelsBreak = false;
                if (!_recording) car.IsRecordingCollisions = true;
                driver.KnockOffVehicleType = KnockOffVehicleType.Never;
                driver.CanFlyThroughWindscreen = false;
            }
            else if (_rolling == null && !car.IsPositionFrozen && unchecked(now - _priorTick) < 150 &&
                car.HasCollided && _priorVelocity.Length() > 2f &&
                !Game.IsControlPressed(GTA.Control.VehicleHandbrake) &&
                !Game.IsControlPressed(Vector3.Dot(_priorVelocity, car.ForwardVector) >= 0f
                    ? GTA.Control.VehicleBrake : GTA.Control.VehicleAccelerate))
            {
                Vector3 delta = _priorVelocity - car.Velocity;
                Vector3 dir = _priorVelocity.Normalized;
                if (Vector3.Dot(delta, dir) > 0.55f || delta.Length() > 2f)
                {
                    Entity obstacle = car.VehicleCollidingWith;
                    if (obstacle == null) obstacle = car.PropCollidingWith;
                    if (obstacle == null) obstacle = car.PedCollidingWith;
                    if (obstacle != null && obstacle.Exists() && obstacle != driver && obstacle != car &&
                        !obstacle.IsPositionFrozen && !obstacle.IsAttached() &&
                        !Function.Call<bool>(Hash.IS_ENTITY_ATTACHED_TO_ENTITY, car.Handle, obstacle.Handle))
                    {
                        Vector3 normal = Function.Call<Vector3>(Hash.GET_COLLISION_NORMAL_OF_LAST_HIT_FOR_ENTITY, car.Handle);
                        if (Math.Abs(Vector3.Dot(normal, car.UpVector)) < 0.8f)
                        {
                            Vector3 v = obstacle.Velocity;
                            float kick = Math.Min(35f, _priorVelocity.Length() + 4f) - Vector3.Dot(v, dir);
                            if (kick > 0f && !(obstacle is Ped)) obstacle.Velocity = v + dir * kick;
                            car.Quaternion = _priorRotation;
                            car.WorldRotationVelocity = _priorSpin;
                            car.Velocity = _priorVelocity;
                        }
                    }
                }
            }
            _priorTick = now;
            _priorVelocity = car.Velocity;
            _priorSpin = car.WorldRotationVelocity;
            _priorRotation = car.Quaternion;
        }

        private NativeCheckboxItem VehicleOption(string id, string title, string description)
        {
            string path = PluginStorage.FilePath("Weapons", id + ".json");
            bool enabled = false;
            try
            {
                if (SafeFiles.Exists(path)) enabled = bool.Parse(SafeFiles.Read(path, s => bool.Parse(s)));
            }
            catch (Exception ex) { PluginLog.Error(id + " load", ex); }
            var item = new NativeCheckboxItem(title, description, enabled);
            item.CheckboxChanged += (sender, args) =>
            {
                try { SafeFiles.Write(path, item.Checked ? "true" : "false", s => bool.Parse(s)); }
                catch (Exception ex) { PluginLog.Error(id + " save", ex); }
            };
            _menu.Add(item);
            return item;
        }

        private void UpdateFlightKeys()
        {
            bool h = _gearKey.Checked && Game.IsKeyPressed(Keys.H);
            bool toggle = h && !_gearHeld;
            _gearHeld = h;
            if ((!h && !_flightArrows.Checked) || Game.IsPaused || MenuTextInput.Active || _menu.Visible) return;
            Ped pilot = Game.Player.Character;
            if (pilot == null || !pilot.Exists() || pilot.IsDead) return;
            Vehicle aircraft = pilot.CurrentVehicle;
            if (aircraft == null || !aircraft.Exists() || aircraft.IsDead || aircraft.Driver != pilot) return;
            bool plane = aircraft.IsPlane;
            if (!plane && !aircraft.IsHelicopter) return;
            if (h && plane && aircraft.IsInAir && Function.Call<bool>(Hash.GET_VEHICLE_HAS_LANDING_GEAR, aircraft.Handle))
            {
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehicleHeadlight, true);
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehicleFlyUnderCarriage, true);
                if (toggle)
                {
                    var state = aircraft.LandingGearState;
                    if (state == VehicleLandingGearState.Deployed || state == VehicleLandingGearState.Retracted)
                        aircraft.LandingGearState = state == VehicleLandingGearState.Deployed
                            ? VehicleLandingGearState.Retracting : VehicleLandingGearState.Deploying;
                }
            }
            if (!_flightArrows.Checked) return;
            int roll = (Game.IsKeyPressed(Keys.Right) ? 1 : 0) - (Game.IsKeyPressed(Keys.Left) ? 1 : 0);
            int pitch = (Game.IsKeyPressed(Keys.Down) ? 1 : 0) - (Game.IsKeyPressed(Keys.Up) ? 1 : 0);
            if (roll != 0 || pitch != 0)
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.Phone, true);
            if (roll != 0) Game.SetControlValueNormalized(GTA.Control.VehicleFlyRollLeftRight, roll);
            if (pitch != 0) Game.SetControlValueNormalized(GTA.Control.VehicleFlyPitchUpDown, pitch);
        }

        private readonly string _gripPath = PluginStorage.FilePath("Weapons", "WallGrip.json");
        private bool _wallGrip;

        private void InitWallGrip()
        {
            try
            {
                if (SafeFiles.Exists(_gripPath))
                    _wallGrip = bool.Parse(SafeFiles.Read(_gripPath, s => bool.Parse(s)));
            }
            catch (Exception ex) { PluginLog.Error("WallGrip load", ex); }
            var item = new NativeCheckboxItem("Прилипание к стенам",
                "Прижимает машину к крутым поверхностям под колёсами и уменьшает сползание.", _wallGrip);
            item.CheckboxChanged += (sender, args) =>
            {
                _wallGrip = item.Checked;
                try { SafeFiles.Write(_gripPath, _wallGrip ? "true" : "false", s => bool.Parse(s)); }
                catch (Exception ex) { PluginLog.Error("WallGrip save", ex); }
            };
            _menu.Add(item);
        }

        private static Vector3 GripVelocity(Vector3 velocity, Vector3 normal, Vector3 forward, float dt)
        {
            float blend = Math.Min(1f, Math.Max(0f, (0.82f - normal.Z) / 0.42f));
            if (blend == 0f || dt <= 0f) return velocity;
            // Cancel world gravity and replace it with gravity towards the track.
            Vector3 side = Vector3.Cross(forward, normal).Normalized;
            float slip = Vector3.Dot(velocity, side);
            float outward = Vector3.Dot(velocity, normal);
            float damping = 1f - (float)Math.Exp(-9f * dt);
            Vector3 correction = new Vector3(0f, 0f, 9.81f * dt)
                - side * (slip * damping)
                - normal * (Math.Max(0f, outward) * damping + 19f * dt);
            return velocity + correction * blend;
        }

        private void UpdateWallGrip()
        {
            if (!_wallGrip || _rolling != null || Game.IsPaused) return;
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists() || player.IsDead) return;
            Vehicle car = player.CurrentVehicle;
            if (car == null || !car.Exists() || car.IsDead || car.Driver != player || car.IsPositionFrozen) return;
            Vector3 up = car.UpVector;
            if (up.Z > 0.92f) return;
            Vector3 sum = Vector3.Zero;
            for (int i = 0; i < 2; ++i)
            {
                var wheel = car.Bones[i == 0 ? "wheel_lf" : "wheel_rr"];
                if (!wheel.IsValid) continue;
                Vector3 center = wheel.Position;
                var hit = World.Raycast(center + up * 0.25f, center - up * 0.85f,
                    IntersectFlags.Map | IntersectFlags.Objects, car);
                if (hit.DidHit && Vector3.Dot(hit.SurfaceNormal, up) > 0.78f)
                    sum += hit.SurfaceNormal;
            }
            if (sum.Length() < 0.5f) return;
            Vector3 normal = sum.Normalized;
            if (normal.Z >= 0.82f) return;
            car.Velocity = GripVelocity(car.Velocity, normal, car.ForwardVector, Math.Min(Game.LastFrameTime, 0.05f));
        }

        private readonly string _flipPath = PluginStorage.FilePath("Weapons", "VehicleFlip.json");
        private bool _flipEnabled, _capsHeld;
        private Vehicle _rolling;
        private Quaternion _rollStart;
        private int _rollTime;

        private void InitFlip()
        {
            try
            {
                if (SafeFiles.Exists(_flipPath))
                    _flipEnabled = bool.Parse(SafeFiles.Read(_flipPath, s => bool.Parse(s)));
            }
            catch (Exception ex) { PluginLog.Error("VehicleFlip load", ex); }
            var item = new NativeCheckboxItem("Переворот на Caps Lock",
                "За рулём нажмите Caps Lock для поворота на 180° вокруг продольной оси транспорта.", _flipEnabled);
            item.CheckboxChanged += (sender, args) =>
            {
                _flipEnabled = item.Checked;
                _rolling = null;
                try { SafeFiles.Write(_flipPath, _flipEnabled ? "true" : "false", s => bool.Parse(s)); }
                catch (Exception ex) { PluginLog.Error("VehicleFlip save", ex); }
            };
            _menu.Add(item);
        }

        private static Quaternion RollAt(Quaternion start, int elapsed)
        {
            float t = Math.Min(1f, Math.Max(0f, elapsed / 650f));
            float angle = (float)Math.PI * (t * t * (3f - 2f * t));
            // Postmultiply to roll around the vehicle's local forward axis.
            return start * Quaternion.RotationAxis(new Vector3(0f, 1f, 0f), angle);
        }

        private void UpdateFlip()
        {
            if (!_flipEnabled) return;
            bool down = Game.IsKeyPressed(Keys.CapsLock);
            bool pressed = down && !_capsHeld;
            _capsHeld = down;
            if (Game.IsPaused || (!down && _rolling == null)) return;
            Ped player = Game.Player.Character;
            Vehicle car = player == null || !player.Exists() || player.IsDead ? null : player.CurrentVehicle;
            if (car == null || !car.Exists() || car.IsDead || car.Driver != player)
            {
                _rolling = null;
                return;
            }
            if (down && !MenuTextInput.Active && !_menu.Visible)
            {
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.SpecialAbilityPC, true);
                Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)GTA.Control.VehicleSpecialAbilityFranklin, true);
                if (pressed && _rolling == null)
                {
                    _rollStart = car.Quaternion;
                    _rollTime = Game.GameTime;
                    _rolling = car;
                }
            }
            if (_rolling != car) { _rolling = null; return; }
            int elapsed = unchecked(Game.GameTime - _rollTime);
            car.WorldRotationVelocity = Vector3.Zero;
            car.Quaternion = RollAt(_rollStart, elapsed);
            if (elapsed >= 650) _rolling = null;
        }

        private readonly string _entryPath = PluginStorage.FilePath("Weapons", "UnfreezeOnEntry.json");
        private bool _unfreezeOnEntry;
        private int _enteredVehicle;

        private void InitUnfreezeOnEntry()
        {
            try
            {
                if (SafeFiles.Exists(_entryPath))
                    _unfreezeOnEntry = bool.Parse(SafeFiles.Read(_entryPath, s => bool.Parse(s)));
            }
            catch (Exception ex) { PluginLog.Error("UnfreezeOnEntry load", ex); }
            var item = new NativeCheckboxItem("Разморозка при посадке",
                "Размораживает транспорт и сцепленный с ним или ближайший подходящий прицеп.", _unfreezeOnEntry);
            item.CheckboxChanged += (sender, args) =>
            {
                _unfreezeOnEntry = item.Checked;
                _enteredVehicle = 0;
                try { SafeFiles.Write(_entryPath, _unfreezeOnEntry ? "true" : "false", s => bool.Parse(s)); }
                catch (Exception ex) { PluginLog.Error("UnfreezeOnEntry save", ex); }
            };
            _menu.Add(item);
        }

        private void UpdateUnfreezeOnEntry()
        {
            if (!_unfreezeOnEntry) return;
            Ped player = Game.Player.Character;
            Vehicle vehicle = player != null && player.Exists() && player.IsInVehicle()
                ? player.CurrentVehicle : null;
            if (vehicle == null || !vehicle.Exists())
            {
                _enteredVehicle = 0;
                return;
            }
            if (_enteredVehicle == vehicle.Handle) return;
            if (vehicle.IsPositionFrozen) vehicle.IsPositionFrozen = false;
            _enteredVehicle = vehicle.Handle;
            Vehicle trailer = FindTrailer(vehicle);
            if (trailer != null && trailer.IsPositionFrozen) trailer.IsPositionFrozen = false;
        }

        private static Vector3 Hitch(Vehicle vehicle, int bone, bool front)
        {
            if (bone >= 0)
                return Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, vehicle.Handle, bone);
            var bounds = vehicle.Model.Dimensions;
            return vehicle.GetOffsetPosition(new Vector3(0f, front ? bounds.Item2.Y : bounds.Item1.Y, 0f));
        }

        private Vehicle FindTrailer(Vehicle truck, bool coupling = false)
        {
            if (truck.IsAttachedToTrailer)
            {
                Vehicle connected = truck.TrailerVehicle;
                return connected != null && connected.Exists() ? connected : null;
            }
            int socket = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, truck.Handle, "attach_female");
            if (socket < 0 && truck.ClassType != VehicleClass.Commercial &&
                truck.ClassType != VehicleClass.Utility && truck.ClassType != VehicleClass.Industrial) return null;
            Vector3 hitch = Hitch(truck, socket, false);
            Vehicle best = null;
            float bestScore = float.MaxValue;
            Vehicle[] nearby = World.GetNearbyVehicles(hitch, 30f);
            var occupied = new HashSet<int>();
            foreach (Vehicle other in nearby)
            {
                if (!other.Exists() || !other.IsAttachedToTrailer) continue;
                Vehicle attached = other.TrailerVehicle;
                if (attached != null) occupied.Add(attached.Handle);
            }
            foreach (Vehicle candidate in nearby)
            {
                if (!candidate.Exists() || candidate.Handle == truck.Handle || !candidate.IsTrailer ||
                    occupied.Contains(candidate.Handle) || candidate.AttachedEntity != null) continue;
                if (coupling && ((_blockedTruck == truck && _blockedTrailer == candidate) ||
                    (!_unfreezeOnEntry && candidate.IsPositionFrozen) || !ReadyToCouple(truck, candidate))) continue;
                int pin = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, candidate.Handle, "attach_male");
                float distance = (Hitch(candidate, pin, true) - hitch).Length();
                bool touching = AreEntitiesTouching(truck, candidate);
                if (!touching && (distance > 4f ||
                    Vector3.Dot(candidate.Position - truck.Position, truck.ForwardVector) >= 0f)) continue;
                float score = distance + (coupling || touching ? 0f : 100f);
                if (score >= bestScore) continue;
                bestScore = score;
                best = candidate;
            }
            return best;
        }

        private readonly string _couplingPath = PluginStorage.FilePath("Weapons", "UniversalCoupling.json");
        private bool _coupling;
        private int _nextCoupling, _attemptAt;
        private Vehicle _tractor, _trailer, _blockedTrailer, _blockedTruck;
        private enum CouplingState { Searching, NativePending, Native, PhysicalPending, Physical }
        private CouplingState _link;

        private void InitCoupling()
        {
            try
            {
                if (SafeFiles.Exists(_couplingPath))
                    _coupling = bool.Parse(SafeFiles.Read(_couplingPath, s => bool.Parse(s)));
            }
            catch (Exception ex) { PluginLog.Error("Coupling load", ex); }
            var item = new NativeCheckboxItem("Универсальная сцепка",
                "Медленно сдай назад к прицепу. J — отцепить. Для новой сцепки сначала отъедь.", _coupling);
            item.CheckboxChanged += (sender, args) =>
            {
                _coupling = item.Checked;
                if (!_coupling) StopCoupling();
                try { SafeFiles.Write(_couplingPath, _coupling ? "true" : "false", s => bool.Parse(s)); }
                catch (Exception ex) { PluginLog.Error("Coupling save", ex); }
            };
            _menu.Add(item);
        }

        private static bool ValidRigPart(Vehicle vehicle)
        {
            return vehicle != null && vehicle.Exists() && !vehicle.IsDead;
        }

        private static int CouplerBone(Vehicle vehicle, bool front)
        {
            return Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, vehicle.Handle,
                front ? "attach_male" : "attach_female");
        }

        private static Vector3 Gap(Vehicle truck, Vehicle trailer)
        {
            return Hitch(trailer, CouplerBone(trailer, true), true) -
                Hitch(truck, CouplerBone(truck, false), false);
        }

        private static bool Aligned(Vector3 gap, Vector3 forward, Vector3 right,
            Vector3 trailerForward, Vector3 toTrailer, float relativeSpeed)
        {
            return relativeSpeed <= 4.5f && Vector3.Dot(toTrailer, forward) < -0.5f &&
                Vector3.Dot(forward, trailerForward) > 0.72f &&
                Math.Abs(Vector3.Dot(gap, right)) <= 0.85f &&
                Math.Abs(Vector3.Dot(gap, forward)) <= 1.65f && Math.Abs(gap.Z) <= 1.35f;
        }

        private static bool ReadyToCouple(Vehicle truck, Vehicle trailer)
        {
            return ValidRigPart(trailer) && trailer.IsTrailer && trailer.AttachedEntity == null &&
                !truck.IsPositionFrozen && truck.Speed <= 5f &&
                Aligned(Gap(truck, trailer), truck.ForwardVector, truck.RightVector,
                    trailer.ForwardVector, trailer.Position - truck.Position,
                    (truck.Velocity - trailer.Velocity).Length());
        }

        private void ForgetLink(bool block)
        {
            if (block) { _blockedTruck = _tractor; _blockedTrailer = _trailer; }
            _link = CouplingState.Searching;
            _tractor = _trailer = null;
        }

        private void StopCoupling()
        {
            try
            {
                if ((_link == CouplingState.Physical || _link == CouplingState.PhysicalPending) &&
                    ValidRigPart(_trailer) && _trailer.AttachedEntity == _tractor && _tractor != null)
                {
                    Function.Call(Hash.DETACH_ENTITY, _trailer.Handle, true, true);
                    Function.Call(Hash.SET_TRAILER_LEGS_LOWERED, _trailer.Handle);
                }
            }
            catch (Exception ex) { PluginLog.Error("Coupling cleanup", ex); }
            finally { ForgetLink(false); }
        }

        private void Unhitch(Vehicle truck)
        {
            if (truck.IsAttachedToTrailer)
            {
                _blockedTruck = truck;
                _blockedTrailer = truck.TrailerVehicle;
                Function.Call(Hash.DETACH_VEHICLE_FROM_TRAILER, truck.Handle);
                if (_tractor == truck) ForgetLink(false);
            }
            else if (_tractor == truck)
            {
                _blockedTruck = truck;
                _blockedTrailer = _trailer;
                StopCoupling();
            }
        }

        private static Vector3 AnchorOffset(Vehicle part, int bone, bool front)
        {
            if (bone >= 0) return Vector3.Zero;
            var bounds = part.Model.Dimensions;
            return new Vector3(0f, front ? bounds.Item2.Y : bounds.Item1.Y, 0f);
        }

        private void TryPhysical(int now)
        {
            if (!ReadyToCouple(_tractor, _trailer) || _trailer.IsPositionFrozen ||
                _trailer.Speed > 5f || Gap(_tractor, _trailer).Length() > 1.45f)
            {
                ForgetLink(false);
                return;
            }
            _link = CouplingState.PhysicalPending;
            _attemptAt = now;
            AttachPhysical();
        }

        private void AttachPhysical()
        {
            int pin = CouplerBone(_trailer, true), socket = CouplerBone(_tractor, false);
            Vector3 a = AnchorOffset(_trailer, pin, true), b = AnchorOffset(_tractor, socket, false);
            Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY_PHYSICALLY, _trailer.Handle, _tractor.Handle,
                Math.Max(0, pin), Math.Max(0, socket), a.X, a.Y, a.Z, b.X, b.Y, b.Z, 0f, 0f, 0f,
                1000000f, false, false, false, true, 2);
        }

        private void UpdateCoupling()
        {
            if (!_coupling || Game.IsPaused) return;
            int now = Game.GameTime;
            Ped player = Game.Player.Character;
            Vehicle truck = player == null || !player.Exists() ? null : player.CurrentVehicle;
            if (!ValidRigPart(truck) || truck.Driver != player) truck = null;

            if (_blockedTrailer != null && (!ValidRigPart(_blockedTrailer) || !ValidRigPart(_blockedTruck) ||
                Gap(_blockedTruck, _blockedTrailer).Length() > 4f))
                _blockedTruck = _blockedTrailer = null;

            if (_link != CouplingState.Searching)
            {
                if (!ValidRigPart(_tractor) || !ValidRigPart(_trailer)) { StopCoupling(); return; }
                if (truck != null && truck != _tractor &&
                    (_link == CouplingState.Physical || _link == CouplingState.PhysicalPending))
                {
                    StopCoupling();
                    return;
                }
                if (_tractor.IsAttachedToTrailer && _tractor.TrailerVehicle == _trailer)
                {
                    _link = CouplingState.Native;
                    if (truck != null && truck != _tractor) ForgetLink(false);
                    return;
                }
                if (_link == CouplingState.Native) { ForgetLink(true); return; }
                if (_trailer.AttachedEntity == _tractor)
                {
                    if (_link != CouplingState.Physical)
                        Function.Call(Hash.SET_TRAILER_LEGS_RAISED, _trailer.Handle);
                    _link = CouplingState.Physical;
                    return;
                }
                if (_link == CouplingState.Physical) { ForgetLink(true); return; }
                if (now - _attemptAt < 250) return;
                if (_link == CouplingState.NativePending && truck == _tractor &&
                    Gap(truck, _trailer).Length() > 1.45f)
                {
                    if (!ReadyToCouple(truck, _trailer)) ForgetLink(false);
                    return;
                }
                if (_link == CouplingState.NativePending && truck == _tractor && !_tractor.IsAttachedToTrailer)
                    TryPhysical(now);
                else ForgetLink(true);
                return;
            }
            if (truck == null || now < _nextCoupling) return;
            _nextCoupling = now + 100;
            if (truck.IsAttachedToTrailer)
            {
                Vehicle connected = truck.TrailerVehicle;
                if (ValidRigPart(connected))
                {
                    _tractor = truck;
                    _trailer = connected;
                    _link = CouplingState.Native;
                }
                return;
            }
            if (truck.Speed > 5f || truck.IsPositionFrozen || truck.IsTrailer ||
                Vector3.Dot(truck.Velocity, truck.ForwardVector) > 0.35f) return;
            Vehicle candidate = FindTrailer(truck, true);
            if (candidate == null) return;
            if (candidate.IsPositionFrozen)
            {
                if (!_unfreezeOnEntry) return;
                candidate.IsPositionFrozen = false;
            }
            _tractor = truck;
            _trailer = candidate;
            _attemptAt = now;
            _link = CouplingState.NativePending;
            Function.Call(Hash.SET_TRAILER_ATTACHMENT_ENABLED, candidate.Handle, true);
            Function.Call(Hash.ATTACH_VEHICLE_TO_TRAILER, truck.Handle, candidate.Handle, 2.5f);
        }

        private readonly string _steeringPath = PluginStorage.FilePath("Weapons", "KeepSteering.json");
        private bool _keepSteering;
        private Vehicle _driven;
        private float _lastAngle;
        private readonly Dictionary<int, ParkedCar> _parked = new Dictionary<int, ParkedCar>();
        private readonly List<int> _released = new List<int>();
        private sealed class ParkedCar
        {
            public Vehicle Vehicle;
            public float Angle;
        }

        private void InitKeepSteering()
        {
            try
            {
                if (SafeFiles.Exists(_steeringPath))
                    _keepSteering = bool.Parse(SafeFiles.Read(_steeringPath, s => bool.Parse(s)));
            }
            catch (Exception ex) { PluginLog.Error("KeepSteering load", ex); }
            var item = new NativeCheckboxItem("Оставлять колёса вывернутыми",
                "Сохраняет угол поворота колёс после выхода, пока за руль снова не сядут.", _keepSteering);
            item.CheckboxChanged += (sender, args) =>
            {
                _keepSteering = item.Checked;
                _driven = null;
                _parked.Clear();
                try { SafeFiles.Write(_steeringPath, _keepSteering ? "true" : "false", s => bool.Parse(s)); }
                catch (Exception ex) { PluginLog.Error("KeepSteering save", ex); }
            };
            _menu.Add(item);
        }

        private void UpdateSteering()
        {
            if (!_keepSteering) return;
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;
            Vehicle current = player.CurrentVehicle;
            if (current != null && (!current.Exists() || current.Driver != player)) current = null;
            if (_driven != null && _driven != current)
            {
                if (_driven.Exists() && Math.Abs(_lastAngle) > 0.1f)
                    _parked[_driven.Handle] = new ParkedCar { Vehicle = _driven, Angle = _lastAngle };
                _driven = null;
            }
            if (current != null)
            {
                _parked.Remove(current.Handle);
                if (_driven == null || !player.IsExitingVehicle)
                    _lastAngle = current.SteeringAngle;
                else current.SteeringAngle = _lastAngle;
                _driven = current;
            }
            _released.Clear();
            foreach (var pair in _parked)
            {
                Vehicle car = pair.Value.Vehicle;
                if (!car.Exists() || car.Driver != null || car.IsDead) _released.Add(pair.Key);
                else car.SteeringAngle = pair.Value.Angle;
            }
            foreach (int id in _released) _parked.Remove(id);
        }

        private readonly string _fallsPath = PluginStorage.FilePath("Weapons", "FunnyFallsSettings.json");
        private NativeCheckboxItem _looseFalls;
        private int _nextScan;
        private sealed class Rider
        {
            public Ped Actor;
            public Vector3 Back;
            public int Seen;
        }
        private sealed class Support
        {
            public Prop Object;
            public Vector3 Previous, Origin, Drift;
            public int Sample, Contact, LastTouch;
            public bool Armed, Fired;
            public readonly Dictionary<int, Rider> Riders = new Dictionary<int, Rider>();
        }
        private sealed class Recoil
        {
            public Rider Rider;
            public int Start, NextTry, Attempts;
            public bool Restore, Pushed;
        }
        private readonly Dictionary<int, Recoil> _recoils = new Dictionary<int, Recoil>();
        private readonly Dictionary<int, Support> _supports = new Dictionary<int, Support>();
        private readonly List<int> _expired = new List<int>();

        private void EndAllFalls()
        {
            foreach (var hit in _recoils.Values)
                try { RestoreActor(hit); }
                catch (Exception ex) { PluginLog.Error("Support recoil cleanup", ex); }
            _queued = _pushed = 0;
            _recoils.Clear();
            _supports.Clear();
            _nextScan = 0;
        }

        private static void RestoreActor(Recoil hit)
        {
            Ped ped = hit.Rider.Actor;
            if (hit.Restore && ped.Exists()) ped.CanRagdoll = false;
        }

        private int _queued, _pushed, _reportAt;
        private void UpdateRecoil(int now)
        {
            _expired.Clear();
            foreach (var pair in _recoils)
            {
                var hit = pair.Value;
                var ped = hit.Rider.Actor;
                int age = now - hit.Start;
                try
                {
                    if (!ped.Exists() || ped.IsDead || ped.IsInVehicle() ||
                        ped.Handle == Game.Player.Character.Handle || age >= 6000 ||
                        (age > 1200 && !ped.IsRagdoll))
                    {
                        _expired.Add(pair.Key);
                        RestoreActor(hit);
                        continue;
                    }
                    if (hit.Pushed)
                    {
                        if (age < 300 && ped.IsRagdoll)
                        {
                            Vector3 v = ped.Velocity;
                            if (v.Z > 1f) ped.Velocity = new Vector3(v.X, v.Y, 0f);
                        }
                        continue;
                    }
                    if (age > 220) continue;
                    if (!ped.IsRagdoll)
                    {
                        if (now < hit.NextTry || hit.Attempts >= 3) continue;
                        hit.Attempts++;
                        hit.NextTry = now + 60;
                        if (!ped.CanRagdoll) ped.CanRagdoll = true;
                        Function.Call(Hash.SET_PED_TO_RAGDOLL, ped.Handle, 1300, 1800, 0, false, false, false);
                        continue;
                    }
                    // Give every actor the same horizontal recoil, independent of body mass.
                    Vector3 back = hit.Rider.Back;
                    Vector3 velocity = ped.Velocity;
                    if (velocity.Z < -4f) continue;
                    ped.Velocity = new Vector3(back.X * 1.65f, back.Y * 1.65f, Math.Min(0f, velocity.Z));
                    ped.ApplyWorldForceWorldOffset(back * 1.2f, Vector3.Zero,
                        ForceType.InternalImpulse, RagdollComponent.Spine3, true, false, true);
                    hit.Pushed = true;
                    _pushed++;
                }
                catch (Exception ex) { PluginLog.Error("Support recoil", ex); }
            }
            foreach (int id in _expired) _recoils.Remove(id);
            if (_queued > 0 && now >= _reportAt)
            {
                PluginLog.Error("Support recoil", "selected=" + _queued + ", impulses=" + _pushed);
                _queued = _pushed = 0;
            }
        }

        private static bool Movable(Prop prop)
        {
            return prop != null && prop.Exists() && !prop.IsPositionFrozen &&
                !Function.Call<bool>(Hash.IS_ENTITY_ATTACHED, prop.Handle);
        }

        private Support Track(Prop prop, int now)
        {
            Support support;
            if (!_supports.TryGetValue(prop.Handle, out support))
            {
                support = new Support { Object = prop, Previous = prop.Position, Sample = now };
                _supports.Add(prop.Handle, support);
            }
            return support;
        }

        private static void Remember(Support support, Ped ped, int now)
        {
            support.Riders[ped.Handle] = new Rider { Actor = ped, Seen = now,
                Back = RotationToDirection(ped.Rotation) * -1f };
        }

        private void ScanSupports(Ped player, int now)
        {
            _expired.Clear();
            foreach (var pair in _supports)
            {
                var obj = pair.Value.Object;
                if (!Movable(obj) || (obj.Position - player.Position).Length() > 70f) _expired.Add(pair.Key);
            }
            foreach (int id in _expired) _supports.Remove(id);
            foreach (Prop prop in World.GetNearbyProps(player.Position, 22f))
                if (Movable(prop)) Track(prop, now);
            foreach (var support in _supports.Values)
            {
                if (support.Armed) continue;
                _expired.Clear();
                foreach (var entry in support.Riders)
                    if (now - entry.Value.Seen > 180) _expired.Add(entry.Key);
                foreach (int id in _expired) support.Riders.Remove(id);
            }
            foreach (Ped ped in World.GetNearbyPeds(player.Position, 65f))
            {
                if (!ped.Exists() || ped.Handle == player.Handle || _recoils.ContainsKey(ped.Handle) ||
                    ped.IsDead || !ped.IsHuman || ped.IsInVehicle() || ped.IsRagdoll || ped.IsFalling) continue;
                Prop prop = ped.GroundEntity as Prop;
                if (prop == null)
                {
                    Vector3 pos = ped.Position;
                    prop = World.Raycast(pos, pos - new Vector3(0f, 0f, 1.65f),
                        IntersectFlags.Map | IntersectFlags.Objects, ped).HitEntity as Prop;
                }
                if (!Movable(prop)) continue;
                Support support = Track(prop, now);
                if (!support.Armed) Remember(support, ped, now);
            }
        }

        private void CaptureContacts(Support support, Ped player, int now)
        {
            foreach (Ped ped in World.GetNearbyPeds(player.Position, 65f))
            {
                if (!ped.Exists() || ped.Handle == player.Handle || !ped.IsHuman || ped.IsDead ||
                    ped.IsInVehicle() || _recoils.ContainsKey(ped.Handle)) continue;
                if (AreEntitiesTouching(ped, support.Object) && !support.Riders.ContainsKey(ped.Handle))
                    Remember(support, ped, now);
            }
        }

        private void CheckImpact(Support support, Ped player, Vehicle vehicle, int now)
        {
            Prop obj = support.Object;
            if (!Movable(obj)) { support.Armed = false; support.Fired = false; return; }
            Vector3 position = obj.Position;
            bool touching = AreEntitiesTouching(player, obj) ||
                (vehicle != null && AreEntitiesTouching(vehicle, obj));
            if (touching)
            {
                support.LastTouch = now;
                if (!support.Armed && !support.Fired)
                {
                    support.Armed = true;
                    support.Contact = now;
                    support.Origin = support.Previous;
                    CaptureContacts(support, player, now);
                }
            }
            else if (now - support.LastTouch > 100)
            {
                support.Armed = support.Fired = false;
            }
            if (support.Armed)
            {
                int age = now - support.Contact;
                Vector3 shift = position - support.Origin;
                Vector3 unexpected = shift - support.Drift * ((now - support.Sample) * 0.001f);
                if (age > 300 || shift.Length() > 10f)
                {
                    support.Armed = false;
                    support.Fired = true;
                }
                else if (shift.Length() >= 0.045f && unexpected.Length() >= 0.035f)
                {
                    support.Fired = true;
                    support.Armed = false;
                    foreach (var rider in support.Riders.Values)
                    {
                        Ped ped = rider.Actor;
                        if (support.Contact - rider.Seen > 180 || !ped.Exists() || ped.Handle == player.Handle ||
                            ped.IsDead || ped.IsInVehicle() || _recoils.ContainsKey(ped.Handle)) continue;
                        _recoils.Add(ped.Handle, new Recoil { Rider = rider, Restore = !ped.CanRagdoll, Start = now });
                        _queued++;
                        _reportAt = now + 450;
                    }
                }
            }
            if (!support.Armed)
            {
                support.Previous = position;
                support.Sample = now;
                support.Drift = obj.Velocity;
            }
        }

        public sealed class FallSettings { public bool Enabled { get; set; } }

        private static FallSettings ParseFalls(string json)
        {
            var value = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<FallSettings>(json);
            if (value == null) throw new System.IO.InvalidDataException("FunnyFallsSettings");
            return value;
        }

        private void InitLooseFalls()
        {
            bool enabled = false;
            try
            {
                if (SafeFiles.Exists(_fallsPath))
                    enabled = ParseFalls(SafeFiles.Read(_fallsPath, s => ParseFalls(s))).Enabled;
            }
            catch (Exception ex) { PluginLog.Error("FunnyFalls load", ex); }
            _looseFalls = new NativeCheckboxItem("Смешно падают",
                "Сдвинь свободный объект ударом пешком или на транспорте, чтобы NPC на нём откинулись назад.", enabled);
            _looseFalls.CheckboxChanged += (sender, args) =>
            {
                EndAllFalls();
                try
                {
                    SafeFiles.Write(_fallsPath, _looseFalls.Checked ? "{\"Enabled\":true}" : "{\"Enabled\":false}", s => ParseFalls(s));
                }
                catch (Exception ex) { PluginLog.Error("FunnyFalls save", ex); }
            };
            _menu.Add(_looseFalls);
        }

        private void UpdateLooseFalls()
        {
            if (_looseFalls == null || !_looseFalls.Checked) return;
            int now = Game.GameTime;
            Ped player = Game.Player.Character;
            if (player != null && player.Exists() && !player.IsDead)
            {
                if (now >= _nextScan)
                {
                    _nextScan = now + 80;
                    ScanSupports(player, now);
                }
                Vehicle vehicle = player.CurrentVehicle;
                foreach (Support support in _supports.Values)
                    CheckImpact(support, player, vehicle, now);
            }
            UpdateRecoil(now);
        }

        private void OnToggleSlipperyRagdoll(object sender, EventArgs e)
        {
            _slipperyRagdollEnabled = _slipperyRagdollCheckbox.Checked;
            if (!_slipperyRagdollEnabled)
            {
                _slipperyCancelledForCurrentFall = false;
                RestoreRagdollFriction();
            }
        }

        private void UpdateSlipperyRagdoll()
        {
            Ped player = Game.Player.Character;
            if (!_slipperyRagdollEnabled || player == null || !player.Exists() ||
                player.IsDead || player.IsInVehicle() || !player.IsRagdoll)
            {
                _slipperyCancelledForCurrentFall = false;
                RestoreRagdollFriction();
                return;
            }

            bool forwardPressed = Function.Call<bool>(Hash.IS_CONTROL_PRESSED, 0, 32) ||
                Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, 32);
            if (_frictionPed == null && !_slipperyCancelledForCurrentFall)
                _slipperyForwardReleased = !forwardPressed;
            if (!forwardPressed)
                _slipperyForwardReleased = true;
            if (_slipperyForwardReleased && forwardPressed)
            {
                _slipperyCancelledForCurrentFall = true;
                RestoreRagdollFriction();
            }
            if (_slipperyCancelledForCurrentFall)
                return;

            if (_frictionPed != null && _frictionPed.Handle == player.Handle)
                return;

            RestoreRagdollFriction();
            try
            {
                var friction = player.Euphoria.SetFrictionScale;
                friction.Scale = 0.12f;
                friction.Mask = "fb";
                friction.Start();
                _frictionPed = player;
            }
            catch (Exception ex)
            {
                _slipperyRagdollEnabled = false;
                _slipperyRagdollCheckbox.Checked = false;
                PluginLog.Error("WeaponManager", "SlipperyRagdoll: " + ex);
            }
        }

        private void RestoreRagdollFriction()
        {
            Ped ped = _frictionPed;
            _frictionPed = null;
            if (ped == null) return;

            try
            {
                if (!ped.Exists()) return;
                var friction = ped.Euphoria.SetFrictionScale;
                friction.Stop();
                friction.Scale = 1.0f;
                friction.Mask = "fb";
                friction.Start(100);
            }
            catch (Exception ex)
            {
                PluginLog.Error("WeaponManager", "RestoreRagdollFriction: " + ex);
            }
        }

        private void OnToggleWeapons(object sender, EventArgs e)
        {
            try
            {
                _weaponsEnabled = _giveWeaponsCheckbox.Checked;
                Ped player = Game.Player.Character;
                if (player == null || !player.Exists()) return;

                if (_weaponsEnabled)
                {
                    foreach (WeaponHash weapon in Enum.GetValues(typeof(WeaponHash)))
                    {
                        if (weapon == WeaponHash.Unarmed) continue;
                        try
                        {
                            Function.Call(Hash.GIVE_WEAPON_TO_PED, player.Handle, (int)weapon, 9999, false, true);
                        }
                        catch { }
                    }
                    Function.Call(Hash.SET_PED_CAN_SWITCH_WEAPON, player.Handle, true);
                    GTA.UI.Notification.PostTicker("~g~Оружие выдано", false);
                }
                else
                {
                    Function.Call(Hash.REMOVE_ALL_PED_WEAPONS, player.Handle, true);
                    GTA.UI.Notification.PostTicker("~r~Оружие убрано", false);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error("WeaponManager", "OnToggleWeapons: " + ex.Message);
            }
        }

        private void OnToggleVehiclePedKnockdown(object sender, EventArgs e)
        {
            try
            {
                _vehiclePedKnockdownEnabled = _vehiclePedKnockdownCheckbox.Checked;
                if (!_vehiclePedKnockdownEnabled)
                {
                    ResetVehicleKnockdownState();
                    GTA.UI.Notification.PostTicker("~r~Сбивание педов выключено", false);
                }
                else
                {
                    GTA.UI.Notification.PostTicker("~g~Сбивание педов включено", false);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error("WeaponManager", "OnToggleVehiclePedKnockdown: " + ex.Message);
            }
        }

        private void UpdateVehiclePedKnockdown()
        {
            if (!_vehiclePedKnockdownEnabled)
                return;

            Ped player = Game.Player.Character;
            if (player == null || !player.Exists() || !player.IsInVehicle())
            {
                ResetVehicleKnockdownState();
                return;
            }

            Vehicle vehicle = player.CurrentVehicle;
            if (vehicle == null || !vehicle.Exists())
            {
                ResetVehicleKnockdownState();
                return;
            }

            if (_activeVehicleHandle != vehicle.Handle)
            {
                ResetVehicleKnockdownState();
                _activeVehicleHandle = vehicle.Handle;
            }

            int now = Game.GameTime;
            Vector3 vehicleVelocity = GetEntityVelocity(vehicle);
            Vector3 velocityBeforeImpact = _lastVehicleVelocity.Length() > vehicleVelocity.Length()
                ? _lastVehicleVelocity
                : vehicleVelocity;

            vehicleVelocity = PreserveVehicleHorizontalSpeed(vehicle, vehicleVelocity, now);
            float speed = velocityBeforeImpact.Length();

            if (speed < MinVehicleSpeed)
            {
                _lastVehicleVelocity = vehicleVelocity;
                return;
            }

            Vector3 forward = velocityBeforeImpact;
            forward.Z = 0f;
            if (forward.Length() < 0.01f)
                forward = RotationToDirection(vehicle.Rotation);
            forward.Z = 0f;
            if (forward.Length() < 0.01f)
                return;
            forward.Normalize();

            Ped[] peds = World.GetNearbyPeds(vehicle.Position, NearbyPedSearchRadius);
            for (int i = 0; peds != null && i < peds.Length; i++)
            {
                Ped ped = peds[i];
                if (ped == null || !ped.Exists() || ped == player || ped.IsDead || ped.IsInVehicle())
                    continue;

                if (!AreEntitiesTouching(vehicle, ped))
                    continue;

                int lastHit;
                if (_lastVehicleHitByPed.TryGetValue(ped.Handle, out lastHit) && unchecked((uint)(now - lastHit)) < PedLaunchCooldownMs)
                    continue;

                LaunchPedFromVehicleHit(ped, forward, speed);
                _lastVehicleHitByPed[ped.Handle] = now;
                _keepVehicleMovingUntil = now + KeepVehicleMovingMs;
                _preservedVehicleVelocity = new Vector3(
                    velocityBeforeImpact.X * PreservedVehicleSpeedFactor,
                    velocityBeforeImpact.Y * PreservedVehicleSpeedFactor,
                    0f);
                vehicleVelocity = PreserveVehicleHorizontalSpeed(vehicle, GetEntityVelocity(vehicle), now);
            }

            _lastVehicleVelocity = vehicleVelocity;
        }

        private Vector3 PreserveVehicleHorizontalSpeed(Vehicle vehicle, Vector3 currentVelocity, int now)
        {
            if (now >= _keepVehicleMovingUntil)
                return currentVelocity;

            float preservedSpeed = (float)Math.Sqrt(
                _preservedVehicleVelocity.X * _preservedVehicleVelocity.X +
                _preservedVehicleVelocity.Y * _preservedVehicleVelocity.Y);
            float currentSpeed = (float)Math.Sqrt(
                currentVelocity.X * currentVelocity.X +
                currentVelocity.Y * currentVelocity.Y);
            if (preservedSpeed <= currentSpeed || preservedSpeed < 0.01f)
                return currentVelocity;

            Vector3 direction = new Vector3(currentVelocity.X, currentVelocity.Y, 0f);
            if (direction.Length() < 0.5f)
                direction = _preservedVehicleVelocity;
            direction.Normalize();

            Vector3 result = new Vector3(
                direction.X * preservedSpeed,
                direction.Y * preservedSpeed,
                currentVelocity.Z);
            Function.Call(Hash.SET_ENTITY_VELOCITY, vehicle.Handle, result.X, result.Y, result.Z);
            return result;
        }

        private static bool AreEntitiesTouching(Entity first, Entity second)
        {
            try
            {
                return Function.Call<bool>(Hash.IS_ENTITY_TOUCHING_ENTITY, first.Handle, second.Handle);
            }
            catch
            {
                return first.IsTouching(second);
            }
        }

        private void ResetVehicleKnockdownState()
        {
            _lastVehicleVelocity = Vector3.Zero;
            _preservedVehicleVelocity = Vector3.Zero;
            _keepVehicleMovingUntil = 0;
            _activeVehicleHandle = 0;
            _lastVehicleHitByPed.Clear();
        }

        private static void LaunchPedFromVehicleHit(Ped ped, Vector3 direction, float vehicleSpeed)
        {
            try
            {
                float launchSpeed = Math.Max(PedLaunchSpeed, vehicleSpeed * 1.45f);
                Function.Call(Hash.SET_PED_TO_RAGDOLL, ped.Handle, 2500, 3500, 0, true, true, false);
                Function.Call(Hash.SET_ENTITY_VELOCITY, ped.Handle,
                    direction.X * launchSpeed,
                    direction.Y * launchSpeed,
                    PedLaunchUpSpeed);
                Function.Call(Hash.APPLY_FORCE_TO_ENTITY, ped.Handle, 1,
                    direction.X * launchSpeed * 1.35f,
                    direction.Y * launchSpeed * 1.35f,
                    2.0f,
                    0f, 0f, 0f,
                    0, false, true, true, false, true);
            }
            catch (Exception ex)
            {
                PluginLog.Error("WeaponManager", "LaunchPedFromVehicleHit: " + ex.Message);
            }
        }

        private static Vector3 GetEntityVelocity(Entity entity)
        {
            try
            {
                return Function.Call<Vector3>(Hash.GET_ENTITY_VELOCITY, entity.Handle);
            }
            catch
            {
                return Vector3.Zero;
            }
        }

        private static Vector3 RotationToDirection(Vector3 rotation)
        {
            double z = rotation.Z * Math.PI / 180.0;
            return new Vector3((float)(-Math.Sin(z)), (float)Math.Cos(z), 0f);
        }

    }
}
