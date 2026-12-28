using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using GTA;
using GTA.Math;
using GTA.Native;
using ModPack.Core;
using Files = System.IO.Path;

namespace ModPack.Camera.Services
{
    // Private, per-take shared memory. Offsets mirror Channel in CameraCapture.cpp.
    internal sealed class FrameRender : CameraTake
    {
        private const int Command = 0, Requested = 4, Status = 8, Written = 12, Sound = 16,
            Settle = 20, RequestTime = 24, SceneRevision = 32;
        private readonly int _frames;
        private readonly bool[] _cuts;
        private readonly SplineCamera _camera;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly WorldStepClock _clock = new WorldStepClock();
        private readonly Action<float> _scale;
        private readonly StringBuilder _samples = new StringBuilder("frame,camera_ms,simulation_ms,game_ms,error_ms,wait_ticks,x,y,z,steps,wall_ms,grab_ms,cut,fov,settle,rotating,prop_yaw,last_step_ms,peak_step_ms\n");
        private readonly RotatingPropSync _props = new RotatingPropSync();
        private Vector3 _previousPosition;
        private int _poseIndex = -1, _quietTicks, _revision;
        private bool _settle, _loadingScene;
        private MemoryMappedFile _mapping;
        private MemoryMappedViewAccessor _view;
        private EventWaitHandle _request;
        private Process _worker;
        private string _folder;
        private long _deadline, _readySince, _audioStart, _rewind, _videoStart, _requestedAt, _cutStart;
        private int _waitTicks, _gameStart, _heldGameTime;
        private bool _paused, _done, _pending;
        internal bool NewPose { get { return _rewind == 0 || _poseIndex != _clock.Index; } }

        internal FrameRender(CameraPath path, Action<float> scale, int frames, SplineCamera camera) : base(path)
        {
            _scale = scale;
            _frames = frames;
            _cuts = WorldStepClock.Cuts(path.Durations, frames);
            _camera = camera;
            _deadline = Utils.NowMs() + 20000;
        }

