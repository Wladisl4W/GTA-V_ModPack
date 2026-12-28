using System;
using System.Collections.Generic;
using System.Drawing;
using GTA;
using GTA.Math;
using GTA.Native;
using ModPack.Camera.Gamepad;

using Camera = GTA.Camera;

namespace ModPack.Camera
{
    public class SplineCamera
    {
        internal Func<bool> HasControl { get; set; }
        // Video rendering supplies its own clock. Preview keeps its speed and loop.
        internal double? ClipTimeMs { get; set; }
        private bool _frameRender, _newShot;
        private CameraInterpolator _interpolator;
        private FadeStateMachine _fadeMachine;
        private GTA.Camera _mainCamera;
        private List<Tuple<Vector3, Vector3>> _nodes;
        private List<int> _durations = new List<int>();
        private List<int> _baseDurations = new List<int>();
        private List<NodeInterpMode> _nodeInterpModes = new List<NodeInterpMode>();
        private readonly List<LinearStopTiming> _stopTimings = new List<LinearStopTiming>();
        private List<int> _nodeColors = new List<int>();
        private List<int> _nodeFovs = new List<int>();
        private int _defaultDuration = 5000;
        private int _defaultFov = 50;
        private int _previewNodeIndex = -1;
        private long _previewUntilMs;
        private float _currentSpeedMult = 1.0f;
        private long _lastFrameMs = 0;
        private int _startNodeIndex = 0;
        private int _startDelayMs;
        private long _startHoldUntilMs;
        // Reading back the camera on the tick it is moved can still return
        // the previous transform. Streaming must target the requested pose.
        internal Vector3 SamplePosition { get; private set; }
        internal Vector3 SampleDirection { get; private set; }
        private Timer _renderSceneTimer;
        private Vector3 _lastStreamingFocusPos;
        private long _lastStreamingFocusMs;
        private bool _hdAreaActive;
        private bool _depthOfFieldEnabled;
        private bool _hasDofTarget;
        private float _dofDistance;
        private float _targetDofDistance;
        private long _lastDofRayMs;
        private long _lastDofUpdateMs;
        private int _dofStrength = 100;
        private int _dofWidth = 8;
        private int _dofFocusSpeed = 90;
        private int _dofMaxDistance = 300;
        private int _dofOffset = 50;
        private bool _dofBlurForeground = true;
        public void ConfigureDepthOfField(int strength, int width, int focusSpeed,
            int maxDistance, int offset, bool blurForeground)
        {
            _dofStrength = strength;
            _dofWidth = width;
            _dofFocusSpeed = focusSpeed;
            _dofMaxDistance = maxDistance;
            _dofOffset = offset;
            _dofBlurForeground = blurForeground;
            _lastDofRayMs = 0;
        }
        public bool DepthOfFieldEnabled
        {
            get { return _depthOfFieldEnabled; }
            set
            {
                _depthOfFieldEnabled = value;
                if (!value) ResetDepthOfField();
            }
        }

        public GTA.Camera MainCamera
        {
            get { return _mainCamera; }
        }

        public bool IsCameraAvailable
        {
            get { return _mainCamera != null && _mainCamera.Exists(); }
        }

        public int DefaultFov
        {
            get { return _defaultFov; }
            set { _defaultFov = Math.Max(1, Math.Min(130, value)); }
        }

