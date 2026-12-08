using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;

using ModPack.Core;

using Camera = GTA.Camera;

namespace ModPack.SlowMo
{
public sealed class SlowMoPlugin : IGtaPlugin
{
    private const int VkMouse4 = 0x05;
    private const int EntranceDurationMs = 450;
    private const int EntranceBlendMs = 140;
    private const int ReturnDurationMs = 450;
    private const int HandoffBlendMs = 140;
    private const int CatchUpSettleMs = 750;
    private static readonly int[] CameraDistances = { 1, 2, 3, 5, 8, 12 };
    private static readonly float[] CameraSensitivities = { 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f };
    private static readonly string[] CameraSensitivityLabels = { "0.50×", "0.75×", "1.00×", "1.25×", "1.50×", "2.00×", "3.00×" };
    private static readonly float[] WheelZoomSensitivities = { 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f, 3f };
    private static readonly string[] WheelZoomSensitivityLabels = { "0.25×", "0.50×", "0.75×", "1.00×", "1.50×", "2.00×", "3.00×" };
    private static readonly float[] TimeScales = { 0.1f, 0.2f, 0.25f, 0.3f, 0.4f, 0.5f, 0.6f, 0.75f, 0.9f };
    private static readonly string[] TimeScaleLabels = { "0.10×", "0.20×", "0.25×", "0.30×", "0.40×", "0.50×", "0.60×", "0.75×", "0.90×" };
    private static readonly uint CurrentProcessId = (uint)Process.GetCurrentProcess().Id;
    private static readonly int[] WeaponSelectionControls = { 12, 13, 14, 15, 16, 17, 37, 99, 100 };
    private static readonly GTA.Control[] RadioControls = {
        GTA.Control.VehicleNextRadio, GTA.Control.VehiclePrevRadio,
        GTA.Control.VehicleNextRadioTrack, GTA.Control.VehiclePrevRadioTrack,
        GTA.Control.VehicleRadioWheel, GTA.Control.RadioWheelUpDown,
        GTA.Control.CursorScrollUp, GTA.Control.CursorScrollDown
    };
    private readonly ControlSession _control = new ControlSession();
    private readonly ObjectPool _pool = new ObjectPool();
    private readonly string _settingsPath = PluginStorage.FilePath("SlowMo", "SlowMoSettings.json");
    private NativeMenu _menu;
    private SlowMoSettings _settings;
    private GTA.Camera _camera;
    private Entity _target;
    private Vector3 _baseOffset;
    private Vector3 _gameplayOffset;
    private Vector3 _entranceStartOffset;
    private Vector3 _returnStartOffset;
    private Vector3 _returnStartRotation;
    private float _returnStartFov;
    private float _returnStartTimeFactor;
    private float _entranceStartTimeFactor;
    private float _currentTimeFactor = 1f;
    private long _lastTick;
    private long _entranceStarted;
    private long _returnStarted;
    private long _handoffStarted;
    private float _orbitYaw;
    private float _orbitHeight;
    private float _smoothOrbitYaw;
    private float _smoothOrbitHeight;
    private float _smoothZoomOffset;
    private float _baseFov;
    private float _zoomOffset;
    private float _desiredZoomDistance;
    private bool _wasDown;
    private bool _returning;
    private bool _entering;
    private bool _handoff;

    private sealed class SlowMoSettings
    {
        public bool ZoomEnabled { get; set; }
        public int CameraDistance { get; set; }
        public float CameraSensitivity { get; set; }
        public float WheelZoomSensitivity { get; set; }
        public bool SlowTimeEnabled { get; set; }
        public float TimeScale { get; set; }

