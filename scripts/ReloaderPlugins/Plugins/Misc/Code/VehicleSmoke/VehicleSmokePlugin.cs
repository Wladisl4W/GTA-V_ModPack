using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;
using ModPack.Core;

namespace ModPack.VehicleSmoke
{
    public sealed class VehicleSmokePlugin : IGtaPlugin
    {
        private const int VkMouse5 = 0x06;
        private const string Asset = "scr_ar_planes";
        private const string Effect = "scr_ar_trail_smoke";
        private static readonly int[] SmokeSizes = CreateSmokeSizes();
        private static readonly int[] RainbowChances = CreateRainbowChances();
        // Standard GTA paint indices; custom RGB paint is read directly from the vehicle.
        private static readonly int[] PaintRgb = {
            0x0d1116, 0x1c1d21, 0x32383d, 0x454b4f, 0x999da0, 0xc2c4c6, 0x979a97, 0x637380,
            0x63625c, 0x3c3f47, 0x444e54, 0x1d2129, 0x13181f, 0x26282a, 0x515554, 0x151921,
            0x1e2429, 0x333a3c, 0x8c9095, 0x39434d, 0x506272, 0x1e232f, 0x363a3f, 0xa0a199,
            0xd3d3d3, 0xb7bfca, 0x778794, 0xc00e1a, 0xda1918, 0xb6111b, 0xa51e23, 0x7b1a22,
            0x8e1b1f, 0x6f1818, 0x49111d, 0xb60f25, 0xd44a17, 0xc2944f, 0xf78616, 0xcf1f21,
            0x732021, 0xf27d20, 0xffc91f, 0x9c1016, 0xde0f18, 0x8f1e17, 0xa94744, 0xb16c51,
            0x371c25, 0x132428, 0x122e2b, 0x12383c, 0x31423f, 0x155c2d, 0x1b6770, 0x66b81f,
            0x22383e, 0x1d5a3f, 0x2d423f, 0x45594b, 0x65867f, 0x222e46, 0x233155, 0x304c7e,
            0x47578f, 0x637ba7, 0x394762, 0xd6e7f1, 0x76afbe, 0x345e72, 0x0b9cf1, 0x2f2d52,
            0x282c4d, 0x2354a1, 0x6ea3c6, 0x112552, 0x1b203e, 0x275190, 0x608592, 0x2446a8,
            0x4271e1, 0x3b39e0, 0x1f2852, 0x253aa7, 0x1c3551, 0x4c5f81, 0x58688e, 0x74b5d8,
            0xffcf20, 0xfbe212, 0x916532, 0xe0e13d, 0x98d223, 0x9b8c78, 0x503218, 0x473f2b,
            0x221b19, 0x653f23, 0x775c3e, 0xac9975, 0x6c6b4b, 0x402e2b, 0xa4965f, 0x46231a,
            0x752b19, 0xbfae7b, 0xdfd5b2, 0xf7edd5, 0x3a2a1b, 0x785f33, 0xb5a079, 0xfffff6,
            0xeaeaea, 0xb0ab94, 0x453831, 0x2a282b, 0x726c57, 0x6a747c, 0x354158, 0x9ba0a8,
            0x5870a1, 0xeae6de, 0xdfddd0, 0xf2ad2e, 0xf9a458, 0x83c566, 0xf1cc40, 0x4cc3da,
            0x4e6443, 0xbcac8f, 0xf8b658, 0xfcf9f1, 0xfffffb, 0x81844c, 0xffffff, 0xf21f99,
            0xfdd6cd, 0xdf5891, 0xf6ae20, 0xb0ee6e, 0x08e9fa, 0x0a0c17, 0x0c0d18, 0x0e0d14,
            0x9f9e8a, 0x621276, 0x0b1421, 0x11141a, 0x6b1f7b, 0x1e1d22, 0xbc1917, 0x2d362a,
            0x696748, 0x7a6c55, 0xc3b492, 0x5a6352, 0x81827f, 0xafd6e4, 0x7a6440, 0x7f6a48
        };
        private static readonly uint CurrentProcessId = (uint)Process.GetCurrentProcess().Id;
        private readonly ObjectPool _pool = new ObjectPool();
        private readonly Random _random = new Random();
        private readonly string _settingsPath = PluginStorage.FilePath("VehicleSmoke", "VehicleSmokeSettings.json");
        private NativeMenu _menu;
        private Settings _settings;
        private Vehicle _vehicle;
        private readonly int[] _fx = new int[8];
        private int _nextFxRetry;
        private int _nextColorUpdate, _rainbowStartTime;
        private bool _on, _wasDown, _rainbow;
        private Color _color;

