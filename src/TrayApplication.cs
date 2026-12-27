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
        private readonly MessageWindow _messages = new MessageWindow();
        private readonly Monitor _monitor;

        public TrayApplication()
        {
            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            _window = new SwitchForm(scale); // also installs the WinForms synchronization context
            _window.ModeRequested += Select;
            _bold = new Font(_menu.Font, FontStyle.Bold);

            foreach (var mode in PowerModes.All)
            {
                var item = new ToolStripMenuItem(mode.Name(), LetterIcon.CreateBitmap(mode.Color(), _menu.ImageScalingSize.Width), (s, e) => Select(mode));
                _modeItems[mode] = item;
                _menu.Items.Add(item);
            }
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_temperatures);
            _menu.Items.Add("Ouvrir la fenêtre", null, (s, e) => _window.BringUp());

            Updater.CleanUp();
            _tray = new NotifyIcon { ContextMenuStrip = _menu, Text = "LenovoPowerSwitch" };
            _updates = new UpdateMenu(_tray, "LenovoPowerSwitch", Updater.Current, FindUpdate, () => true);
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
            _monitor.ChangeFailed += (mode, reason) =>
                _updates.Notify("Mode " + mode.Name() + " non appliqué", reason, ToolTipIcon.Warning);
            _monitor.Start();
        }

        private static AppUpdate FindUpdate()
        {
            var version = Updater.Check();
            return version == null ? null : new AppUpdate(version, () => Updater.Install(version)); // it closes this copy, then starts itself
        }

        private void Select(PowerMode mode) => _monitor.Request(mode);

        private void ShowIcon(PowerMode mode)
        {
            if (!_icons.TryGetValue(mode, out var icon))
                _icons[mode] = icon = LetterIcon.Create(mode.Color(), SystemInformation.SmallIconSize.Width);
            if (_tray.Icon != icon) _tray.Icon = _window.Icon = icon;
        }

        private void ShowStatus(Status status)
        {
            // Same rule as Lenovo Vantage: performance only on mains power.
            bool pluggedIn = SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Offline;
            ShowIcon(status.Mode);
            string temperatures = "CPU " + SwitchForm.Degrees(status.Cpu) + " · GPU " + SwitchForm.Degrees(status.Gpu);
            _tray.Text = "LenovoPowerSwitch : " + status.Mode.Name() + "\n" + temperatures; // 63 characters at most
            _temperatures.Text = temperatures;
            foreach (var pair in _modeItems)
            {
                bool available = pair.Key != PowerMode.Performance || pluggedIn;
                pair.Value.Text = pair.Key.Name() + (pair.Key == status.Mode ? " (actif)" : available ? "" : " (sur secteur uniquement)");
                pair.Value.Font = pair.Key == status.Mode ? _bold : _menu.Font;
                pair.Value.Enabled = status.Error == null && available;
            }
            _window.ShowStatus(status, pluggedIn);
        }

        private void Exit()
        {
            _tray.Visible = false;
            _window.Hide();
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
                _bold.Dispose();
                foreach (var icon in _icons.Values) icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