        public SlowMoSettings()
        {
            ZoomEnabled = false;
            CameraDistance = 5;
            CameraSensitivity = 1f;
            WheelZoomSensitivity = 1f;
            SlowTimeEnabled = true;
            TimeScale = 0.5f;
        }
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    public void OnStart()
    {
        _settings = LoadSettings();
        _menu = new NativeMenu("Замедление", "Камера и скорость времени · Mouse4");
        var zoom = new NativeCheckboxItem("Отдалять камеру", "Включать кинематографическую камеру при удержании Mouse4", _settings.ZoomEnabled);
        var distance = new NativeListItem<int>("Отдаление камеры", "Дополнительное расстояние в метрах", CameraDistances);
        distance.SelectedItem = _settings.CameraDistance;
        var sensitivity = new NativeListItem<string>("Чувствительность камеры", "Скорость вращения при удержании Mouse4", CameraSensitivityLabels);
        sensitivity.SelectedIndex = Array.IndexOf(CameraSensitivities, _settings.CameraSensitivity);
        var wheelSensitivity = new NativeListItem<string>("Чувствительность колёсика", "Шаг приближения и отдаления за одно движение колеса", WheelZoomSensitivityLabels);
        wheelSensitivity.SelectedIndex = Array.IndexOf(WheelZoomSensitivities, _settings.WheelZoomSensitivity);
        var slow = new NativeCheckboxItem("Замедлять время", "При удержании Mouse4 уменьшать скорость игры", _settings.SlowTimeEnabled);
        var scale = new NativeListItem<string>("Скорость времени", "Множитель обычной скорости", TimeScaleLabels);
        scale.SelectedIndex = Array.IndexOf(TimeScales, _settings.TimeScale);
        _menu.Add(zoom);
        _menu.Add(distance);
        _menu.Add(sensitivity);
        _menu.Add(wheelSensitivity);
        _menu.Add(slow);
        _menu.Add(scale);
        zoom.CheckboxChanged += (sender, args) => { _settings.ZoomEnabled = zoom.Checked; ApplyCameraDistance(); SaveSettings(); };
        distance.ItemChanged += (sender, args) => { _settings.CameraDistance = distance.SelectedItem; ApplyCameraDistance(); SaveSettings(); };
        sensitivity.ItemChanged += (sender, args) => { _settings.CameraSensitivity = CameraSensitivities[args.Index]; SaveSettings(); };
        wheelSensitivity.ItemChanged += (sender, args) => { _settings.WheelZoomSensitivity = WheelZoomSensitivities[args.Index]; SaveSettings(); };
        slow.CheckboxChanged += (sender, args) => { _settings.SlowTimeEnabled = slow.Checked; ApplyTimeScale(); SaveSettings(); };
        scale.ItemChanged += (sender, args) => { _settings.TimeScale = TimeScales[args.Index]; ApplyTimeScale(); SaveSettings(); };
        _pool.Add(_menu);
        MenuRegistry.Register("SlowMo", _menu);
        _wasDown = IsMouse4Down();
    }

    private SlowMoSettings LoadSettings()
    {
        try
        {
            if (!SafeFiles.Exists(_settingsPath)) return new SlowMoSettings();
            SlowMoSettings settings = new JavaScriptSerializer().Deserialize<SlowMoSettings>(SafeFiles.Read(_settingsPath, ValidateSettings));
            if (settings.CameraSensitivity == 0f) settings.CameraSensitivity = 1f;
            if (settings.WheelZoomSensitivity == 0f) settings.WheelZoomSensitivity = 1f;
            return settings;
        }
        catch (Exception ex)
        {
            PluginLog.Error("SlowMo settings load", ex);
            return new SlowMoSettings();
        }
    }

    private static void ValidateSettings(string json)
    {
        SlowMoSettings settings = new JavaScriptSerializer().Deserialize<SlowMoSettings>(json);
        if (settings == null || Array.IndexOf(CameraDistances, settings.CameraDistance) < 0 ||
            Array.IndexOf(TimeScales, settings.TimeScale) < 0 ||
            (settings.CameraSensitivity != 0f && Array.IndexOf(CameraSensitivities, settings.CameraSensitivity) < 0) ||
            (settings.WheelZoomSensitivity != 0f && Array.IndexOf(WheelZoomSensitivities, settings.WheelZoomSensitivity) < 0))
            throw new InvalidDataException("Invalid SlowMo settings");
    }

