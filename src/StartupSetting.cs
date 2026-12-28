using System;
using System.Reflection;
using Microsoft.Win32;

namespace Sideplay
{
    internal sealed class StartupSetting
    {
        internal const string TrayArgument = "--tray";
        private const string ValueName = "Sideplay";
        private readonly string keyPath;
        private readonly string approvedPath, command;

        public StartupSetting() : this(@"Software\Microsoft\Windows\CurrentVersion\Run", Assembly.GetExecutingAssembly().Location,
                                       @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run") { }

        internal StartupSetting(string keyPath, string executable, string approvedPath)
        {
            this.approvedPath = approvedPath;
            this.keyPath = keyPath;
            command = "\"" + executable + "\" " + TrayArgument;
        }

        // Task Manager and Windows Settings turn an entry off here. An odd first byte means off.
        private bool TurnedOff
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(approvedPath))
                    return key?.GetValue(ValueName) is byte[] state && state.Length > 0 && state[0] % 2 == 1;
            }
        }

        public bool Enabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(keyPath))
                    return string.Equals(key?.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase) && !TurnedOff;
            }
            set
            {
                if (value && command.Length > 260)
                    throw new InvalidOperationException("Move Sideplay to a shorter folder path and try again.");

                using (var key = value ? Registry.CurrentUser.CreateSubKey(keyPath)
                                       : Registry.CurrentUser.OpenSubKey(keyPath, writable: true))
                {
                    if (value)
                        key.SetValue(ValueName, command, RegistryValueKind.String);
                    else if (string.Equals(key?.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase))
                        key.DeleteValue(ValueName, throwOnMissingValue: false);
                }
                if (!value || !TurnedOff) return;
                using (var key = Registry.CurrentUser.OpenSubKey(approvedPath, writable: true))
                    key?.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
    }
}
