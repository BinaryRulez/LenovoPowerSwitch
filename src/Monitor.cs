using System;
using System.Diagnostics;
using System.Threading;

namespace LenovoPowerSwitch
{
    internal sealed class Status
    {
        public PowerMode Mode;
        public int? Cpu, Gpu;
        public string Error;
    }

    /// <summary>Talks to the firmware from its own thread, so that a slow answer never freezes the window.</summary>
    internal sealed class Monitor : IDisposable
    {
        private const int PeriodMs = 2000;

        private readonly SynchronizationContext _ui = SynchronizationContext.Current;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Thread _thread;
        private int _requested; // a PowerMode, 0 for none
        private volatile bool _stop;

        /// <summary>Raised on the UI thread after each reading.</summary>
        public event Action<Status> Updated;

        /// <summary>Raised on the UI thread when a change was not applied.</summary>
        public event Action<PowerMode, string> ChangeFailed;

        public Monitor()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Firmware" };
        }

        public void Start() => _thread.Start();

        public void Request(PowerMode mode)
        {
            Interlocked.Exchange(ref _requested, (int)mode);
            _wake.Set();
        }

        /// <summary>Reads again now.</summary>
        public void Refresh() => _wake.Set();

        private void Run()
        {
            Firmware firmware = null;
            while (!_stop)
            {
                var status = new Status();
                var wanted = (PowerMode)Interlocked.Exchange(ref _requested, 0);
                try
                {
                    if (firmware == null) firmware = new Firmware();
                    if (wanted != PowerMode.Unknown) Change(firmware, wanted);
                    // Read every time: the mode can also change with Fn+Q or Lenovo Vantage.
                    status.Mode = firmware.ReadMode();
                    status.Cpu = firmware.ReadCpuTemperature();
                    status.Gpu = firmware.ReadGpuTemperature();
                }
                catch (Exception ex)
                {
                    status.Error = ex.Message;
                    if (wanted != PowerMode.Unknown) Post(() => ChangeFailed?.Invoke(wanted, ex.Message));
                    firmware?.Dispose(); // look for it again next time, for example after sleep
                    firmware = null;
                }
                Post(() => Updated?.Invoke(status));
                _wake.WaitOne(PeriodMs);
            }
            firmware?.Dispose();
        }

        private void Change(Firmware firmware, PowerMode wanted)
        {
            firmware.WriteMode(wanted);
            var clock = Stopwatch.StartNew();
            while (firmware.ReadMode() != wanted)
            {
                if (clock.ElapsedMilliseconds > 1500)
                {
                    Post(() => ChangeFailed?.Invoke(wanted, "Le PC a gardé son mode actuel."));
                    return;
                }
                Thread.Sleep(100);
            }
        }

        private void Post(Action action) => _ui.Post(_ => { if (!_stop) action(); }, null);

        public void Dispose()
        {
            _stop = true;
            _wake.Set();
        }
    }
}
