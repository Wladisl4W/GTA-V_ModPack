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
        private const string EffectAsset = "scr_sr_tr";
        private const string EffectName = "scr_sr_tr_car_change";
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
            Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, EffectAsset);
        }

        public void OnTick()
        {
            _pool.Process();
            if (_pendingEffectVehicle == null) return;
            if (!Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, EffectAsset) &&
                unchecked((uint)(Game.GameTime - _effectRequestedAt)) < 2000u) return;
            Vehicle vehicle = _pendingEffectVehicle;
            _pendingEffectVehicle = null;
            if (vehicle == null || !vehicle.Exists() ||
                !Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, EffectAsset)) return;
            try
            {
                Function.Call(Hash.USE_PARTICLE_FX_ASSET, EffectAsset);
                Function.Call(Hash.START_PARTICLE_FX_NON_LOOPED_ON_ENTITY, EffectName, vehicle.Handle,
                    0f, 0f, 0f, 0f, 0f, 0f, 1.25f, false, false, false);
            }
            catch (Exception ex) { PluginLog.Error("QuickPresetPaint effect", ex); }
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
            try
            {
                Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "FocusIn", "HintCamSounds", true);
                Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "Event_Message_Purple",
                    "GTAO_FM_Events_Soundset", false);
            }
            catch (Exception ex) { PluginLog.Error("QuickPresetPaint sound", ex); }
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
            _pendingEffectVehicle = null;
            MenuRegistry.Unregister("QuickPresetPaint", _menu);
            if (_menu != null) _menu.Visible = false;
        }
    }
}
