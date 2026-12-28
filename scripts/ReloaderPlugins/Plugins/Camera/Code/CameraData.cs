using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Xml.Serialization;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using Newtonsoft.Json;
using ModPack.Core;

namespace ModPack.Camera
{
    public static class PathManager
    {
        private static readonly string PathsFolder = ModPack.Core.PluginStorage.CameraPaths();
        private const string JsonExtension = ".json";
        private const string XmlExtension = ".xml";
        private const int CurrentPathVersion = CameraPath.CurrentVersion;
        private static readonly XmlSerializer PathXmlSerializer = new XmlSerializer(typeof(CameraPath));
        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings();
        private static bool _jsonSettingsInitialized = false;

        private static void EnsureJsonSettings()
        {
            if (!_jsonSettingsInitialized)
            {
                JsonSettings.Formatting = Formatting.Indented;
                JsonSettings.TypeNameHandling = TypeNameHandling.None;
                JsonSettings.NullValueHandling = NullValueHandling.Ignore;
                JsonSettings.Converters = new List<JsonConverter> { new Vector3JsonConverter() };
                _jsonSettingsInitialized = true;
            }
        }

        static PathManager()
        {
            if (!Directory.Exists(PathsFolder))
            {
                Directory.CreateDirectory(PathsFolder);
            }
            MigrateXmlToJson();
        }

        private static void MigrateXmlToJson()
        {
            try
            {
                EnsureJsonSettings();
                string[] xmlFiles = Directory.GetFiles(PathsFolder, "*" + XmlExtension);
                int migrated = 0;
                foreach (string xmlFile in xmlFiles)
                {
                    try
                    {
                        CameraPath path;
                        using (StreamReader reader = new StreamReader(xmlFile))
                        {
                            path = (CameraPath)PathXmlSerializer.Deserialize(reader);
                        }
                        string jsonFile = Path.ChangeExtension(xmlFile, JsonExtension);
                        if (SafeFiles.Exists(jsonFile)) continue;
                        string json = JsonConvert.SerializeObject(path, JsonSettings);
                        SafeFiles.Write(jsonFile, json, ValidatePathJson);
                        SafeFiles.Read(jsonFile, ValidatePathJson);
                        File.Move(xmlFile, xmlFile + ".archived-" + Guid.NewGuid().ToString("N"));
                        migrated++;
                        Logger.Info("Migrated: " + Path.GetFileName(xmlFile) + " to JSON");
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Failed to migrate XML file: " + xmlFile);
                    }
                }
                if (migrated > 0) Logger.Info("XML->JSON migration complete. " + migrated + " file(s).");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error during XML->JSON migration");
            }
        }

        private static void ValidatePathJson(string text)
        {
            EnsureJsonSettings();
            if (JsonConvert.DeserializeObject<CameraPath>(text, JsonSettings) == null)
                throw new InvalidDataException("Invalid camera path");
        }

        public static string SavePath(CameraPath path)
        {
            try
            {
                EnsureJsonSettings();
                if (path == null)
                {
                    Logger.Error("SavePath: path is null");
                    return null;
                }
                if (string.IsNullOrEmpty(path.Name))
                {
                    Logger.Error("SavePath: path name is empty");
                    return null;
                }
                path.Version = CurrentPathVersion;
                string fileName = SanitizeFileName(path.Name) + JsonExtension;
                string filePath = Path.Combine(PathsFolder, fileName);
                string json = JsonConvert.SerializeObject(path, JsonSettings);
                SafeFiles.Write(filePath, json, ValidatePathJson);
                Logger.Info("SavePath: Saved " + fileName);
                return filePath;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to save path");
                return null;
            }
        }

