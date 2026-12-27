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
        private readonly string command;

        public StartupSetting() : this(@"Software\Microsoft\Windows\CurrentVersion\Run",
                                       Assembly.GetExecutingAssembly().Location) { }

        internal StartupSetting(string keyPath, string executable)
        {
            this.keyPath = keyPath;
            command = "\"" + executable + "\" " + TrayArgument;
        }

        public bool Enabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(keyPath))
                    return string.Equals(key?.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase);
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
            }
        }
    }
}
