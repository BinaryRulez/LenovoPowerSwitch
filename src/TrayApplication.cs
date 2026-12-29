using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using BinaryRulez;

namespace LenovoPowerSwitch
{
    internal sealed class TrayApplication : ApplicationContext
    {
        private readonly Dictionary<PowerMode, Icon> _icons = new Dictionary<PowerMode, Icon>();
        private readonly Dictionary<PowerMode, ToolStripMenuItem> _modeItems = new Dictionary<PowerMode, ToolStripMenuItem>();
        private readonly ContextMenuStrip _menu = new ContextMenuStrip();
        private readonly ToolStripMenuItem _temperatures = new ToolStripMenuItem("…") { Enabled = false };
        private readonly Font _bold;
        private readonly NotifyIcon _tray;
        private readonly UpdateMenu _updates;
        private readonly SwitchForm _window;
        private readonly Overlay _overlay;
        private bool _learning;
        private readonly MessageWindow _messages = new MessageWindow();
        private readonly Monitor _monitor;

        public TrayApplication()
        {
            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            _window = new SwitchForm(scale); // also installs the WinForms synchronization context
            _overlay = new Overlay(scale);
            _window.ModeRequested += Select;
            _bold = new Font(_menu.Font, FontStyle.Bold);

            _window.TargetRequested += (target, edited) => _monitor.Request(target, edited);
            _window.OptimiseRequested += start => _monitor.Optimise(start);
            _window.ReuseRequested += date => _monitor.Reuse(date);
            _window.UnmarkRequested += () => _monitor.Unmark();
            _window.LimitRequested += (on, fps) => _monitor.Limit(on, fps);
            _window.HistoryChanged += change => _monitor.Change(change);
            foreach (var mode in PowerModes.Choices)
            {
                var item = new ToolStripMenuItem(mode.Name(), LetterIcon.CreateBitmap(mode.Color(), _menu.ImageScalingSize.Width), (s, e) => Select(mode));
                item.Visible = mode != PowerMode.Custom; // until the PC is known to allow it
                _modeItems[mode] = item;
                _menu.Items.Add(item);
            }
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_temperatures);
            _menu.Items.Add("Ouvrir la fenêtre", null, (s, e) => _window.BringUp());

            Updater.CleanUp();
            _tray = new NotifyIcon { ContextMenuStrip = _menu, Text = "LenovoPowerSwitch" };
            _updates = new UpdateMenu(_tray, "LenovoPowerSwitch", Updater.Current, FindUpdate, () => true)
            {
                Obstacle = () => _learning ? "« Optimiser » est en cours. Installe la mise à jour quand il aura terminé." : null,
            };
            _menu.Items.Add(new ToolStripSeparator());
            _updates.AddTo(_menu.Items);
            _menu.Items.Add("LenovoPowerSwitch " + Updater.Current + " sur GitHub", null, (s, e) =>
                // Through Explorer, so that the browser does not start with administrator rights.
                Process.Start("explorer.exe", Updater.Site)?.Dispose());
            _menu.Items.Add("Quitter", null, (s, e) => Exit());
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) _window.BringUp(); };
            ShowIcon(PowerMode.Unknown);
            _tray.Visible = true;

            _messages.ShowRequested += _window.BringUp;
            _messages.QuitRequested += Exit;

            _monitor = new Monitor();
            _monitor.Updated += ShowStatus;
            _monitor.Failed += (title, reason) => _updates.Notify(title, reason, ToolTipIcon.Warning);
            _monitor.Optimised += answer =>
            {
                _overlay.ShowResult(answer);
                _updates.Notify("Optimiser a terminé", answer, ToolTipIcon.Info);
            };
            _window.SetTarget(_monitor.Target);
            _window.SetOnlyRunning(_monitor.OnlyRunning);
            _window.OnlyRunningChanged += only => _monitor.ShowOnlyRunning(only);
            _monitor.Start();
        }

        private static AppUpdate FindUpdate()
        {
            var version = Updater.Check();
            return version == null ? null : new AppUpdate(version, () => Updater.Install(version)); // it closes this copy, then starts itself
        }

        private void Select(PowerMode mode)
        {
            if (mode == PowerMode.Custom) _monitor.Request(_window.Target, false);
            else _monitor.Request(mode);
        }

        private void ShowIcon(PowerMode mode)
        {
            if (!_icons.TryGetValue(mode, out var icon))
                _icons[mode] = icon = LetterIcon.Create(mode.Color(), SystemInformation.SmallIconSize.Width);
            if (_tray.Icon != icon) _tray.Icon = _window.Icon = icon;
        }

        private void ShowStatus(Status status)
        {
            _window.ShowStatus(status);
            _overlay.ShowStatus(status);
            _learning = status.Target?.Learning == true;
            ShowIcon(status.ShownMode);
            string temperatures = "CPU " + SwitchForm.Degrees(status.Cpu) + " · GPU " + SwitchForm.Degrees(status.Gpu);
            _tray.Text = status.ModeName + "\n" + temperatures + (status.Fan.HasValue ? "\n" + SwitchForm.Rpm(status.Fan.Value) : ""); // 63 characters at most
            _temperatures.Text = temperatures;
            foreach (var pair in _modeItems)
                // Same rule as Lenovo Vantage: performance only on mains power.
                ShowItem(pair.Value, pair.Key.Name(), pair.Key == status.ShownMode, status.Error == null && (pair.Key < PowerMode.Performance || status.PluggedIn));
            _modeItems[PowerMode.Custom].Visible = status.FanLadder != null;
        }

        private void ShowItem(ToolStripMenuItem item, string text, bool active, bool available)
        {
            item.Text = text + (active ? " (actif)" : available ? "" : " (sur secteur uniquement)");
            item.Font = active ? _bold : _menu.Font;
            item.Enabled = available;
        }

        private void Exit()
        {
            _tray.Visible = false;
            _window.Hide();
            _overlay.Hide();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _monitor.Dispose();
                _messages.Dispose();
                _tray.Dispose();
                _updates.Dispose();
                _menu.Dispose();
                _window.Dispose();
                _overlay.Dispose();
                _bold.Dispose();
                foreach (var icon in _icons.Values) icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
