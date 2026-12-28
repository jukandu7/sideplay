using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace Sideplay
{
    // Remembers the last phone and whether it should be connected, so the next start can
    // pick up where this one ended. Saved as it changes, so a crash or power loss keeps it.
    internal sealed class LastSession
    {
        internal const string DefaultKey = @"Software\Sideplay";
        private readonly string path;
        internal string Phone { get; private set; }
        internal bool Connected { get; private set; }

        internal LastSession(string path = DefaultKey)
        {
            this.path = path;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(path))
                {
                    Phone = key?.GetValue("LastPhone") as string;
                    Connected = Phone != null && key.GetValue("Connected") is int value && value == 1;
                }
            }
            catch (Exception ex) { Debug.WriteLine("Last session unavailable: " + ex.Message); }
        }

        internal void Save(string phone, bool connected)
        {
            if (phone == null || (phone == Phone && connected == Connected)) return;
            Phone = phone;
            Connected = connected;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(path))
                {
                    key.SetValue("LastPhone", phone, RegistryValueKind.String);
                    key.SetValue("Connected", connected ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch (Exception ex) { Debug.WriteLine("Last session not saved: " + ex.Message); }
        }
    }
}
