using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Sideplay
{
    internal static class Check
    {
        [STAThread]
        static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Startup += async (s, e) =>
            {
                try
                {
                    await ReceiverTests.Run();
                    await Inspect();
                    app.Shutdown(0);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
            };
            return app.Run();
        }

        static async Task Inspect()
        {
            var window = Program.LoadWindow();
            using (var panel = new PanelController(window, false))
            {
                await panel.Scan();
                await panel.UpdateOutput();
                var phones = (ComboBox)window.FindName("Phones");
                Console.WriteLine($"Playback sources: {phones.Items.Count}");
                Console.WriteLine("Selected: " + (phones.SelectedItem as Windows.Devices.Enumeration.DeviceInformation)?.Name);
                Console.WriteLine("Windows output: " + ((TextBlock)window.FindName("Output")).Text);
                Console.WriteLine("Status: " + ((TextBlock)window.FindName("Status")).Text);
                if (((Button)window.FindName("Action")).IsEnabled != (phones.Items.Count > 0))
                    throw new Exception("Unexpected Connect button state.");
                var body = (FrameworkElement)window.Content;
                body.Measure(new Size(480, double.PositiveInfinity));
                int height = (int)Math.Ceiling(body.DesiredSize.Height);
                body.Arrange(new Rect(0, 0, 480, height));
                body.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.Background);
                var bitmap = new RenderTargetBitmap(480, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(body);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(@"obj\preview.png")) encoder.Save(file);
            }
        }
    }
}