        private sealed class Settings
        {
            public bool Enabled { get; set; }
            public bool MatchPrimary { get; set; }
            public bool FromExhaust { get; set; }
            public int SizePercent { get; set; }
            public int? RainbowChance { get; set; }
        }

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        private static int[] CreateSmokeSizes()
        {
            var sizes = new int[30];
            for (int i = 0; i < sizes.Length; i++) sizes[i] = (i + 1) * 5;
            return sizes;
        }

        private static int[] CreateRainbowChances()
        {
            var chances = new int[101];
            for (int i = 0; i < chances.Length; i++) chances[i] = i;
            return chances;
        }

        public void OnStart()
        {
            _settings = Load();
            if (!SafeFiles.Exists(_settingsPath)) Save();
            _menu = new NativeMenu("Дымовая завеса", "Mouse5 — включить/выключить");
            var enabled = new NativeCheckboxItem("Включить мод", "Разрешить дымовую завесу на Mouse5", _settings.Enabled);
            var match = new NativeCheckboxItem("Цвет основной краски", "Дым меняет цвет вместе с кузовом. Если выключено, цвет выбирается случайно при включении.", _settings.MatchPrimary);
            var rainbowChance = new NativeListItem<int>("Шанс радужного дыма", "При каждом включении Mouse5, от 0 до 100%", RainbowChances);
            rainbowChance.SelectedIndex = _settings.RainbowChance.Value;
            var exhaust = new NativeCheckboxItem("Дым из выхлопных труб", "Выпускать дым из найденных выхлопных труб", _settings.FromExhaust);
            var size = new NativeListItem<int>("Размер дыма", "Масштаб струи в процентах", SmokeSizes);
            size.SelectedIndex = Array.IndexOf(SmokeSizes, _settings.SizePercent);
            enabled.CheckboxChanged += (s, e) => { _settings.Enabled = enabled.Checked; if (!_settings.Enabled) Stop(); Save(); };
            match.CheckboxChanged += (s, e) => { _settings.MatchPrimary = match.Checked; Save(); };
            rainbowChance.ItemChanged += (s, e) => { _settings.RainbowChance = rainbowChance.SelectedItem; Save(); };
            exhaust.CheckboxChanged += (s, e) => { _settings.FromExhaust = exhaust.Checked; Save(); RestartFx(); };
            size.ItemChanged += (s, e) => { _settings.SizePercent = size.SelectedItem; Save(); RestartFx(); };
            _menu.Add(enabled); _menu.Add(match); _menu.Add(rainbowChance); _menu.Add(exhaust); _menu.Add(size); _pool.Add(_menu);
            MenuRegistry.Register("VehicleSmoke", _menu);
            _wasDown = IsMouse5Down();
        }

