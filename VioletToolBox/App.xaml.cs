using System.Configuration;
using System.Data;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Text;
using System.Threading;

namespace WpfApp1
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : System.Windows.Application
    {
        private const string SingleInstanceName = @"Local\LvdaoToolBox.SingleInstance";
        private static Mutex? _singleInstanceMutex;
        private static bool _ownsMutex;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        protected override void OnStartup(StartupEventArgs e)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

            _singleInstanceMutex = new Mutex(true, SingleInstanceName, out var createdNew);
            _ownsMutex = createdNew;
            if (!createdNew)
            {
                ActivateExistingInstance();
                Shutdown();
                return;
            }

            base.OnStartup(e);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_ownsMutex)
            {
                try
                {
                    _singleInstanceMutex?.ReleaseMutex();
                }
                catch
                {
                }
            }
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
            base.OnExit(e);
        }

        private static void ActivateExistingInstance()
        {
            var current = Process.GetCurrentProcess();
            for (var attempt = 0; attempt < 20; attempt++)
            {
                Process? existing = null;
                try
                {
                    existing = Process.GetProcessesByName(current.ProcessName)
                        .FirstOrDefault(p => p.Id != current.Id && p.MainWindowHandle != IntPtr.Zero);
                }
                catch
                {
                }

                if (existing != null)
                {
                    var handle = existing.MainWindowHandle;
                    ShowWindow(handle, 9);
                    SetForegroundWindow(handle);
                    return;
                }
                Thread.Sleep(100);
            }
        }
    }

}
