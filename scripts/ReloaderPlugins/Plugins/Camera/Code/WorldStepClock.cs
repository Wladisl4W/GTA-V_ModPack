using System;

namespace ModPack.Camera.Services
{
    // Sample the live simulation on an absolute grid. A late step must not
    // shift every subsequent target. The scale set now affects the next tick.
    internal sealed class WorldStepClock
    {
        internal const int Fps = 60;
        internal static double Target(int index) { return index * 1000.0 / Fps; }
        internal static int FrameCount(long durationMs)
        {
            if (durationMs <= 0 || durationMs > 600000)
                throw new ArgumentOutOfRangeException("durationMs");
            return (int)((durationMs * Fps + 999) / 1000);
        }
        internal double ElapsedMs { get; private set; }
        internal int Index { get; private set; }
        internal double ErrorMs { get { return ElapsedMs - Target(Index); } }
        internal bool Holding { get; private set; }
        internal double MaxErrorMs { get; private set; }
        internal double MaxIntervalErrorMs { get; private set; }
        internal int Recoveries { get; private set; }
        internal int Steps { get; private set; }
        internal double LastStepMs { get; private set; }
        internal double PeakStepMs { get; private set; }
        // The script can run before the ped pose for this tick is published.
        // Budget a small final game update *inside* the 60 Hz interval. A pause
        // after a large step can otherwise leave the skeleton one large step late.
        private const double PoseBudgetMs = 1.0 / 3.0;
        // A slow tick can run substantially longer than predicted, especially
        // just after unpausing. Keep room for feedback inside each interval.
        private const double StepBudgetMs = 6.5;
        private const double SlowTickMs = 24;
        private bool _finishingPose;
        private double _lastSampleMs;
        private double _estimateMs = 16.666667;
        // The first update after SET_GAME_PAUSED(false) has a different
        // timestep distribution. Mixing it into normal ticks inflates jitter.
        private double _resumeMs = 9;
        private double _jitter = 0.1;
        private double _catchUpMs;
        private int _guardSteps;
        private float _requested;

        // A zero length segment is a cut, including chains of cuts between
        // two output samples. The last duration is a hold and has no successor.
        internal static bool[] Cuts(System.Collections.Generic.IList<int> durations, int count)
        {
            bool[] result = new bool[count];
            long ms = 0;
            for (int i = 0; i + 1 < durations.Count; i++)
            {
                long frame = (ms * Fps + 999) / 1000;
                if (frame >= count) break;
                if (durations[i] == 0) result[frame] = true;
                ms += Math.Max(0, durations[i]);
            }
            return result;
        }

        // A very short non-zero segment can also teleport the camera.
        internal static bool Distant(float distanceSquared) { return distanceSquared >= 12f * 12f; }

        internal void GuardCut() { _guardSteps = 10; }

        internal void Tick(double dtMs)
        {
            if (dtMs < 0 || double.IsInfinity(dtMs) || double.IsNaN(dtMs) || (Holding && dtMs != 0))
                throw new InvalidOperationException("Invalid simulation delta");
            if (Holding) return;
            LastStepMs = dtMs;
            PeakStepMs = Math.Max(PeakStepMs, dtMs);
            if (Index > 0) Steps++;
            // Estimate unscaled simulation time without counting IO or scheduling
            // overhead. Below the engine floor dt / scale is no longer valid.
            if (!_finishingPose && _requested > 0 && dtMs > 0.33334)
            {
                double raw = Math.Max(2, Math.Min(200, dtMs / _requested));
                if (Steps == 1) _resumeMs += 0.25 * (raw - _resumeMs);
                else
                {
                    _jitter += 0.18 * (Math.Min(1, Math.Abs(raw / _estimateMs - 1)) - _jitter);
                    _estimateMs += 0.34 * (raw - _estimateMs);
                }
            }
            if (_guardSteps > 0) --_guardSteps;
            ElapsedMs += dtMs;
            if (Index > 0)
            {
                if (!_finishingPose)
                {
                    if (ErrorMs - _catchUpMs < -PoseBudgetMs - 0.14) return;
                    _finishingPose = true;
                    return;
                }
                // A slow frame can exhaust the budget in a single tick. Never
                // pad with a second full step or accept a stale pose on a zero dt.
                if (Steps < 3 || dtMs <= 0 || dtMs > 1.0) return;
            }
            if (ErrorMs - _catchUpMs < -0.18) return;
            if (ErrorMs - _catchUpMs >= Target(1)) Recoveries++;
            Holding = true;
            MaxErrorMs = Math.Max(MaxErrorMs, Math.Abs(ErrorMs));
            if (Index > 0) MaxIntervalErrorMs = Math.Max(MaxIntervalErrorMs,
                Math.Abs(ElapsedMs - _lastSampleMs - Target(1)));
            _lastSampleMs = ElapsedMs;
        }

        internal void Release()
        {
            if (!Holding) throw new InvalidOperationException("No sample to release");
            // A streaming stall cannot be undone. Pay back a large error in
            // small increments, never by dropping a frame or freezing the next one.
            _catchUpMs = Math.Max(0, ErrorMs - 0.45);
            ++Index;
            Steps = 0;
            PeakStepMs = 0;
            _finishingPose = false;
            Holding = false;
        }

        internal float NextScale()
        {
            // Stay near GTA's minimum positive step even at single-digit fps.
            if (_finishingPose && !Holding) return _requested = 0.002f;
            // A literal zero stalls GET_GAME_TIMER while physics advances by
            // 1/3000 s. The actual hold uses SET_GAME_PAUSED.
            double left = _catchUpMs - ErrorMs - PoseBudgetMs;
            double fraction = Math.Max(0.54, Math.Min(0.80, 0.92 - 2.0 * _jitter));
            if (Steps == 1) fraction = Math.Min(0.65, fraction);
            // When frame time varies, reserve enough of the remaining interval
            // for a 24 ms tick. Bound the number of corrections on fast GPUs.
            if (Steps > 1 && _jitter >= 0.04)
                fraction = Math.Min(fraction, Math.Max(0.45, _estimateMs / SlowTickMs));
            double fineStep = _jitter < 0.03 ? 3.0 : 1.0;
            double ms = Holding ? 0.68 : left > fineStep ? Math.Min(StepBudgetMs, left * fraction) : Math.Max(0.36, left);
            double estimate = Steps == 0 ? _resumeMs : _estimateMs;
            // A large streaming request can stretch a single update beyond
            // 100 ms. Limit the effect of this spike during the cut itself.
            // Resume is usually fast, but an occasional full-sized tick here
            // must still leave room to correct the remaining part of the frame.
            double limit = _guardSteps > 0 ? 0.035 : Steps == 0 ? 0.35 : Steps == 1 ? 0.55 : 1.0;
            _requested = (float)Math.Min(limit, ms / estimate);
            return _requested;
        }
    }
}
