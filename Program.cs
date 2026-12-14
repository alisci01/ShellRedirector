using System.Management;
using System.Windows.Forms;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace ShellRedirector
{
    // The whole program is Windows-only (WMI + WinForms), so declare that up front and let the
    // compiler stop CA1416 from flagging every Windows-only API we call.
    [SupportedOSPlatform("windows")]
    internal static class ProcessExtensions
    {
        internal static List<Process> GetChildProcesses(this Process ParentProcess)
        {
            var Children = new List<Process>();

            // Query WMI for processes where the Parent is our process ID
            string Query = $"SELECT ProcessId FROM Win32_Process WHERE ParentProcessId = {ParentProcess.Id}";

            using (var Searcher = new ManagementObjectSearcher(Query))
            using (var Results = Searcher.Get())
            {
                foreach (ManagementObject MO in Results)
                {
                    int ChildPid = Convert.ToInt32(MO["ProcessId"]);
                    try
                    {
                        // Convert the PID back into a trackable .NET Process object
                        Children.Add(Process.GetProcessById(ChildPid));
                    }
                    catch (ArgumentException)
                    {
                        // The process might have exited between the query and this line
                    }
                }
            }
            return Children;
        }

        // Waits for the process to exit, then for any processes it spawned (for example, Steam's
        // updater), and so on down the tree, since a launcher process usually exits right away.
        internal static void WaitForExitAndChildren(this Process RootProcess)
        {
            List<Process> ProcessesToWaitForExit = new List<Process>() { RootProcess };

            while (ProcessesToWaitForExit.Count > 0)
            {
                var CurrentProcessToWait = ProcessesToWaitForExit[0];
                ProcessesToWaitForExit.RemoveAt(0);

                try
                {
                    CurrentProcessToWait.WaitForExit();
                    ProcessesToWaitForExit.AddRange(CurrentProcessToWait.GetChildProcesses());
                }
                catch (InvalidOperationException)
                {
                    // No process handle to wait on (can happen when UseShellExecute is true and the
                    // shell didn't hand us one), or the process vanished before we got to it.
                }
                finally
                {
                    if (CurrentProcessToWait != RootProcess)
                    {
                        CurrentProcessToWait.Dispose();
                    }
                }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    internal class Program
    {
        static void Main(string[] args)
        {
            string ShellRedirectorLocalAppPath = Path.Combine(Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "ShellRedirector");
            string ShellRedirectorSettignsPath = Path.Combine(ShellRedirectorLocalAppPath, "settings.json");

            // A settings.json that doesn't exist yet is how we know the user has never been through
            // setup, so nothing can match and every logon would go straight to explorer.
            bool bFirstRun = !Path.Exists(ShellRedirectorSettignsPath);

            Settings RedirectorSettings = SettingsUpgrader.Load(ShellRedirectorSettignsPath, out bool bUpgradedSettings);

            if (bFirstRun)
            {
                // Writing settings.json out is also what records that setup already happened, so a
                // run that never got to ask the user leaves the file absent and asks next time.
                bUpgradedSettings = SetupForConnectedMonitors(RedirectorSettings, ShellRedirectorSettignsPath);
            }

            // Query the Win32_PnPEntity class for all PnP devices
            string query = "SELECT * FROM Win32_PnPEntity";
            List<string> MatchedDeviceIDs = new List<string>();
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query))
            {
                foreach (ManagementObject device in searcher.Get())
                {
                    // Win32_PnPEntity also lists device nodes that aren't currently connected
                    // (phantom/ghost devices), plus disabled or failed devices, and those still have
                    // a DeviceID. Only act on devices that are actually there and healthy.
                    string Status = device["Status"] != null ? device["Status"].ToString() : "";
                    if (Status != "OK")
                    {
                        continue;
                    }

                    string DeviceID = device["DeviceID"] != null ? device["DeviceID"].ToString() : "";
                    if (!string.IsNullOrEmpty(DeviceID) && !MatchedDeviceIDs.Any(ExistingID => string.Equals(ExistingID, DeviceID, StringComparison.OrdinalIgnoreCase)))
                    {
                        MatchedDeviceIDs.Add(DeviceID);
                    }
                }
            }

            // Every entry whose device IDs intersect the connected healthy devices, in the order
            // they are defined in the settings file.
            List<SettingsEntry> MatchedEntries = SettingsUpgrader.FindEntriesForDeviceIDs(RedirectorSettings, MatchedDeviceIDs);

            // Nothing else in this run changes the settings, so the file is only written back out
            // when it came from an older version or when first-time setup just filled it in.
            if (bUpgradedSettings)
            {
                SettingsUpgrader.Save(ShellRedirectorLocalAppPath, ShellRedirectorSettignsPath, RedirectorSettings);
            }

            foreach (SettingsEntry MatchedEntry in MatchedEntries)
            {
                RunEntry(MatchedEntry);
            }

            ProcessStartInfo ExplorerStartInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true,
                CreateNoWindow = false
            };

            Process.Start(ExplorerStartInfo);
            Environment.Exit(0);
        }

        // First-time setup: asks whether the monitors connected right now should boot into Steam
        // Big Picture, and if the user agrees, adds them to the Steam Big Picture entry. The entry
        // matching in Main happens after this, so an accepted setup takes effect on this very run.
        // Returns true if the user was asked (either answer counts) and settings.json should be
        // written out to record that setup happened.
        static bool SetupForConnectedMonitors(Settings RedirectorSettings, string SettingsPath)
        {
            List<(string DeviceID, string Name)> Monitors;

            try
            {
                Monitors = GetConnectedMonitors();
            }
            catch (Exception)
            {
                // WMI can fail this early in a boot/logon. Never let setup hold up the shell, and
                // leave settings.json absent so the question gets asked on the next run.
                return false;
            }

            if (Monitors.Count == 0)
            {
                // Nothing to offer (a headless or RDP session reports no monitors). Settings stay
                // un-written so a later run, once a monitor is plugged in, can still offer setup.
                return false;
            }

            string MonitorList = string.Join("\n", Monitors.Select(Monitor =>
                string.IsNullOrEmpty(Monitor.Name) ? Monitor.DeviceID : $"{Monitor.Name} ({Monitor.DeviceID})"));

            // Show the same path the entry gets created with, so a wrong Steam location is at least
            // visible in the question instead of only in the file afterwards.
            string SteamCommand = SettingsUpgrader.GetSteamCommand();

            string Question = $"ShellRedirector has no settings yet, so nothing is redirected on logon.\n\n"
                + $"Monitors connected right now:\n\n{MonitorList}\n\n"
                + $"Set these monitors up to boot into Steam Big Picture mode?\n\n"
                + $"This runs:\n\"{SteamCommand}\" {SettingsUpgrader.SteamArguments}\n\n"
                + $"Choosing No leaves ShellRedirector with no entries, so it only starts the normal Windows shell. "
                + $"You can edit {SettingsPath} by hand at any time.";

            DialogResult Result = MessageBox.Show(Question, "ShellRedirector", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (Result != DialogResult.Yes)
            {
                // Declined: an entry-less settings.json is still the answer, and keeps this
                // first-time prompt from coming back on every logon.
                return true;
            }

            SettingsEntry SteamEntry = SettingsUpgrader.GetSteamEntry(RedirectorSettings);

            foreach ((string DeviceID, string Name) in Monitors)
            {
                if (!SteamEntry.MatchesDevice(DeviceID))
                {
                    SteamEntry.DeviceIDs.Add(DeviceID);
                }
            }

            return true;
        }

        // The monitors the user can actually see, as (device ID, display name) pairs. The same
        // phantom/disabled device caveat as the matching loop applies, so keep healthy monitors only.
        static List<(string DeviceID, string Name)> GetConnectedMonitors()
        {
            List<(string DeviceID, string Name)> Monitors = new List<(string DeviceID, string Name)>();

            using (ManagementObjectSearcher Searcher = new ManagementObjectSearcher("SELECT * FROM Win32_PnPEntity"))
            {
                foreach (ManagementObject Device in Searcher.Get())
                {
                    string PNPClass = Device["PNPClass"] != null ? Device["PNPClass"].ToString() : "";
                    string Status = Device["Status"] != null ? Device["Status"].ToString() : "";
                    string DeviceID = Device["DeviceID"] != null ? Device["DeviceID"].ToString() : "";

                    if (PNPClass != "Monitor" || Status != "OK" || string.IsNullOrEmpty(DeviceID))
                    {
                        continue;
                    }

                    if (!Monitors.Any(Monitor => string.Equals(Monitor.DeviceID, DeviceID, StringComparison.OrdinalIgnoreCase)))
                    {
                        string Name = Device["Name"] != null ? Device["Name"].ToString() : "";
                        Monitors.Add((DeviceID, Name));
                    }
                }
            }

            return Monitors;
        }

        // Launches the entry's command, waits for it and all of its child processes to exit,
        // then returns so the caller can start explorer.
        static void RunEntry(SettingsEntry Entry)
        {
            if (string.IsNullOrWhiteSpace(Entry.Command))
            {
                return;
            }

            ProcessStartInfo EntryStartInfo = new ProcessStartInfo
            {
                FileName = Entry.Command, // The application to run
                Arguments = Entry.Arguments, // Optional command-line arguments
                UseShellExecute = true,
                CreateNoWindow = false,
            };

            try
            {
                using (Process EntryProcess = Process.Start(EntryStartInfo))
                {
                    EntryProcess.WaitForExitAndChildren();
                }
            }
            catch (Exception e)
            {
                MessageBox.Show($"Failed to run {Entry.Command}: {e.Message}", "ShellRedirector", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
