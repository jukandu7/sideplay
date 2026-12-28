using System;
using System.Windows;
using System.Windows.Interop;

namespace Sideplay
{
    internal static class PinTests
    {
        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Taskbar test failed: " + label);
        }

        internal static void Run()
        {
            const string files = @"C:\Program Files", x86 = @"C:\Program Files (x86)";
            string Id(string path) => TaskbarPin.Id(path, files, x86);
            Require(Id(@"D:\My Apps\Sideplay.exe") == @"D:\My Apps\Sideplay.exe", "a normal folder uses the path");
            Require(Id(files + @"\Sideplay\Sideplay.exe") == @"{6D809377-6AF0-444B-8957-A3773F02200E}\Sideplay\Sideplay.exe", "Program Files");
            Require(Id(x86 + @"\Sideplay.exe") == @"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Sideplay.exe", "Program Files (x86)");
            Require(Id(@"C:\Program Files Old\Sideplay.exe") == @"C:\Program Files Old\Sideplay.exe", "a similar folder name");
            Require(TaskbarPin.Id(@"C:\Sideplay.exe", "", null) == @"C:\Sideplay.exe", "missing folders");

            // Longer than the 128 characters that Windows documents for an app ID.
            CheckWindow(@"D:\My Apps\Sideplay.exe");
            CheckWindow(@"D:\" + new string('a', 200) + @"\Sideplay.exe");
            Console.WriteLine("Taskbar ID, tray hide and show, and cleanup passed.");
        }

        // A real but invisible window, kept off the taskbar.
        private static void CheckWindow(string path)
        {
            var window = new Window { ShowInTaskbar = false, ShowActivated = false, Opacity = 0, AllowsTransparency = true, WindowStyle = WindowStyle.None };
            TaskbarPin.Attach(window, path);
            var handle = IntPtr.Zero;
            window.SourceInitialized += (s, e) =>
            {
                handle = new WindowInteropHelper(window).Handle;
                Require(TaskbarPin.Read(handle, TaskbarPin.AppId) == path, "set before showing");
            };
            bool cleared = false;
            window.Closed += (s, e) => cleared = TaskbarPin.Read(handle, TaskbarPin.AppId) == null &&
                TaskbarPin.Read(handle, TaskbarPin.Command) == null && TaskbarPin.Read(handle, TaskbarPin.Icon) == null &&
                TaskbarPin.Read(handle, TaskbarPin.Name) == null;
            window.Show();
            window.Hide();
            window.Show();
            Require(new WindowInteropHelper(window).Handle == handle, "the tray keeps the same window");
            Require(TaskbarPin.Read(handle, TaskbarPin.AppId) == path, "the ID survives the tray");
            Require(TaskbarPin.Read(handle, TaskbarPin.Command) == "\"" + path + "\"" &&
                TaskbarPin.Read(handle, TaskbarPin.Icon) == path + ",0" &&
                TaskbarPin.Read(handle, TaskbarPin.Name) == "Sideplay", "pinning the window pins the exe");
            window.Close();
            Require(cleared, "cleared on close");
        }
    }
}