        private bool Open()
        {
            string tools = Files.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "ReloaderPlugins", "Plugins", "Camera", "Tools");
            string helper = Files.Combine(tools, "CameraCapture.exe");
            if (!File.Exists(helper)) return Fail("Восстанови CameraCapture.exe из архива в Camera/Tools.");
            string ffmpeg = Files.Combine(tools, "ffmpeg.exe");
            // A code-only update of an older installation may still use WinGet.
            if (!File.Exists(ffmpeg))
                ffmpeg = Files.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "WinGet", "Links", "ffmpeg.exe");
            if (!File.Exists(ffmpeg)) return Fail("Восстанови ffmpeg.exe из архива в Camera/Tools.");
            Logger.Info("MP4: FFmpeg " + ffmpeg);
            string id = Guid.NewGuid().ToString("N");
            _folder = Files.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "GTA V", "Camera", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", Inv) + "-" + id.Substring(0, 6));
            Directory.CreateDirectory(_folder);
            Logger.Info("MP4: " + _folder);
            string name = @"Local\Camera-" + id;
            _mapping = MemoryMappedFile.CreateNew(name, 64);
            _view = _mapping.CreateViewAccessor();
            _request = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-request");
            _view.Write(Requested, -1);
            using (var game = Process.GetCurrentProcess())
            {
                if (game.MainWindowHandle == IntPtr.Zero) throw new InvalidOperationException("GTA window unavailable");
                _worker = Process.Start(new ProcessStartInfo {
                    FileName = helper, WorkingDirectory = _folder, UseShellExecute = false,
                    CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    Arguments = string.Format(Inv, "{0} {1} {2} {3} \"{4}\"",
                        game.MainWindowHandle.ToInt64(), game.Id, name, _frames, ffmpeg)
                });
            }
            return true;
        }

        internal override bool Update(int now, bool ready)
        {
            long wall = Utils.NowMs();
            if (!_paused && Game.IsPaused) return Fail("Игра приостановлена.");
            if (wall > _deadline) return Fail(_settle ?
                "Кадр " + _clock.Index + " не стабилизировался. Запись остановлена." : "Истекло время ожидания записи.");
            if (_worker == null && !Open()) return false;
            int state = _view.ReadInt32(Status);
            bool exited = state != 4 && _worker.HasExited;
            if (exited) state = _view.ReadInt32(Status);
            if (state == -3) return Fail("FFmpeg не смог запустить H.264 на видеокарте или процессоре. Проверь Camera/Tools.");
            if (state == -2) return Fail("Мало места на диске. Для записи нужен запас 2 ГиБ.");
            if (exited && state != 4)
                return Fail("Запись остановлена. См. capture.log в папке видео.");
            Function.Call(Hash.HIDE_HUD_AND_RADAR_THIS_FRAME);
            if (!ready)
            {
                _readySince = 0;
                if (_audioStart != 0) return Fail("Камера недоступна.");
                return true;
            }
            if (_readySince == 0) _readySince = wall;
            if (state == 0) return true;
            if (state == 1)
            {
                if (wall > _readySince && StreamingQuiet()) _view.Write(Command, 1);
                return true;
            }
            if (state == 2)
            {
                if (_audioStart == 0)
                {
                    _audioStart = wall;
                    _deadline = wall + (long)Math.Ceiling(WorldStepClock.Target(_frames)) + 12000;
                }
                if (_rewind != 0) return true;
                TimeMs = wall - _audioStart;
                if (TimeMs >= WorldStepClock.Target(_frames))
                {
                    _view.Write(Command, 2);
                    TimeMs = 0;
                    _rewind = wall;
                    _camera.PrepareRenderView();
                    _deadline = wall + 25000;
                }
                return true;
            }
            if (_settle)
            {
                bool readyNow = StreamingQuiet();
                if (_pending && ((_revision & 1) != 0) == readyNow)
                    _view.Write(SceneRevision, ++_revision);
            }
            if (_videoStart == 0)
            {
                if (_poseIndex < 0 || _quietTicks < 3) return true;
                _videoStart = wall;
                _clock.GuardCut();
            }
            if (_clock.Index < _frames)
            {
                if (!Advance(now, wall)) return false;
                if (_clock.Index < _frames) return true;
            }
            if (state != 4) return true;
            if (!File.Exists(Files.Combine(_folder, "video.mp4"))) return Fail("Файл MP4 не найден.");
            _done = true;
            Result = "MP4 готов. Видео / GTA V / Camera" +
                (_view.ReadInt32(Sound) == 0 ? " (звук игры отсутствует)" : "");
            Logger.Info(string.Format(Inv, "MP4: {0} frames in {3} ms. Max phase {1:F4} ms, max interval error {2:F4} ms, recovered stalls {4}.",
                _frames, _clock.MaxErrorMs, _clock.MaxIntervalErrorMs, wall - _videoStart, _clock.Recoveries));
            return false;
        }

        // Called after the new camera, streaming focus and player are in place.
        internal void AfterCameraUpdate()
        {
            if (_rewind == 0 || _clock.Index >= _frames) return;
            Vector3 position = _camera.SamplePosition;
            if (_poseIndex != _clock.Index)
            {
                _poseIndex = _clock.Index;
                _settle = _poseIndex == 0 || _cuts[_poseIndex] ||
                    WorldStepClock.Distant((position - _previousPosition).LengthSquared());
                _previousPosition = position;
                if (_settle)
                {
                    if (_poseIndex > 0 && !_cuts[_poseIndex])
                    {
                        _clock.GuardCut();
                        _scale(_clock.NextScale());
                    }
                    _cutStart = Utils.NowMs();
                    _deadline = _cutStart + 25000;
                    _quietTicks = _revision = 0;
                    if (!Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE))
                        _loadingScene = Function.Call<bool>(Hash.NEW_LOAD_SCENE_START_SPHERE,
                            position.X, position.Y, position.Z, 90f, 2);
                }
            }
            _props.Render(position, _poseIndex);
        }

        private void StopSceneLoad()
        {
            if (!_loadingScene) return;
            _loadingScene = false;
            if (Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE))
                Function.Call(Hash.NEW_LOAD_SCENE_STOP);
        }

        private bool StreamingQuiet()
        {
            if (_loadingScene)
            {
                if (Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_ACTIVE) &&
                    !Function.Call<bool>(Hash.IS_NEW_LOAD_SCENE_LOADED)) return false;
                StopSceneLoad();
                _quietTicks = 0;
                return false;
            }
            if (!Function.Call<bool>(Hash.IS_SCREEN_FADED_IN) ||
                Function.Call<int>(Hash.GET_NUMBER_OF_STREAMING_REQUESTS) != 0)
                _quietTicks = 0;
            else ++_quietTicks;
            return _quietTicks >= 3;
        }

        private void RequestWhenReady(long wall)
        {
            if (_pending) return;
            // GTA acknowledges a camera move before the queued render passes
            // reach the compositor. Count the passes already spent advancing
            // physics at this pose. WGC still returned the previous pose on
            // passes 1-3 in motion tests. Frame zero was primed by the rewind.
            // Also let the last active skeleton update reach a paused render.
            if (_clock.Index != 0 && (_waitTicks == 0 || _clock.Steps + _waitTicks < 4)) return;
            if (_settle && _quietTicks < 3) return;
            var cam = _camera.MainCamera;
            Vector3 position = Function.Call<Vector3>(Hash.GET_FINAL_RENDERED_CAM_COORD);
            if ((position - _camera.SamplePosition).Length() > 0.02f ||
                Math.Abs(Function.Call<float>(Hash.GET_FINAL_RENDERED_CAM_FOV) - cam.FieldOfView) > 0.05f) return;
            // The camera is aimed at sample N while the world advances to N.
            // Only a WGC frame newer than this barrier may occupy its queue slot.
            long stamp = Stopwatch.GetTimestamp();
            _view.Write(Settle, _settle ? 1 : 0);
            if (_settle) _view.Write(SceneRevision, _revision);
            _view.Write(RequestTime, (long)(stamp * (10000000.0 / Stopwatch.Frequency)));
            _view.Write(Requested, _clock.Index);
            _requestedAt = wall;
            _pending = true;
            _request.Set();
        }

        private bool Advance(int now, long wall)
        {
            if (_paused)
            {
                if (_heldGameTime != now) return Fail("Мир сдвинулся на паузе.");
                ++_waitTicks;
                RequestWhenReady(wall);
                if (_view.ReadInt32(Written) != _clock.Index + 1) return true;
                Vector3 p = Function.Call<Vector3>(Hash.GET_FINAL_RENDERED_CAM_COORD);
                _samples.AppendFormat(Inv, "{0},{1:F6},{2:F6},{3},{4:F6},{5},{6:F6},{7:F6},{8:F6},{9},{10},{11},{12},{13:F4},{14},{15},{16:F4},{17:F6},{18:F6}\n",
                    _clock.Index, TimeMs, _clock.ElapsedMs, unchecked(now - _gameStart),
                    _clock.ErrorMs, _waitTicks, p.X, p.Y, p.Z, _clock.Steps, wall - _videoStart,
                    wall - _requestedAt, _cuts[_clock.Index] ? 1 : 0, Function.Call<float>(Hash.GET_FINAL_RENDERED_CAM_FOV),
                    _settle ? 1 : 0, _props.ActiveCount, _props.SampleYaw,
                    _clock.LastStepMs, _clock.PeakStepMs);
                if (_settle)
                    Logger.Info("MP4: frame " + _clock.Index + " ready in " + (wall - _cutStart) + " ms, scene revision " + _revision);
                _settle = false;
                _pending = false;
                Pause(false);
                _clock.Release();
                _deadline = wall + (_clock.Index == _frames ? 32000 : 12000);
                if (_clock.Index < _frames)
                {
                    TimeMs = WorldStepClock.Target(_clock.Index);
                    if (_cuts[_clock.Index])
                    {
                        _clock.GuardCut();
                        _camera.PrepareRenderView();
                    }
                }
                _scale(_clock.Index == _frames ? 1f : _clock.NextScale());
                return true;
            }
            if (_clock.Index == 0) _gameStart = now;
            _clock.Tick(_clock.Index == 0 ? 0 : Game.LastFrameTime * 1000.0);
            _scale(_clock.NextScale());
            if (_clock.Holding)
            {
                _heldGameTime = now;
                _waitTicks = 0;
                Pause(true);
                RequestWhenReady(wall);
            }
            return true;
        }

        private void Pause(bool pause)
        {
            if (_paused == pause) return;
            Function.Call(Hash.SET_GAME_PAUSED, pause);
            _paused = pause;
        }

        private bool Fail(string message)
        {
            Error = message;
            Logger.Warn("MP4: " + message);
            return false;
        }

        internal override void Close()
        {
            try
            {
                try { Pause(false); }
                finally { StopSceneLoad(); }
            }
            finally
            {
                if (_view != null)
                {
                    if (!_done)
                    {
                        _view.Write(Command, -1);
                        if (_request != null) _request.Set();
                    }
                    _view.Dispose();
                    _view = null;
                }
                if (_mapping != null) _mapping.Dispose();
                if (_request != null) _request.Dispose();
                if (_worker != null) _worker.Dispose();
            }
            if (_folder != null && _clock.Index > 0)
                File.WriteAllText(Files.Combine(_folder, "timing.csv"), _samples.ToString(), new UTF8Encoding(false));
            Logger.Flush();
        }
    }
}
