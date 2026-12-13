using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using GTA;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;
using ModPack.Core;

namespace ModPack.PedLod
{
    public sealed class PedLodPlugin : IGtaPlugin
    {
        private const int ScanIntervalMs = 750;
        private static readonly int[] Distances = { 0, 100, 150, 200, 300, 500 };
        private static readonly string[] Labels = { "Обычная", "100 м", "150 м", "200 м", "300 м", "500 м" };
        private static readonly float[] WorldScales = { 1f, 1.25f, 1.5f, 2f, 3f, 4f };
        private static readonly string[] WorldLabels = { "Обычная", "×1,25", "×1,5", "×2", "×3", "×4" };

        private readonly ObjectPool _pool = new ObjectPool();
        private readonly Dictionary<int, PedState> _modified = new Dictionary<int, PedState>();
        private readonly string _settingsPath = PluginStorage.FilePath("PedLod", "PedLodSettings.json");
        private readonly string _legacyWorldSettingsPath = PluginStorage.FilePath("WorldLod", "WorldLodSettings.json");
        private NativeMenu _menu;
        private int _distance;
        private float _worldScale;
        private bool _farShadows;
        private int _nextScan;

        private sealed class Settings
        {
            public int Distance { get; set; }
            public float WorldScale { get; set; }
            public bool FarShadows { get; set; }
        }

        private sealed class LegacyWorldSettings
        {
            public float WorldScale { get; set; }
            public bool FarShadows { get; set; }
        }

        private sealed class PedState
        {
            public Ped Ped;
            public IntPtr Address;
            public int OriginalDistance;
        }

        public void OnStart()
        {
            Settings settings = LoadSettings();
            _distance = settings.Distance;
            _worldScale = settings.WorldScale;
            _farShadows = settings.FarShadows;
            _menu = new NativeMenu("Детализация и тени", "Педы, мир и дальние тени");
            var distance = new NativeListItem<string>("Детализация педов", "Для всех загруженных педов; большие значения могут снижать FPS", Labels);
            distance.SelectedIndex = Array.IndexOf(Distances, _distance);
            distance.ItemChanged += (sender, args) => SelectDistance(Distances[args.Index]);
            _menu.Add(distance);

            var world = new NativeListItem<string>("Прорисовка мира", "Общий множитель LOD; может влиять также на педов и машины", WorldLabels);
            world.SelectedIndex = Array.IndexOf(WorldScales, _worldScale);
            world.ItemChanged += (sender, args) => SelectWorld(WorldScales[args.Index]);
            _menu.Add(world);

            var shadows = new NativeCheckboxItem("Дальние тени", "Дальность теней всей сцены, включая машины", _farShadows);
            shadows.CheckboxChanged += (sender, args) => SelectShadows(shadows.Checked);
            _menu.Add(shadows);
            _pool.Add(_menu);
            MenuRegistry.Register("PedLod", _menu);
            if (_distance > 0) ApplyToAll();
        }

        public void OnTick()
        {
            _pool.Process();
            if (_worldScale > 1f)
            {
                try { Function.Call(Hash.OVERRIDE_LODSCALE_THIS_FRAME, _worldScale); }
                catch (Exception ex) { PluginLog.Error("PedLod world", ex); }
            }
            if (_farShadows) SetFarShadows(true);
            if (_distance == 0 || Game.GameTime < _nextScan) return;
            _nextScan = Game.GameTime + ScanIntervalMs;
            try { ApplyToAll(); }
            catch (Exception ex) { PluginLog.Error("PedLod scan", ex); }
        }

        public void OnKeyDown(Keys key) { }

        public void OnAbort()
        {
            MenuRegistry.Unregister("PedLod", _menu);
            _pool.HideAll();
            RestoreAll();
            if (_farShadows) SetFarShadows(false);
        }

        private void SelectDistance(int distance)
        {
            if (_distance == distance) return;
            _distance = distance;
            SaveSettings();
            if (_distance == 0) RestoreAll();
            else
            {
                try { ApplyToAll(); }
                catch (Exception ex) { PluginLog.Error("PedLod apply", ex); }
            }
            _nextScan = Game.GameTime + ScanIntervalMs;
        }

        private void SelectWorld(float scale)
        {
            if (_worldScale == scale) return;
            _worldScale = scale;
            SaveSettings();
        }

        private void SelectShadows(bool enabled)
        {
            if (_farShadows == enabled) return;
            _farShadows = enabled;
            SaveSettings();
            SetFarShadows(enabled);
        }