        public static CameraPath LoadPath(string pathName)
        {
            EnsureJsonSettings();
            string fileName = SanitizeFileName(pathName) + JsonExtension;
            string filePath = Path.Combine(PathsFolder, fileName);
            if (!SafeFiles.Exists(filePath))
            {
                string xmlFile = Path.ChangeExtension(filePath, XmlExtension);
                if (File.Exists(xmlFile))
                {
                    try
                    {
                        using (StreamReader reader = new StreamReader(xmlFile))
                        {
                            CameraPath path = (CameraPath)PathXmlSerializer.Deserialize(reader);
                            return ApplyBackwardCompatibility(path);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Failed to load fallback XML path: " + pathName);
                        return null;
                    }
                }
                return null;
            }
            try
            {
                string json = SafeFiles.Read(filePath, ValidatePathJson);
                CameraPath path = JsonConvert.DeserializeObject<CameraPath>(json, JsonSettings);
                return ApplyBackwardCompatibility(path);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to load path: " + pathName);
                return null;
            }
        }

        public static bool PathExists(string pathName)
        {
            string fileName = SanitizeFileName(pathName);
            return SafeFiles.Exists(Path.Combine(PathsFolder, fileName + JsonExtension)) ||
                   File.Exists(Path.Combine(PathsFolder, fileName + XmlExtension));
        }

        public static List<string> GetAllSavedPaths()
        {
            List<string> paths = new List<string>();
            if (!Directory.Exists(PathsFolder)) return paths;
            string[] jsonFiles = Directory.GetFiles(PathsFolder, "*" + JsonExtension);
            foreach (string file in jsonFiles)
            {
                paths.Add(Path.GetFileNameWithoutExtension(file));
            }
            foreach (string backup in Directory.GetFiles(PathsFolder, "*.json.bak"))
            {
                string name = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(backup));
                if (!paths.Contains(name)) paths.Add(name);
            }
            string[] xmlFiles = Directory.GetFiles(PathsFolder, "*" + XmlExtension);
            foreach (string file in xmlFiles)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!paths.Contains(name)) paths.Add(name);
            }
            return paths;
        }

        public static bool DeletePath(string pathName)
        {
            string fileName = SanitizeFileName(pathName);
            string jsonPath = Path.Combine(PathsFolder, fileName + JsonExtension);
            string xmlPath = Path.Combine(PathsFolder, fileName + XmlExtension);
            bool existed = SafeFiles.Exists(jsonPath) || File.Exists(xmlPath);
            SafeFiles.Delete(jsonPath);
            if (File.Exists(xmlPath)) File.Delete(xmlPath);
            return existed;
        }

        public static bool RenamePath(string oldName, string newName)
        {
            try
            {
                if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName)) return false;
                CameraPath path = LoadPath(oldName);
                if (path == null) return false;
                string oldFile = Path.Combine(PathsFolder, SanitizeFileName(oldName) + JsonExtension);
                string newFile = Path.Combine(PathsFolder, SanitizeFileName(newName) + JsonExtension);
                if (!string.Equals(oldFile, newFile, StringComparison.OrdinalIgnoreCase) && PathExists(newName))
                    return false;
                path.Name = newName;
                path.Version = CurrentPathVersion;
                SafeFiles.Rename(oldFile, newFile, JsonConvert.SerializeObject(path, JsonSettings), ValidatePathJson);
                string oldXml = Path.ChangeExtension(oldFile, XmlExtension);
                if (File.Exists(oldXml)) File.Delete(oldXml);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to rename path");
                return false;
            }
        }

        private static CameraPath ApplyBackwardCompatibility(CameraPath path)
        {
            if (path == null) return null;

            int originalVersion = path.Version;
            bool legacyPath = originalVersion < 1;
            if (path.Positions == null) path.Positions = new List<Vector3>();
            if (path.Rotations == null) path.Rotations = new List<Vector3>();
            if (path.Durations == null) path.Durations = new List<int>();
            if (path.NodeInterpolationModes == null) path.NodeInterpolationModes = new List<int>();
            if (path.NodeColors == null) path.NodeColors = new List<int>();
            if (path.NodeFovs == null) path.NodeFovs = new List<int>();
            if (path.NodeStopTimings == null) path.NodeStopTimings = new List<LinearStopTiming>();

            if (path.Fov <= 0) path.Fov = 50;
            if (path.Speed <= 0) path.Speed = 1.0f;
            if (path.DefaultDuration <= 0) path.DefaultDuration = 5000;
            path.InterpolationMode = NormalizeInterpolationMode(path.InterpolationMode, originalVersion);

            int nodeCount = Math.Min(path.Positions.Count, path.Rotations.Count);
            while (path.Durations.Count < nodeCount)
                path.Durations.Add(path.DefaultDuration);
            if (path.Durations.Count > nodeCount)
                path.Durations.RemoveRange(nodeCount, path.Durations.Count - nodeCount);
            for (int i = 0; i < path.Durations.Count; i++)
                path.Durations[i] = Math.Max(0, path.Durations[i]);

            bool missingNodeModes = path.NodeInterpolationModes.Count == 0;
            if (legacyPath && missingNodeModes)
            {
                // Convert old int Speed (1-100, normal=3) to new float multiplier (normal=1.0)
                path.Speed = path.Speed / 3.0f;
            }

            path.Speed = SnapSpeed(path.Speed);

            while (path.NodeInterpolationModes.Count < nodeCount)
                path.NodeInterpolationModes.Add(missingNodeModes ? 0 : path.InterpolationMode);
            if (path.NodeInterpolationModes.Count > nodeCount)
                path.NodeInterpolationModes.RemoveRange(nodeCount, path.NodeInterpolationModes.Count - nodeCount);
            for (int i = 0; i < path.NodeInterpolationModes.Count; i++)
                path.NodeInterpolationModes[i] = NormalizeInterpolationMode(path.NodeInterpolationModes[i], originalVersion);

            while (path.NodeStopTimings.Count < nodeCount)
                path.NodeStopTimings.Add(new LinearStopTiming());
            if (path.NodeStopTimings.Count > nodeCount)
                path.NodeStopTimings.RemoveRange(nodeCount, path.NodeStopTimings.Count - nodeCount);

            while (path.NodeColors.Count < nodeCount)
                path.NodeColors.Add(Color.White.ToArgb());
            if (path.NodeColors.Count > nodeCount)
                path.NodeColors.RemoveRange(nodeCount, path.NodeColors.Count - nodeCount);

            while (path.NodeFovs.Count < nodeCount)
                path.NodeFovs.Add(path.Fov);
            if (path.NodeFovs.Count > nodeCount)
                path.NodeFovs.RemoveRange(nodeCount, path.NodeFovs.Count - nodeCount);
            for (int i = 0; i < path.NodeFovs.Count; i++)
                path.NodeFovs[i] = Math.Max(1, Math.Min(130, path.NodeFovs[i]));

            path.Version = CurrentPathVersion;
            return path;
        }

        private static int NormalizeInterpolationMode(int mode, int version)
        {
            // Version 2 already used mode 2 for arcs. Keep these paths intact.
            if ((version < 2 && mode == 2) || (version < 3 && mode == 3)) return 0;
            return CameraInterpolator.NormalizeMode(mode);
        }

        private static float SnapSpeed(float speed)
        {
            float nearestSpd = Utils.ValidSpeeds[0];
            float minDiffSpd = Math.Abs(speed - nearestSpd);
            for (int si = 1; si < Utils.ValidSpeeds.Length; si++)
            {
                float diffSpd = Math.Abs(speed - Utils.ValidSpeeds[si]);
                if (diffSpd < minDiffSpd)
                {
                    minDiffSpd = diffSpd;
                    nearestSpd = Utils.ValidSpeeds[si];
                }
            }
            return nearestSpd;
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "unnamed_path";
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim();
        }
    }

    public static class CameraRenderer
    {
        public static void UpdateFocusArea(Vector3 position)
        {
            UpdateFocusArea(position, Vector3.Zero);
        }

        public static void UpdateFocusArea(Vector3 position, Vector3 velocity)
        {
            try
            {
                Function.Call(NativeHashes.SET_FOCUS_POS_AND_VEL,
                    position.X, position.Y, position.Z, velocity.X, velocity.Y, velocity.Z);
            }
            catch (Exception ex)
            {
                Logger.Debug("SET_FOCUS_POS_AND_VEL warning: " + ex.Message);
            }
        }

        public static void UpdateHdArea(Vector3 position, float radius)
        {
            Function.Call(NativeHashes.SET_HD_AREA, position.X, position.Y, position.Z, radius);
        }

        public static void ClearHdArea()
        {
            Function.Call(NativeHashes.CLEAR_HD_AREA);
        }

        public static void ClearFocus()
        {
            try
            {
                // Настоящий сброс фокуса стриминга. Предыдущий вариант ставил
                // SET_FOCUS_POS_AND_VEL на точку выхода — фокус залипал там навсегда:
                // карта вокруг игрока переставала грузиться, педы вставали
                // рывками. CLEAR_FOCUS возвращает управление движку.
                Function.Call(NativeHashes.CLEAR_FOCUS);
            }
            catch (Exception ex)
            {
                Logger.Debug("ClearFocus warning: " + ex.Message);
            }
        }

        public static void DrawPositionMarker(Vector3 cameraPos, Vector3 previousPos)
        {
            try
            {
                Vector3 direction = Vector3.Subtract(cameraPos, previousPos);
                Function.Call(NativeHashes.DRAW_MARKER_SPRITE, cameraPos.X, cameraPos.Y, cameraPos.Z, direction.X, direction.Y, direction.Z);
            }
            catch (Exception ex)
            {
                Logger.Debug("Draw marker warning: " + ex.Message);
            }
        }
    }

    public enum FadeState { None, FadingOut, Activating, FadingOutExit, Deactivating }

    public class FadeStateMachine
    {
        private readonly Action _onActivate;
        private readonly Action _onDeactivate;
        private readonly string _logPrefix;

        public FadeState State { get; private set; }

        // Safety net: if a fade never reaches the expected screen state
        // (e.g. overlapping fades from other scripts/mods), force the
        // transition anyway so the machine can't get stuck and leave
        // IsActive inconsistent with reality.
        private const long FADE_TIMEOUT_MS = 5000;
        private long _fadeStartMs;

        public FadeStateMachine(Action onActivate, Action onDeactivate, string logPrefix)
        {
            this.State = FadeState.None;
            _onActivate = onActivate;
            _onDeactivate = onDeactivate;
            _logPrefix = logPrefix;
        }

        public void StartFadeOut(int fadeOutMs = 1200)
        {
            State = FadeState.FadingOut;
            _fadeStartMs = Utils.NowMs();
            Function.Call(Hash.DO_SCREEN_FADE_OUT, fadeOutMs);
        }

        public void StartFadeOutExit(int fadeOutMs = 1200)
        {
            State = FadeState.FadingOutExit;
            _fadeStartMs = Utils.NowMs();
            Function.Call(Hash.DO_SCREEN_FADE_OUT, fadeOutMs);
        }

        public void Update()
        {
            if (State == FadeState.None) return;
            try
            {
                long fadeElapsed = Utils.NowMs() - _fadeStartMs;

                if (State == FadeState.FadingOut)
                {
                    if (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) || fadeElapsed > FADE_TIMEOUT_MS)
                    {
                        if (_onActivate != null) _onActivate();
                        State = FadeState.Activating;
                        _fadeStartMs = Utils.NowMs();
                        Function.Call(Hash.DO_SCREEN_FADE_IN, 800);
                    }
                }
                else if (State == FadeState.Activating)
                {
                    if (Function.Call<bool>(Hash.IS_SCREEN_FADED_IN) || fadeElapsed > FADE_TIMEOUT_MS)
                        State = FadeState.None;
                }
                else if (State == FadeState.FadingOutExit)
                {
                    if (Function.Call<bool>(Hash.IS_SCREEN_FADED_OUT) || fadeElapsed > FADE_TIMEOUT_MS)
                    {
                        if (_onDeactivate != null) _onDeactivate();
                        State = FadeState.Deactivating;
                        _fadeStartMs = Utils.NowMs();
                        Function.Call(Hash.DO_SCREEN_FADE_IN, 800);
                    }
                }
                else if (State == FadeState.Deactivating)
                {
                    if (Function.Call<bool>(Hash.IS_SCREEN_FADED_IN) || fadeElapsed > FADE_TIMEOUT_MS)
                        State = FadeState.None;
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, _logPrefix + " UpdateFade: Unexpected error");
                State = FadeState.None;
            }
        }

        public void Reset()
        {
            State = FadeState.None;
        }
    }

    public static class Utils
    {
        private static readonly System.Diagnostics.Stopwatch _realClock = System.Diagnostics.Stopwatch.StartNew();

        public static readonly float[] ValidSpeeds = new float[]
        {
            0.10f, 0.20f, 0.25f, 0.50f, 0.75f, 1.00f, 1.25f, 1.50f, 1.75f, 2.00f, 2.50f, 3.00f, 4.00f, 5.00f, 10.00f
        };

        public static string[] SpeedLabels
        {
            get
            {
                string[] labels = new string[ValidSpeeds.Length];
                for (int i = 0; i < ValidSpeeds.Length; i++)
                    labels[i] = "x" + ValidSpeeds[i].ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
                return labels;
            }
        }

        public static long NowMs()
        {
            return _realClock.ElapsedMilliseconds;
        }

        public static Vector3 RotationToDirection(Vector3 rotation)
        {
            double num = (double)(rotation.Z * 0.01745329f);
            double num2 = (double)(rotation.X * 0.01745329f);
            double num3 = Math.Abs(Math.Cos(num2));
            return new Vector3(
                (float)(-(float)(Math.Sin(num) * num3)),
                (float)(Math.Cos(num) * num3),
                (float)Math.Sin(num2));
        }

        public static Vector3 RightVector(this Vector3 position, Vector3 up)
        {
            position.Normalize();
            up.Normalize();
            return Vector3.Cross(position, up);
        }

        public static Vector3 LeftVector(this Vector3 position, Vector3 up)
        {
            position.Normalize();
            up.Normalize();
            return -Vector3.Cross(position, up);
        }
    }
}
