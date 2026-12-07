using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using WpfMessageBox = System.Windows.MessageBox;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace WpfApp1;

public partial class LvdaoWorkbenchWindow
{
    private bool _driverBusy;

    private async void RefreshDriverStatus_Click(object sender, RoutedEventArgs e) =>
        await RefreshDriverStatusAsync();

    private async Task RefreshDriverStatusAsync()
    {
        if (_driverBusy)
            return;
        _driverBusy = true;
        try
        {
            if (OverviewDriverStatusText != null)
                OverviewDriverStatusText.Text = "正在检查 USB 与驱动…";

            var report = await LvdaoDriverSetup.InspectAsync();
            var adb = LvdaoShell.FindTool("adb");

            if (OverviewDriverStatusText != null)
            {
                OverviewDriverStatusText.Text = report.Summary;
                OverviewDriverStatusText.Foreground = (System.Windows.Media.Brush)FindResource(
                    report.AndroidHealthy ? "LvdaoSuccessBrush" : "LvdaoTextSecondaryBrush");
            }

            if (OverviewDriverCountText != null)
            {
                var packages = report.DriverPackages.Count == 0
                    ? "未导入 Android 驱动包"
                    : $"已导入 {report.DriverPackages.Count} 个 Android 驱动包";
                OverviewDriverCountText.Text = $"{packages} · ADB {(adb == null ? "未找到" : "已就绪")}";
            }

            if (DriverDeviceList != null)
            {
                DriverDeviceList.ItemsSource = report.Devices;
                DriverEmptyHint.Visibility = report.Devices.Count == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (DriverSummaryText != null)
            {
                DriverSummaryText.Text = report.Summary;
                DriverSummaryText.Foreground = (System.Windows.Media.Brush)FindResource(
                    report.AndroidHealthy ? "LvdaoSuccessBrush" : "LvdaoTextSecondaryBrush");
            }

            if (DriverPackageList != null)
                DriverPackageList.ItemsSource = report.DriverPackages;

            if (DriverInfPathText != null)
            {
                var bundled = LvdaoDriverSetup.FindBundledDriverInf();
                DriverInfPathText.Text = bundled == null
                    ? "随包驱动未找到；可以下载官方驱动或用“选择 INF”。"
                    : $"随包驱动：{bundled}";
            }
        }
        finally
        {
            _driverBusy = false;
        }
    }

    private async void InstallDriverFromOverview_Click(object sender, RoutedEventArgs e)
    {
        SelectNavigation("driver");
        await InstallBundledDriverAsync();
    }

    private async void InstallBundledDriver_Click(object sender, RoutedEventArgs e) =>
        await InstallBundledDriverAsync();

    private async Task InstallBundledDriverAsync()
    {
        if (WpfMessageBox.Show(
                "将把随包的 Universal ADB 驱动导入系统，并尝试绑定到已连接的 Android 设备。\n\n" +
                "需要管理员权限；Windows 可能弹出驱动发布者确认。继续？",
                "安装 Android USB 驱动", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        await RunDriverInstallAsync(LvdaoDriverSetup.FindBundledDriverInf());
    }

    private async void InstallChosenDriver_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Filter = "驱动 INF|*.inf|所有文件|*.*",
            Title = "选择 Android 驱动的 INF"
        };
        if (dialog.ShowDialog() != true)
            return;

        await RunDriverInstallAsync(dialog.FileName);
    }

    private async Task RunDriverInstallAsync(string? inf)
    {
        if (DriverLogBox == null)
            return;

        DriverLogBox.Text = "正在导入驱动，请稍候…\r\n";
        DriverInstallButton.IsEnabled = false;
        try
        {
            var (ok, log) = await LvdaoDriverSetup.InstallAsync(inf, includeSubdirs: true);
            DriverLogBox.Text += log;
            if (!ok && LvdaoDriverSetup.IsAccessDenied(log))
            {
                var elevate = WpfMessageBox.Show(
                    "普通权限下 pnputil 无法安装驱动。要现在用管理员权限重新打开本工具吗？",
                    "需要管理员权限", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (elevate == MessageBoxResult.Yes)
                    RelaunchElevated();
                return;
            }

            await RefreshDriverStatusAsync();
        }
        finally
        {
            DriverInstallButton.IsEnabled = true;
        }
    }

    private void RelaunchElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"无法提权重启：{ex.Message}", "提权失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void DownloadDriver_Click(object sender, RoutedEventArgs e)
    {
        var target = LvdaoDriverSetup.EnsureBundledDriverDirectory();
        var zipPath = Path.Combine(target, "usb_driver_r13-windows.zip");
        DriverLogBox.Text = "正在从 Google 官方地址下载 USB 驱动…\r\n";
        try
        {
            using var http = new System.Net.Http.HttpClient();
            await using var stream = await http.GetStreamAsync(LvdaoDriverSetup.GoogleUsbDriverUrl);
            await using var file = File.Create(zipPath);
            await stream.CopyToAsync(file);

            var extractDir = Path.Combine(target, "google");
            if (Directory.Exists(extractDir))
                Directory.Delete(extractDir, true);
            System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, extractDir);

            var source = Path.Combine(extractDir, "usb_driver");
            if (!Directory.Exists(source))
                throw new InvalidOperationException("压缩包里没有 usb_driver 目录。");

            foreach (var filePath in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, filePath);
                var dest = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(filePath, dest, true);
            }

            DriverLogBox.Text += $"下载完成：{target}\r\n现在可以点“安装随包驱动”。";
            await RefreshDriverStatusAsync();
        }
        catch (Exception ex)
        {
            DriverLogBox.Text += $"下载失败：{ex.Message}\r\n也可以手动打开 Google 驱动页面。";
        }
    }

    private void OpenGoogleDriverPage_Click(object sender, RoutedEventArgs e) =>
        LvdaoShell.OpenPath("https://developer.android.com/studio/run/win-usb");

    private void OpenOnePlusSupport_Click(object sender, RoutedEventArgs e) =>
        LvdaoShell.OpenPath(LvdaoDriverSetup.OnePlusSupportUrl);

    private async void RestartAdb_Click(object sender, RoutedEventArgs e)
    {
        if (DriverLogBox == null)
            return;
        DriverLogBox.Text = "正在重启 ADB…\r\n";
        var (_, log) = await LvdaoDriverSetup.RestartAdbAsync();
        DriverLogBox.Text += log;
        await RefreshDriverStatusAsync();
    }

    private async void ExportLocalDriver_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择导出 Android 驱动的目录"
        };
        if (dialog.ShowDialog() != true)
            return;

        var (ok, log) = await LvdaoDriverSetup.ExportLocalDriverAsync(dialog.FolderName);
        DriverLogBox.Text = log;
        if (ok)
            WpfMessageBox.Show($"驱动已导出到：\n{dialog.FolderName}", "导出完成",
                MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
