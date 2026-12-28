using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;
using ModPack.Core;
using Newtonsoft.Json;

namespace ModPack.Camera.Services
{
    public class CameraService
    {
        private readonly ControlSession _control = new ControlSession();
        private FrameRender _clip;
        private Vector3 _clipReturnPosition;
        internal bool IsRenderingVideo { get { return _clip != null; } }
        private bool _splineExitPending;
        public bool HasControl { get { return _control.Held; } }
        public bool IsPlaybackRunning { get { return _splineCamWasUsed; } }

        public SplineCamera SplineCamera { get; private set; }
        public PositionSelector PositionSelector { get; private set; }

        public int CurrentFov { get; set; }
        private float _currentSpeed = 1.0f;
        private readonly RotatingPropSync _rotatingPropSync = new RotatingPropSync();
        private static readonly string SpeedSettingsPath = PluginStorage.FilePath("ModdedCamera", "CameraSpeed.json");
        private static readonly string DofSettingsPath = PluginStorage.FilePath("ModdedCamera", "CameraDof.json");
        private bool _depthOfFieldEnabled;
        public int DofStrength { get; private set; }
        public int DofWidth { get; private set; }
        public int DofFocusSpeed { get; private set; }
        public int DofMaxDistance { get; private set; }
        public int DofOffset { get; private set; }
        public bool DofBlurForeground { get; private set; }
        public bool DepthOfFieldEnabled
        {
            get { return _depthOfFieldEnabled; }
            set
            {
                if (_depthOfFieldEnabled == value) return;
                _depthOfFieldEnabled = value;
                if (SplineCamera != null) SplineCamera.DepthOfFieldEnabled = value;
                SaveDofSettings();
            }
        }
        public void ConfigureDepthOfField(int strength, int width, int focusSpeed,
            int maxDistance, int offset, bool blurForeground)
        {
            DofStrength = Math.Max(0, Math.Min(100, strength));
            DofWidth = Math.Max(1, Math.Min(50, width));
            DofFocusSpeed = Math.Max(0, Math.Min(100, focusSpeed));
            DofMaxDistance = Math.Max(10, Math.Min(500, maxDistance));
            DofOffset = Math.Max(0, Math.Min(100, offset));
            DofBlurForeground = blurForeground;
            ApplyDofOptions();
            SaveDofSettings();
        }