        public float Speed
        {
            get { return _currentSpeedMult; }
            set
            {
                try
                {
                    float mult = Math.Max(0.1f, Math.Min(10f, value));
                    if (Math.Abs(mult - _currentSpeedMult) < 0.001f)
                        return;
                    float oldMult = _currentSpeedMult;
                    _currentSpeedMult = mult;
                    for (int i = 0; i < _baseDurations.Count; i++)
                    {
                        _durations[i] = (int)Math.Max(0, _baseDurations[i] / mult);
                    }
                    Logger.Info("Speed changed from x" + oldMult.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " to x" + mult.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Error setting speed");
                }
            }
        }

        public List<Tuple<Vector3, Vector3>> Nodes
        {
            get { return _nodes; }
        }

        public List<Vector3> GetPositions()
        {
            List<Vector3> positions = new List<Vector3>();
            foreach (var node in _nodes)
                positions.Add(node.Item1);
            return positions;
        }

        public List<Vector3> GetRotations()
        {
            List<Vector3> rotations = new List<Vector3>();
            foreach (var node in _nodes)
                rotations.Add(node.Item2);
            return rotations;
        }

        public List<int> GetDurations()
        {
            return new List<int>(_durations);
        }

        internal CameraPath CaptureClipPath()
        {
            return new CameraPath("Rockstar Editor", GetPositions(), GetRotations(),
                new List<int>(_baseDurations), GetNodeInterpolationModes(), _defaultDuration,
                _defaultFov, 1f, 0) { NodeFovs = GetNodeFovs(), NodeColors = GetNodeColors(),
                    NodeStopTimings = GetStopTimings() };
        }

        internal void EndClip()
        {
            ClipTimeMs = null;
            _frameRender = _newShot = false;
            _interpolator.Stop();
            ResetDepthOfField();
            ClearStreamingHdArea();
        }

        internal void PrepareRenderView()
        {
            _frameRender = _newShot = true;
            _lastStreamingFocusMs = 0;
            ResetDepthOfField();
        }

        public int NominalDurationMs
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < _baseDurations.Count; i++)
                    sum += Math.Max(0, _baseDurations[i]);
                return sum;
            }
        }

        public int CurrentDurationMs
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < _durations.Count; i++)
                    sum += Math.Max(0, _durations[i]);
                return sum;
            }
        }

        public SplineCamera()
        {
            try
            {
                _interpolator = new CameraInterpolator();

                int cameraHandle = Function.Call<int>(Hash.CREATE_CAM, "DEFAULT_SCRIPTED_CAMERA", 0);
                if (cameraHandle == 0)
                    throw new Exception("Failed to create DEFAULT_SCRIPTED_CAMERA");

                _mainCamera = new GTA.Camera(cameraHandle);
                if (_mainCamera == null || !_mainCamera.Exists())
                    throw new Exception("Camera creation failed");

                _nodes = new List<Tuple<Vector3, Vector3>>();
                _renderSceneTimer = new Timer(200);
                _renderSceneTimer.Start();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error creating SplineCamera - attempting fallback");
                try
                {
                    int fallbackHandle = Function.Call<int>(Hash.CREATE_CAM, "DEFAULT_SPLINE_CAMERA", 0);
                    if (fallbackHandle == 0)
                        throw new Exception("Fallback camera creation also failed");
                    _mainCamera = new GTA.Camera(fallbackHandle);
                    _interpolator = new CameraInterpolator();
                    _nodes = new List<Tuple<Vector3, Vector3>>();
                    _renderSceneTimer = new Timer(200);
                    _renderSceneTimer.Start();
                    Logger.Warn("Using fallback DEFAULT_SPLINE_CAMERA");
                }
                catch (Exception ex2)
                {
                    Logger.Error(ex2, "CRITICAL: Failed to create any camera!");
                    throw;
                }
            }

            _fadeMachine = new FadeStateMachine(
                onActivate: () => {
                    if (HasControl == null || !HasControl()) return;
                    this.MainCamera.IsActive = true;
                    ScriptCameraDirector.StartRendering();
                    Function.Call(Hash.RENDER_SCRIPT_CAMS, true, 0, 0, false, false);
                    if (_interpolator != null)
                    {
                        _interpolator.SetStartNodeIndex(_startNodeIndex);
                        _interpolator.Start();
                        _startNodeIndex = 0;
                        _startHoldUntilMs = Utils.NowMs() + _startDelayMs;
                        _startDelayMs = 0;
                        _lastFrameMs = Utils.NowMs();
                        Logger.Info("Interpolator playback STARTED");
                    }
                    Function.Call(Hash.DO_SCREEN_FADE_IN, 800);
                },
                onDeactivate: () => {
                    if (HasControl == null || !HasControl()) return;
                    if (_interpolator != null)
                    {
                        _interpolator.Stop();
                        Logger.Info("Interpolator playback STOPPED");
                    }
                    this.MainCamera.IsActive = false;
                    ScriptCameraDirector.StopRendering(false);
                    Function.Call(Hash.RENDER_SCRIPT_CAMS, false, 0, 0, false, false);
                    Function.Call(Hash.DO_SCREEN_FADE_IN, 800);
                },
                logPrefix: "SplineCamera"
            );
        }

        public FadeState FadeState { get { return _fadeMachine != null ? _fadeMachine.State : FadeState.None; } }

        public void AbortPendingFade()
        {
            try { _fadeMachine.Reset(); } catch (Exception ex) { Logger.Debug("AbortPendingFade warning: " + ex.Message); }
        }

        public void Dispose()
        {
            try
            {
                if (HasControl != null && HasControl()) CameraRenderer.ClearFocus();
                ClearStreamingHdArea();
                ResetDepthOfField();
                if (_renderSceneTimer != null)
                {
                    try { _renderSceneTimer.Stop(); } catch { }
                    _renderSceneTimer = null;
                }
                if (_interpolator != null)
                {
                    try { _interpolator.Stop(); } catch { }
                }
                if (_mainCamera != null && _mainCamera.Exists())
                {
                    if (_mainCamera.IsActive) _mainCamera.IsActive = false;
                    Function.Call(Hash.DESTROY_CAM, _mainCamera.Handle);
                    _mainCamera = null;
                }
                if (_nodes != null) _nodes.Clear();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error disposing SplineCamera");
            }
        }

        public void AddNode(Vector3 position, Vector3 rotation, int duration)
        {
            AddNode(position, rotation, duration, 0, Color.White.ToArgb(), _defaultFov);
        }

        public void AddNode(Vector3 position, Vector3 rotation, int duration, int interpolationMode)
        {
            AddNode(position, rotation, duration, interpolationMode, Color.White.ToArgb(), _defaultFov);
        }

        public void AddNode(Vector3 position, Vector3 rotation, int duration, int interpolationMode, int color)
        {
            AddNode(position, rotation, duration, interpolationMode, color, _defaultFov);
        }

        public void AddNode(Vector3 position, Vector3 rotation, int duration, int interpolationMode, int color, int fov,
            LinearStopTiming timing = default(LinearStopTiming))
        {
            try
            {
                if (_mainCamera == null)
                {
                    Logger.Error("AddNode: Camera is null!");
                    return;
                }
                if (!_mainCamera.Exists())
                {
                    Logger.Error("AddNode: Camera does not exist!");
                    return;
                }
                if (duration < 0)
                {
                    Logger.Warn("AddNode: Negative duration, using 0ms");
                    duration = 0;
                }

                _nodes.Add(new Tuple<Vector3, Vector3>(position, rotation));
                _baseDurations.Add(duration);
                int adjustedDuration = (int)Math.Max(0, duration / _currentSpeedMult);
                _durations.Add(adjustedDuration);
                _nodeInterpModes.Add((NodeInterpMode)CameraInterpolator.NormalizeMode(interpolationMode));
                _stopTimings.Add(timing);
                _nodeColors.Add(color);
                _nodeFovs.Add(fov);
                _defaultDuration = duration;

                Logger.Debug("Node added: pos=(" + position.X.ToString("F1") + ", " + position.Y.ToString("F1") + ", " + position.Z.ToString("F1") +
                    ") rot=(" + rotation.X.ToString("F1") + ", " + rotation.Y.ToString("F1") + ", " + rotation.Z.ToString("F1") + ") duration=" + duration + "ms fov=" + fov);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error adding node");
            }
        }

        public List<int> GetNodeFovs()
        {
            return new List<int>(_nodeFovs);
        }

        public int GetNodeFov(int index)
        {
            if (index >= 0 && index < _nodeFovs.Count)
                return _nodeFovs[index];
            return 50;
        }

        public void SetNodeFov(int index, int fov)
        {
            if (index >= 0 && index < _nodeFovs.Count)
                _nodeFovs[index] = Math.Max(1, Math.Min(130, fov));
        }

        public void ClearNodes()
        {
            try
            {
                _nodes.Clear();
                _durations.Clear();
                _baseDurations.Clear();
                _nodeInterpModes.Clear();
                _stopTimings.Clear();
                _nodeColors.Clear();
                _nodeFovs.Clear();
                _startNodeIndex = 0;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error clearing nodes");
            }
        }

        public void RebuildSplineWithCurrentMode()
        {
            try
            {
                if (_nodes.Count == 0) return;
                Logger.Info("Rebuilding spline with " + _nodes.Count + " nodes");

                var savedNodes = new List<Tuple<Vector3, Vector3>>(_nodes);
                var savedBaseDurations = new List<int>(_baseDurations);
                var savedModes = new List<NodeInterpMode>(_nodeInterpModes);
                var savedTimings = GetStopTimings();
                var savedColors = new List<int>(_nodeColors);
                var savedFovs = new List<int>(_nodeFovs);

                _nodes.Clear();
                _durations.Clear();
                _baseDurations.Clear();
                _nodeInterpModes.Clear();
                _stopTimings.Clear();
                _nodeColors.Clear();
                _nodeFovs.Clear();

                for (int i = 0; i < savedNodes.Count; i++)
                {
                    int originalDuration = (savedBaseDurations.Count > i) ? savedBaseDurations[i] : _defaultDuration;
                    int nodeMode = (savedModes.Count > i) ? (int)savedModes[i] : 0;
                    int nodeColor = (savedColors.Count > i) ? savedColors[i] : Color.White.ToArgb();
                    int nodeFov = (savedFovs.Count > i) ? savedFovs[i] : _defaultFov;
                    AddNode(savedNodes[i].Item1, savedNodes[i].Item2, originalDuration, nodeMode, nodeColor, nodeFov, savedTimings[i]);
                }
                Logger.Info("Spline rebuilt: " + _nodes.Count + " nodes");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error rebuilding spline");
            }
        }

        public List<int> GetNodeInterpolationModes()
        {
            var result = new List<int>(_nodeInterpModes.Count);
            foreach (var m in _nodeInterpModes) result.Add((int)m);
            return result;
        }

        public void SetNodeInterpolationMode(int index, int mode)
        {
            if (index >= 0 && index < _nodeInterpModes.Count)
            {
                _nodeInterpModes[index] = (NodeInterpMode)CameraInterpolator.NormalizeMode(mode);
            }
        }

        internal List<LinearStopTiming> GetStopTimings()
        {
            return new List<LinearStopTiming>(_stopTimings);
        }

        internal LinearStopTiming GetStopTiming(int index)
        {
            return _stopTimings[index];
        }

        internal void SetStopTiming(int index, LinearStopTiming timing)
        {
            if (index >= 0 && index < _stopTimings.Count) _stopTimings[index] = timing;
        }

        public void SetNodeDuration(int index, int durationMs)
        {
            if (index < 0 || index >= _baseDurations.Count) return;
            if (durationMs < 0) durationMs = 0;
            _baseDurations[index] = durationMs;
            _durations[index] = (int)Math.Max(0, durationMs / _currentSpeedMult);
        }

        public List<int> GetNodeColors()
        {
            return new List<int>(_nodeColors);
        }

        public int GetNodeColor(int index)
        {
            if (index >= 0 && index < _nodeColors.Count)
                return _nodeColors[index];
            return Color.White.ToArgb();
        }

        public void SetNodeColor(int index, int argb)
        {
            if (index >= 0 && index < _nodeColors.Count)
                _nodeColors[index] = argb;
        }

        public bool RemoveNode(int index)
        {
            try
            {
                if (index < 0 || index >= _nodes.Count) return false;
                if (_nodes.Count <= 2)
                {
                    Logger.Warn("RemoveNode: cannot remove - minimum 2 nodes required");
                    return false;
                }
                _nodes.RemoveAt(index);
                _baseDurations.RemoveAt(index);
                _durations.RemoveAt(index);
                _nodeInterpModes.RemoveAt(index);
                _stopTimings.RemoveAt(index);
                _nodeColors.RemoveAt(index);
                _nodeFovs.RemoveAt(index);
                if (_startNodeIndex > index) _startNodeIndex--;
                Logger.Info("Node removed at index " + index + ", remaining: " + _nodes.Count);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error removing node");
                return false;
            }
        }

        public sealed class NodeSnapshot
        {
            public Vector3 Position;
            public Vector3 Rotation;
            public int Duration;
            public int Mode;
            public LinearStopTiming StopTiming;
            public int Color;
            public int Fov;
        }

        public NodeSnapshot CaptureNode(int index)
        {
            if (index < 0 || index >= _nodes.Count) return null;
            return new NodeSnapshot {
                Position = _nodes[index].Item1,
                Rotation = _nodes[index].Item2,
                Duration = _baseDurations[index],
                Mode = (int)_nodeInterpModes[index],
                StopTiming = _stopTimings[index],
                Color = _nodeColors[index],
                Fov = _nodeFovs[index]
            };
        }

        public bool RestoreNode(int index, NodeSnapshot node)
        {
            if (node == null || index < 0 || index > _nodes.Count) return false;
            _nodes.Insert(index, new Tuple<Vector3, Vector3>(node.Position, node.Rotation));
            _baseDurations.Insert(index, node.Duration);
            _durations.Insert(index, (int)Math.Max(0, node.Duration / _currentSpeedMult));
            _nodeInterpModes.Insert(index, (NodeInterpMode)CameraInterpolator.NormalizeMode(node.Mode));
            _stopTimings.Insert(index, node.StopTiming);
            _nodeColors.Insert(index, node.Color);
            _nodeFovs.Insert(index, node.Fov);
            if (_startNodeIndex > index) _startNodeIndex++;
            return true;
        }

        public bool DuplicateNode(int index)
        {
            try
            {
                if (index < 0 || index >= _nodes.Count) return false;
                int insertAt = index + 1;
                _nodes.Insert(insertAt, new Tuple<Vector3, Vector3>(_nodes[index].Item1, _nodes[index].Item2));
                _baseDurations.Insert(insertAt, _baseDurations[index]);
                _durations.Insert(insertAt, _durations[index]);
                _nodeInterpModes.Insert(insertAt, _nodeInterpModes[index]);
                _stopTimings.Insert(insertAt, _stopTimings[index]);
                _nodeColors.Insert(insertAt, _nodeColors[index]);
                _nodeFovs.Insert(insertAt, _nodeFovs[index]);
                Logger.Info("Node duplicated at index " + insertAt + ", total: " + _nodes.Count);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error duplicating node");
                return false;
            }
        }

        public void SetNodePosition(int index, Vector3 position, Vector3 rotation)
        {
            if (index >= 0 && index < _nodes.Count)
                _nodes[index] = new Tuple<Vector3, Vector3>(position, rotation);
        }

        public void DrawNodeMarkers()
        {
            DrawNodeMarkers(-1);
        }

        public void DrawNodeMarkers(int selectedIndex)
        {
            try
            {
                for (int i = 0; i < _nodes.Count; i++)
                {
                    int argb = GetNodeColor(i);
                    Color c = Color.FromArgb(argb);
                    bool selected = i == selectedIndex;
                    float size = selected ? 1.0f + 0.16f * (float)Math.Sin(Utils.NowMs() / 180.0) : 0.6f;
                    Function.Call(NativeHashes.DRAW_MARKER,
                        1,
                        _nodes[i].Item1.X, _nodes[i].Item1.Y, _nodes[i].Item1.Z,
                        0f, 0f, 0f,
                        0f, 0f, 0f,
                        size, size, size,
                        selected ? 255 : (int)c.R, selected ? 230 : (int)c.G, selected ? 40 : (int)c.B, selected ? 255 : (int)c.A,
                        false, true, 2, false,
                        false, false, false);
                }
            }
            catch (Exception ex)
            {
                Logger.Debug("DrawNodeMarkers warning: " + ex.Message);
            }
        }

        public void SetStartNodeIndex(int index)
        {
            _startNodeIndex = Math.Max(0, index);
        }

        public void SetStartDelayMs(int delayMs)
        {
            _startDelayMs = Math.Max(0, delayMs);
        }

        public void RestartInterpolator()
        {
            try
            {
                if (_interpolator == null)
                {
                    Logger.Warn("Cannot restart: interpolator is null");
                    return;
                }
                if (_nodes.Count < 2)
                {
                    Logger.Warn("Cannot restart: insufficient nodes (" + _nodes.Count + ")");
                    return;
                }

                Logger.Info("Restarting interpolator" + (_startNodeIndex > 0 ? " from node " + _startNodeIndex : ""));
                var positions = GetPositions();
                var rotations = GetRotations();
                var durations = GetDurations();
                var modes = GetNodeInterpolationModes();
                var fovs = GetNodeFovs();
                _interpolator.SetPath(positions, rotations, durations, modes, fovs, _stopTimings);
                _interpolator.SetStartNodeIndex(_startNodeIndex);
                _interpolator.Start();
                _startNodeIndex = 0;
                Logger.Info("Interpolator restarted");
                _lastFrameMs = Utils.NowMs();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Error restarting interpolator");
            }
        }

        public void PreviewNodeFov(int index)
        {
            if (index < 0 || index >= _nodes.Count || _nodes.Count < 2) return;
            _previewNodeIndex = index;
            _previewUntilMs = 0;
            SetStartNodeIndex(index);
            if (_mainCamera.IsActive) RestartInterpolator();
            _mainCamera.Position = _nodes[index].Item1;
            _mainCamera.Rotation = _nodes[index].Item2;
            _mainCamera.FieldOfView = GetNodeFov(index);
        }

        public void CancelFovPreview()
        {
            _previewNodeIndex = -1;
            _previewUntilMs = 0;
        }

        public void UpdateSpeed(float speed)
        {
            if (_interpolator == null || _nodes.Count < 2) return;
            Speed = speed;
            RestartInterpolator();
        }

        public void EnterCameraView(Vector3 position, CameraPath clipPath = null)
        {
            _mainCamera.Position = position;
            _lastStreamingFocusMs = 0;
            if (clipPath != null)
            {
                SamplePosition = position;
                SampleDirection = Utils.RotationToDirection(_mainCamera.Rotation);
                CancelFovPreview();
                _startNodeIndex = _startDelayMs = 0;
                ClipTimeMs = 0;
                _interpolator.SetPath(clipPath.Positions, clipPath.Rotations, clipPath.Durations,
                    clipPath.NodeInterpolationModes, clipPath.NodeFovs, clipPath.NodeStopTimings);
            }
            else if (_nodes.Count >= 2)
            {
                try
                {
                    var positions = GetPositions();
                    var rotations = GetRotations();
                    var durations = GetDurations();
                    var modes = GetNodeInterpolationModes();
                    var fovs = GetNodeFovs();
                    _interpolator.SetPath(positions, rotations, durations, modes, fovs, _stopTimings);
                    Logger.Info("Interpolator ready: " + positions.Count + " waypoints");
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Error setting interpolator path");
                }
            }
            _fadeMachine.StartFadeOut(1200);
        }

        public void ExitCameraView()
        {
            CameraRenderer.ClearFocus();
            ClearStreamingHdArea();
            ResetDepthOfField();
            _fadeMachine.StartFadeOutExit(1200);
        }

        public void Update()
        {
            if (HasControl == null || !HasControl()) return;
            _fadeMachine.Update();
            bool isActive = _mainCamera.IsActive;
            if (isActive)
            {
                try
                {
                    UpdateWithInterpolator();
                }
                catch (Exception ex)
                {
                    if (ClipTimeMs.HasValue) throw;
                    Logger.Error(ex, "Error in interpolator update");
                    try { GTA.UI.Notification.PostTicker("~r~Ошибка обновления камеры!", false, false); } catch { }
                }
            }
        }

        private void UpdateWithInterpolator()
        {
            try
            {
                if (_mainCamera == null || !_mainCamera.Exists())
                {
                    Logger.Warn("UpdateWithInterpolator: Camera not available");
                    return;
                }

                Vector3 interpPos;
                Vector3 interpRot;
                float interpFov;
                // Camera timing uses real elapsed time. Speed is already baked
                // into segment durations, while SET_TIME_SCALE only affects the
                // world; using Game.GameTime here would apply slow-mo twice.
                long now = Utils.NowMs();
                long frameDelta = now - _lastFrameMs;
                _lastFrameMs = now;
                if (frameDelta < 0) frameDelta = 0;
                if (frameDelta > 250) frameDelta = 250;
                if (_previewNodeIndex >= 0)
                {
                    if (_previewNodeIndex >= _nodes.Count) CancelFovPreview();
                    else
                    {
                        if (_previewUntilMs == 0) _previewUntilMs = now + 1000;
                        if (now < _previewUntilMs)
                        {
                            _mainCamera.Position = _nodes[_previewNodeIndex].Item1;
                            _mainCamera.Rotation = _nodes[_previewNodeIndex].Item2;
                            _mainCamera.FieldOfView = GetNodeFov(_previewNodeIndex);
                            UpdateDepthOfField(now);
                            UpdateRenderScene();
                            return;
                        }
                        CancelFovPreview();
                        frameDelta = 0;
                    }
                }
                if (now < _startHoldUntilMs) frameDelta = 0;
                if (ClipTimeMs.HasValue)
                    _interpolator.SampleClip(ClipTimeMs.Value, out interpPos, out interpRot, out interpFov);
                else
                {
                    _interpolator.Advance(frameDelta);
                    _interpolator.UpdateAt(_interpolator.ElapsedMs, out interpPos, out interpRot, out interpFov);
                }

                if (_frameRender && !_newShot &&
                    Services.WorldStepClock.Distant((interpPos - SamplePosition).LengthSquared()))
                    PrepareRenderView();
                if (ClipTimeMs.HasValue)
                {
                    SamplePosition = interpPos;
                    SampleDirection = Utils.RotationToDirection(interpRot);
                }
                _mainCamera.Position = interpPos;
                _mainCamera.Rotation = interpRot;
                _mainCamera.FieldOfView = interpFov;

                // Autofocus follows movie time even if one readback is slow.
                UpdateDepthOfField(_frameRender && ClipTimeMs.HasValue
                    ? 1 + (long)Math.Round(ClipTimeMs.Value) : now);
                UpdateRenderScene();
            }
            catch (Exception ex)
            {
                if (ClipTimeMs.HasValue) throw;
                Logger.Error(ex, "UpdateWithInterpolator: Critical error");
            }
        }

        private void UpdateDepthOfField(long now)
        {
            if (!_depthOfFieldEnabled) return;
            try
            {
                if (_lastDofRayMs == 0 || now - _lastDofRayMs >= 100)
                {
                    _lastDofRayMs = now;
                    RaycastResult hit = World.Raycast(_mainCamera.Position,
                        _mainCamera.Position + _mainCamera.Direction * _dofMaxDistance,
                        IntersectFlags.Map | IntersectFlags.Objects | IntersectFlags.Vehicles | IntersectFlags.Peds,
                        Game.Player.Character);
                    _hasDofTarget = hit.DidHit;
                    if (_hasDofTarget)
                    {
                        _targetDofDistance = Math.Max(1f, (hit.HitPosition - _mainCamera.Position).Length()
                            + (_dofOffset - 50) * 0.1f);
                        if (_lastDofUpdateMs == 0) _dofDistance = _targetDofDistance;
                    }
                }

                if (_hasDofTarget)
                {
                    long elapsed = _lastDofUpdateMs == 0 ? 0 : Math.Max(0, Math.Min(250, now - _lastDofUpdateMs));
                    float blend = 1f - (float)Math.Exp(-elapsed / (1000f - _dofFocusSpeed * 9f));
                    _dofDistance += (_targetDofDistance - _dofDistance) * blend;
                    float halfRange = Math.Max(0.25f, _dofDistance * _dofWidth / 100f);
                    Function.Call(Hash.SET_CAM_NEAR_DOF, _mainCamera.Handle,
                        _dofBlurForeground ? Math.Max(0.1f, _dofDistance - halfRange) : 0.1f);
                    Function.Call(Hash.SET_CAM_FAR_DOF, _mainCamera.Handle, _dofDistance + halfRange);
                }
                Function.Call(Hash.SET_CAM_USE_SHALLOW_DOF_MODE, _mainCamera.Handle, true);
                Function.Call(Hash.SET_CAM_DOF_STRENGTH, _mainCamera.Handle,
                    _hasDofTarget ? _dofStrength / 100f : 0f);
                Function.Call(Hash.SET_USE_HI_DOF);
                _lastDofUpdateMs = now;
            }
            catch (Exception ex) { Logger.Debug("UpdateDepthOfField warning: " + ex.Message); }
        }

        private void ResetDepthOfField()
        {
            _hasDofTarget = false;
            _lastDofRayMs = _lastDofUpdateMs = 0;
            if (_mainCamera == null || !_mainCamera.Exists()) return;
            try
            {
                Function.Call(Hash.SET_CAM_DOF_STRENGTH, _mainCamera.Handle, 0f);
                Function.Call(Hash.SET_CAM_USE_SHALLOW_DOF_MODE, _mainCamera.Handle, false);
            }
            catch (Exception ex) { Logger.Debug("ResetDepthOfField warning: " + ex.Message); }
        }

        private void UpdateRenderScene()
        {
            try
            {
                if (_mainCamera == null || !_mainCamera.Exists())
                {
                    Logger.Warn("UpdateRenderScene: Camera not available");
                    return;
                }
                // Не трогаем фокус стриминга пока идёт выходной фейд: ExitCameraView
                // уже сделал CLEAR_FOCUS, повторный SET_FOCUS_POS_AND_VEL вернул бы залипание.
                if (_fadeMachine != null && (_fadeMachine.State == FadeState.FadingOutExit || _fadeMachine.State == FadeState.Deactivating))
                    return;

                if (_frameRender)
                {
                    Vector3 actual = SamplePosition;
                    if (_newShot || (actual - _lastStreamingFocusPos).Length() > 0.25f)
                    {
                        CameraRenderer.UpdateFocusArea(actual);
                        if (_newShot)
                            Function.Call(Hash.REQUEST_COLLISION_AT_COORD, actual.X, actual.Y, actual.Z);
                        if (_newShot || !_hdAreaActive || Utils.NowMs() - _lastStreamingFocusMs >= 100)
                        {
                            CameraRenderer.UpdateHdArea(actual + SampleDirection * 20f, 80f);
                            _hdAreaActive = true;
                            _lastStreamingFocusMs = Utils.NowMs();
                        }
                        _lastStreamingFocusPos = actual;
                        _newShot = false;
                    }
                    return;
                }
                bool shouldRender = _renderSceneTimer.Enabled && _renderSceneTimer.Check();
                if (shouldRender)
                {
                    long now = Utils.NowMs();
                    Vector3 position = _mainCamera.Position;
                    Vector3 velocity = Vector3.Zero;
                    if (_lastStreamingFocusMs > 0 && now > _lastStreamingFocusMs)
                    {
                        velocity = (position - _lastStreamingFocusPos) * (1000f / (now - _lastStreamingFocusMs));
                        if (velocity.Length() > 60f) velocity = velocity.Normalized * 60f;
                    }
                    CameraRenderer.UpdateFocusArea(position, velocity);
                    if (velocity.Length() > 15f)
                    {
                        Vector3 ahead = position + velocity * 0.75f;
                        CameraRenderer.UpdateHdArea(ahead, 80f);
                        _hdAreaActive = true;
                    }
                    else ClearStreamingHdArea();
                    _lastStreamingFocusPos = position;
                    _lastStreamingFocusMs = now;
                    _renderSceneTimer.Reset();
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "UpdateRenderScene: Error");
            }
        }

        private void ClearStreamingHdArea()
        {
            if (!_hdAreaActive) return;
            try { CameraRenderer.ClearHdArea(); }
            catch (Exception ex) { Logger.Debug("ClearHdArea warning: " + ex.Message); }
            _hdAreaActive = false;
        }
    }

}
