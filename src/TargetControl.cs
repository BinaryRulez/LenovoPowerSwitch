using System;

namespace LenovoPowerSwitch
{
    /// <summary>What is applied right now, for the window.</summary>
    internal sealed class TargetStatus
    {
        public Target Target;
        /// <summary>Waiting for mains power.</summary>
        public bool Paused;
        public int TargetRpm;
        public uint LimitMhz;
        public double? Mhz;
        public Constraint Constraint;
        public int Ceiling;
        public bool CannotHold;
        public int? SustainedWatts, BoostWatts;
    }

    /// <summary>
    /// Holds a fan speed and a temperature: custom mode of the firmware (the only one
    /// where it follows a fan table) with the power limits of the mode chosen by the user, a fan
    /// table for the lowest fan speed, and a processor frequency limit that follows the Governor.
    /// Whatever goes wrong, it ends with the frequency limit removed and the fans back under a factory mode.
    /// Use from one thread only.
    /// </summary>
    internal sealed class TargetControl
    {
        private const int MissingReadings = 5, TrialSeconds = 60, StillSeconds = 40;

        private readonly TargetFile _file;
        private readonly ICpuCap _cap;
        private readonly ICpuClock _clock;
        private readonly int _baseMhz;
        private readonly Func<DateTime> _now;
        private Governor _governor;
        private uint _applied;
        private int[] _ladder;
        private int _missing, _slow;
        private bool _paused, _tableSentAgain;
        private DateTime _started, _last;
        private int? _sustained, _boost;

        public TargetControl(TargetFile file, ICpuCap cap, ICpuClock clock, int baseMhz, Func<DateTime> now)
        {
            _file = file;
            _cap = cap;
            _clock = clock;
            _baseMhz = baseMhz;
            _now = now;
        }

        public bool Active => _governor != null || _paused;
        public Target Target => _file.Target;

        /// <summary>To be called once, before anything else.</summary>
        /// <returns>A message for the user, or null.</returns>
        public string Recover(IFirmware firmware, bool pluggedIn)
        {
            _cap.Restore(); // left by a crash
            if (_file.State == TargetState.Off) return null;
            if (_file.State == TargetState.On)
            {
                if (pluggedIn) Start(firmware, _file.Target);
                else _paused = true;
                return null;
            }
            // Never again by itself: it could switch the PC off at every start.
            Save(TargetState.Off);
            LeaveCustomMode(firmware, pluggedIn);
            return "Le PC ou le programme s'est arrêté juste après son activation. Il n'a pas été réactivé.";
        }

        public void Start(IFirmware firmware, Target target)
        {
            target = target.Checked();
            _ladder = firmware.ReadFanLadder();
            if (_ladder == null) throw new InvalidOperationException("Ce PC ne permet pas de régler son ventilateur.");
            bool sameMode = _governor != null && _file.Target.Mode == target.Mode;
            _file.Target = target;
            Save(TargetState.Trying);
            _paused = false;
            try
            {
                if (firmware.ReadMode() != PowerMode.Custom) firmware.ChangeMode(PowerMode.Custom);
                if (!sameMode) firmware.UsePowerOf(target.Mode, out _sustained, out _boost);
                firmware.WriteFanTable(FanTable.For(target.FanLevel));
                _governor = new Governor(target.Celsius, _ladder[target.FanLevel - 1], target.FanLevel < _ladder.Length ? _ladder[target.FanLevel] : 0, _baseMhz, _governor);
                _started = _last = _now();
                _missing = _slow = 0;
                _tableSentAgain = false;
                _clock.Read(out _, out _); // starts a new measurement
                Apply(_applied);
            }
            catch
            {
                Stop(firmware, true);
                throw;
            }
        }

        /// <summary>The user does not want it any more, or it cannot go on.</summary>
        public void Stop(IFirmware firmware, bool pluggedIn)
        {
            try { Save(TargetState.Off); }
            finally { Release(firmware, pluggedIn); }
        }