    private void SaveSettings()
    {
        try { SafeFiles.Write(_settingsPath, new JavaScriptSerializer().Serialize(_settings), ValidateSettings); }
        catch (Exception ex) { PluginLog.Error("SlowMo settings save", ex); }
    }

    private void ApplyCameraDistance()
    {
        if (!_control.Held) return;
        if (!_settings.ZoomEnabled)
        {
            ReleaseCamera();
            _entering = false;
            ApplyTimeScale();
            return;
        }
        if (_camera != null && !_returning) _zoomOffset = _settings.CameraDistance;
    }

    private void ApplyTimeScale()
    {
        if (_control.Held && !_returning)
        {
            float targetFactor = _settings.SlowTimeEnabled ? _settings.TimeScale : 1f;
            _currentTimeFactor = _entering
                ? _entranceStartTimeFactor + (targetFactor - _entranceStartTimeFactor) *
                    SmoothStep((float)((Stopwatch.GetTimestamp() - _entranceStarted) * 1000.0 /
                        Stopwatch.Frequency / EntranceDurationMs))
                : targetFactor;
            _control.TimeScale(_control.OriginalTimeScale * _currentTimeFactor);
        }
    }

    public void OnTick()
    {
        try
        {
            _pool.Process();
            bool down = IsMouse4Down();
            if (_returning)
            {
                if (!_control.Valid || _target == null || !_target.Exists() || _camera == null || !_camera.Exists()) Stop();
                else if (down && !_wasDown) Resume();
                else UpdateReturnCamera();
            }
            else if (!down)
            {
                if (_control.Held)
                {
                    if (_camera == null) Stop();
                    else BeginReturn();
                }
            }
            else if (!_wasDown && !_control.Held)
            {
                if (_menu == null || !_menu.Visible) Start();
            }
            else if (_control.Held)
            {
                if (!_control.Valid) Stop();
                else if (_camera != null) UpdateCamera();
            }
            if (_control.Held && _camera != null)
            {
                foreach (int control in WeaponSelectionControls)
                {
                    Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, control, true);
                    Function.Call(Hash.DISABLE_CONTROL_ACTION, 2, control, true);
                }
            }
            if (_control.Held && down && _control.Valid && _control.Player.CurrentVehicle != null)
            {
                foreach (GTA.Control control in RadioControls)
                {
                    Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, (int)control, true);
                    Function.Call(Hash.DISABLE_CONTROL_ACTION, 2, (int)control, true);
                }
            }
            _wasDown = down;
        }
        catch (Exception ex)
        {
            PluginLog.Error("CinematicMoment", ex);
            Stop();
        }
    }

    private static bool IsMouse4Down()
    {
        uint foregroundProcess;
        IntPtr window = GetForegroundWindow();
        return window != IntPtr.Zero &&
            GetWindowThreadProcessId(window, out foregroundProcess) != 0 &&
            foregroundProcess == CurrentProcessId &&
            (GetAsyncKeyState(VkMouse4) & 0x8000) != 0;
    }

