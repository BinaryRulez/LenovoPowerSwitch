using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>A power limit sent to the firmware, and what it answers when asked again.</summary>
    internal struct AppliedPower
    {
        public PowerLimit Limit;
        public int Asked;
        /// <summary>Null when the firmware does not say.</summary>
        public int? Read;
        public bool Refused => Read.HasValue && Read != Asked;
    }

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
        public AppliedPower[] Power = new AppliedPower[0];
        /// <summary>Power of the graphics card: the most that the user wants; the limit now; measured. Null when unknown.</summary>
        public int? GpuMaxWatts, GpuLimitWatts, GpuWatts;
        public bool GpuHeldByTemperature;
    }

    /// <summary>
    /// Holds a fan speed and a temperature: custom mode of the firmware (the only one
    /// where it follows a fan table) with the power limits of the mode chosen by the user, a fan
    /// table for the lowest fan speed, and a processor frequency limit that follows the Governor. In the "Perso" mode, the
    /// power of the graphics card also follows the GpuGovernor.
    /// Whatever goes wrong, it ends with the frequency limit removed and the fans back under a factory mode.
    /// Use from one thread only.
    /// </summary>
    internal sealed class TargetControl
    {
        private const int MissingReadings = 5, TrialSeconds = 60, StillSeconds = 40, CheckSeconds = 30, GpuAwakeCelsius = 50;

        private readonly TargetFile _file;
        private readonly ICpuCap _cap;
        private readonly ICpuClock _clock;
        private readonly IGpuMeter _meter;
        private readonly int _baseMhz;
        private readonly Func<DateTime> _now;
        private Governor _governor;
        private GpuGovernor _gpu;
        private double? _gpuLead;
        private bool _gpuBlamed;
        private int _sinceCheck;
        private Dictionary<PowerLimit, AppliedPower> _power = new Dictionary<PowerLimit, AppliedPower>();
        private uint _applied;
        private int[] _ladder;
        private int _missing, _slow;
        private bool _paused, _tableSentAgain;
        private DateTime _started, _last;

        public TargetControl(TargetFile file, ICpuCap cap, ICpuClock clock, IGpuMeter meter, int baseMhz, Func<DateTime> now)
        {
            _file = file;
            _cap = cap;
            _clock = clock;
            _meter = meter;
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
                if (!sameMode)
                {
                    _power.Clear();
                    _gpu = null;
                }
                UsePower(firmware, target);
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
            _gpu = null;
            _power.Clear();
            _meter.Rest();
            _paused = false;
            _applied = 0;
            _cap.Restore();
            if (controlled || firmware?.ReadMode() == PowerMode.Custom) LeaveCustomMode(firmware, pluggedIn);
        }

        private void LeaveCustomMode(IFirmware firmware, bool pluggedIn)
        {
            var mode = _file.Target.PowerSource;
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
            if ((now - _last).TotalSeconds > 15) // lost during sleep
            {
                firmware.WriteFanTable(FanTable.For(_file.Target.FanLevel));
                foreach (var power in _power.Values.ToArray()) Write(firmware, power.Limit, power.Asked);
            }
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

            var duty = _gpu == null ? FanDuty.Watch : StepGpu(firmware, status);
            _governor.Add(status.Cpu.Value, status.Fan.Value, mhz, load, duty);
            if (_governor.Ignored)
            {
                Stop(firmware, true);
                return "Le processeur ne respecte pas la limite de fréquence de Windows.";
            }
            if (_governor.Limit != _applied) Apply(_governor.Limit);
            if (++_sinceCheck >= CheckSeconds) CheckPower(firmware);
            if (_file.State == TargetState.Trying && (now - _started).TotalSeconds >= TrialSeconds) Save(TargetState.On);
            return null;
        }

        /// <summary>Sends the limits that are not in place yet.</summary>
        private void UsePower(IFirmware firmware, Target target)
        {
            var ranges = firmware.ReadPowerRanges();
            var plan = PowerPlan.For(target, ranges);
            if (target.Mode == PowerMode.Custom && plan.TryGetValue(PowerLimit.GpuPower, out int max))
            {
                int celsius = plan.TryGetValue(PowerLimit.GpuTemperature, out int limit) ? limit : 87;
                _gpu = new GpuGovernor(ranges.First(r => r.Limit == PowerLimit.GpuPower), max, celsius, _ladder, target.FanLevel, _gpu);
                plan[PowerLimit.GpuPower] = _gpu.Limit;
            }
            foreach (var pair in plan)
                if (!_power.TryGetValue(pair.Key, out var current) || current.Asked != pair.Value) Write(firmware, pair.Key, pair.Value);
            _sinceCheck = 0;
        }

        private void Write(IFirmware firmware, PowerLimit limit, int value)
        {
            firmware.WritePower(limit, value);
            _power[limit] = Check(firmware, limit, value);
        }

        private static AppliedPower Check(IFirmware firmware, PowerLimit limit, int asked)
        {
            int? read = firmware.ReadPower(limit);
            return new AppliedPower { Limit = limit, Asked = asked, Read = read == 0 && asked != 0 ? null : read }; // 0: this one cannot be read
        }

        /// <summary>Lenovo Vantage may change the limits: they are read again from time to time, and sent again if needed.</summary>
        private void CheckPower(IFirmware firmware)
        {
            _sinceCheck = 0;
            foreach (var power in _power.Values.ToArray())
            {
                var now = Check(firmware, power.Limit, power.Asked);
                if (now.Refused) Write(firmware, power.Limit, power.Asked);
                else _power[power.Limit] = now;
            }
        }

        /// <returns>What the processor has to do: the graphics card gives half of its range first, and the rest last.</returns>
        private FanDuty StepGpu(IFirmware firmware, Status status)
        {
            // Measuring keeps the card awake: only while it is warm, so already in use.
            if (status.Gpu >= GpuAwakeCelsius) status.GpuWatts = _meter.ReadWatts();
            else _meter.Rest();
            bool busy = status.GpuWatts.HasValue ? status.GpuWatts >= 30 : status.Gpu >= 60;
            // The processor is normally the hotter one. Far hotter, it is what makes the fans run.
            double lead = (status.Gpu ?? 0) - status.Cpu.Value;
            _gpuLead = _gpuLead + 0.1 * (lead - _gpuLead) ?? lead;
            _gpuBlamed = busy && _gpuLead > (_gpuBlamed ? -20 : -15);
            _gpu.Add(status.Fan.Value, status.Gpu, status.GpuWatts, busy, _gpuBlamed, _governor.HeldByFan, _governor.Exhausted);
            if (_power[PowerLimit.GpuPower].Asked != _gpu.Limit) Write(firmware, PowerLimit.GpuPower, _gpu.Limit);
            if (!_gpuBlamed || _gpu.AtLowest) return FanDuty.Watch;
            return !_gpu.GaveItsShare ? FanDuty.Release : _governor.Exhausted ? FanDuty.Hold : FanDuty.Watch;
        }

        public TargetStatus Describe(Status status)
        {
            if (!Active) return null;
            var result = new TargetStatus { Target = _file.Target, Paused = _paused, Power = _power.Values.ToArray() };
            if (_governor == null) return result;
            result.TargetRpm = _ladder[_file.Target.FanLevel - 1];
            result.LimitMhz = _applied;
            result.Mhz = status.Mhz;
            result.Constraint = _governor.Constraint;
            result.Ceiling = _governor.Ceiling;
            result.CannotHold = _governor.CannotHold;
            result.GpuMaxWatts = _gpu?.Max;
            result.GpuLimitWatts = _gpu?.Limit;
            result.GpuWatts = status.GpuWatts;
            result.GpuHeldByTemperature = _gpu?.HeldByTemperature == true;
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