        /// <summary>The program closes: puts everything back, and starts again next time.</summary>
        public void Suspend(IFirmware firmware, bool pluggedIn)
        {
            if (!Active) return;
            Save(TargetState.On);
            Release(firmware, pluggedIn);
        }

        private void Release(IFirmware firmware, bool pluggedIn)
        {
            bool controlled = _governor != null;
            _governor = null;
            _paused = false;
            _applied = 0;
            _cap.Restore();
            if (controlled || firmware?.ReadMode() == PowerMode.Custom) LeaveCustomMode(firmware, pluggedIn);
        }

        private void LeaveCustomMode(IFirmware firmware, bool pluggedIn)
        {
            var mode = _file.Target.Mode;
            if (!pluggedIn && mode == PowerMode.Performance) mode = PowerMode.Balanced; // performance needs mains power
            if (firmware?.ReadMode() == PowerMode.Custom) firmware.ChangeMode(mode);
        }

        /// <summary>To be called every second while Active.</summary>
        /// <returns>Null while it goes on; otherwise why it has just stopped.</returns>
        public string Step(IFirmware firmware, Status status, bool pluggedIn)
        {
            if (_paused)
            {
                if (pluggedIn) Start(firmware, _file.Target);
                return null;
            }
            if (!pluggedIn)
            {
                Release(firmware, false);
                _paused = true;
                Save(TargetState.On);
                return null;
            }
            if (status.Mode != PowerMode.Custom)
            {
                Stop(firmware, true);
                return "Le mode a été changé avec Fn+Q ou Lenovo Vantage.";
            }

            var now = _now();
            if ((now - _last).TotalSeconds > 15) firmware.WriteFanTable(FanTable.For(_file.Target.FanLevel)); // lost during sleep
            _last = now;
            _clock.Read(out double? mhz, out double? load);
            status.Mhz = mhz;
            if (!status.Cpu.HasValue || !status.Fan.HasValue)
            {
                if (++_missing < MissingReadings) return null;
                Stop(firmware, true);
                return status.Cpu.HasValue ? "Le PC ne donne plus la vitesse du ventilateur." : "Le PC ne donne plus la température du processeur.";
            }
            _missing = 0;

            // Much slower than asked for a while: the firmware has lost the table, or does not follow it.
            _slow = status.Fan < 0.8 * _ladder[_file.Target.FanLevel - 1] ? _slow + 1 : 0;
            if (_slow >= StillSeconds)
            {
                if (_tableSentAgain)
                {
                    Stop(firmware, true);
                    return "Le ventilateur ne suit pas la vitesse demandée (" + status.Fan + " tr/min).";
                }
                firmware.WriteFanTable(FanTable.For(_file.Target.FanLevel));
                _tableSentAgain = true;
                _slow = 0;
            }

            _governor.Add(status.Cpu.Value, status.Fan.Value, mhz, load);
            if (_governor.Ignored)
            {
                Stop(firmware, true);
                return "Le processeur ne respecte pas la limite de fréquence de Windows.";
            }
            if (_governor.Limit != _applied) Apply(_governor.Limit);
            if (_file.State == TargetState.Trying && (now - _started).TotalSeconds >= TrialSeconds) Save(TargetState.On);
            return null;
        }

        public TargetStatus Describe(Status status)
        {
            if (!Active) return null;
            var result = new TargetStatus { Target = _file.Target, Paused = _paused, SustainedWatts = _sustained, BoostWatts = _boost };
            if (_governor == null) return result;
            result.TargetRpm = _ladder[_file.Target.FanLevel - 1];
            result.LimitMhz = _applied;
            result.Mhz = status.Mhz;
            result.Constraint = _governor.Constraint;
            result.Ceiling = _governor.Ceiling;
            result.CannotHold = _governor.CannotHold;
            return result;
        }

        private void Apply(uint mhz)
        {
            _cap.Set(mhz);
            _applied = mhz;
        }

        private void Save(TargetState state)
        {
            _file.State = state;
            _file.Save();
        }
    }
}
