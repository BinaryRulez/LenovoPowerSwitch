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
        /// <summary>Null when the "ECO Test" mode is not in use.</summary>
        public EcoTestStatus EcoTest;
        /// <summary>For the user: with a target, the mode it is based on. Unknown when another program uses the custom mode.</summary>
        public PowerMode ShownMode => EcoTest != null ? PowerMode.EcoTest : Target != null && !Target.Paused ? Target.Target.Mode : Mode == PowerMode.Custom ? PowerMode.Unknown : Mode;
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
        private bool _ecoTest; // asked for
        private EcoTestPart? _run; // asked for, None to stop
        private volatile bool _stop;

        /// <summary>Raised on the UI thread after each reading.</summary>
        public event Action<Status> Updated;

        /// <summary>Raised on the UI thread when something was not applied, or has stopped: title and reason.</summary>
        public event Action<string, string> Failed;

        /// <summary>Raised on the UI thread when "ECO Test" has its answer.</summary>
        public event Action<string> Tested;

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
                _ecoTest = false;
            }
            _wake.Set();
        }

        public void Request(Target target)
        {
            lock (_gate)
            {
                _target = target;
                _mode = PowerMode.Unknown;
                _ecoTest = false;
            }
            _wake.Set();
        }

        public void RequestEcoTest()
        {
            lock (_gate)
            {
                _ecoTest = true;
                _mode = PowerMode.Unknown;
                _target = null;
            }
            _wake.Set();
        }

        public void RunEcoTest(EcoTestPart part)
        {
            lock (_gate) _run = part;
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
                var test = new EcoTest(Installer.Folder, cap, clock, meter, games, new Surroundings());
                var control = new TargetControl(_file, cap, clock, meter, CpuClock.BaseMhz, () => DateTime.UtcNow);
                while (!_stop)
                {
                    var status = new Status { PluggedIn = PluggedIn };
                    PowerMode mode;
                    Target? target;
                    bool ecoTest;
                    EcoTestPart? run;
                    lock (_gate)
                    {
                        mode = _mode;
                        target = _target;
                        _mode = PowerMode.Unknown;
                        _target = null;
                        ecoTest = _ecoTest;
                        run = _run;
                        _ecoTest = false;
                        _run = null;
                    }
                    string what = mode != PowerMode.Unknown ? "Mode " + mode.Name() + " non appliqué"
                        : target.HasValue ? target.Value.Mode.CustomName() + " non appliqué" : ecoTest ? "ECO Test non appliqué" : null;
                    try
                    {
                        if (firmware == null) firmware = new Firmware();
                        if (!recovered)
                        {
                            recovered = true;
                            what = what ?? (_file.State == TargetState.Off ? null : _file.Target.Mode.CustomName() + " non appliqué");
                            Report(_file.Target.Mode.CustomName() + " est désactivé", control.Recover(firmware, status.PluggedIn));
                            Report("ECO Test", test.Recover(firmware));
                        }
                        if (mode != PowerMode.Unknown)
                        {
                            if (control.Active) control.Stop(firmware, status.PluggedIn);
                            if (test.Active) test.Stop(firmware);
                            firmware.ChangeMode(mode);
                        }
                        else if (target.HasValue)
                        {
                            if (!status.PluggedIn) throw new InvalidOperationException("Branche d'abord le PC sur secteur.");
                            if (test.Active) test.Stop(firmware);
                            control.Start(firmware, target.Value);
                        }
                        else if (ecoTest)
                        {
                            if (!status.PluggedIn) throw new InvalidOperationException("Branche d'abord le PC sur secteur.");
                            if (control.Active) control.Stop(firmware, status.PluggedIn);
                            test.Start(firmware);
                        }
                        if (run > EcoTestPart.None) test.Run(firmware, run.Value);
                        if (run == EcoTestPart.None) test.Interrupt(firmware, "arrêté avec le bouton");
                        if (control.Active) what = _file.Target.Mode.CustomName() + " est désactivé";
                        if (test.Active) what = "ECO Test est désactivé";
                        Read(firmware, status);
                        if (control.Active)
                        {
                            string end = control.Step(firmware, status, status.PluggedIn);
                            Report(what, end);
                            status.Mode = firmware.ReadMode(); // Step may have changed it
                        }
                        if (test.Active)
                        {
                            Report(what, test.Step(firmware, status, status.PluggedIn));
                            status.Mode = firmware.ReadMode();
                            string answer = test.Finished;
                            test.Finished = null;
                            if (answer != null) Post(() => Tested?.Invoke(answer));
                        }
                        status.Target = control.Describe(status);
                        status.EcoTest = test.Describe();
                    }
                    catch (Exception ex)
                    {
                        // A refused change says nothing about the readings; the next ones tell whether the PC still answers.
                        if (what == null) status.Error = ex.Message;
                        else Report(what, ex.Message);
                        if (control.Active) Quietly(() => control.Stop(firmware, status.PluggedIn));
                        if (test.Active) Quietly(() => test.Stop(firmware));
                        firmware?.Dispose(); // look for it again next time, for example after sleep
                        firmware = null;
                        if (status.Error == null)
                        {
                            Thread.Sleep(200);
                            continue;
                        }
                    }
                    Post(() => Updated?.Invoke(status));
                    _wake.WaitOne(control.Active || test.Active ? TargetPeriodMs : PeriodMs);
                }
                Quietly(() => control.Suspend(firmware, PluggedIn));
                Quietly(() => { if (test.Active) test.Stop(firmware); });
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
