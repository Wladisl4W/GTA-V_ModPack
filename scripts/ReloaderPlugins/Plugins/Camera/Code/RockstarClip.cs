using System;
using System.Collections.Generic;
using System.IO;
using GTA.Native;
using Newtonsoft.Json;

namespace ModPack.Camera.Services
{
    internal abstract class CameraTake
    {
        internal readonly CameraPath Path;
        internal double TimeMs { get; set; }
        internal string Error { get; set; }
        internal string Result { get; set; }
        protected CameraTake(CameraPath path) { Path = path; }
        internal abstract bool Update(int now, bool ready);
        internal abstract void Close();
    }

    // One Story Mode take. Game time stops with the game and is independent
    // of the camera's preview speed. The first shot waits for recorder acknowledgement.
    internal sealed class RockstarClip : CameraTake
    {
        internal const int TestDurationMs = 10000;
        private enum Phase { Preparing, Starting, Recording, Closed }
        private Phase _phase;
        private readonly int _created;
        private int? _readySince;
        private int _requested;
        private int _started;
        internal int StartDelayMs { get { return unchecked(_started - _requested); } }
        internal bool Complete { get; private set; }

        internal RockstarClip(CameraPath path, int now) : base(path)
        {
            Result = "Проверяю сохранение клипа...";
            _created = now;
        }

        internal static bool IsRecording()
        {
            return Function.Call<bool>(Hash.IS_REPLAY_RECORDING);
        }

        internal override bool Update(int now, bool ready)
        {
            if (_phase == Phase.Closed) return false;
            if (_phase == Phase.Preparing)
            {
                if (unchecked(now - _created) > 15000)
                    return Fail("Камера не подготовилась. Повтори тест.");
                if (!ready) { _readySince = null; return true; }
                if (!_readySince.HasValue) _readySince = now;
                if (unchecked(now - _readySince.Value) < 1000) return true;
                // F1 or action replay may have been started during the fade.
                if (IsRecording()) return Fail("В GTA уже идёт запись. Тест пропущен.");
                _requested = now;
                Function.Call(Hash.START_REPLAY_RECORDING, 1);
                _phase = Phase.Starting;
                Logger.Info("Rockstar Editor: requested manual clip");
            }

            if (!ready) return Fail("Камера недоступна. Тест прерван.");
            bool recording = IsRecording();
            if (_phase == Phase.Starting)
            {
                if (!recording)
                {
                    if (unchecked(now - _requested) < 3000) return true;
                    return Fail("GTA не начала запись. Проверь запись через F1 и место для клипов.");
                }
                _phase = Phase.Recording;
                _started = now;
                Logger.Info("Rockstar Editor: recording confirmed after " + StartDelayMs + " ms");
            }

            if (!recording)
            {
                _phase = Phase.Closed; // Manual stop. Never claim a subsequent recording.
                return Fail("Запись в GTA завершилась раньше времени.");
            }
            int elapsed = unchecked(now - _started);
            if (elapsed < 0) return Fail("Игровое время сбросилось. Тест прерван.");
            TimeMs = elapsed;
            if (elapsed < TestDurationMs) return true;
            Close();
            Complete = true;
            Logger.Info("Rockstar Editor: clip save requested at " + elapsed + " ms");
            return false;
        }

        private bool Fail(string message)
        {
            Error = message;
            Logger.Warn("Rockstar Editor: " + message);
            return false;
        }

        internal override void Close()
        {
            bool requested = _phase == Phase.Starting || _phase == Phase.Recording;
            _phase = Phase.Closed;
            // STOP_REPLAY_RECORDING saves the take, including an interrupted one.
            if (requested && IsRecording()) Function.Call(Hash.STOP_REPLAY_RECORDING);
        }
    }

    // GTA writes the clip asynchronously. Only a single new, non-empty file
    // whose size has settled can be associated with the take.
    internal sealed class RockstarClipFiles
    {
        private readonly string _directory;
        private readonly HashSet<string> _before;
        private string _candidate;
        private long _size;
        private long _nextPoll;
        private long _deadline;
        private RockstarClip _take;

        internal RockstarClipFiles(string directory)
        {
            _directory = directory;
            _before = new HashSet<string>(Clips(), StringComparer.OrdinalIgnoreCase);
        }

        private string[] Clips()
        {
            return Directory.Exists(_directory) ? Directory.GetFiles(_directory, "*.clip") : new string[0];
        }

        internal void WaitForSave(RockstarClip take, long now)
        {
            _take = take;
            _nextPoll = now + 500;
            _deadline = now + 15000;
        }

        internal string Poll(long now)
        {
            if (_take == null || now < _nextPoll) return null;
            _nextPoll = now + 500;
            if (now >= _deadline)
                return "~y~Новый файл клипа не подтверждён. Проверь Rockstar Editor.";
            string found = null;
            foreach (string file in Clips())
            {
                if (_before.Contains(file)) continue;
                if (found != null) return "~y~Появилось несколько клипов. Проверь Rockstar Editor.";
                found = file;
            }
            if (found == null) return null;
            long size = new FileInfo(found).Length;
            if (size <= 0 || found != _candidate || size != _size)
            {
                _candidate = found;
                _size = size;
                return null;
            }

            string name = Path.GetFileNameWithoutExtension(found);
            Logger.Info("Rockstar Editor: new clip " + name + " (" + size + " bytes)");
            try
            {
                // Keep the exact nominal path, even for an unsaved shot, for
                // comparison with this replay. Never overwrite an earlier take.
                string folder = Path.Combine(Path.GetDirectoryName(ModPack.Core.PluginStorage.CameraPaths()), "RockstarEditor");
                Directory.CreateDirectory(folder);
                string target = Path.Combine(folder, name + ".json");
                if (File.Exists(target)) target = Path.Combine(folder, name + "-" + Guid.NewGuid().ToString("N") + ".json");
                var data = new { Clip = Path.GetFileName(found), DurationMs = RockstarClip.TestDurationMs,
                    RecorderAckMs = _take.StartDelayMs, Path = _take.Path };
                string json = JsonConvert.SerializeObject(data, Formatting.Indented, new Vector3JsonConverter());
                using (var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream)) writer.Write(json);
                Logger.Info("Rockstar Editor: take metadata " + target);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Rockstar Editor: path snapshot failed");
                return "~y~Клип найден, но путь камеры сохранить не удалось.";
            }
            return "~g~Клип найден~s~ — " + name;
        }
    }
}
