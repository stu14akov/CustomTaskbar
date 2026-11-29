using System;
using System.Media;

namespace CustomTaskbar
{
    internal enum PomodoroPhase { Idle, Work, Break }

    /// <summary>
    /// Встроенный Pomodoro / таймер фокуса с единым состоянием для всех панелей.
    /// </summary>
    internal static class PomodoroService
    {
        private static int _workMinutes = 25;
        private static int _breakMinutes = 5;
        private static PomodoroPhase _phase = PomodoroPhase.Idle;
        private static bool _running;
        private static int _secondsLeft = 25 * 60;
        private static int _completedSessions;
        private static DateTime _lastTick = DateTime.UtcNow;

        public static PomodoroPhase Phase => _phase;
        public static bool IsRunning => _running;
        public static int CompletedSessions => _completedSessions;
        public static int WorkMinutes => _workMinutes;
        public static int BreakMinutes => _breakMinutes;

        public static void SetPreset(int workMin, int breakMin)
        {
            _workMinutes = Math.Clamp(workMin, 1, 120);
            _breakMinutes = Math.Clamp(breakMin, 1, 60);
            Reset();
        }

        public static void Toggle()
        {
            if (_phase == PomodoroPhase.Idle)
            {
                _phase = PomodoroPhase.Work;
                _secondsLeft = _workMinutes * 60;
                _running = true;
                _lastTick = DateTime.UtcNow;
                return;
            }
            _running = !_running;
            _lastTick = DateTime.UtcNow;
        }

        public static void Reset()
        {
            _phase = PomodoroPhase.Idle;
            _running = false;
            _secondsLeft = _workMinutes * 60;
            _lastTick = DateTime.UtcNow;
        }

        public static void SkipPhase()
        {
            if (_phase == PomodoroPhase.Work)
            {
                _completedSessions++;
                _phase = PomodoroPhase.Break;
                _secondsLeft = _breakMinutes * 60;
            }
            else
            {
                _phase = PomodoroPhase.Work;
                _secondsLeft = _workMinutes * 60;
            }
            _running = true;
            _lastTick = DateTime.UtcNow;
        }

        /// <summary>Обновляет счётчик (вызывается из 1-секундного таймера только на главной панели).</summary>
        public static bool Step()
        {
            if (!_running || _phase == PomodoroPhase.Idle) return false;
            var now = DateTime.UtcNow;
            int elapsed = (int)(now - _lastTick).TotalSeconds;
            if (elapsed < 1) return false;
            _lastTick = _lastTick.AddSeconds(elapsed);
            _secondsLeft -= elapsed;
            if (_secondsLeft <= 0)
            {
                try { SystemSounds.Asterisk.Play(); } catch { }
                SkipPhase();
                return true;
            }
            return false;
        }

        public static string DisplayText()
        {
            int m = Math.Max(0, _secondsLeft) / 60;
            int s = Math.Max(0, _secondsLeft) % 60;
            string p = _phase switch
            {
                PomodoroPhase.Work => _running ? "🍅" : "⏸",
                PomodoroPhase.Break => "☕",
                _ => "🍅"
            };
            return _phase == PomodoroPhase.Idle
                ? $"{p} {_workMinutes:00}:00"
                : $"{p} {m:00}:{s:00}";
        }
    }
}
