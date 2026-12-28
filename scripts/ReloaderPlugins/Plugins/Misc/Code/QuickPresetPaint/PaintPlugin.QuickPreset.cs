using System;
using System.Collections.Generic;
using System.Drawing;
using GTA;
using GTA.Native;
using ModPack.Core;

namespace ModPack.Paint
{
    public partial class PaintPlugin
    {
        public bool? LegacyQuickPresetPaintEnabled { get { return _settings.QuickPresetPaintEnabled; } }

        public bool TryApplyLastPresetToVehicle(Vehicle vehicle, out string message)
        {
            message = null;
            if (vehicle == null || !vehicle.Exists()) return false;
            if (_presetRun != null || _swapJob != null || _textureVariationProps != null ||
                _plateVehicles != null || _pendingPlateText != null || _doorVehicles != null ||
                _motorcyclePassengerVehicles != null || _presetLiveryTargets != null ||
                IsAnyMenuVisible())
            {
                message = "~y~Дождись завершения текущего действия.";
                return false;
            }
            PaintPreset saved = _presets.Find(item => item.Id == _settings.LastAppliedPresetId);
            if (saved == null)
            {
                message = "~y~Сначала примени пресет в Templates.";
                return false;
            }
            PaintPreset preset = ClonePreset(saved);
            try
            {
                // G explicitly requests paint. RandomPaint only gates the full preset run.
                bool painted = ApplyQuickPresetPaint(vehicle, preset);
                bool livery = preset.RandomLiveries && ApplyQuickPresetLivery(vehicle, preset);
                CrashDiagnostics.Event("RainbowPaint", "Quick preset: " + preset.Name +
                    "; painted=" + painted + "; livery=" + livery);
                if (!painted && !livery)
                    message = "~y~Для этой машины в пресете нет доступной покраски или раскраски.";
                return painted || livery;
            }
            catch (Exception ex)
            {
                PluginLog.Error("RainbowPaint: QuickPresetPaint", ex);
                message = "~r~Не удалось применить покраску. Проверь журнал.";
                return false;
            }
        }

        private bool ApplyQuickPresetPaint(Vehicle vehicle, PaintPreset preset)
        {
            PaintPreset previousContext = _presetPaintContext;
            _presetPaintContext = preset;
            try
            {
                if (IsExcluded(vehicle)) return false;
                List<int> primaryColors = GetEnabledRandomColorIndices(false, true);
                List<int> secondaryColors = preset.BothSame ? primaryColors :
                    GetEnabledRandomColorIndices(false, false);
                bool primaryRainbow = IsRandomColorEnabled(_rainbowColors[RainbowIndex].Name, true);
                bool secondaryRainbow = preset.BothSame ? primaryRainbow :
                    IsRandomColorEnabled(_rainbowColors[RainbowIndex].Name, false);
                if ((primaryColors.Count == 0 && !primaryRainbow) ||
                    (secondaryColors.Count == 0 && !secondaryRainbow)) return false;

                // Use the same candidate pool as a full preset run. With a one-car pool
                // PickRainbowTargets makes the player's car rainbow 80% of the time.
                int targetCount = 0;
                int playerIndex = -1;
                foreach (Vehicle candidate in World.GetAllVehicles() ?? new Vehicle[0])
                {
                    if (candidate == null || !candidate.Exists() || IsExcluded(candidate)) continue;
                    if (candidate.Handle == vehicle.Handle) playerIndex = targetCount;
                    targetCount++;
                }
                if (playerIndex < 0) playerIndex = targetCount++;
                bool usePrimaryRainbow = PickRainbowTargets(targetCount, primaryRainbow,
                    primaryColors.Count == 0).Contains(playerIndex);
                bool useSecondaryRainbow = preset.BothSame ? usePrimaryRainbow :
                    PickRainbowTargets(targetCount, secondaryRainbow,
                        secondaryColors.Count == 0).Contains(playerIndex);

                RainbowSlot slot = FindSlot(vehicle);
                if (slot != null) _rainbowSlots.Remove(slot);
                ApplyPaintTypeToVehicle(vehicle, true, true);
                int primary = usePrimaryRainbow ?
                    RainbowIndex : PickColorForVehicle(vehicle, new List<PaintAssignment>(), primaryColors, -1, true);
                int secondary = preset.BothSame ? primary :
                    (useSecondaryRainbow ?
                    RainbowIndex : PickColorForVehicle(vehicle, new List<PaintAssignment>(), secondaryColors, primary, false));
                Color color = ApplyColorToChannel(vehicle, primary, true);
                ApplyColorToChannel(vehicle, secondary, false);
                if (primary == RainbowIndex || secondary == RainbowIndex)
                {
                    slot = GetOrCreateSlot(vehicle);
                    slot.Primary = primary == RainbowIndex;
                    slot.Secondary = secondary == RainbowIndex;
                }
                ApplyTyreSmokeColor(vehicle, color);
                vehicle.DirtLevel = 0f;
                return true;
            }
            finally { _presetPaintContext = previousContext; }
        }

        private bool ApplyQuickPresetLivery(Vehicle vehicle, PaintPreset preset)
        {
            PresetLiveryModel model = preset.LiveryModels.Find(item => item.Hash == vehicle.Model.Hash);
            if (model == null || model.Numbers.Count == 0) return false;
            Function.Call(Hash.SET_VEHICLE_MOD_KIT, vehicle.Handle, 0);
            int nativeCount = Function.Call<int>(Hash.GET_VEHICLE_LIVERY_COUNT, vehicle.Handle);
            bool native = nativeCount > 0;
            int count = native ? nativeCount : Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, vehicle.Handle, 48);
            if (count <= 0) return false;
            List<int> allowed = model.Numbers.FindAll(number => number <= count);
            if (allowed.Count == 0) return false;
            int current = native ? Function.Call<int>(Hash.GET_VEHICLE_LIVERY, vehicle.Handle) + 1 :
                Function.Call<int>(Hash.GET_VEHICLE_MOD, vehicle.Handle, 48) + 1;
            if (allowed.Count > 1) allowed.Remove(current);
            int selectedNumber = allowed[_rng.Next(allowed.Count)];
            if (native) Function.Call(Hash.SET_VEHICLE_LIVERY, vehicle.Handle, selectedNumber - 1);
            else Function.Call(Hash.SET_VEHICLE_MOD, vehicle.Handle, 48, selectedNumber - 1, false);
            return true;
        }
    }
}
