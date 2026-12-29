using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    internal sealed class Status
    {
        public PowerMode Mode;
        public int? Cpu, Gpu, Fan, GpuWatts, GpuMhz;
        public double? Mhz;
        public string Error;
        public bool PluggedIn;
        /// <summary>Fan speed of each level; null when the fan of this PC cannot be set.</summary>
        public int[] FanLadder;
        /// <summary>The power limits of this PC; may be empty.</summary>
        public IReadOnlyList<PowerRange> PowerRanges = new PowerRange[0];
        /// <summary>The highest frequency of the graphics card; null when unknown.</summary>
        public int? GpuHighestMhz;
        /// <summary>Null when "Perso" is not in use.</summary>
        public TargetStatus Target;
        /// <summary>The results of "Optimiser", the favourites first, then the latest.</summary>
        public HistoryEntry[] History = new HistoryEntry[0];
        public LimitStatus Limit;
        /// <summary>The games being played, as far as they are known.</summary>
        public string[] Running = new string[0];
        /// <summary>For the user. Unknown when another program uses the custom mode.</summary>
        public PowerMode ShownMode => Mode != PowerMode.Custom ? Mode : Target != null && !Target.Paused ? PowerMode.Custom : PowerMode.Unknown;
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
        private bool _edited;
        private bool? _optimise; // asked for, false to stop
        private bool _unmark;
        private (bool On, int Fps)? _limit; // asked for
        private DateTime? _reuse; // asked for: a result of the history
        private readonly Queue<Action<History>> _changes = new Queue<Action<History>>();
        private bool _guarded;
        private volatile bool _stop;

        /// <summary>Raised on the UI thread after each reading.</summary>
        public event Action<Status> Updated;

        /// <summary>Raised on the UI thread when something was not applied, or has stopped: title and reason.</summary>
        public event Action<string, string> Failed;

        /// <summary>Raised on the UI thread when "Optimiser" has finished.</summary>
        public event Action<string> Optimised;

        public Monitor()
        {
            Target = _file.Target;
            OnlyRunning = _file.OnlyRunning;
            _thread = new Thread(Run) { IsBackground = true, Name = "Firmware" };
        }

        /// <summary>The last settings used in "Perso".</summary>
        public Target Target { get; }

        /// <summary>As saved: the history only shows the game being played.</summary>
        public bool OnlyRunning { get; }

        public void ShowOnlyRunning(bool only) => Change(_ =>
        {
            _file.OnlyRunning = only;
            _file.Save();
        });

        public void Start() => _thread.Start();

        /// <summary>Asks for a factory mode. It also ends "Perso".</summary>
        public void Request(PowerMode mode)
        {
            lock (_gate)
            {
                _mode = mode;
                _target = null;
                _optimise = null;
                _reuse = null;
            }
            _wake.Set();
        }

        /// <summary>Asks for "Perso".</summary>
        /// <param name="edited">False: only the fan speed and its cap are new.</param>
        public void Request(Target target, bool edited)
        {
            lock (_gate)
            {
                _edited = edited || _edited && _target.HasValue;
                _target = target;
                _mode = PowerMode.Unknown;
                _reuse = null;
            }
            _wake.Set();
        }

        public void Optimise(bool start)
        {
            lock (_gate) _optimise = start;
            _wake.Set();
        }

        /// <summary>Asks for "Perso" with a result of the history.</summary>
        public void Reuse(DateTime date)
        {
            lock (_gate)
            {
                _reuse = date;
                _unmark = false;
                _target = null;
                _mode = PowerMode.Unknown;
            }
            _wake.Set();
        }

        /// <summary>The result in use is not marked any more; the settings stay.</summary>
        public void Unmark()
        {
            lock (_gate) _unmark = true;
            _wake.Set();
        }

        /// <summary>The highest FPS for every game, whatever the mode.</summary>
        public void Limit(bool on, int fps)
        {
            lock (_gate) _limit = (on, fps);
            _wake.Set();
        }

        /// <summary>Changes the history: a name, a favourite, a removal.</summary>
        public void Change(Action<History> change)
        {
            lock (_gate) _changes.Enqueue(change);
            _wake.Set();
        }

        /// <summary>Remembers the mode to put back, for the guard: a second copy that acts if this one is killed.</summary>
        private void NoteUse(PowerMode? mode)
        {
            if (mode == null)
            {
                File.Delete(Installer.InUse);
                return;
            }
            File.WriteAllText(Installer.InUse, mode.ToString());
            if (_guarded) return;
            _guarded = true;
            Process.Start(new ProcessStartInfo(Installer.CurrentExe, "--guard " + Process.GetCurrentProcess().Id) { UseShellExecute = false })?.Dispose();
        }

        /// <summary>The guard: waits for the end of the program, and puts the factory fans back if it could not do it.</summary>
        public static void Guard(int process)
        {
            try { using (var other = Process.GetProcessById(process)) other.WaitForExit(); }
            catch (ArgumentException) { } // already gone
            if (!File.Exists(Installer.InUse) || !Enum.TryParse(File.ReadAllText(Installer.InUse), out PowerMode mode)) return;
            using (var firmware = new Firmware()) TargetControl.PutBack(firmware, mode, PluggedIn);
            new GpuMeter(Installer.CardLimit).Dispose();
            File.Delete(Installer.InUse);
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
                Quietly(new CpuCap(Installer.CapBackup).Restore);
                int? highest = meter.ReadHighestMhz();
                meter.Rest();
                var history = new History(Path.Combine(Installer.Folder, "historique.txt"));
                var card = new SharedCard(meter);
                var control = new TargetControl(_file, Path.Combine(Installer.Folder, "Jeux"), history, clock, card.ForTarget, games, NoteUse, () => DateTime.UtcNow);
                var limiter = new FpsLimiter(new NvidiaFrameLimit(), card.ForFps, Installer.FpsLimit, games.IsOpen, () => DateTime.UtcNow);
                var opened = DateTime.UtcNow;
                string lastGame = null;
                var running = new string[0];
                var looked = DateTime.MinValue;
                while (!_stop)
                {
                    var status = new Status { PluggedIn = PluggedIn, GpuHighestMhz = highest };
                    PowerMode mode;
                    Target? target;
                    bool edited;
                    bool? optimise;
                    DateTime? reuse;
                    bool unmark;
                    (bool On, int Fps)? limit;
                    Action<History>[] changes;
                    lock (_gate)
                    {
                        mode = _mode;
                        target = _target;
                        edited = _edited;
                        optimise = _optimise;
                        reuse = _reuse;
                        unmark = _unmark;
                        _unmark = false;
                        limit = _limit;
                        _limit = null;
                        changes = _changes.ToArray();
                        _mode = PowerMode.Unknown;
                        _target = null;
                        _optimise = null;
                        _reuse = null;
                        _changes.Clear();
                    }
                    string what = mode != PowerMode.Unknown ? "Mode " + mode.Name() + " non appliqué" : target.HasValue || reuse.HasValue ? "Perso non appliqué" : null;
                    foreach (var change in changes) Quietly(() => change(history));
                    if (!limiter.Status.Available && (DateTime.UtcNow - opened).TotalSeconds > 30)
                    {
                        opened = DateTime.UtcNow;
                        limiter.Open();
                    }
                    if (limit.HasValue)
                    {
                        try { limiter.Set(limit.Value.On, limit.Value.Fps); }
                        catch (Exception ex) { Report("Limite de FPS non appliquée", ex.Message); }
                    }
                    try
                    {
                        if (firmware == null) firmware = new Firmware();
                        if (!recovered)
                        {
                            recovered = true;
                            what = what ?? (_file.State == TargetState.Off ? null : "Perso non appliqué");
                            Report("Perso est désactivé", control.Recover(firmware, status.PluggedIn));
                        }
                        if (mode != PowerMode.Unknown)
                        {
                            if (control.Active) control.Stop(firmware, status.PluggedIn);
                            firmware.ChangeMode(mode);
                        }
                        else if (target.HasValue || reuse.HasValue)
                        {
                            if (!status.PluggedIn) throw new InvalidOperationException("Branche d'abord le PC sur secteur.");
                            if (reuse.HasValue) control.Reuse(firmware, reuse.Value);
                            else control.Start(firmware, target.Value, edited);
                        }
                        if (unmark) control.Unmark();
                        if (optimise == true) control.Optimise();
                        if (optimise == false) control.StopOptimising();
                        if (control.Active) what = "Perso est désactivé";
                        Read(firmware, status);
                        if (control.Active)
                        {
                            Report(what, control.Step(firmware, status, status.PluggedIn));
                            status.Mode = firmware.ReadMode(); // Step may have changed it
                            string answer = control.Finished;
                            control.Finished = null;
                            if (answer != null) Post(() => Optimised?.Invoke(answer));
                        }
                        status.Target = control.Describe(status);
                    }
                    catch (Exception ex)
                    {
                        // A refused change says nothing about the readings; the next ones tell whether the PC still answers.
                        if (what == null) status.Error = ex.Message;
                        else Report(what, ex.Message);
                        if (control.Active) Quietly(() => control.Stop(firmware, status.PluggedIn));
                        firmware?.Dispose(); // look for it again next time, for example after sleep
                        firmware = null;
                        if (status.Error == null)
                        {
                            Thread.Sleep(200);
                            continue;
                        }
                    }
                    Quietly(() =>
                    {
                        limiter.Lift(control.Learning);
                        var game = control.Game;
                        if (!control.Active) // nobody else reads the FPS
                        {
                            if (limiter.Watches) game = games.Read();
                            else games.Rest();
                        }
                        limiter.Add(game);
                        if (!control.Active) meter.Rest();
                    });
                    status.Limit = limiter.Status;
                    status.History = history.Entries;
                    if (status.Target?.Game != null && status.Target.Fps >= 5) lastGame = status.Target.Game;
                    if ((DateTime.UtcNow - looked).TotalSeconds > 4)
                    {
                        looked = DateTime.UtcNow;
                        Quietly(() => running = history.Running(lastGame, games.IsOpen));
                    }
                    status.Running = running;
                    Post(() => Updated?.Invoke(status));
                    _wake.WaitOne(control.Active || limiter.Follows ? TargetPeriodMs : PeriodMs);
                }
                Quietly(() => control.Suspend(firmware, PluggedIn));
                Quietly(limiter.Close);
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
            catch (Exception) { } // nothing more can be done now; the rest is put back at the next start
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
