using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    internal sealed class Status
    {
        public PowerMode Mode;
        public int? Cpu, Gpu, Fan, GpuWatts;
        public double? Mhz;
        public string Error;
        public bool PluggedIn;
        /// <summary>Fan speed of each level; null when the fan of this PC cannot be set.</summary>
        public int[] FanLadder;
        /// <summary>The power limits of this PC; may be empty.</summary>
        public IReadOnlyList<PowerRange> PowerRanges = new PowerRange[0];
        /// <summary>Null when no target is active.</summary>
        public TargetStatus Target;
        /// <summary>Null when the "Auto" mode is not in use.</summary>
        public AutoStatus Auto;
        /// <summary>The fan speed of the "Auto" mode, in use or not.</summary>
        public int AutoFan;
        /// <summary>For the user: with a target, the mode it is based on. Unknown when another program uses the custom mode.</summary>
        public PowerMode ShownMode => Auto != null && !Auto.Paused ? PowerMode.Auto : Target != null && !Target.Paused ? Target.Target.Mode : Mode == PowerMode.Custom ? PowerMode.Unknown : Mode;
        public string ModeName => Mode == PowerMode.Custom && ShownMode != PowerMode.Custom ? "Personnalisé ailleurs" : ShownMode.Name();
    }

    /// <summary>Talks to the firmware from its own thread, so that a slow answer never freezes the window.</summary>
    internal sealed class Monitor : IDisposable
    {
        private const int PeriodMs = 2000, TargetPeriodMs = 1000;

        private readonly SynchronizationContext _ui = SynchronizationContext.Current;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Thread _thread;
        private readonly object _gate = new object();
        private readonly TargetFile _file = new TargetFile(Path.Combine(Installer.Folder, "target.txt"));
        private PowerMode _mode; // asked for, Unknown for none
        private Target? _target; // asked for
        private int _autoFan; // asked for, 0 for none
        private bool? _learn; // asked for: start or stop
        private volatile bool _stop;

        /// <summary>Raised on the UI thread after each reading.</summary>
        public event Action<Status> Updated;

        /// <summary>Raised on the UI thread when something was not applied, or has stopped: title and reason.</summary>
        public event Action<string, string> Failed;

        /// <summary>Raised on the UI thread when a game is learnt: what was found.</summary>
        public event Action<string> Learnt;

        public Monitor()
        {
            Targets = _file.All;
            _thread = new Thread(Run) { IsBackground = true, Name = "Firmware" };
        }

        /// <summary>The last targets used, one for each mode and for "Perso".</summary>
        public IEnumerable<Target> Targets { get; }

        public void Start() => _thread.Start();

        /// <summary>Asks for a factory mode. It also ends the target.</summary>
        public void Request(PowerMode mode)
        {
            lock (_gate)
            {
                _mode = mode;
                _target = null;
                _autoFan = 0;
            }
            _wake.Set();
        }

        public void Request(Target target)
        {
            lock (_gate)
            {
                _target = target;
                _mode = PowerMode.Unknown;
                _autoFan = 0;
            }
            _wake.Set();
        }

        /// <summary>Asks for the "Auto" mode, or for another fan speed in it.</summary>
        public void RequestAuto(int fanLevel)
        {
            lock (_gate)
            {
                _autoFan = fanLevel;
                _mode = PowerMode.Unknown;
                _target = null;
            }
            _wake.Set();
        }

        public void Learn(bool start)
        {
            lock (_gate) _learn = start;
            _wake.Set();
        }

        private static bool PluggedIn => SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;

        private void Run()
        {
            Firmware firmware = null;
            bool recovered = false;
            using (var clock = new CpuClock())
            using (var meter = new GpuMeter(Installer.CardLimit))
            using (var games = new GameWatch())
            {
                var cap = new CpuCap(Installer.CapBackup);
                var auto = new AutoControl(Installer.Folder, cap, clock, meter, games);
                var control = new TargetControl(_file, cap, clock, meter, CpuClock.BaseMhz, () => DateTime.UtcNow);
                while (!_stop)
                {
                    var status = new Status { PluggedIn = PluggedIn };
                    PowerMode mode;
                    Target? target;
                    int fan;
                    bool? learn;
                    lock (_gate)
                    {
                        mode = _mode;
                        target = _target;
                        _mode = PowerMode.Unknown;
                        _target = null;
                        fan = _autoFan;
                        learn = _learn;
                        _autoFan = 0;
                        _learn = null;
                    }
                    string what = mode != PowerMode.Unknown ? "Mode " + mode.Name() + " non appliqué"
                        : target.HasValue ? target.Value.Mode.CustomName() + " non appliqué" : fan > 0 ? "Mode Auto non appliqué" : null;
                    try
                    {
                        if (firmware == null) firmware = new Firmware();
                        if (!recovered)
                        {
                            recovered = true;
                            what = what ?? (_file.State == TargetState.Off ? null : _file.Target.Mode.CustomName() + " non appliqué");
                            Report(_file.Target.Mode.CustomName() + " est désactivé", control.Recover(firmware, status.PluggedIn));
                            Report("Mode Auto non repris", auto.Recover(firmware));
                        }
                        if (mode != PowerMode.Unknown)
                        {
                            if (control.Active) control.Stop(firmware, status.PluggedIn);
                            if (auto.Active) auto.Stop(firmware);
                            firmware.ChangeMode(mode);
                        }
                        else if (target.HasValue)
                        {
                            if (!status.PluggedIn) throw new InvalidOperationException("Branche d'abord le PC sur secteur.");
                            if (auto.Active) auto.Stop(firmware);
                            control.Start(firmware, target.Value);
                        }
                        else if (fan > 0)
                        {
                            if (!status.PluggedIn) throw new InvalidOperationException("Branche d'abord le PC sur secteur.");
                            if (control.Active) control.Stop(firmware, status.PluggedIn);
                            auto.Start(firmware, fan);
                        }
                        if (learn == true) auto.Learn();
                        if (learn == false) auto.StopLearning();
                        if (control.Active) what = _file.Target.Mode.CustomName() + " est désactivé";
                        if (auto.Active) what = "Le mode Auto est désactivé";
                        Read(firmware, status);
                        if (control.Active)
                        {
                            string end = control.Step(firmware, status, status.PluggedIn);
                            Report(what, end);
                            status.Mode = firmware.ReadMode(); // Step may have changed it
                        }
                        if (auto.Active)
                        {
                            Report(what, auto.Step(firmware, status, status.PluggedIn));
                            status.Mode = firmware.ReadMode();
                            string found = auto.Finished;
                            auto.Finished = null;
                            if (found != null) Post(() => Learnt?.Invoke(found));
                        }
                        status.Target = control.Describe(status);
                        status.Auto = auto.Describe();
                        status.AutoFan = auto.FanLevel;
                    }
                    catch (Exception ex)
                    {
                        // A refused change says nothing about the readings; the next ones tell whether the PC still answers.
                        if (what == null) status.Error = ex.Message;
                        else Report(what, ex.Message);
                        if (control.Active) Quietly(() => control.Stop(firmware, status.PluggedIn));
                        if (auto.Active) Quietly(() => auto.Stop(firmware));
                        firmware?.Dispose(); // look for it again next time, for example after sleep
                        firmware = null;
                        if (status.Error == null)
                        {
                            Thread.Sleep(200);
                            continue;
                        }
                    }
                    Post(() => Updated?.Invoke(status));
                    _wake.WaitOne(control.Active || auto.Active ? TargetPeriodMs : PeriodMs);
                }
                Quietly(() => control.Suspend(firmware, PluggedIn));
                Quietly(() => auto.Suspend(firmware));
            }
            firmware?.Dispose();
        }

        private static void Read(Firmware firmware, Status status)
        {
            // Read every time: the mode can also change with Fn+Q or Lenovo Vantage.
            status.Mode = firmware.ReadMode();
            status.Cpu = firmware.ReadCpuTemperature();
            status.Gpu = firmware.ReadGpuTemperature();
            int? cpu = firmware.ReadCpuFan(), gpu = firmware.ReadGpuFan();
            status.Fan = cpu > gpu || gpu == null ? cpu : gpu; // the one that is heard
            status.FanLadder = firmware.ReadFanLadder();
            if (status.FanLadder != null) status.PowerRanges = firmware.ReadPowerRanges();
        }

        private static void Quietly(Action action)
        {
            try { action(); }
            catch (Exception) { } // nothing more can be done; the frequency limit is put back at the next start
        }

        private void Report(string title, string reason)
        {
            if (reason != null) Post(() => Failed?.Invoke(title, reason));
        }

        private void Post(Action action) => _ui.Post(_ => { if (!_stop) action(); }, null);

        /// <summary>Waits until everything is put back.</summary>
        public void Dispose()
        {
            _stop = true;
            _wake.Set();
            if (_thread.IsAlive) _thread.Join(3500);
        }
    }
}
