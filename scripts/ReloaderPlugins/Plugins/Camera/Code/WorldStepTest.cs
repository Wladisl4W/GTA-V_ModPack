using System;
using System.Globalization;
using System.IO;
using System.Text;
using GTA;
using GTA.Math;
using GTA.Native;
using ModPack.Core;

namespace ModPack.Camera.Services
{
    internal sealed class WorldStepTest : IDisposable
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly ControlSession _control = new ControlSession();
        private readonly WorldStepClock _clock = new WorldStepClock();
        private readonly StringBuilder _report = new StringBuilder();
        private readonly Model _model = new Model("prop_bowling_ball");
        private Prop _probe;
        private long _start;
        private int _gameStart, _wait;
        private bool _paused;
        private float _scale;
        private Vector3 _origin;

        internal bool Active { get { return _control.Held; } }

        internal bool Start()
        {
            if (ControlSession.Owner != null || RockstarClip.IsRecording())
            {
                GTA.UI.Screen.ShowSubtitle("~y~Сначала останови камеру и запись GTA.", 2500);
                return false;
            }
            if (!_control.Acquire("Шаг мира", true)) return false;
            try
            {
                _start = Utils.NowMs();
                _model.Request();
                Logger.Info("WorldStep: preparing 60 live intervals with render holds");
                return true;
            }
            catch { Dispose(); throw; }
        }

        private void CreateProbe()
        {
            Vector3 p = _control.Player.Position + new Vector3(0, 0, 18);
            int handle = Function.Call<int>(Hash.CREATE_OBJECT_NO_OFFSET, _model.Hash, p.X, p.Y, p.Z, false, false, true);
            _probe = Entity.FromHandle(handle) as Prop;
            if (_probe == null || !_probe.Exists()) throw new InvalidOperationException("Test prop unavailable");
            _probe.IsVisible = false;
            Function.Call(Hash.SET_ENTITY_DYNAMIC, handle, true);
            Function.Call(Hash.SET_ENTITY_COLLISION, handle, false, true);
            Function.Call(Hash.ACTIVATE_PHYSICS, handle);
            Function.Call(Hash.SET_ENTITY_VELOCITY, handle, 6f, 0f, 0f);
            _origin = _probe.Position;
            _gameStart = Game.GameTime;
            _report.AppendLine("frame,tick,wall_ms,game_ms,dt_ms,sum_ms,scale,phase,target_ms,error_ms,dx,dz,vx,vz");
        }

        internal void Update()
        {
            if (!Active) return;
            long now = Utils.NowMs();
            if (!_control.Valid || (!_paused && Game.IsPaused) || now - _start > 45000)
            {
                Stop("Тест остановлен");
                return;
            }
            if (_probe == null)
            {
                if (!_model.IsLoaded)
                {
                    if (now - _start > 5000) Stop("Не загрузилась модель для теста");
                    return;
                }
                CreateProbe();
            }
            if (!_probe.Exists()) { Stop("Тестовый объект исчез"); return; }
            double dtMs = _clock.Index == 0 && !_clock.Holding ? 0 : Game.LastFrameTime * 1000.0;
            int gameMs = unchecked(Game.GameTime - _gameStart);
            bool waiting = _clock.Holding;
            _clock.Tick(_paused ? 0 : dtMs);
            Vector3 dp = _probe.Position - _origin, v = _probe.Velocity;
            _report.AppendFormat(Inv, "{0},{1},{2},{3},{4:F6},{5:F6},{6:F6},{7},{8:F6},{9:F6},{10:F6},{11:F6},{12:F5},{13:F5}\n",
                _clock.Index, Game.FrameCount, now - _start, gameMs, dtMs, _clock.ElapsedMs, _scale,
                waiting ? "hold" : _clock.Holding ? "sample" : "advance", WorldStepClock.Target(_clock.Index),
                _clock.ErrorMs, dp.X, dp.Z, v.X, v.Z);
            if (_clock.Holding && !waiting)
            {
                if (_clock.Index == WorldStepClock.Fps)
                {
                    Logger.Info(string.Format(Inv, "WorldStep: 60 intervals, game {0} ms, sum {1:F4} ms, max phase {2:F4} ms, max interval error {3:F4} ms, dx {4:F4}, dz {5:F4}",
                        gameMs, _clock.ElapsedMs, _clock.MaxErrorMs, _clock.MaxIntervalErrorMs, dp.X, dp.Z));
                    Stop("60 шагов. Время GTA " + gameMs + " мс. Максимальная ошибка интервала " +
                        _clock.MaxIntervalErrorMs.ToString("F3", Inv) + " мс");
                    return;
                }
                _wait = 2 + _clock.Index % 3;
                if (_clock.Index % 10 == 0)
                    Logger.Info(string.Format(Inv, "WorldStep: sample {0}, game {1} ms, sum {2:F6}, dx {3:F6}, dz {4:F6}",
                        _clock.Index, gameMs, _clock.ElapsedMs, dp.X, dp.Z));
            }
            else if (waiting && --_wait == 0) _clock.Release();
            _scale = _clock.NextScale();
            _control.TimeScale(_scale);
            PauseForCapture(_clock.Holding);
        }

        private void PauseForCapture(bool pause)
        {
            if (_paused == pause) return;
            Function.Call(Hash.SET_GAME_PAUSED, pause);
            _paused = pause;
        }

        internal void Stop(string reason)
        {
            Dispose();
            GTA.UI.Screen.ShowSubtitle(reason, 5000);
        }

        public void Dispose()
        {
            if (!Active) return;
            try { PauseForCapture(false); }
            catch (Exception ex) { Logger.Error(ex, "WorldStep: release pause"); }
            try
            {
                if (_probe != null && _probe.Exists() && _probe.Model.Hash == _model.Hash) _probe.Delete();
            }
            catch (Exception ex) { Logger.Error(ex, "WorldStep: release prop"); }
            finally { _control.Dispose(); }
            try
            {
                _model.MarkAsNoLongerNeeded();
                if (_report.Length > 0)
                {
                    string folder = Path.Combine(Path.GetDirectoryName(PluginStorage.CameraPaths()), "Logs");
                    Directory.CreateDirectory(folder);
                    string file = Path.Combine(folder, "WorldStep-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", Inv) + ".csv");
                    File.WriteAllText(file, _report.ToString(), new UTF8Encoding(false));
                    Logger.Info("WorldStep: " + file);
                }
                Logger.Flush();
            }
            catch (Exception ex) { Logger.Error(ex, "WorldStep: close test"); }
        }
    }
}
