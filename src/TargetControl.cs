using System;
using System.Collections.Generic;
using System.IO;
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

    /// <summary>What became of the wish that the fans never go above FanTable.CapLevel.</summary>
    internal enum CapState
    {
        Off,
        /// <summary>The PC has kept the capped table.</summary>
        Locked,
        /// <summary>The PC has put its own table back: only the power keeps the fans slow.</summary>
        Refused,
        /// <summary>The PC was too hot: its own table is back for a while.</summary>
        Lifted,
    }

    /// <summary>The FPS for each highest temperature, all computed at once so that the window can follow the slider.</summary>
    internal sealed class HeatPrices
    {
        private readonly (double? Fps, bool Tried)[] _at;

        /// <summary>Without a highest temperature.</summary>
        public double? Free { get; }

        public HeatPrices(double? free, Func<int, (double?, bool)> at)
        {
            Free = free;
            _at = Enumerable.Range(Target.LowestCelsius, HeatLimits.HardCpu - Target.LowestCelsius + 1).Select(at).ToArray();
        }

        /// <summary>The FPS, null when it seems impossible, and whether they were measured.</summary>
        public (double? Fps, bool Tried) At(int celsius) => _at[celsius - Target.LowestCelsius];
    }

    /// <summary>What is applied right now, for the window.</summary>
    internal sealed class TargetStatus
    {
        /// <summary>The settings in use: the ones of the game in front if it has some, the general ones otherwise.</summary>
        public Target Target;
        /// <summary>Waiting for mains power.</summary>
        public bool Paused;
        public AppliedPower[] Power = new AppliedPower[0];
        public CapState Cap;
        /// <summary>What is taken away for the fans or the heat, compared with the settings.</summary>
        public int GpuMhzNow, CpuWattsLess, GpuWattsLess;
        /// <summary>The fan level really held: faster than the one asked for when the game is too hot for it.</summary>
        public int Level;
        public bool Raised => Level > Target.FanLevel;
        /// <summary>The temperature really held: higher than the one asked for when that one is impossible. 0 for no limit.</summary>
        public int Most;
        public bool HeatRaised => Most > Target.Most;
        /// <summary>What each highest temperature costs; null when too little is known.</summary>
        public HeatPrices Prices;
        /// <summary>Everything is at its lowest, and it is still too hot for this fan speed.</summary>
        public bool CannotHold;
        public bool CardRefuses;
        public string Game;
        /// <summary>The result of the history in use, or null.</summary>
        public HistoryEntry InUse;

        /// <summary>The wishes that this game does not allow, for the start of a sentence; empty for none.</summary>
        public string Impossible(int[] ladder)
        {
            string fan = Raised ? SwitchForm.Rpm(ladder[Target.FanLevel - 1]) : "", heat = HeatRaised ? Target.Most + " °C" : "";
            return fan + heat == "" ? "" : fan + (fan != "" && heat != "" ? " et " : "") + heat + " : impossible dans ce jeu. Le mieux : ";
        }

        public double Fps;
        /// <summary>What was learnt about the game; null when nothing.</summary>
        public GameProfile Profile;
        /// <summary>The settings are the ones of the game.</summary>
        public HeldResult Result;
        /// <summary>These settings were found for the fan level held.</summary>
        public bool Exact;

        public bool Learning, WaitsForGame;
        public string Step = "", Message;
        public double Progress;
        public int SecondsLeft;
        public int MinutesLeft => Math.Max(1, (int)Math.Round(SecondsLeft / 60.0));
    }

    /// <summary>
    /// The "Perso" mode: the custom mode of the firmware (the only one where it follows a fan table and power limits), with
    /// the settings of the user or the ones that "Optimiser" has found for the game in front. The fans follow the
    /// temperatures: each chip gets less power when it reaches the temperature at which they would exceed the speed chosen.
    /// Whatever goes wrong, it ends with the factory fan table and a factory mode. Use from one thread only.
    /// </summary>
    internal sealed class TargetControl
    {
        private const int MissingReadings = 5, TrialSeconds = 60, StillSeconds = 40, CheckSeconds = 30, GpuAwakeCelsius = 50;
        private const int CutWatts = 5;
        private const double CutClock = 0.03;

        private readonly TargetFile _file;
        private readonly string _games;
        private readonly History _history;
        private readonly ICpuClock _clock;
        private readonly IGpuMeter _meter;
        private readonly IGameWatch _watch;
        private readonly Action<PowerMode?> _inUse;
        private readonly Func<DateTime> _now;

        private bool _active, _paused;
        private int[] _ladder;
        private IReadOnlyList<PowerRange> _ranges;
        private IReadOnlyList<FanCurve> _curves;
        private readonly Dictionary<PowerLimit, AppliedPower> _power = new Dictionary<PowerLimit, AppliedPower>();
        private int _cardMhz;
        private bool _cardRefuses;
        private int _missing, _slow, _sinceCheck;
        private bool _tableSentAgain;
        private DateTime _started, _last;

        // Fan table
        private byte[] _table;
        private CapState _cap;
        private int _boiling, _calm, _calmNeeded, _above;

        // Heat
        private HeatGovernor _gpuHeat, _cpuHeat;
        private int _margin, _tooFast, _raised, _raisedHeat, _cool;
        private double? _mhz, _smoothFan;
        private int _reference; // frequency of the card when it was first slowed down

        // Game
        private GameReading _game;
        private GameProfile _profile;
        private Optimizer _optimizer;
        private string _student, _candidate; // the game being learnt; the one seen until it is certain
        private int _seen;
        private bool _waits;
        private string _message;
        /// <summary>
        /// The result of the history in use. It stays, whether its game is open or not, until the user changes a setting or
        /// the mode, or until another game that has its own results comes in front.
        /// </summary>
        private HistoryEntry _entry;

        /// <param name="games">Folder of the settings of each game.</param>
        /// <param name="history">Receives each result.</param>
        /// <param name="inUse">Told before the custom mode starts, with the mode to put back, and with null once it is put back.</param>
        public TargetControl(TargetFile file, string games, History history, ICpuClock clock, IGpuMeter meter, IGameWatch watch, Action<PowerMode?> inUse, Func<DateTime> now)
        {
            _file = file;
            _games = games;
            _history = history;
            _clock = clock;
            _meter = meter;
            _watch = watch;
            _inUse = inUse;
            _now = now;
            _entry = history.Entries.FirstOrDefault(e => e.Date.Ticks == file.InUse);
        }

        private void Use(HistoryEntry entry)
        {
            _entry = entry;
            _file.InUse = entry?.Date.Ticks ?? 0;
            _file.Save();
        }

        /// <summary>The result is not marked as in use any more. The settings stay the same.</summary>
        public void Unmark()
        {
            if (_entry == null) return;
            var target = _file.Target;
            target.Power = _entry.Result.Power;
            target.GpuMhz = _entry.Result.GpuMhz;
            target.FanLevel = Math.Max(target.FanLevel, Math.Min(Highest, _entry.Goal.Level));
            _file.Target = target;
            Use(null);
        }

        public bool Active => _active || _paused;

        /// <summary>The result of the learning that has just ended; to be cleared by the reader.</summary>
        public string Finished { get; set; }

        /// <summary>To be called once, before anything else.</summary>
        /// <returns>A message for the user, or null.</returns>
        public string Recover(IFirmware firmware, bool pluggedIn)
        {
            _meter.LimitMhz(0); // left by a crash
            if (_history.IsNew && firmware.ReadFanLadder() is int[] ladder) FillHistory(ladder);
            if (_file.State == TargetState.Off) return null;
            if (_file.State == TargetState.On)
            {
                if (pluggedIn) Start(firmware, _file.Target, false);
                else _paused = true;
                return null;
            }
            // Never again by itself: it could switch the PC off at every start.
            Use(null);
            Save(TargetState.Off);
            LeaveCustomMode(firmware, pluggedIn);
            return "Le PC ou le programme s'est arrêté pendant un essai. Perso n'a pas été réactivé.";
        }

        /// <summary>Starts, or changes the settings: the ones of the game in front if it has some, the general ones otherwise.</summary>
        /// <param name="edited">False: only the fan speed and its cap are new.</param>
        public void Start(IFirmware firmware, Target target, bool edited = true)
        {
            target = target.Checked();
            _ladder = firmware.ReadFanLadder();
            if (_ladder == null) throw new InvalidOperationException("Ce PC ne permet pas de régler son ventilateur.");
            _ranges = firmware.ReadPowerRanges();
            _curves = firmware.ReadFanCurves();
            var old = _file.Target;
            if (_entry != null && (edited || target.FanLevel != old.FanLevel || target.Capped != old.Capped || target.Most != old.Most)) Use(null);
            if (edited && _active && _profile?.For(new Goal(_file.Target.FanLevel, _file.Target.Most)) != null)
            {
                _profile.Results[new Goal(Math.Max(target.FanLevel, _profile.Lowest), target.Most)] = new HeldResult { Power = PowerPlan.For(target, _ranges), GpuMhz = target.GpuMhz };
                _profile.Save(_games);
                edited = false;
            }
            if (!edited)
            {
                target.Copied = _file.Target.Copied;
                target.Power = _file.Target.Power;
                target.GpuMhz = _file.Target.GpuMhz;
            }
            _file.Target = target;
            Save(TargetState.Trying);
            _paused = false;
            _optimizer = null;
            try
            {
                if (!_active)
                {
                    _inUse(target.Copied);
                    if (firmware.ReadMode() != PowerMode.Custom) firmware.ChangeMode(PowerMode.Custom);
                    _power.Clear();
                    _cap = CapState.Off;
                    _calmNeeded = 120;
                    _table = null;
                    _cardMhz = 0;
                    _cardRefuses = false;
                    _message = null;
                    _profile = null;
                    _clock.Read(out _, out _); // starts a new measurement
                    _active = true;
                }
                Forget();
                _started = _last = _now();
                _missing = _slow = _sinceCheck = 0;
                _tableSentAgain = false;
                Apply(firmware);
                UseTable(firmware);
            }
            catch
            {
                Stop(firmware, true);
                throw;
            }
        }

        /// <summary>The results found before there was a history.</summary>
        private void FillHistory(int[] ladder)
        {
            if (!Directory.Exists(_games)) return;
            var found = new List<HistoryEntry>();
            foreach (string path in Directory.GetFiles(_games, "*.txt"))
            {
                string game = Path.GetFileNameWithoutExtension(path);
                foreach (var pair in GameProfile.Load(_games, game)?.Results ?? new Dictionary<Goal, HeldResult>())
                {
                    if (pair.Value.Fps == 0) continue; // changed by hand
                    int level = pair.Key.Level;
                    while (level < ladder.Length && pair.Value.Rpm > HeatLimits.TooFast(ladder, level)) level++; // the speed really held
                    found.Add(new HistoryEntry { Date = File.GetLastWriteTimeUtc(path), Game = game, Goal = new Goal(level, pair.Key.Most), Result = pair.Value });
                }
            }
            _history.Add(found.ToArray());
        }

        /// <summary>Puts a result of the history back in use for its game, with its fan speed.</summary>
        public void Reuse(IFirmware firmware, DateTime date)
        {
            var entry = _history.Entries.FirstOrDefault(e => e.Date == date);
            if (entry == null || Learning) return;
            var profile = _profile?.Game == entry.Game ? _profile : GameProfile.Load(_games, entry.Game) ?? new GameProfile(entry.Game);
            if (profile.Lowest > entry.Goal.Level) profile.Lowest = 0; // it was held that day
            profile.Results[entry.Goal] = entry.Result;
            profile.Save(_games);
            var target = _file.Target;
            target.FanLevel = entry.Goal.Level;
            target.Capped &= entry.Goal.Level <= FanTable.CapLevel;
            target.LimitsHeat = entry.Goal.Most > 0;
            if (target.LimitsHeat) target.MaxCelsius = entry.Goal.Most;
            _message = null;
            _file.Target = target;
            Use(entry);
            Start(firmware, _file.Target, false);
        }

        /// <summary>The next seconds will be different: another fan speed, other settings, another game.</summary>
        private void Forget()
        {
            _gpuHeat = new HeatGovernor();
            _cpuHeat = new HeatGovernor();
            _margin = _tooFast = _reference = _raised = _raisedHeat = _cool = 0;
            _smoothFan = null;
        }

        /// <summary>Looks for the best settings for the game that comes in front.</summary>
        public void Optimise()
        {
            if (!_active || _optimizer != null || _student != null) return;
            _message = null;
            _candidate = null;
            _seen = 0;
            _student = "";
            _waits = true;
            Save(TargetState.Trying);
        }

        public void StopOptimising()
        {
            _optimizer = null;
            _student = null;
            if (!_active) return;
            Forget();
            _started = _now();
        }

        public bool Learning => _student != null;

        /// <summary>The last reading of the game in front.</summary>
        public GameReading Game => _game;

        /// <summary>The user does not want it any more, or it cannot go on.</summary>
        public void Stop(IFirmware firmware, bool pluggedIn)
        {
            try
            {
                Save(TargetState.Off);
                Use(null);
            }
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
            bool controlled = _active;
            _active = _paused = false;
            _optimizer = null;
            _student = null;
            _power.Clear();
            _profile = null;
            _game = default;
            _watch.Rest();
            _meter.LimitMhz(0);
            _meter.Rest();
            if (controlled || firmware?.ReadMode() == PowerMode.Custom) LeaveCustomMode(firmware, pluggedIn);
            _inUse(null);
        }

        private void LeaveCustomMode(IFirmware firmware, bool pluggedIn) => PutBack(firmware, _file.Target.Copied, pluggedIn);

        /// <summary>The factory fan table, then a factory mode.</summary>
        public static void PutBack(IFirmware firmware, PowerMode mode, bool pluggedIn)
        {
            if (!pluggedIn && mode == PowerMode.Performance) mode = PowerMode.Balanced; // performance needs mains power
            if (firmware?.ReadMode() != PowerMode.Custom) return;
            try { firmware.WriteFanTable(FanTable.For(1)); }
            finally { firmware.ChangeMode(mode); }
        }

        /// <summary>To be called every second while Active.</summary>
        /// <returns>Null while it goes on; otherwise why it has just stopped.</returns>
        public string Step(IFirmware firmware, Status status, bool pluggedIn)
        {
            if (_paused)
            {
                if (pluggedIn) Start(firmware, _file.Target, false);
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

            if (_entry != null && _history.Entries.All(e => e.Date != _entry.Date)) Unmark(); // removed from the history
            var now = _now();
            if ((now - _last).TotalSeconds > 15) // lost during sleep
            {
                _table = null;
                UseTable(firmware);
                foreach (var power in _power.Values.ToArray()) Write(firmware, power.Limit, power.Asked);
                _cardMhz = -1;
                _optimizer?.Interrupt();
            }
            _last = now;
            _clock.Read(out double? mhz, out _);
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
                _table = null;
                UseTable(firmware);
                _tableSentAgain = true;
                _slow = 0;
            }

            // Measuring keeps the card awake: only while it is warm, so already in use.
            if (status.Gpu >= GpuAwakeCelsius)
            {
                status.GpuWatts = _meter.ReadWatts();
                status.GpuMhz = _meter.ReadMhz();
                _mhz = _mhz + 0.2 * (status.GpuMhz - _mhz) ?? status.GpuMhz;
            }
            else
            {
                _meter.Rest();
                _mhz = null;
            }
            try { _game = _watch.Read(); }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                _game = default;
                if (Learning)
                {
                    _message = "Windows ne donne pas les FPS : " + ex.Message;
                    StopOptimising();
                }
            }
            bool playing = _game.Name != null && _game.Fps >= 5;

            WatchHeat(firmware, status);
            if (Learning) Learn(firmware, status, playing);
            else
            {
                FollowGame(playing);
                HoldFans(status);
            }
            Apply(firmware);
            if (++_sinceCheck >= CheckSeconds) CheckPower(firmware);
            if (!Learning && _file.State == TargetState.Trying && (now - _started).TotalSeconds >= TrialSeconds) Save(TargetState.On);
            return null;
        }

        // ---- Fan table

        /// <summary>Sends the fan table, unless it is there already. A capped one is read again: the PC may refuse it.</summary>
        private void UseTable(IFirmware firmware)
        {
            var target = _file.Target;
            if (!target.Capped) _cap = CapState.Off;
            else if (_cap == CapState.Off) _cap = CapState.Locked; // to be tried
            var table = FanTable.For(target.FanLevel, _cap == CapState.Locked);
            if (_table != null && table.SequenceEqual(_table)) return;
            _table = table;
            firmware.WriteFanTable(table);
            if (_cap != CapState.Locked || Has(firmware, table)) return;
            // The PC replaces what is too low in custom mode, but it may keep what it finds when this mode starts.
            firmware.ChangeMode(target.Copied == PowerMode.Performance ? PowerMode.Balanced : target.Copied);
            firmware.WriteFanTable(table);
            firmware.ChangeMode(PowerMode.Custom);
            foreach (var power in _power.Values.ToArray()) Write(firmware, power.Limit, power.Asked);
            if (!Has(firmware, table)) RefuseCap(firmware);
        }

        private void RefuseCap(IFirmware firmware)
        {
            _cap = CapState.Refused;
            _table = FanTable.For(_file.Target.FanLevel);
            firmware.WriteFanTable(_table);
        }

        private static bool Has(IFirmware firmware, byte[] table)
        {
            var now = firmware.ReadFanTable();
            return now != null && now.SequenceEqual(table);
        }

        /// <summary>With the cap, the fans do not speed up any more when the PC gets hot: this takes over.</summary>
        private void WatchHeat(IFirmware firmware, Status status)
        {
            if (_cap == CapState.Locked)
            {
                // The table was accepted, but the fans do not follow it.
                int level = FanTable.CapLevel;
                _above = status.Fan > (_ladder[level - 1] + _ladder[level]) / 2 ? _above + 1 : 0;
                var most = HeatLimits.For(_curves, level);
                bool powerless = !Learning && (_gpuHeat.Exhausted && status.Gpu > most.Gpu || _cpuHeat.Exhausted && status.Cpu > most.Cpu);
                _boiling = status.Cpu > HeatLimits.HardCpu + 1 || status.Gpu > HeatLimits.HardGpu + 1 ? _boiling + 1 : 0;
                if (_above >= 40)
                {
                    _above = 0;
                    RefuseCap(firmware);
                }
                else if (_boiling >= 8 || powerless)
                {
                    _cap = CapState.Lifted;
                    _boiling = _calm = 0;
                    UseTable(firmware);
                }
            }
            else if (_cap == CapState.Lifted)
            {
                // The ones of the cap: the game may never get below the ones of a slower fan.
                var limits = HeatLimits.For(_curves, FanTable.CapLevel);
                _calm = status.Cpu <= limits.Cpu && !(status.Gpu > limits.Gpu) ? _calm + 1 : Math.Max(0, _calm - 5);
                if (_calm < (Learning ? 10 : _calmNeeded)) return;
                if (!Learning) _calmNeeded = Math.Min(3600, 2 * _calmNeeded);
                _cap = CapState.Off;
                UseTable(firmware);
            }
        }

        // ---- Heat

        private int Highest => _file.Target.Capped ? FanTable.CapLevel : FanTable.Levels;

        /// <summary>The fan level to hold: the one asked for, or the slowest one that this game allows.</summary>
        private int Level => Math.Min(Highest, Math.Max(_file.Target.FanLevel, Math.Max(_raised, Math.Max(_profile?.Lowest ?? 0, _entry?.Goal.Level ?? 0))));

        /// <summary>The highest temperature to hold: the one asked for, or the lowest one that this game allows. 0 for no limit.</summary>
        private int Most => _file.Target.Most == 0 ? 0 : Math.Max(_file.Target.Most, Math.Max(_raisedHeat, Exact?.Held ?? 0));

        private HeatLimits Limits => HeatLimits.For(_curves, Level).AtMost(Most);

        private double TooFast => HeatLimits.TooFast(_ladder, Level);

        private void HoldFans(Status status)
        {
            var limits = Limits;
            _smoothFan = _smoothFan + 0.25 * (status.Fan - _smoothFan) ?? status.Fan;
            // Faster than the temperatures say: the firmware waits for a lower one before it slows them down again.
            bool cool = status.Cpu <= limits.Cpu - _margin && !(status.Gpu > limits.Gpu - _margin);
            _tooFast = _smoothFan > TooFast && cool && _cap != CapState.Lifted ? _tooFast + 1 : 0;
            if (_tooFast >= 40)
            {
                _tooFast = 0;
                if (_margin >= 8 && Raise(status)) return;
                _margin = Math.Min(8, _margin + 2);
            }

            int before = _gpuHeat.Cut;
            if (status.Gpu.HasValue) _gpuHeat.Add(status.Gpu.Value, limits.Gpu - _margin, GpuSteps);
            if (before == 0 && _gpuHeat.Cut > 0)
            {
                int most = Current.GpuMhz;
                _reference = _mhz.HasValue ? most > 0 ? Math.Min(most, (int)_mhz) : (int)_mhz : most;
            }
            _cpuHeat.Add(status.Cpu.Value, limits.Cpu - _margin, CpuSteps);
            if ((_gpuHeat.Exhausted || _cpuHeat.Exhausted) && Raise(status)) return;
            if (_raised == 0 && _raisedHeat == 0) return;
            // Cool enough for the speed asked for, without taking anything away.
            var asked = HeatLimits.For(_curves, Math.Max(_file.Target.FanLevel, _profile?.Lowest ?? 0)).AtMost(_file.Target.Most);
            _cool = _gpuHeat.Cut == 0 && _cpuHeat.Cut == 0 && status.Cpu < asked.Cpu - 3 && !(status.Gpu >= asked.Gpu - 3) ? _cool + 1 : 0;
            if (_cool >= 120) _raised = _raisedHeat = _cool = 0;
        }

        /// <summary>
        /// Everything was tried and the fans are still faster than asked for. Fewer FPS would bring nothing: the slowest level
        /// that is really held becomes the target, and the power comes back.
        /// </summary>
        private bool Raise(Status status)
        {
            int level = Level, raised = _raised;
            // Slow enough, only hotter than asked for: the fans stay slow, the temperature gives way.
            if (Most > 0 && HeatLimits.For(_curves, level).Allow(status.Cpu.Value, status.Gpu ?? 0) && _smoothFan <= TooFast)
            {
                int heat = Math.Max(Most, Math.Max(status.Cpu.Value, status.Gpu ?? 0)) + 1;
                Forget();
                _raised = raised;
                _raisedHeat = heat;
                return true;
            }
            if (level >= Highest) return false;
            for (level++; level < Highest; level++)
            {
                var limits = HeatLimits.For(_curves, level);
                if (status.Cpu <= limits.Cpu && !(status.Gpu > limits.Gpu) && _smoothFan <= HeatLimits.TooFast(_ladder, level)) break;
            }
            Forget();
            _raised = level;
            return true;
        }

        private int GpuSteps => ByClock ? Math.Max(1, (int)((1 - Target.LowestGpuMhz / (_reference > 0 ? _reference : _mhz.Value)) / CutClock)) : StepsOf(PowerPlan.GraphicsCard);

        private int CpuSteps => StepsOf(PowerPlan.Processor);

        private int StepsOf(PowerLimit[] limits) => Current.Power.Where(p => Array.IndexOf(limits, p.Key) >= 0).Select(p => Steps(p.Key, p.Value)).DefaultIfEmpty(0).Max();

        private int Steps(PowerLimit limit, int watts) => (watts - _ranges.First(r => r.Limit == limit).Min + CutWatts - 1) / CutWatts;

        /// <summary>The frequency of the card is more precise than its power; without the driver, only the power is left.</summary>
        private bool ByClock => !_cardRefuses && (_mhz.HasValue || _reference > 0);

        // ---- Settings

        private struct Settings
        {
            public Dictionary<PowerLimit, int> Power;
            public int GpuMhz;
        }

        private HeldResult Result => _entry?.Result ?? _profile?.For(new Goal(Level, _file.Target.Most));

        /// <summary>The result found for these very wishes, or null.</summary>
        private HeldResult Exact => _entry != null ? _entry.Result : _profile != null && _profile.Results.TryGetValue(new Goal(Level, _file.Target.Most), out var result) ? result : null;

        /// <summary>Before anything is taken away for the heat.</summary>
        private Settings Current
        {
            get
            {
                if (_optimizer != null) return new Settings { Power = _optimizer.Power, GpuMhz = _optimizer.GpuMhz };
                var result = Result;
                if (result == null) return new Settings { Power = PowerPlan.For(_file.Target, _ranges), GpuMhz = _file.Target.GpuMhz };
                var target = _file.Target;
                target.Power = result.Power;
                return new Settings { Power = PowerPlan.For(target, _ranges), GpuMhz = result.GpuMhz };
            }
        }

        private void Apply(IFirmware firmware)
        {
            var wanted = Current;
            if (_optimizer == null)
            {
                if (_gpuHeat.Cut > 0 && _reference > 0 && !_cardRefuses) wanted.GpuMhz = Math.Max(Target.LowestGpuMhz, (int)Math.Round(_reference * (1 - CutClock * _gpuHeat.Cut) / 15) * 15);
                else foreach (var limit in PowerPlan.GraphicsCard) Take(wanted.Power, limit, _gpuHeat.Cut);
                foreach (var limit in PowerPlan.Processor) Take(wanted.Power, limit, _cpuHeat.Cut);
            }
            foreach (var pair in wanted.Power)
                if (!_power.TryGetValue(pair.Key, out var current) || current.Asked != pair.Value) Write(firmware, pair.Key, pair.Value);
            if (wanted.GpuMhz == _cardMhz || _cardRefuses && wanted.GpuMhz > 0) return;
            if (!_meter.LimitMhz(wanted.GpuMhz) && wanted.GpuMhz > 0)
            {
                _cardRefuses = true;
                if (_optimizer != null) _optimizer.CardRefuses = true;
                _cardMhz = 0;
                return;
            }
            _cardMhz = wanted.GpuMhz;
        }

        private void Take(Dictionary<PowerLimit, int> power, PowerLimit limit, int steps)
        {
            if (steps > 0 && power.TryGetValue(limit, out int watts)) power[limit] = _ranges.First(r => r.Limit == limit).Snap(watts - steps * CutWatts);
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

        /// <summary>Lenovo Vantage may change the limits and the fan table: they are read again from time to time, and sent again if needed.</summary>
        private void CheckPower(IFirmware firmware)
        {
            _sinceCheck = 0;
            foreach (var power in _power.Values.ToArray())
            {
                var now = Check(firmware, power.Limit, power.Asked);
                if (now.Refused) Write(firmware, power.Limit, power.Asked);
                else _power[power.Limit] = now;
            }
            if (_cap == CapState.Locked && !Has(firmware, _table))
            {
                _table = null;
                UseTable(firmware);
            }
        }

        // ---- Games

        /// <summary>Uses what is known about the game in front, until it is closed.</summary>
        private void FollowGame(bool playing)
        {
            var before = _profile;
            if (playing && _profile?.Game != _game.Name)
            {
                var known = Known(_game.Name);
                if (known != null || _profile == null || !_watch.IsOpen(_profile.Game)) _profile = known;
            }
            else if (!playing && _profile != null && !_watch.IsOpen(_profile.Game)) _profile = null;
            if (_profile == before) return;
            Forget();
            if (_profile == null || _profile.Game == _entry?.Game) return;
            // The results of this game, if it has some, instead of the ones of the previous one.
            var previous = _entry;
            _entry = null;
            var result = Result;
            if (result == null) _entry = previous;
            else Use(_history.Entries.FirstOrDefault(e => e.Same(_profile.Game, result)));
        }

        /// <summary>Up to version 1.5.1, a fan speed that could not be held left the slowest settings: they are dropped.</summary>
        private GameProfile Known(string game)
        {
            var profile = GameProfile.Load(_games, game);
            if (profile == null || !profile.IsOld) return profile;
            foreach (var goal in profile.Results.Keys.OrderBy(g => g.Level).ToArray())
            {
                if (!profile.Results.TryGetValue(goal, out var result)) continue;
                int level = goal.Level;
                if (result.Fps == 0 || level >= _ladder.Length || result.Rpm <= HeatLimits.TooFast(_ladder, level)) continue;
                int held = level + 1;
                while (held < _ladder.Length && result.Rpm > HeatLimits.TooFast(_ladder, held)) held++;
                profile.Forbid(held);
            }
            return profile;
        }

        private void Learn(IFirmware firmware, Status status, bool playing)
        {
            if (_optimizer == null)
            {
                _waits = true;
                if (!playing) return;
                // Not a program only passed through on the way back to the game.
                _seen = _candidate == _game.Name ? _seen + 1 : 1;
                _candidate = _game.Name;
                if (_seen < 5) return;
                _student = _game.Name;
                _profile = Known(_student) ?? new GameProfile(_student);
                _optimizer = new Optimizer(_profile, _ranges, PowerPlan.For(_file.Target, _ranges), _curves, _ladder, _file.Target.FanLevel, Highest, _file.Target.Most) { CardRefuses = _cardRefuses };
                return;
            }
            _waits = !playing || _game.Name != _student;
            if (_waits)
            {
                _optimizer.Interrupt();
                if (_watch.IsOpen(_student)) return;
                _message = "Le jeu s'est fermé avant la fin. Relance-le et clique sur Optimiser.";
                _profile = null;
                StopOptimising();
                return;
            }
            bool goesOn = _optimizer.Add(new Sample { Fps = _game.Fps, Cpu = status.Cpu.Value, Gpu = status.Gpu ?? 0, Fan = status.Fan.Value, GpuMhz = status.GpuMhz });
            _profile = _optimizer.Profile;
            _cardRefuses |= _optimizer.CardRefuses;
            if (goesOn) return;
            _message = _optimizer.Message;
            _entry = null; // the one of before
            StopOptimising();
            _profile.Save(_games);
            var result = Result;
            var found = new HistoryEntry { Date = _now(), Game = _profile.Game, Goal = new Goal(Level, _file.Target.Most), Result = result };
            _history.Add(found);
            Use(found);
            string impossible = Describe(new Status()).Impossible(_ladder);
            Finished = _message ?? _profile.Game + (impossible == "" ? " : " : ". ") + impossible + Math.Round(result.Fps) + " FPS à " + SwitchForm.Rpm(result.Rpm) + (_file.Target.LimitsHeat ? ", " + Math.Round(Math.Max(result.Cpu, result.Gpu)) + " °C" : "") + ".";
        }

        public TargetStatus Describe(Status status)
        {
            if (!Active) return null;
            var result = new TargetStatus { Target = _file.Target, Paused = _paused, Power = _power.Values.ToArray(), Message = _message, Level = Level, Most = Most, InUse = _entry };
            if (_paused) return result;
            var current = Current;
            result.Target.Power = current.Power;
            result.Target.GpuMhz = current.GpuMhz;
            result.Cap = _cap;
            result.CardRefuses = _cardRefuses;
            result.Game = _profile?.Game ?? _game.Name;
            result.Fps = _game.Fps;
            result.Learning = Learning;
            if (_optimizer != null)
            {
                result.Step = _optimizer.Step;
                result.Progress = _optimizer.Progress;
                result.SecondsLeft = _optimizer.SecondsLeft;
            }
            result.WaitsForGame = Learning && _waits;
            if (Learning) return result;
            result.GpuMhzNow = _gpuHeat.Cut > 0 ? _cardMhz : 0;
            result.GpuWattsLess = PowerPlan.GraphicsCard.Max(limit => Less(current, limit));
            result.CpuWattsLess = PowerPlan.Processor.Max(limit => Less(current, limit));
            result.CannotHold = _gpuHeat.Exhausted || _cpuHeat.Exhausted;
            result.Result = Result;
            result.Exact = Exact != null;
            if (_profile == null) return result;
            result.Profile = _profile;
            result.Prices = Prices();
            return result;
        }

        private HeatPrices _prices;
        private HeldResult _pricedFrom;
        private int _pricedLevel, _pricedResults;

        /// <summary>Only computed again when something has changed.</summary>
        private HeatPrices Prices()
        {
            int level = Level;
            _profile.Results.TryGetValue(new Goal(level, 0), out var free);
            var from = free?.Fps > 0 ? free : _profile.Results.Where(p => p.Key.Level == level && p.Value.Fps > 0).OrderByDescending(p => p.Value.Fps).Select(p => p.Value).FirstOrDefault();
            if (from == null) return null;
            if (_prices != null && from == _pricedFrom && level == _pricedLevel && _profile.Results.Count == _pricedResults) return _prices;
            _pricedFrom = from;
            _pricedLevel = level;
            _pricedResults = _profile.Results.Count;
            var limits = HeatLimits.For(_curves, level);
            return _prices = new HeatPrices(from == free ? free.Fps : Optimizer.Estimate(_profile, _ranges, from, limits), celsius =>
            {
                if (_profile.Results.TryGetValue(new Goal(level, celsius), out var tried) && tried.Fps > 0) return (tried.Fps, true);
                return (from.Cpu <= celsius + 0.5 && from.Gpu <= celsius + 0.5 ? from.Fps : Optimizer.Estimate(_profile, _ranges, from, limits.AtMost(celsius)), false);
            });
        }

        private int Less(Settings settings, PowerLimit limit) =>
            settings.Power.TryGetValue(limit, out int wanted) && _power.TryGetValue(limit, out var now) ? Math.Max(0, wanted - now.Asked) : 0;

        private void Save(TargetState state)
        {
            _file.State = state;
            _file.Save();
        }
    }
}
