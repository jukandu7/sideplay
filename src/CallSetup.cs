using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Windows.Foundation.Metadata;
using Windows.Management.Deployment;

namespace Sideplay
{
    internal enum SetupState { Unsupported, Needed, Stuck, Ready }

    // Windows gives call access only to apps with a package identity. Setup installs a
    // small embedded package that points to this folder. Music never needs it.
    internal class CallSetup
    {
        internal const string InstallArgument = "--install-calls", PackagedArgument = "--packaged";
        internal const int WrongUser = 2;
        private const string Name = "Sideplay.Calls", File = "Sideplay.exe";
        private const string Publisher = "CN=Sideplay, OID.2.25.311729368913984317654407730594956997722=1";

        private static string Program => Assembly.GetExecutingAssembly().Location;
        private static string Folder => Path.GetDirectoryName(Program);

        // Stuck: installed for this folder, but Windows started Sideplay without it.
        internal static SetupState Resolve(bool supported, bool identity, string installed, string folder) =>
            !supported ? SetupState.Unsupported : identity ? SetupState.Ready :
            SameFolder(installed, folder) ? SetupState.Stuck : SetupState.Needed;

        internal static bool SameFolder(string a, string b) => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        internal static bool ShouldRelaunch(string[] args, SetupState state) =>
            state == SetupState.Stuck && !args.Contains(PackagedArgument);

        internal virtual SetupState Read()
        {
            try
            {
                if (HasIdentity()) return SetupState.Ready;
                bool supported = Supported();
                return Resolve(supported, false, supported ? InstalledFolder() : null, Folder);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Call setup unavailable: " + ex.Message);
                return SetupState.Needed;
            }
        }

        // Returns null when done, an empty string when the user said no, or a message.
        internal virtual async Task<string> Install()
        {
            if (!string.Equals(Path.GetFileName(Program), File, StringComparison.OrdinalIgnoreCase))
                return "Rename this file to Sideplay.exe, open it again and try once more.";
            int code;
            try
            {
                using (var user = WindowsIdentity.GetCurrent())
                using (var process = Process.Start(new ProcessStartInfo(Program, InstallArgument + " " + user.User.Value)
                    { UseShellExecute = true, Verb = "runas" }))
                {
                    await Task.Run(() => process.WaitForExit());
                    code = process.ExitCode;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return ""; }
            if (code == WrongUser)
                return "Calls can only be set up from an administrator account. Sign in to Windows with one and try again.";
            if (code != 0) return $"Windows couldn’t set up calls. (0x{code:X8})";
            return await Task.Run(() => Read()) == SetupState.Stuck ? null : "Windows didn’t link calls to this folder. Try again.";
        }

        // Runs in the short elevated process. Administrator rights end with it.
        internal static int InstallElevated(string expectedUser)
        {
            string folder = null;
            try
            {
                using (var user = WindowsIdentity.GetCurrent())
                    if (user.User.Value != expectedUser) return WrongUser;
                folder = Path.Combine(Path.GetTempPath(), "Sideplay-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string package = Path.Combine(folder, "Calls.msix");
                using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("Calls.msix"))
                using (var target = System.IO.File.Create(package)) source.CopyTo(target);
                // Nobody can replace the package while Windows reads it.
                using (new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Task.Run(() => Add(package)).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex) { return ex.HResult == 0 ? 1 : ex.HResult; }
            finally
            {
                try { if (folder != null) Directory.Delete(folder, true); }
                catch (Exception) { /* Windows cleans its temporary folder. */ }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task Add(string package)
        {
            // A package keeps its first folder, so moving Sideplay needs a fresh one.
            await RemoveAll();
            var options = new AddPackageOptions { AllowUnsigned = true, ExternalLocationUri = new Uri(Folder) };
            Verify(await new PackageManager().AddPackageByUriAsync(new Uri(package), options));
        }

        // Windows closes a running Sideplay that has this identity, so call this last.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static async Task RemoveAll()
        {
            var manager = new PackageManager();
            foreach (var package in manager.FindPackagesForUser("", Name, Publisher).ToArray())
                Verify(await manager.RemovePackageAsync(package.Id.FullName));
        }

        private static void Verify(DeploymentResult result)
        {
            if (result.ExtendedErrorCode != null) throw result.ExtendedErrorCode;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string InstalledFolder()
        {
            var package = new PackageManager().FindPackagesForUser("", Name, Publisher).FirstOrDefault();
            return string.IsNullOrEmpty(package?.EffectiveExternalPath) ? package?.UserExternalPath : package.EffectiveExternalPath;
        }

        // The folder that call setup points to, or null without call setup.
        internal static string PackageFolder() => Supported() ? InstalledFolder() : null;

        // Installing unsigned packages and reading calls both need Windows 11.
        private static bool Supported() =>
            ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 14) &&
            ApiInformation.IsApiContractPresent("Windows.ApplicationModel.Calls.CallsPhoneContract", 6);

        internal static bool HasIdentity()
        {
            int length = 256;
            var name = new StringBuilder(length);
            return GetCurrentPackageFullName(ref length, name) == 0 && name.ToString().StartsWith(Name + "_", StringComparison.Ordinal);
        }

        // Opens Sideplay through its package entry, which gives it the identity.
        internal static bool Relaunch(string[] args)
        {
            try
            {
                string family = Family();
                if (family == null) return false;
                AllowSetForegroundWindow(-1);
                string line = string.Join(" ", args.Where(a => a != PackagedArgument).Concat(new[] { PackagedArgument }));
                return ((IActivation)new Activation()).ActivateApplication(family + "!Sideplay", line, 2, out _) >= 0;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Call identity unavailable: " + ex.Message);
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Family() =>
            new PackageManager().FindPackagesForUser("", Name, Publisher).FirstOrDefault()?.Id.FamilyName;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFullName(ref int length, StringBuilder name);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int process);

        [ComImport, System.Runtime.InteropServices.Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
        private class Activation { }

        [ComImport, System.Runtime.InteropServices.Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivation
        {
            [PreserveSig]
            int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string app, [MarshalAs(UnmanagedType.LPWStr)] string arguments,
                                    int options, out uint process);
        }
    }
}