        private void ApplyDofOptions()
        {
            if (SplineCamera != null)
                SplineCamera.ConfigureDepthOfField(DofStrength, DofWidth, DofFocusSpeed,
                    DofMaxDistance, DofOffset, DofBlurForeground);
        }
        public float CurrentSpeed
        {
            get { return _currentSpeed; }
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f) return;
                if (Math.Abs(_currentSpeed - value) < 0.001f) return;
                _currentSpeed = value;
                SaveSpeedSettings();
            }
        }

        private sealed class SpeedSettings
        {
            public float Speed { get; set; }
        }

        private sealed class DofSettings
        {
            public bool Enabled { get; set; }
            public int? Strength { get; set; }
            public int? Width { get; set; }
            public int? FocusSpeed { get; set; }
            public int? MaxDistance { get; set; }
            public int? Offset { get; set; }
            public bool? BlurForeground { get; set; }
        }

        private void SaveDofSettings()
        {
            try
            {
                SafeFiles.Write(DofSettingsPath, JsonConvert.SerializeObject(new DofSettings
                {
                    Enabled = _depthOfFieldEnabled,
                    Strength = DofStrength,
                    Width = DofWidth,
                    FocusSpeed = DofFocusSpeed,
                    MaxDistance = DofMaxDistance,
                    Offset = DofOffset,
                    BlurForeground = DofBlurForeground
                }), ValidateDofSettings);
            }
            catch (Exception ex) { Logger.Error(ex, "CameraService: Could not save depth of field setting"); }
        }

        private static void ValidateDofSettings(string text)
        {
            if (JsonConvert.DeserializeObject<DofSettings>(text) == null)
                throw new InvalidDataException("Invalid camera depth of field setting");
        }

        private void SaveSpeedSettings()
        {
            try
            {
                SafeFiles.Write(SpeedSettingsPath, JsonConvert.SerializeObject(new SpeedSettings
                {
                    Speed = _currentSpeed
                }), ValidateSpeedSettings);
            }
            catch (Exception ex) { Logger.Error(ex, "CameraService: Could not save camera settings"); }
        }

        private static void ValidateSpeedSettings(string text)
        {
            var settings = JsonConvert.DeserializeObject<SpeedSettings>(text);
            if (settings == null || float.IsNaN(settings.Speed) || float.IsInfinity(settings.Speed) || settings.Speed <= 0f)
                throw new InvalidDataException("Invalid camera speed settings");
        }

        public bool IsSplineCamActive
        {
            get
            {
                if (SplineCamera != null && SplineCamera.MainCamera != null)
                    return SplineCamera.MainCamera.IsActive;
                return false;
            }
        }

        public bool IsSelectorActive
        {
            get
            {
                if (PositionSelector != null && PositionSelector.MainCamera != null)
                    return PositionSelector.MainCamera.IsActive;
                return false;
            }
        }

        public bool IsAnyCameraActive
        {
            get { return IsSplineCamActive || IsSelectorActive; }
        }

        public int NodeDuration { get; set; }

        // Вызывается после правки узла во время воспроизведения, когда
        // воспроизведение было временно остановлено и затем возобновлено.
        public event Action<int> OnNodeEditResumed;

        private bool _selectorWasUsed = false;
        private bool _splineCamWasUsed = false;

        // True между ExitPointSelector() и фактическим завершением фейда.
        // Пока висит — селектор продолжает тикать, чтобы его fade-машина
        // дошла до None (иначе ранний выход клинит FadingOutExit навсегда
        // и игрок потом дёргается "покадрово").
        private bool _selectorExitPending = false;
        private bool _isPlayerFollowing = false;
        private Vector3 _lastSelectorPlayerPosition;
        private bool _selectorPlayerPositionTracked;
        private bool _savedPlayerVisible = true;
        private bool _savedPlayerCollision = true;
        private bool _savedPlayerInvincible = false;
        private bool _savedPlayerPosFrozen = false;
        private long _lastFollowTeleportMs = 0;
        private const int FollowTeleportIntervalMs = 200;
        private float _lastTimeScale = 1f;
        private long _playbackStartMs = 0;
        private int _editNodeIndex = -1;

        public CameraService()
        {
            CurrentFov = 50;
            DofStrength = 100;
            DofWidth = 8;
            DofFocusSpeed = 90;
            DofMaxDistance = 300;
            DofOffset = 50;
            DofBlurForeground = true;
            try
            {
                if (SafeFiles.Exists(SpeedSettingsPath))
                {
                    string text = SafeFiles.Read(SpeedSettingsPath, ValidateSpeedSettings);
                    SpeedSettings settings = JsonConvert.DeserializeObject<SpeedSettings>(text);
                    float saved = settings.Speed;
                    foreach (float valid in Utils.ValidSpeeds)
                        if (Math.Abs(saved - valid) < 0.001f) { _currentSpeed = valid; break; }
                }
            }
            catch (Exception ex) { Logger.Error(ex, "CameraService: Could not load camera speed"); }
            try
            {
                if (SafeFiles.Exists(DofSettingsPath))
                {
                    DofSettings settings = JsonConvert.DeserializeObject<DofSettings>(
                        SafeFiles.Read(DofSettingsPath, ValidateDofSettings));
                    _depthOfFieldEnabled = settings.Enabled;
                    DofStrength = Math.Max(0, Math.Min(100, settings.Strength ?? DofStrength));
                    DofWidth = Math.Max(1, Math.Min(50, settings.Width ?? DofWidth));
                    DofFocusSpeed = Math.Max(0, Math.Min(100, settings.FocusSpeed ?? DofFocusSpeed));
                    DofMaxDistance = Math.Max(10, Math.Min(500, settings.MaxDistance ?? DofMaxDistance));
                    DofOffset = Math.Max(0, Math.Min(100, settings.Offset ?? DofOffset));
                    DofBlurForeground = settings.BlurForeground ?? DofBlurForeground;
                }
            }
            catch (Exception ex) { Logger.Error(ex, "CameraService: Could not load depth of field setting"); }
            NodeDuration = 5000;
        }

        public void Initialize()
        {
            try
            {
                Logger.Info("CameraService: Initializing cameras...");
                SplineCamera = new SplineCamera() { HasControl = delegate { return _control.Held; } };
                PositionSelector = new PositionSelector(Vector3.Zero, Vector3.Zero) { HasControl = delegate { return _control.Held; } };
                ApplyCameraSettings();
                Logger.Info("CameraService: Cameras initialized");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error during initialization");
                throw;
            }
        }

        public void ApplyCameraSettings()
        {
            try
            {
                if (SplineCamera != null && SplineCamera.MainCamera != null && SplineCamera.MainCamera.Exists())
                {
                    SplineCamera.MainCamera.FieldOfView = (float)CurrentFov;
                    SplineCamera.DefaultFov = CurrentFov;
                    SplineCamera.Speed = CurrentSpeed;
                    SplineCamera.DepthOfFieldEnabled = DepthOfFieldEnabled;
                    ApplyDofOptions();
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error applying camera settings");
            }
        }

        public void EnterPointSelector()
        {
            try
            {
                if (PositionSelector == null || SplineCamera == null)
                {
                    GTA.UI.Notification.PostTicker("~r~Камеры не инициализированы!", false, false);
                    Logger.Warn("CameraService: EnterPointSelector called but cameras not initialized");
                    return;
                }

                if (IsSelectorActive || IsSplineCamActive)
                {
                    GTA.UI.Notification.PostTicker("Камера уже активна.", false, false);
                    Logger.Warn("CameraService: EnterPointSelector rejected - camera already active");
                    return;
                }

                if (!_control.Acquire("Камера", true)) return;
                DevelopmentDiagnostics.State("Camera", "Position selector");
                Logger.Info("CameraService: Entering point selector mode");
                Game.Player.Character.IsPositionFrozen = true;
                _selectorWasUsed = true;
                _lastSelectorPlayerPosition = Game.Player.Character.Position;
                _selectorPlayerPositionTracked = true;
                try
                {
                    // Повторный вход, пока старый выходной фейд ещё не догорел:
                    // гасим его, чтобы поздний onDeactivate не убил новую сессию.
                    if (_selectorExitPending)
                    {
                        PositionSelector.AbortPendingFade();
                        _selectorExitPending = false;
                    }
                    PositionSelector.EnterCameraView(Game.Player.Character.GetOffsetPosition(new Vector3(0f, 0f, 10f)));
                }
                catch
                {
                    // Откат: никогда не оставляем героя замороженным при неудачном входе.
                    // Original player state is restored by the control session.
                    _selectorWasUsed = false;
                    _selectorExitPending = false;
                    throw;
                }
            }
            catch (Exception ex)
            {
                GTA.UI.Notification.PostTicker("~r~Ошибка!", false, false);
                Logger.Error(ex, "CameraService: Error in EnterPointSelector");
                EndControlImmediately();
            }
        }

        public void EnterPointSelectorForNode(int nodeIndex)
        {
            try
            {
                if (PositionSelector == null || SplineCamera == null)
                {
                    GTA.UI.Notification.PostTicker("~r~Камеры не инициализированы!", false, false);
                    return;
                }
                if (nodeIndex < 0 || nodeIndex >= SplineCamera.Nodes.Count)
                {
                    GTA.UI.Notification.PostTicker("~r~Узел не найден!", false, false);
                    return;
                }
                if (IsSelectorActive)
                {
                    GTA.UI.Notification.PostTicker("Камера уже активна.", false, false);
                    return;
                }
                if (!_control.Acquire("Камера", true)) return;
                if (IsSplineCamActive)
                {
                    // Во время воспроизведения spline-камера занята. Временно
                    // останавливаем её, чтобы открыть свободную камеру узла для
                    // правки. После применения изменений воспроизведение
                    // начнётся с изменённого узла (см. AddNodeAtCurrentPosition).
                    StopPlayback();
                    // Сразу гасим spline-камеру и отменяем её отложенный
                    // onDeactivate, иначе он сработает ~1.2с спустя и убьёт
                    // рендер селектора, который сейчас включится.
                    if (SplineCamera != null && SplineCamera.MainCamera != null && SplineCamera.MainCamera.Exists())
                        SplineCamera.MainCamera.IsActive = false;
                    if (SplineCamera != null) SplineCamera.AbortPendingFade();
                    _splineExitPending = false;
                    _splineCamWasUsed = false;
                }

                Logger.Info("CameraService: Entering point selector to edit node " + nodeIndex);
                _editNodeIndex = nodeIndex;
                Game.Player.Character.IsPositionFrozen = true;
                _selectorWasUsed = true;
                _lastSelectorPlayerPosition = Game.Player.Character.Position;
                _selectorPlayerPositionTracked = true;
                try
                {
                    if (_selectorExitPending)
                    {
                        PositionSelector.AbortPendingFade();
                        _selectorExitPending = false;
                    }
                    var node = SplineCamera.Nodes[nodeIndex];
                    PositionSelector.EnterCameraView(node.Item1);
                    if (PositionSelector.MainCamera != null)
                    {
                        PositionSelector.SetRotation(node.Item2);
                        PositionSelector.MainCamera.FieldOfView = SplineCamera.GetNodeFov(nodeIndex);
                    }
                }
                catch
                {
                    // Original player state is restored by the control session.
                    _selectorWasUsed = false;
                    _selectorExitPending = false;
                    _editNodeIndex = -1;
                    throw;
                }
            }
            catch (Exception ex)
            {
                GTA.UI.Notification.PostTicker("~r~Ошибка!", false, false);
                Logger.Error(ex, "CameraService: Error in EnterPointSelectorForNode");
                EndControlImmediately();
            }
        }

        public void ExitPointSelector()
        {
            if (!_control.Held || (!_selectorWasUsed && !IsSelectorActive && !_selectorExitPending)) return;
            try
            {
                Logger.Info("CameraService: Exiting point selector mode");
                try
                {
                    if (PositionSelector != null)
                        PositionSelector.ExitCameraView();
                }
                finally
                {
                    // Разморозка и сброс времени — всегда, даже если выход бросил.
                    // _selectorWasUsed гасится только по завершении фейда (см. Update),
                    // чтобы fade-машина продолжала тикать до None.
                    // Original player state is restored by the control session.
                    try { _control.TimeScale(_control.OriginalTimeScale); } catch { }
                    _selectorPlayerPositionTracked = false;
                    _selectorExitPending = true;
                }
                _editNodeIndex = -1;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error in ExitPointSelector");
            }
        }

        public void CancelPointSelector()
        {
            if (!_control.Held || (!_selectorWasUsed && !IsSelectorActive)) return;
            int editedNodeIndex = _editNodeIndex;
            ExitPointSelector();
            if (editedNodeIndex >= 0 && SplineCamera != null && editedNodeIndex < SplineCamera.Nodes.Count)
                ResumeNodePlayback(editedNodeIndex);
        }

        private void ResumeNodePlayback(int nodeIndex)
        {
            // Отложенное выключение селектора не должно погасить новую spline-камеру.
            if (PositionSelector != null && PositionSelector.MainCamera != null && PositionSelector.MainCamera.Exists())
                PositionSelector.MainCamera.IsActive = false;
            if (PositionSelector != null) PositionSelector.AbortPendingFade();
            SplineCamera.SetStartNodeIndex(nodeIndex);
            SplineCamera.SetStartDelayMs(1000);
            if (StartPlayback() && OnNodeEditResumed != null) OnNodeEditResumed(nodeIndex);
        }

        public bool AddNodeAtCurrentPosition()
        {
            try
            {
                if (SplineCamera == null) return false;
                if (PositionSelector == null || PositionSelector.MainCamera == null) return false;

                Vector3 pos = PositionSelector.MainCamera.Position;
                Vector3 rot = PositionSelector.CaptureRotation();

                if (_editNodeIndex >= 0)
                {
                    int editedNodeIndex = _editNodeIndex;
                    if (_editNodeIndex < SplineCamera.Nodes.Count)
                    {
                        SplineCamera.SetNodePosition(_editNodeIndex, pos, rot);
                        SplineCamera.SetNodeFov(_editNodeIndex, (int)Math.Round(PositionSelector.MainCamera.FieldOfView));
                        Logger.Info("CameraService: Node " + _editNodeIndex + " updated at (" + pos.X.ToString("F1") + ", " + pos.Y.ToString("F1") + ", " + pos.Z.ToString("F1") + ")");
                    }
                    ExitPointSelector();
                    GTA.UI.Notification.PostTicker("~g~Узел обновлён!", false, false);
                    ResumeNodePlayback(editedNodeIndex);
                    return true;
                }

                SplineCamera.AddNode(pos, rot, NodeDuration, 0, Color.White.ToArgb(), CurrentFov);
                GTA.UI.Notification.PostTicker("Узел добавлен\nПоз: (" + pos.X.ToString("F1") + ", " + pos.Y.ToString("F1") + ", " + pos.Z.ToString("F1") + ")\nДлительность: " + ((float)NodeDuration / 1000f).ToString("F2") + "с", false, false);

                Logger.Info("CameraService: Node added at (" + pos.X.ToString("F1") + ", " + pos.Y.ToString("F1") + ", " + pos.Z.ToString("F1") + ")");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error adding node");
                return false;
            }
        }

        internal bool StartRender()
        {
            try
            {
                if (_clip != null || HasControl || IsAnyCameraActive)
                {
                    GTA.UI.Screen.ShowSubtitle("~y~Дождись завершения записи или выхода из камеры.", 3000);
                    return false;
                }
                if (SplineCamera == null || !SplineCamera.IsCameraAvailable ||
                    SplineCamera.Nodes.Count < 2 || SplineCamera.NominalDurationMs <= 0)
                {
                    GTA.UI.Screen.ShowSubtitle("~y~Нужны хотя бы два узла и ненулевая длительность пути.", 3000);
                    return false;
                }
                if (RockstarClip.IsRecording())
                {
                    GTA.UI.Screen.ShowSubtitle("~y~В GTA уже идёт запись или включён повтор.", 3000);
                    return false;
                }
                // Following the camera teleports the player. Keep vehicles in the scene in place.
                if (Game.Player.Character.IsInVehicle())
                {
                    GTA.UI.Screen.ShowSubtitle("~y~Перед записью выйди из транспорта.", 3000);
                    return false;
                }
                long duration = SplineCamera.NominalDurationMs;
                if (duration > 600000)
                {
                    GTA.UI.Screen.ShowSubtitle("~y~Для MP4 выбери путь до 10 минут.", 3000);
                    return false;
                }
                return StartPlayback(new FrameRender(SplineCamera.CaptureClipPath(),
                    _control.TimeScale, WorldStepClock.FrameCount(duration), SplineCamera));
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Camera: MP4 setup");
                GTA.UI.Screen.ShowSubtitle("~r~Не удалось подготовить запись. Проверь журнал Camera.", 3500);
                return false;
            }
        }

        internal void CancelRender()
        {
            if (_clip == null) return;
            EndControlImmediately();
            GTA.UI.Screen.ShowSubtitle("Рендер MP4 остановлен.", 3000);
        }

        private void FinishClip()
        {
            var take = _clip;
            _clip = null;
            if (take == null) return;
            try { take.Close(); }
            catch (Exception ex) { Logger.Error(ex, "MP4: stop recording"); }
            try { if (SplineCamera != null) SplineCamera.EndClip(); }
            catch (Exception ex) { Logger.Error(ex, "MP4: reset camera"); }
            try { if (_control.Valid) _control.Player.Position = _clipReturnPosition; }
            catch (Exception ex) { Logger.Error(ex, "MP4: restore position"); }
        }

        public bool StartPlayback()
        {
            return StartPlayback(null);
        }

        private bool StartPlayback(FrameRender take)
        {
            try
            {
                if (SplineCamera == null)
                {
                    GTA.UI.Notification.PostTicker("~r~Камера не инициализирована!", false, false);
                    return false;
                }

                if (IsSelectorActive)
                {
                    GTA.UI.Notification.PostTicker("~y~Сначала выйдите из режима расстановки.", false, false);
                    Logger.Warn("CameraService: StartPlayback rejected - selector still active");
                    return false;
                }

                int nodeCount = take == null ? SplineCamera.Nodes.Count : take.Path.Positions.Count;
                if (nodeCount < 2)
                {
                    GTA.UI.Notification.PostTicker("Сначала создайте минимум 2 узла!", false, false);
                    Logger.Warn("CameraService: StartPlayback rejected - only " + SplineCamera.Nodes.Count + " nodes");
                    return false;
                }

                if (!_control.Acquire("Камера", true)) return false;
                if (take != null)
                {
                    _clipReturnPosition = _control.Player.Position;
                    _clip = take;
                    _control.TimeScale(1f);
                    _lastTimeScale = 1f;
                }
                _splineExitPending = false;
                DevelopmentDiagnostics.State("Camera", "Path playback");
                Logger.Info("CameraService: Starting playback with " + nodeCount + " nodes");
                _splineCamWasUsed = true;
                _playbackStartMs = Utils.NowMs();
                SplineCamera.EnterCameraView(Game.Player.Character.GetOffsetPosition(new Vector3(0f, 0f, 10f)),
                    take == null ? null : take.Path);
                SetupPlayerForFollow();
                if (take != null && !_isPlayerFollowing)
                    throw new InvalidOperationException("Player follow setup failed");
                return true;
            }
            catch (Exception ex)
            {
                GTA.UI.Notification.PostTicker("~r~Ошибка!", false, false);
                Logger.Error(ex, "CameraService: Error in StartPlayback");
                EndControlImmediately();
                return false;
            }
        }

        public void StopPlayback()
        {
            if (_clip != null) { CancelRender(); return; }
            _rotatingPropSync.Clear();
            if (SplineCamera != null) SplineCamera.CancelFovPreview();
            if (!_control.Held) return;
            try
            {
                // Гасим флаг даже если камера уже не активна (гонка с AbortPendingFade
                // или повторный Stop из меню) — иначе _splineCamWasUsed залипает true
                // и SplineCamera.Update тикает вечно.
                bool wasActive = SplineCamera != null && IsSplineCamActive;
                bool hadSession = _splineCamWasUsed;
                if ((wasActive || hadSession) && SplineCamera != null)
                {
                    long realMs = Utils.NowMs() - _playbackStartMs;
                    Logger.Info("CameraService: Stopping playback. Real elapsed: " + realMs + " ms; nominal duration: "
                        + SplineCamera.NominalDurationMs + " ms; current (speed-adjusted) duration: "
                        + SplineCamera.CurrentDurationMs + " ms; speed x" + SplineCamera.Speed.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                        + ". Ratio real/nominal: " + (SplineCamera.NominalDurationMs > 0 ? ((double)realMs / SplineCamera.NominalDurationMs).ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "n/a"));
                    Logger.Info("CameraService: Stopping playback");
                    SplineCamera.ExitCameraView();
                }
                // Флаг чистим в любом случае, даже если Exit бросил исключение.
                _splineExitPending = hadSession || wasActive;
                _splineCamWasUsed = false;

                _lastTimeScale = 1f;
                try { _control.TimeScale(_control.OriginalTimeScale); } catch { }
                TeleportPlayerBehindCamera();
                RestorePlayerState();
            }
            catch (Exception ex)
            {
                // Страховка: не оставляем вечный тик spline.
                _splineCamWasUsed = false;
                Logger.Error(ex, "CameraService: Error in StopPlayback");
                EndControlImmediately();
                try { RestorePlayerState(); } catch { }
            }
        }

        private void TeleportPlayerBehindCamera()
        {
            try
            {
                if (!_isPlayerFollowing || SplineCamera == null || SplineCamera.MainCamera == null || !SplineCamera.MainCamera.Exists())
                    return;
                var cam = SplineCamera.MainCamera;
                Vector3 dir = Utils.RotationToDirection(cam.Rotation);
                Vector3 followPos = cam.Position - dir * 2.0f + new Vector3(0f, 0f, 0.5f);
                Game.Player.Character.Position = followPos;
                _lastFollowTeleportMs = Utils.NowMs();
            }
            catch (Exception ex)
            {
                Logger.Debug("TeleportPlayerBehindCamera warning: " + ex.Message);
            }
        }

        public void RestartPlaybackIfActive()
        {
            try
            {
                if (SplineCamera == null || !IsSplineCamActive) return;
                Logger.Info("CameraService: Restarting playback due to settings change");
                if (SplineCamera.Nodes.Count > 0)
                    SplineCamera.RebuildSplineWithCurrentMode();
                SplineCamera.RestartInterpolator();
                Logger.Info("CameraService: Interpolator restarted");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error in RestartPlaybackIfActive");
            }
        }

        public void PreviewNodeFov(int index)
        {
            if (SplineCamera == null || index < 0 || index >= SplineCamera.Nodes.Count) return;
            if (IsSelectorActive) return;
            if (!IsSplineCamActive && !StartPlayback()) return;
            SplineCamera.PreviewNodeFov(index);
        }

        private void SetupPlayerForFollow()
        {
            try
            {
                var player = Game.Player.Character;
                if (player == null) return;
                _savedPlayerVisible = player.IsVisible;
                _savedPlayerCollision = player.IsCollisionEnabled;
                _savedPlayerInvincible = player.IsInvincible;
                _savedPlayerPosFrozen = player.IsPositionFrozen;
                player.IsVisible = false;
                player.IsCollisionEnabled = false;
                player.IsInvincible = true;
                player.IsPositionFrozen = true;
                _isPlayerFollowing = true;
                Logger.Info("CameraService: Player follow enabled");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error setting up player follow");
            }
        }

        private void RestorePlayerState()
        {
            try
            {
                if (!_control.Held || !_isPlayerFollowing) return;
                var player = _control.Player;
                // Флаг чистим ВСЕГДА, даже если пед временно null (стриминг/телепорт/
                // Menyoo-карта в океане). Иначе _isPlayerFollowing залипает true
                // и UpdatePlayerFollow вечно телепортирует к мёртвой камере.
                bool restored = false;
                if (player != null && player.Exists())
                {
                    try
                    {
                        player.IsVisible = _savedPlayerVisible;
                        player.IsCollisionEnabled = _savedPlayerCollision;
                        player.IsInvincible = _savedPlayerInvincible;
                        player.IsPositionFrozen = _savedPlayerPosFrozen;
                        restored = true;
                    }
                    catch (Exception ex2)
                    {
                        Logger.Debug("RestorePlayerState apply warning: " + ex2.Message);
                    }
                }
                _isPlayerFollowing = false;
                if (restored) Logger.Info("CameraService: Player state restored");
                else Logger.Info("CameraService: Player follow flag cleared (player not available)");
            }
            catch (Exception ex)
            {
                // Страховка: даже при исключении флаг не должен залипнуть.
                _isPlayerFollowing = false;
                Logger.Error(ex, "CameraService: Error restoring player state");
            }
        }

        private void UpdatePlayerFollow()
        {
            if (!_isPlayerFollowing || SplineCamera == null || SplineCamera.MainCamera == null || !SplineCamera.MainCamera.Exists())
                return;
            try
            {
                long now = Utils.NowMs();
                var render = _clip;
                if (render == null ? now - _lastFollowTeleportMs < FollowTeleportIntervalMs : !render.NewPose) return;
                var cam = SplineCamera.MainCamera;
                Vector3 target = render != null ? SplineCamera.SamplePosition + SplineCamera.SampleDirection * 2f
                    : cam.Position + Utils.RotationToDirection(cam.Rotation) * 2f;
                // Keep local effects aligned with movie time, including near water.
                if (render != null && (_control.Player.Position - target).LengthSquared() < 0.000001f) return;
                _lastFollowTeleportMs = now;
                Game.Player.Character.Position = target;
            }
            catch (Exception ex)
            {
                Logger.Debug("UpdatePlayerFollow warning: " + ex.Message);
            }
        }

        public bool LoadPath(CameraPath path)
        {
            try
            {
                if (path == null) return false;
                ResetAll();

                var nodes = path.ToNodes();
                for (int i = 0; i < nodes.Count; i++)
                {
                    int dur = (path.Durations.Count > i) ? path.Durations[i] : path.DefaultDuration;
                    int nodeMode = (path.NodeInterpolationModes.Count > i) ? path.NodeInterpolationModes[i] : 0;
                    int nodeColor = path.GetNodeColor(i);
                    int nodeFov = (path.NodeFovs != null && i < path.NodeFovs.Count) ? path.NodeFovs[i] : 50;
                    SplineCamera.AddNode(nodes[i].Item1, nodes[i].Item2, dur, nodeMode, nodeColor, nodeFov, path.GetStopTiming(i));
                }

                NodeDuration = path.DefaultDuration;
                CurrentFov = path.Fov;
                // Playback speed is a user preference, independent of the saved path.
                ApplyCameraSettings();

                Logger.Info("CameraService: Path loaded with " + nodes.Count + " nodes");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error loading path");
                return false;
            }
        }

        public void Update()
        {
            try
            {
                if (_control.Held && !_control.Valid) { EndControlImmediately(); return; }
                if (_control.Held && _selectorPlayerPositionTracked && _selectorWasUsed)
                {
                    Ped player = _control.Player;
                    if (player != null && player.Exists())
                    {
                        Vector3 currentPosition = player.Position;
                        if ((currentPosition - _lastSelectorPlayerPosition).Length() > 25f)
                        {
                            Logger.Warn("CameraService: Player teleported during node placement; closing selector");
                            EndControlImmediately();
                            GTA.UI.Screen.ShowSubtitle("~y~Расстановка закрыта после телепорта", 2000);
                            return;
                        }
                        _lastSelectorPlayerPosition = currentPosition;
                    }
                }
                ApplyTimeScale();

                if (IsSplineCamActive || _splineCamWasUsed || _splineExitPending)
                {
                    if (SplineCamera != null && SplineCamera.MainCamera != null && SplineCamera.MainCamera.Exists())
                    {
                        if (_clip != null)
                        {
                            bool ready = IsSplineCamActive && SplineCamera.FadeState == FadeState.None;
                            if (!_clip.Update(Game.GameTime, ready))
                            {
                                string message = _clip.Error == null ? _clip.Result : "~y~" + _clip.Error;
                                EndControlImmediately();
                                GTA.UI.Screen.ShowSubtitle(message, 4500);
                                return;
                            }
                            SplineCamera.ClipTimeMs = _clip.TimeMs;
                        }
                        SplineCamera.Update();
                    }
                    else
                    {
                        DevelopmentDiagnostics.Event("Camera", "Stopped: camera entity missing");
                        EndControlImmediately();
                        return;
                    }
                }

                if (_splineExitPending && (SplineCamera == null || SplineCamera.FadeState == FadeState.None))
                {
                    _splineExitPending = false;
                    _splineCamWasUsed = false;
                }
                if (_clip == null && _splineCamWasUsed && IsSplineCamActive &&
                    CurrentSpeed < 1f && SplineCamera != null &&
                    SplineCamera.MainCamera != null && SplineCamera.MainCamera.Exists())
                    _rotatingPropSync.Update(SplineCamera.MainCamera.Position, CurrentSpeed);
                else _rotatingPropSync.Clear();
                if (_clip == null || IsSplineCamActive) UpdatePlayerFollow();
                if (_clip != null && IsSplineCamActive) _clip.AfterCameraUpdate();

                if (IsSelectorActive || _selectorWasUsed || _selectorExitPending)
                {
                    if (SplineCamera != null && SplineCamera.Nodes.Count > 0)
                        SplineCamera.DrawNodeMarkers();
                    if (PositionSelector != null && PositionSelector.MainCamera != null && PositionSelector.MainCamera.Exists())
                    {
                        PositionSelector.Update();
                        // Выход считается завершённым только когда fade-машина
                        // селектора дошла до None. Только тогда гасим флаги.
                        if (_selectorExitPending && PositionSelector.FadeState == FadeState.None)
                        {
                            if (!IsSplineCamActive) CameraRenderer.ClearFocus();
                            _selectorExitPending = false;
                            _selectorWasUsed = false;
                        }
                    }
                    else
                    {
                        if (PositionSelector != null)
                            Logger.Warn("CameraService: PositionSelector no longer exists");
                        if (!IsSplineCamActive) CameraRenderer.ClearFocus();
                        _selectorExitPending = false;
                        _selectorWasUsed = false;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "CameraService: Error in Update");
                bool recording = _clip != null;
                EndControlImmediately();
                if (recording) GTA.UI.Screen.ShowSubtitle("~r~Ошибка записи. Проверь журнал Camera.", 3000);
            }
            finally
            {
                if (_control.Held && !IsAnyCameraActive && !_selectorWasUsed &&
                    !_splineCamWasUsed && !_selectorExitPending && !_splineExitPending)
                {
                    _control.Dispose();
                    _selectorPlayerPositionTracked = false;
                    DevelopmentDiagnostics.State("Camera", "Idle");
                }
            }
        }

        private void ApplyTimeScale()
        {
            try
            {
                // Кинематографичный slow-mo: когда скорость пролётки < 1, замедляем
                // ВЕСЬ мир пропорционально, чтобы камера и мир двигались синхронно.
                // При выходе из камеры (IsSplineCamActive=false) время всегда сбрасывается в 1.
                if (!_control.Held) return;
                float target = _control.OriginalTimeScale;
                if (_clip != null) target = 1f;
                else if (_splineCamWasUsed && IsSplineCamActive && SplineCamera != null)
                {
                    float s = CurrentSpeed;
                    if (s > 0.05f && s < 1f)
                        target = s;
                }
                if (Math.Abs(target - _lastTimeScale) > 0.001f)
                {
                    _control.TimeScale(target);
                    _lastTimeScale = target;
                }
            }
            catch (Exception ex)
            {
                Logger.Debug("ApplyTimeScale warning: " + ex.Message);
            }
        }

        private void EndControlImmediately()
        {
            FinishClip();
            if (!_control.Held) return;
            try
            {
                if (SplineCamera != null)
                {
                    SplineCamera.CancelFovPreview();
                    SplineCamera.AbortPendingFade();
                    if (SplineCamera.MainCamera != null && SplineCamera.MainCamera.Exists())
                        SplineCamera.MainCamera.IsActive = false;
                }
                if (PositionSelector != null)
                {
                    PositionSelector.AbortPendingFade();
                    if (PositionSelector.MainCamera != null && PositionSelector.MainCamera.Exists())
                        PositionSelector.MainCamera.IsActive = false;
                }
                ScriptCameraDirector.StopRendering(false);
                Function.Call(NativeHashes.RENDER_SCRIPT_CAMS, false, 0, 0, false, false);
                Function.Call(NativeHashes.UNDO_SCREEN_FADE, 0);
                CameraRenderer.ClearFocus();
                try { CameraRenderer.ClearHdArea(); } catch (Exception ex) { Logger.Debug("ClearHdArea warning: " + ex.Message); }
                RestorePlayerState();
            }
            catch (Exception ex) { Logger.Error(ex, "Camera cleanup"); }
            finally
            {
                _selectorWasUsed = _splineCamWasUsed = _selectorExitPending = _splineExitPending = _isPlayerFollowing = false;
                _selectorPlayerPositionTracked = false;
                _control.Dispose();
                DevelopmentDiagnostics.State("Camera", "Idle");
            }
        }

        public void ResetAll()
        {
            if (_clip != null) EndControlImmediately();
            _rotatingPropSync.Clear();
            try
            {
                Logger.Info("CameraService: ResetAll called");
                if (_control.Held) Function.Call(NativeHashes.UNDO_SCREEN_FADE);
                if (_control.Held) CameraRenderer.ClearFocus();
                RestorePlayerState();
                _lastTimeScale = 1f;
                try { _control.TimeScale(_control.OriginalTimeScale); } catch { }
                _isPlayerFollowing = false;
                _selectorExitPending = false;
                _selectorWasUsed = false;
                _splineCamWasUsed = false;

                if (SplineCamera != null)
                {
                    if (SplineCamera.MainCamera != null && SplineCamera.MainCamera.Exists())
                        SplineCamera.MainCamera.IsActive = false;
                    SplineCamera.Dispose();
                    SplineCamera = null;
                }

                if (PositionSelector != null)
                {
                    if (PositionSelector.MainCamera != null && PositionSelector.MainCamera.Exists())
                        PositionSelector.MainCamera.IsActive = false;
                    PositionSelector.Dispose();
                    PositionSelector = null;
                }

                if (_control.Held) ScriptCameraDirector.StopRendering(false);
                if (_control.Held) Function.Call(NativeHashes.RENDER_SCRIPT_CAMS, false, 0, 0, false, false);
                if (_control.Held) CameraRenderer.ClearFocus();

                // Original player state is restored by the control session.

                SplineCamera = new SplineCamera() { HasControl = delegate { return _control.Held; } };
                PositionSelector = new PositionSelector(Vector3.Zero, Vector3.Zero) { HasControl = delegate { return _control.Held; } };
                _selectorWasUsed = false;
                _splineCamWasUsed = false;
                _selectorExitPending = false;
                _isPlayerFollowing = false;
                ApplyCameraSettings();

                Logger.Info("CameraService: ResetAll completed");
            }
            catch (Exception ex)
            {
                _isPlayerFollowing = false;
                _selectorExitPending = false;
                _selectorWasUsed = false;
                _splineCamWasUsed = false;
                _lastTimeScale = 1f;
                try { _control.TimeScale(_control.OriginalTimeScale); } catch { }
                try { if (_control.Held) CameraRenderer.ClearFocus(); } catch { }
                Logger.Error(ex, "CameraService: Error in ResetAll");
            }
            finally { EndControlImmediately(); }
        }

        public void Dispose()
        {
            if (_clip != null) EndControlImmediately();
            _rotatingPropSync.Clear();
            try
            {
                Logger.Info("CameraService: Disposing...");
                if (_control.Held) Function.Call(NativeHashes.UNDO_SCREEN_FADE);
                if (_control.Held) CameraRenderer.ClearFocus();
                _lastTimeScale = 1f;
                try { _control.TimeScale(_control.OriginalTimeScale); } catch { }
                _isPlayerFollowing = false;
                _selectorExitPending = false;

                if (SplineCamera != null)
                {
                    if (SplineCamera.MainCamera != null && SplineCamera.MainCamera.Exists())
                    {
                        SplineCamera.MainCamera.IsActive = false;
                    }
                    SplineCamera.Dispose();
                    SplineCamera = null;
                }

                if (PositionSelector != null)
                {
                    if (PositionSelector.MainCamera != null && PositionSelector.MainCamera.Exists())
                        PositionSelector.MainCamera.IsActive = false;
                    PositionSelector.Dispose();
                    PositionSelector = null;
                }

                if (_control.Held) ScriptCameraDirector.StopRendering(false);
                if (_control.Held) Function.Call(NativeHashes.RENDER_SCRIPT_CAMS, false, 0, 0, false, false);
                if (_control.Held) CameraRenderer.ClearFocus();
                try { RestorePlayerState(); } catch { }
                _isPlayerFollowing = false;
                _selectorExitPending = false;
                _selectorWasUsed = false;
                _splineCamWasUsed = false;

                Logger.Info("CameraService: Disposed");
            }
            catch (Exception ex)
            {
                _isPlayerFollowing = false;
                _selectorExitPending = false;
                _selectorWasUsed = false;
                _splineCamWasUsed = false;
                _lastTimeScale = 1f;
                try { _control.TimeScale(_control.OriginalTimeScale); } catch { }
                try { if (_control.Held) CameraRenderer.ClearFocus(); } catch { }
                Logger.Error(ex, "CameraService: Error during Dispose");
            }
            finally { EndControlImmediately(); }
        }
    }

}
