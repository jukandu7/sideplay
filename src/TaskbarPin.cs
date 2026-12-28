using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Sideplay
{
    // The call package gives Sideplay its own app ID, so Windows would show the window
    // beside a pinned Sideplay.exe. The window takes the ID of the exe itself instead.
    internal static class TaskbarPin
    {
        internal const int Command = 2, Icon = 3, Name = 4, AppId = 5;
        private static readonly Guid Group = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

        internal static void Attach(Window window) =>
            Attach(window, Assembly.GetExecutingAssembly().Location);

        internal static void Attach(Window window, string program)
        {
            var handle = IntPtr.Zero;
            // Before the window first shows. The values stay while it hides in the tray.
            window.SourceInitialized += (s, e) =>
            {
                handle = new WindowInteropHelper(window).Handle;
                // Pinning the open window should pin the exe too. The ID goes last.
                Write(handle, "\"" + program + "\"", program + ",0", "Sideplay", Id(program));
            };
            // Windows asks for these to be cleared before the window is gone.
            window.Closed += (s, e) => { if (handle != IntPtr.Zero) Write(handle, null, null, null, null); };
        }

        internal static string Id(string program) => Id(program,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

        // Windows uses the path of a plain exe as its ID, with a fixed code for Program Files.
        internal static string Id(string program, string programFiles, string programFilesX86) =>
            Shorten(program, programFiles, "{6D809377-6AF0-444B-8957-A3773F02200E}") ??
            Shorten(program, programFilesX86, "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}") ?? program;

        private static string Shorten(string program, string folder, string code) =>
            !string.IsNullOrEmpty(folder) && program.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)
                ? code + program.Substring(folder.Length) : null;

        private static void Write(IntPtr handle, string command, string icon, string name, string id)
        {
            try
            {
                var store = Open(handle);
                try
                {
                    Set(store, Command, command);
                    Set(store, Icon, icon);
                    Set(store, Name, name);
                    Set(store, AppId, id);
                }
                finally { Marshal.ReleaseComObject(store); }
            }
            catch (Exception ex) { Debug.WriteLine("Taskbar grouping unavailable: " + ex.Message); }
        }

        private static void Set(IPropertyStore store, int id, string text)
        {
            var key = new Key { Group = Group, Id = id };
            // Type 31 is text. Type 0 clears the value.
            var value = new Value { Type = (short)(text == null ? 0 : 31), Text = Marshal.StringToCoTaskMemUni(text) };
            try { store.SetValue(ref key, ref value); }
            finally { Marshal.FreeCoTaskMem(value.Text); }
        }

        internal static string Read(IntPtr handle, int id)
        {
            var store = Open(handle);
            try
            {
                var key = new Key { Group = Group, Id = id };
                store.GetValue(ref key, out var value);
                try { return value.Type == 31 ? Marshal.PtrToStringUni(value.Text) : null; }
                finally { PropVariantClear(ref value); }
            }
            finally { Marshal.ReleaseComObject(store); }
        }

        private static IPropertyStore Open(IntPtr handle)
        {
            var type = typeof(IPropertyStore).GUID;
            SHGetPropertyStoreForWindow(handle, ref type, out var store);
            return store;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct Key { public Guid Group; public int Id; }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct Value
        {
            [FieldOffset(0)] public short Type;
            [FieldOffset(8)] public IntPtr Text;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out int count);
            void GetAt(int index, out Key key);
            void GetValue(ref Key key, out Value value);
            void SetValue(ref Key key, ref Value value);
            void Commit();
        }

        [DllImport("shell32.dll", PreserveSig = false)]
        private static extern void SHGetPropertyStoreForWindow(IntPtr window, ref Guid type, out IPropertyStore store);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref Value value);
    }
}