    private void Start()
    {
        if (!_settings.ZoomEnabled && !_settings.SlowTimeEnabled) return;
        if (!_control.Acquire(_settings.ZoomEnabled ? "Кинематографическая камера" : "Замедление времени", false)) return;
        try
        {
            _returning = false;
            _currentTimeFactor = 1f;
            if (!_settings.ZoomEnabled)
            {
                ApplyTimeScale();
                DevelopmentDiagnostics.State("CinematicMoment", "TimeOnly");
                return;
            }

            Ped player = _control.Player;
            Vehicle vehicle = player.CurrentVehicle;
            _target = vehicle != null && vehicle.Exists() ? (Entity)vehicle : player;

            Vector3 startPos = Function.Call<Vector3>(Hash.GET_GAMEPLAY_CAM_COORD);
            Vector3 startRot = Function.Call<Vector3>(Hash.GET_GAMEPLAY_CAM_ROT, 2);
            float startFov = Function.Call<float>(Hash.GET_GAMEPLAY_CAM_FOV);
            _gameplayOffset = _target.GetPositionOffset(startPos);
            _entranceStartOffset = startPos - _target.Position;
            _baseFov = startFov;
            _camera = GTA.Camera.Create("DEFAULT_SCRIPTED_CAMERA", startPos, startRot, startFov);
            if (_camera == null || !_camera.Exists()) throw new InvalidOperationException("Camera creation failed");
            _camera.PointAt(_target, new Vector3(0f, 0f, vehicle != null ? 0.9f : 0.8f));

            float pitch = startRot.X * (float)Math.PI / 180f;
            float yaw = startRot.Z * (float)Math.PI / 180f;
            Vector3 viewForward = new Vector3(
                -(float)Math.Sin(yaw) * (float)Math.Cos(pitch),
                (float)Math.Cos(yaw) * (float)Math.Cos(pitch),
                (float)Math.Sin(pitch));
            _baseOffset = startPos - _target.Position - viewForward * (vehicle != null ? 5f : 3f);
            _orbitYaw = 0f;
            _orbitHeight = 0f;
            _smoothOrbitYaw = 0f;
            _smoothOrbitHeight = 0f;
            _zoomOffset = _settings.ZoomEnabled ? _settings.CameraDistance : 0f;
            _smoothZoomOffset = _zoomOffset;
            _desiredZoomDistance = Math.Max(vehicle != null ? 3f : 2f,
                Math.Min(35f, (_baseOffset - new Vector3(0f, 0f, vehicle != null ? 0.9f : 0.8f)).Length() + _zoomOffset));
            _entranceStartTimeFactor = 1f;
            _entranceStarted = Stopwatch.GetTimestamp();
            _lastTick = _entranceStarted;
            _entering = true;
            _camera.IsActive = true;
            // Blend only the initial viewing angle; the position follows one smooth path below.
            Function.Call(Hash.RENDER_SCRIPT_CAMS, true, true, EntranceBlendMs, false, false);
            DevelopmentDiagnostics.State("CinematicMoment", "Active");
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private void UpdateCamera()
    {
        if (!_control.Valid || _target == null || !_target.Exists() || _camera == null || !_camera.Exists())
        {
            Stop();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        float dt = (float)((now - _lastTick) / (double)Stopwatch.Frequency);
        _lastTick = now;
        dt = Math.Max(0f, Math.Min(dt, 0.1f));

        Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 1, true);
        Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 2, true);
        Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 14, true);
        Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 15, true);
        Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 241, true);
        Function.Call(Hash.DISABLE_CONTROL_ACTION, 0, 242, true);
        float lookX = Function.Call<float>(Hash.GET_DISABLED_CONTROL_NORMAL, 0, 1);
        float lookY = Function.Call<float>(Hash.GET_DISABLED_CONTROL_NORMAL, 0, 2);
        _orbitYaw = WrapAngle(_orbitYaw - lookX * 2f * _settings.CameraSensitivity);
        _orbitHeight = Math.Max(-2.5f, Math.Min(5f, _orbitHeight + lookY * 0.175f * _settings.CameraSensitivity));
        if (Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 241)) _zoomOffset -= _settings.WheelZoomSensitivity;
        if (Function.Call<bool>(Hash.IS_DISABLED_CONTROL_JUST_PRESSED, 0, 242)) _zoomOffset += _settings.WheelZoomSensitivity;

        float move = 1f - (float)Math.Exp(-12f * dt);
        _smoothOrbitYaw = WrapAngle(_smoothOrbitYaw + WrapAngle(_orbitYaw - _smoothOrbitYaw) * move);
        _smoothOrbitHeight += (_orbitHeight - _smoothOrbitHeight) * move;
        _smoothZoomOffset += (_zoomOffset - _smoothZoomOffset) * move;

        bool inVehicle = _target is Vehicle;
        Vector3 focus = _target.Position + new Vector3(0f, 0f, inVehicle ? 0.9f : 0.8f);
        float radians = _smoothOrbitYaw * (float)Math.PI / 180f;
        float cosine = (float)Math.Cos(radians);
        float sine = (float)Math.Sin(radians);
        Vector3 desired = _target.Position + new Vector3(
            _baseOffset.X * cosine - _baseOffset.Y * sine,
            _baseOffset.X * sine + _baseOffset.Y * cosine,
            _baseOffset.Z + _smoothOrbitHeight);
        Vector3 orbitOffset = desired - focus;
        float baseDistance = orbitOffset.Length();
        if (baseDistance > 0.01f)
        {
            float distance = Math.Max(inVehicle ? 3f : 2f, Math.Min(35f, baseDistance + _smoothZoomOffset));
            _desiredZoomDistance = distance;
            _zoomOffset = Math.Max(inVehicle ? 3f : 2f, Math.Min(35f, baseDistance + _zoomOffset)) - baseDistance;
            desired = focus + orbitOffset * (distance / baseDistance);
        }

        // Move with the subject exactly; smooth only the relative orbit and zoom.
        if (_entering)
        {
            float progress = (float)((now - _entranceStarted) * 1000.0 /
                Stopwatch.Frequency / EntranceDurationMs);
            _camera.Position = Vector3.Lerp(_target.Position + _entranceStartOffset, desired,
                SmoothStep(progress));
            ApplyTimeScale();
            if (progress >= 1f) _entering = false;
        }
        else _camera.Position = desired;
        _camera.FieldOfView = _baseFov;
    }

    private void UpdateReturnCamera()
    {
        Vector3 gameplayPosition = Function.Call<Vector3>(Hash.GET_GAMEPLAY_CAM_COORD);
        Vector3 gameplayRotation = Function.Call<Vector3>(Hash.GET_GAMEPLAY_CAM_ROT, 2);
        float gameplayFov = Function.Call<float>(Hash.GET_GAMEPLAY_CAM_FOV);
        if ((gameplayPosition - _target.Position).Length() > 100f)
            gameplayPosition = _target.GetOffsetPosition(_gameplayOffset);
        if (_handoff)
        {
            _camera.Position = gameplayPosition;
            _camera.Rotation = gameplayRotation;
            _camera.FieldOfView = gameplayFov;
            double handoffMs = (Stopwatch.GetTimestamp() - _handoffStarted) * 1000.0 / Stopwatch.Frequency;
            if (handoffMs >= CatchUpSettleMs &&
                !Function.Call<bool>(Hash.IS_INTERPOLATING_FROM_SCRIPT_CAMS) &&
                Function.Call<bool>(Hash.IS_GAMEPLAY_CAM_RENDERING))
                Stop(true);
            else if (handoffMs > 2500.0)
                Stop();
            return;
        }
        float elapsedMs = (float)((Stopwatch.GetTimestamp() - _returnStarted) * 1000.0 / Stopwatch.Frequency);
        float progress = Math.Max(0f, Math.Min(1f, elapsedMs / ReturnDurationMs));
        float eased = SmoothStep(progress);
        Vector3 startPosition = _target.GetOffsetPosition(_returnStartOffset);
        _camera.Position = Vector3.Lerp(startPosition, gameplayPosition, eased);
        _camera.Rotation = new Vector3(
            _returnStartRotation.X + WrapAngle(gameplayRotation.X - _returnStartRotation.X) * eased,
            _returnStartRotation.Y + WrapAngle(gameplayRotation.Y - _returnStartRotation.Y) * eased,
            _returnStartRotation.Z + WrapAngle(gameplayRotation.Z - _returnStartRotation.Z) * eased);
        _camera.FieldOfView = _returnStartFov + (gameplayFov - _returnStartFov) * eased;
        if (_returnStartTimeFactor < 1f)
        {
            _currentTimeFactor = _returnStartTimeFactor + (1f - _returnStartTimeFactor) * eased;
            _control.TimeScale(_control.OriginalTimeScale * _currentTimeFactor);
        }
        if (progress < 1f) return;

        ScriptCameraDirector.StopRenderingUsingCatchUp(false, 0f, CamSplineSmoothingMode.SlowInOutSmooth);
        _handoff = true;
        _handoffStarted = Stopwatch.GetTimestamp();
    }

    private static float WrapAngle(float angle)
    {
        angle = (angle + 180f) % 360f;
        if (angle < 0f) angle += 360f;
        return angle - 180f;
    }

    private static float SmoothStep(float progress)
    {
        progress = Math.Max(0f, Math.Min(1f, progress));
        return progress * progress * (3f - 2f * progress);
    }

    private void BeginReturn()
    {
        _returnStartOffset = _target.GetPositionOffset(_camera.Position);
        _returnStartRotation = _camera.Rotation;
        _returnStartFov = _camera.FieldOfView;
        Function.Call(Hash.STOP_CAM_POINTING, _camera.Handle);
        Function.Call(Hash.SET_GAMEPLAY_CAM_RELATIVE_HEADING,
            WrapAngle(_returnStartRotation.Z - _target.Heading));
        _returnStartTimeFactor = _currentTimeFactor;
        _entering = false;
        _handoff = false;
        _returning = true;
        _returnStarted = Stopwatch.GetTimestamp();
        DevelopmentDiagnostics.State("CinematicMoment", "Returning");
    }

    private void Resume()
    {
        if (_handoff)
            Function.Call(Hash.RENDER_SCRIPT_CAMS, true, true, HandoffBlendMs, false, false);
        _camera.PointAt(_target, new Vector3(0f, 0f, _target is Vehicle ? 0.9f : 0.8f));
        _handoff = false;
        _returning = false;
        _entranceStartOffset = _camera.Position - _target.Position;
        _entranceStartTimeFactor = _currentTimeFactor;
        _entranceStarted = Stopwatch.GetTimestamp();
        _lastTick = _entranceStarted;
        _entering = true;
        _baseOffset = _camera.Position - _target.Position;
        _orbitYaw = _smoothOrbitYaw = 0f;
        _orbitHeight = _smoothOrbitHeight = 0f;
        Vector3 focus = _target.Position + new Vector3(0f, 0f, _target is Vehicle ? 0.9f : 0.8f);
        _zoomOffset = _smoothZoomOffset = _desiredZoomDistance - (_camera.Position - focus).Length();
        ApplyTimeScale();
        DevelopmentDiagnostics.State("CinematicMoment", "Active");
    }

    private void Stop(bool handoffComplete = false)
    {
        try
        {
            ReleaseCamera(handoffComplete);
        }
        finally
        {
            _camera = null;
            _target = null;
            _returning = false;
            _entering = false;
            _handoff = false;
            _control.Dispose();
            _currentTimeFactor = 1f;
            DevelopmentDiagnostics.State("CinematicMoment", "Idle");
        }
    }

    private void ReleaseCamera(bool handoffComplete = false)
    {
        if (_camera == null) return;
        try
        {
            if (_control.Held && !handoffComplete)
            {
                try { ScriptCameraDirector.StopRendering(false); }
                catch (Exception ex) { PluginLog.Error("CinematicMoment camera stop", ex); }
                try { Function.Call(Hash.RENDER_SCRIPT_CAMS, false, false, 0, false, false); }
                catch (Exception ex) { PluginLog.Error("CinematicMoment render stop", ex); }
            }
            if (_camera.Exists()) _camera.Delete();
        }
        finally
        {
            _camera = null;
            _target = null;
            _returning = false;
        }
    }

    public void OnKeyDown(Keys key) { }
    public void OnAbort()
    {
        MenuRegistry.Unregister("SlowMo", _menu);
        _pool.HideAll();
        Stop();
    }
}
}
