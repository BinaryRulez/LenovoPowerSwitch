using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace LenovoPowerSwitch
{
    /// <summary>
    /// Without options: installs itself, or shows the window when it is the installed copy.
    /// --tray: the program itself (started by the scheduled task). --install, --uninstall: with administrator rights.
    /// --guard: puts the fans back if the program, whose process number follows, is killed. --quiet: no message box.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool quiet = args.Contains("--quiet"); // no message box
            string option = args.FirstOrDefault(a => a != "--quiet") ?? "";
            try
            {
                if (option == "")
                {
                    if (!Installer.IsInstalledCopy) option = "--install";
                    else
                    {
                        if (MessageWindow.AskToShow()) return 0;
                        if (Installer.StartTask()) return ShowWhenReady();
                        option = "--tray"; // the task was removed or disabled
                    }
                }
                if (!IsAdministrator())
                {
                    Process.Start(new ProcessStartInfo(Installer.CurrentExe, quiet ? option + " --quiet" : option) { UseShellExecute = true, Verb = "runas" })?.Dispose();
                    return 0;
                }
                switch (option)
                {
                    case "--install":
                        Installer.Install();
                        return ShowWhenReady();
                    case "--uninstall":
                        Installer.Uninstall();
                        if (!quiet) MessageBox.Show("LenovoPowerSwitch est désinstallé.", "LenovoPowerSwitch", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return 0;
                    case "--tray":
                        using (new Mutex(true, "LenovoPowerSwitch.Running", out bool first))
                        {
                            if (!first) return 0;
                            using (var application = new TrayApplication()) Application.Run(application);
                        }
                        return 0;
                    case "--guard":
                        Monitor.Guard(int.Parse(args.Last()));
                        return 0;
                    default:
                        throw new ArgumentException("Option inconnue : " + option);
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return 1; } // the user refused the administrator rights
            catch (Exception ex)
            {
                if (quiet) Console.Error.WriteLine(ex);
                else MessageBox.Show(ex.Message, "LenovoPowerSwitch", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        /// <summary>Waits for the copy that was just started, then opens its window.</summary>
        private static int ShowWhenReady()
        {
            for (int attempt = 0; attempt < 50; attempt++)
            {
                if (MessageWindow.AskToShow()) return 0;
                Thread.Sleep(200);
            }
            return 1;
        }

        private static bool IsAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }
}