        public void OnTick()
        {
            _pool.Process();
            bool down = IsMouse5Down();
            bool pressed = down && !_wasDown;
            _wasDown = down;
            if (_on && (_vehicle == null || !_vehicle.Exists() || Game.Player.Character == null ||
                !Game.Player.Character.IsInVehicle(_vehicle))) Stop();
            if (_on && !HasFx() && Game.GameTime >= _nextFxRetry)
            {
                _nextFxRetry = Game.GameTime + 250;
                try { StartFx(); }
                catch (Exception ex) { PluginLog.Error("VehicleSmoke effect", ex); Stop(); }
            }
            if (_on && (_rainbow || _settings.MatchPrimary) && Game.GameTime >= _nextColorUpdate)
            {
                _nextColorUpdate = Game.GameTime + 50;
                try
                {
                    Color next = _rainbow ? RainbowColor(unchecked(Game.GameTime - _rainbowStartTime))
                        : PrimaryColor(_vehicle);
                    if (next.ToArgb() != _color.ToArgb())
                    {
                        _color = next;
                        foreach (int fx in _fx) ColorFx(fx, next);
                    }
                }
                catch (Exception ex) { PluginLog.Error("VehicleSmoke color", ex); Stop(); }
            }
            if (!pressed || !_settings.Enabled || Game.IsPaused || _menu.Visible || MenuTextInput.Active ||
                ScriptCameraDirector.RenderingCam != null) return;
            if (_on)
            {
                Stop();
                return;
            }
            Ped player = Game.Player.Character;
            Vehicle vehicle = player == null ? null : player.CurrentVehicle;
            if (vehicle == null || !vehicle.Exists()) return;
            try
            {
                _rainbow = _random.Next(100) < _settings.RainbowChance.Value;
                _rainbowStartTime = Game.GameTime;
                _nextColorUpdate = Game.GameTime + 50;
                _color = _rainbow ? RainbowColor(0) : _settings.MatchPrimary ? PrimaryColor(vehicle) :
                    Color.FromArgb(_random.Next(80, 256), _random.Next(80, 256), _random.Next(80, 256));
                _vehicle = vehicle;
                _on = true;
                StartFx();
            }
            catch (Exception ex) { Stop(); PluginLog.Error("VehicleSmoke start", ex); }
        }