        private static void SetFarShadows(bool enabled)
        {
            try { Function.Call(Hash.CASCADE_SHADOWS_ENABLE_ENTITY_TRACKER, !enabled); }
            catch (Exception ex) { PluginLog.Error("PedLod shadows", ex); }
        }

        private void ApplyToAll()
        {
            Ped[] peds = World.GetAllPeds();
            if (peds == null) return;
            var seen = new HashSet<int>();
            foreach (Ped ped in peds)
            {
                if (ped == null || !ped.Exists()) continue;
                IntPtr address = ped.MemoryAddress;
                if (address == IntPtr.Zero) continue;
                seen.Add(ped.Handle);
                PedState state;
                if (!_modified.TryGetValue(ped.Handle, out state) || state.Address != address)
                {
                    state = new PedState { Ped = ped, Address = address, OriginalDistance = ped.LodDistance };
                    _modified[ped.Handle] = state;
                }
                try
                {
                    int target = Math.Max(state.OriginalDistance, _distance);
                    if (ped.LodDistance != target) ped.LodDistance = target;
                    Function.Call(Hash.SET_PED_LOD_MULTIPLIER, ped.Handle, _distance / 100f);
                }
                catch (Exception ex) { PluginLog.Error("PedLod ped", ex); }
            }
            var stale = new List<int>();
            foreach (int handle in _modified.Keys)
                if (!seen.Contains(handle)) stale.Add(handle);
            foreach (int handle in stale) _modified.Remove(handle);
        }

        private void RestoreAll()
        {
            foreach (PedState state in _modified.Values)
            {
                try
                {
                    Ped ped = state.Ped;
                    if (ped == null || !ped.Exists() || ped.MemoryAddress != state.Address) continue;
                    ped.LodDistance = state.OriginalDistance;
                    Function.Call(Hash.SET_PED_LOD_MULTIPLIER, ped.Handle, 1f);
                }
                catch (Exception ex) { PluginLog.Error("PedLod restore", ex); }
            }
            _modified.Clear();
        }

        private Settings LoadSettings()
        {
            var settings = new Settings { WorldScale = 1f };
            try
            {
                bool exists = SafeFiles.Exists(_settingsPath);
                if (exists)
                    settings = new JavaScriptSerializer().Deserialize<Settings>(SafeFiles.Read(_settingsPath, ValidateSettings));
                bool needsMigration = !exists || settings.WorldScale == 0f;
                if (needsMigration)
                {
                    settings.WorldScale = 1f;
                    if (SafeFiles.Exists(_legacyWorldSettingsPath))
                    {
                        var legacy = new JavaScriptSerializer().Deserialize<LegacyWorldSettings>(
                            SafeFiles.Read(_legacyWorldSettingsPath, ValidateLegacyWorldSettings));
                        settings.WorldScale = legacy.WorldScale;
                        settings.FarShadows = legacy.FarShadows;
                    }
                    SaveSettings(settings);
                }
            }
            catch (Exception ex)
            {
                PluginLog.Error("PedLod settings load", ex);
                if (settings.WorldScale == 0f) settings.WorldScale = 1f;
            }
            return settings;
        }

        private void SaveSettings()
        {
            SaveSettings(new Settings { Distance = _distance, WorldScale = _worldScale, FarShadows = _farShadows });
        }

        private void SaveSettings(Settings settings)
        {
            try
            {
                SafeFiles.Write(_settingsPath,
                    new JavaScriptSerializer().Serialize(settings), ValidateSettings);
            }
            catch (Exception ex) { PluginLog.Error("PedLod settings save", ex); }
        }

        private static void ValidateSettings(string json)
        {
            Settings settings = new JavaScriptSerializer().Deserialize<Settings>(json);
            if (settings == null || Array.IndexOf(Distances, settings.Distance) < 0 ||
                (settings.WorldScale != 0f && Array.IndexOf(WorldScales, settings.WorldScale) < 0))
                throw new InvalidDataException("Invalid ped LOD distance");
        }

        private static void ValidateLegacyWorldSettings(string json)
        {
            LegacyWorldSettings settings = new JavaScriptSerializer().Deserialize<LegacyWorldSettings>(json);
            if (settings == null || Array.IndexOf(WorldScales, settings.WorldScale) < 0)
                throw new InvalidDataException("Invalid world LOD settings");
        }
    }
}
