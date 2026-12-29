using System;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Sideplay
{
    // Asks GitHub for the newest release number. Sends nothing about the user, the phone or this PC.
    // The download itself opens in the browser, so Sideplay never fetches or runs a program.
    internal sealed class Updates
    {
        internal const string Latest = "https://api.github.com/repos/jukandu7/sideplay/releases/latest";
        internal const string Download = "https://github.com/jukandu7/sideplay/releases/latest/download/Sideplay-Setup.exe";
        private readonly Func<Task<string>> read;
        private readonly Version current;

        internal Updates(Version current, Func<Task<string>> read = null)
        {
            this.current = current;
            this.read = read ?? Read;
        }

        // The newer version, or null when there is none or GitHub can't be reached.
        internal async Task<Version> Newer()
        {
            try
            {
                var latest = Parse(await read());
                return latest != null && latest > new Version(current.Major, current.Minor, current.Build) ? latest : null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Update check failed: " + ex.Message);
                return null;
            }
        }

        internal static Version Parse(string answer)
        {
            var match = Regex.Match(answer ?? "", "\"tag_name\"\\s*:\\s*\"v(\\d{1,5}\\.\\d{1,5}\\.\\d{1,5})\"");
            return match.Success ? new Version(match.Groups[1].Value) : null;
        }

        internal static async Task<string> Read()
        {
            // This kind of build starts with older encryption that GitHub refuses.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = WebRequest.CreateHttp(Latest);
            request.UserAgent = "Sideplay";
            request.Accept = "application/vnd.github+json";
            var answer = request.GetResponseAsync();
            // The timeout setting doesn't cover this kind of request.
            if (await Task.WhenAny(answer, Task.Delay(TimeSpan.FromSeconds(15))) != answer)
            {
                _ = answer.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                request.Abort();
                throw new TimeoutException();
            }
            using (var response = await answer)
            using (var reader = new StreamReader(response.GetResponseStream())) return await reader.ReadToEndAsync();
        }
    }
}