        private void StartFx()
        {
            Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, Asset);
            if (!Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, Asset)) return;
            if (_settings.FromExhaust)
            {
                for (int i = 0; i < _fx.Length; i++)
                {
                    string boneName = i == 0 ? "exhaust" : "exhaust_" + (i + 1);
                    int bone = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, _vehicle.Handle, boneName);
                    if (bone >= 0) _fx[i] = StartOneBone(bone);
                }
                if (HasFx()) return;
            }
            GTA.Math.Vector3 min, max;
            _vehicle.Model.GetDimensions(out min, out max);
            bool motorcycle = Function.Call<int>(Hash.GET_VEHICLE_CLASS, _vehicle.Handle) == 8;
            float rear = min.Y - (motorcycle ? 0.25f : 0.3f);
            float height = motorcycle ? Math.Max(0.45f, min.Z + 0.65f) : Math.Max(0.35f, min.Z + 0.5f);
            _fx[0] = StartOne(rear, height);
        }

        private int StartOneBone(int bone)
        {
            Function.Call(Hash.USE_PARTICLE_FX_ASSET, Asset);
            int fx = Function.Call<int>(Hash.START_PARTICLE_FX_LOOPED_ON_ENTITY_BONE, Effect, _vehicle.Handle,
                0f, 0f, 0f, 0f, 0f, 0f, bone,
                _settings.SizePercent / 100f, false, false, false);
            ColorFx(fx, _color);
            return fx;
        }

        private int StartOne(float y, float z)
        {
            Function.Call(Hash.USE_PARTICLE_FX_ASSET, Asset);
            int fx = Function.Call<int>(Hash.START_PARTICLE_FX_LOOPED_ON_ENTITY, Effect, _vehicle.Handle,
                0f, y, z, 0f, 0f, 0f,
                _settings.SizePercent / 100f, false, false, false);
            ColorFx(fx, _color);
            return fx;
        }

        private static void ColorFx(int fx, Color color)
        {
            if (fx != 0)
            {
                Function.Call(Hash.SET_PARTICLE_FX_LOOPED_COLOUR, fx,
                    color.R / 255f, color.G / 255f, color.B / 255f, false);
                Function.Call(Hash.SET_PARTICLE_FX_LOOPED_ALPHA, fx, 1.0f);
            }
        }

        private static Color RainbowColor(int elapsedMs)
        {
            float hue = (elapsedMs % 3600) / 10f;
            float sector = hue / 60f;
            int part = (int)sector;
            int moving = (int)(255f * (sector - part));
            switch (part)
            {
                case 0: return Color.FromArgb(255, moving, 0);
                case 1: return Color.FromArgb(255 - moving, 255, 0);
                case 2: return Color.FromArgb(0, 255, moving);
                case 3: return Color.FromArgb(0, 255 - moving, 255);
                case 4: return Color.FromArgb(moving, 0, 255);
                default: return Color.FromArgb(255, 0, 255 - moving);
            }
        }

        private static Color PrimaryColor(Vehicle vehicle)
        {
            if (!Function.Call<bool>(Hash.GET_IS_VEHICLE_PRIMARY_COLOUR_CUSTOM, vehicle.Handle))
            {
                var primary = new OutputArgument(); var secondary = new OutputArgument();
                Function.Call(Hash.GET_VEHICLE_COLOURS, vehicle.Handle, primary, secondary);
                int index = primary.GetResult<int>();
                if (index >= 0 && index < PaintRgb.Length) return Color.FromArgb(255, Color.FromArgb(PaintRgb[index]));
                return Color.White;
            }
            var r = new OutputArgument(); var g = new OutputArgument(); var b = new OutputArgument();
            Function.Call(Hash.GET_VEHICLE_CUSTOM_PRIMARY_COLOUR, vehicle.Handle, r, g, b);
            return Color.FromArgb(Math.Max(0, Math.Min(255, r.GetResult<int>())),
                Math.Max(0, Math.Min(255, g.GetResult<int>())), Math.Max(0, Math.Min(255, b.GetResult<int>())));
        }

        private bool HasFx()
        {
            foreach (int fx in _fx) if (fx != 0) return true;
            return false;
        }

        private void RestartFx()
        {
            if (!_on) return;
            StopFx();
            try { StartFx(); }
            catch (Exception ex) { PluginLog.Error("VehicleSmoke restart", ex); Stop(); }
        }

        private void StopFx()
        {
            for (int i = 0; i < _fx.Length; i++)
            {
                try { if (_fx[i] != 0) Function.Call(Hash.STOP_PARTICLE_FX_LOOPED, _fx[i], false); }
                catch (Exception ex) { PluginLog.Error("VehicleSmoke stop", ex); }
                _fx[i] = 0;
            }
        }

        private void Stop()
        {
            _on = false;
            _rainbow = false;
            StopFx();
            _vehicle = null;
        }

        private bool IsMouse5Down()
        {
            uint process;
            IntPtr window = GetForegroundWindow();
            return window != IntPtr.Zero && GetWindowThreadProcessId(window, out process) != 0 &&
                process == CurrentProcessId && (GetAsyncKeyState(VkMouse5) & 0x8000) != 0;
        }

        private Settings Load()
        {
            try
            {
                if (SafeFiles.Exists(_settingsPath))
                {
                    var settings = new JavaScriptSerializer().Deserialize<Settings>(SafeFiles.Read(_settingsPath, ValidateSettings));
                    if (settings.SizePercent == 0) settings.SizePercent = 80;
                    else if (settings.SizePercent > 150) settings.SizePercent = 150;
                    else if (settings.SizePercent < 5) settings.SizePercent = 5;
                    if (!settings.RainbowChance.HasValue) settings.RainbowChance = 3;
                    return settings;
                }
            }
            catch (Exception ex) { PluginLog.Error("VehicleSmoke load", ex); }
            return new Settings { SizePercent = 80, RainbowChance = 3 };
        }

        private static void ValidateSettings(string json)
        {
            var settings = new JavaScriptSerializer().Deserialize<Settings>(json);
            if (settings == null || settings.SizePercent < 0 || settings.SizePercent > 180 ||
                (settings.SizePercent != 0 && settings.SizePercent % 5 != 0) ||
                (settings.RainbowChance.HasValue && (settings.RainbowChance.Value < 0 || settings.RainbowChance.Value > 100)))
                throw new InvalidDataException("Invalid VehicleSmoke settings");
        }

        private void Save()
        {
            try { SafeFiles.Write(_settingsPath, new JavaScriptSerializer().Serialize(_settings), ValidateSettings); }
            catch (Exception ex) { PluginLog.Error("VehicleSmoke save", ex); }
        }

        public void OnKeyDown(Keys key) { }
        public void OnAbort() { Stop(); MenuRegistry.Unregister("VehicleSmoke", _menu); _menu.Visible = false; }
    }
}
