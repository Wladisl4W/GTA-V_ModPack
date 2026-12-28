using System;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;
using ModPack.Core;
using ModPack.Paint;

namespace ModPack.QuickPresetPaint
{
    public sealed class QuickPresetPaintPlugin : IGtaPlugin
    {
        private const string EffectAsset = "scr_rcbarry2";
        private const string EffectName = "scr_clown_bul";
        private static readonly string[] Banks = {
            @"SCRIPT\BARRY_02_CLOWN_A", @"SCRIPT\BARRY_02_CLOWN_B", @"SCRIPT\BARRY_02_CLOWN_C"
        };
        private int _loadedBanks, _nextBankRequest;

        private void RequestSound()
        {
            if (_loadedBanks == Banks.Length || Game.GameTime < _nextBankRequest) return;
            _nextBankRequest = Game.GameTime + 100;
            while (_loadedBanks < Banks.Length &&
                Function.Call<bool>(Hash.REQUEST_SCRIPT_AUDIO_BANK, Banks[_loadedBanks], false, -1))
                _loadedBanks++;
        }

        private readonly ObjectPool _pool = new ObjectPool();
        private readonly string _settingsPath = PluginStorage.FilePath("QuickPresetPaint", "QuickPresetPaintSettings.json");
        private NativeMenu _menu;
        private Settings _settings;
        private Vehicle _pendingEffectVehicle;
        private int _effectRequestedAt;

        private sealed class Settings
        {
            public bool Enabled { get; set; }
        }

        public void OnStart()
        {
            _settings = Load();
            _menu = new NativeMenu("Случайная покраска своей машины", "G — по последнему пресету");
            var enabled = new NativeCheckboxItem("Включить мод",
                "Клавиша G меняет цвет и раскраску текущей машины", _settings.Enabled);
            enabled.CheckboxChanged += (s, e) =>
            {
                _settings.Enabled = enabled.Checked;
                if (!_settings.Enabled) _pendingEffectVehicle = null;
                Save();
            };
            _menu.Add(enabled);
            _pool.Add(_menu);
            MenuRegistry.Register("QuickPresetPaint", _menu);
            if (_settings.Enabled) RequestSound();
            Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, EffectAsset);
        }

        private static void Flowers(Vehicle vehicle, float x, float y, float z, float size)
        {
            Function.Call(Hash.USE_PARTICLE_FX_ASSET, EffectAsset);
            Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_ON_ENTITY, EffectName, vehicle.Handle,
                x, y, z, 0f, 0f, 0f, size, false, false, false);
        }

        public void OnTick()
        {
            _pool.Process();
            if (_settings.Enabled) RequestSound();
            if (_pendingEffectVehicle == null) return;
            if (!Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, EffectAsset) &&
                unchecked((uint)(Game.GameTime - _effectRequestedAt)) < 2000u) return;
            Vehicle vehicle = _pendingEffectVehicle;
            _pendingEffectVehicle = null;
            if (vehicle == null || !vehicle.Exists() ||
                !Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, EffectAsset)) return;
            try
            {
                var bounds = vehicle.Model.Dimensions;
                var center = (bounds.Item1 + bounds.Item2) * 0.5f;
                var size = bounds.Item2 - bounds.Item1;
                float z = center.Z - Math.Min(0.35f, size.Z * 0.13f);
                float x = Math.Min(0.85f, size.X * 0.28f);
                float y = Math.Min(1.1f, size.Y * 0.19f);
                Flowers(vehicle, center.X, center.Y, z, 3.2f);
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    Flowers(vehicle, center.X + sign*x, center.Y, z, 2.6f);
                    if (size.X > 1.3f)
                    {
                        Flowers(vehicle, center.X + sign*x, center.Y + y, z, 2.3f);
                        Flowers(vehicle, center.X + sign*x, center.Y - y, z, 2.3f);
                    }
                }
            }
            catch (Exception ex) { PluginLog.Error("QuickPresetPaint effect", ex); }
            try
            {
                var pos = vehicle.Position;
                Function.Call(Hash.PLAY_SOUND_FROM_COORD, -1, "clown_die_wrapper",
                    pos.X, pos.Y, pos.Z, "BARRY_02_SOUNDSET", false, 0, false);
            }
            catch (Exception ex) { PluginLog.Error("QuickPresetPaint sound", ex); }
        }

        public void OnKeyDown(Keys key)
        {
            if (key != Keys.G || !_settings.Enabled || Game.IsPaused || _menu.Visible ||
                MenuTextInput.Active || ScriptCameraDirector.RenderingCam != null) return;
            Ped player = Game.Player.Character;
            Vehicle vehicle = player == null ? null : player.CurrentVehicle;
            if (vehicle == null || !vehicle.Exists()) return;
            PaintPlugin paint = PaintPlugin.Current;
            if (paint == null) return;
            string message;
            if (!paint.TryApplyLastPresetToVehicle(vehicle, out message))
            {
                if (!string.IsNullOrEmpty(message)) GTA.UI.Screen.ShowSubtitle(message, 2500);
                return;
            }
            _pendingEffectVehicle = vehicle;
            _effectRequestedAt = Game.GameTime;
            Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, EffectAsset);
        }

        private Settings Load()
        {
            try
            {
                if (SafeFiles.Exists(_settingsPath))
                    return new JavaScriptSerializer().Deserialize<Settings>(SafeFiles.Read(_settingsPath, Validate));
            }
            catch (Exception ex) { PluginLog.Error("QuickPresetPaint settings", ex); }
            PaintPlugin paint = PaintPlugin.Current;
            bool? previous = paint == null ? null : paint.LegacyQuickPresetPaintEnabled;
            var settings = new Settings { Enabled = previous ?? true };
            try { SafeFiles.Write(_settingsPath, new JavaScriptSerializer().Serialize(settings), Validate); }
            catch (Exception ex) { PluginLog.Error("QuickPresetPaint settings", ex); }
            return settings;
        }

        private static void Validate(string json)
        {
            if (new JavaScriptSerializer().Deserialize<Settings>(json) == null)
                throw new InvalidDataException("Invalid quick preset paint settings");
        }

        private void Save()
        {
            try { SafeFiles.Write(_settingsPath, new JavaScriptSerializer().Serialize(_settings), Validate); }
            catch (Exception ex) { PluginLog.Error("QuickPresetPaint save", ex); }
        }

        public void OnAbort()
        {
            for (int i = 0; i < _loadedBanks; i++)
                Function.Call(Hash.RELEASE_NAMED_SCRIPT_AUDIO_BANK, Banks[i]);
            _loadedBanks = 0;
            _pendingEffectVehicle = null;
            MenuRegistry.Unregister("QuickPresetPaint", _menu);
            if (_menu != null) _menu.Visible = false;
        }
    }
}
