using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using WpfMessageBox = System.Windows.MessageBox;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace WpfApp1
{
    public partial class LvdaoWorkbenchWindow
    {
        private const string RollbackFuseBuild = "16.0.3.501";

        private void BrowseRomInspect_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Title = "选择要体检的 ROM",
                Filter = "ROM|*.zip;*.ozip;*.ofp;*.bin;*.img|所有文件|*.*",
                InitialDirectory = Directory.Exists(_settings.FirmwareDirectory)
                    ? _settings.FirmwareDirectory
                    : _settings.ProjectRoot
            };
            if (dialog.ShowDialog() == true)
                RomInspectBox.Text = dialog.FileName;
        }

        private async void InspectRom_Click(object sender, RoutedEventArgs e) =>
            await InspectRomAsync(deep: false);

        private async void DeepVerifyRom_Click(object sender, RoutedEventArgs e) =>
            await InspectRomAsync(deep: true);

        private async Task InspectRomAsync(bool deep)
        {
            var path = RomInspectBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
            {
                RomVerdictText.Text = "先选一个 ROM 包或已解包目录。";
                return;
            }

            RomVerdictText.Text = deep ? "雫正在深度校验（大包会久一点）…" : "雫正在体检…";
            RomFindingsBox.Clear();
            var progress = new Progress<string>(p => RomVerdictText.Text = $"校验中 {p}");

            try
            {
                var report = await Task.Run(() => LvdaoRomInspector.Inspect(path, deep ? progress : null));
                var sb = new StringBuilder();
                foreach (var finding in report.Findings)
                    sb.AppendLine($"[{finding.Status}] {finding.Area}：{finding.Text}");

                RomFindingsBox.Text = sb.ToString();
                RomVerdictText.Text = report.Failed
                    ? "雫的结论：不建议刷 —— 有 FAIL 项"
                    : report.Findings.Any(f => f.Status == "warn")
                        ? "雫的结论：可以刷，但先看 WARN"
                        : "雫的结论：检查通过";
            }
            catch (Exception ex)
            {
                RomVerdictText.Text = "体检失败";
                RomFindingsBox.Text = ex.Message;
            }
        }

        private async void CheckAntiRollback_Click(object sender, RoutedEventArgs e)
        {
            var path = RomInspectBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(path))
            {
                RomVerdictText.Text = "先选一个 ROM 包。";
                return;
            }

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.SupportsAdb)
            {
                RomVerdictText.Text =
                    $"反回滚要系统 ADB；当前是 {LvdaoDeviceProbe.DescribeMode(device.Mode)}。";
                return;
            }

            try
            {
                var romReport = await Task.Run(() => LvdaoRomInspector.Inspect(path));
                var installed = device.Firmware;
                var romVersion = romReport.Version;
                var installedVersion = ExtractVersionName(installed);

                var sb = new StringBuilder();
                sb.AppendLine($"ROM：{romVersion}");
                sb.AppendLine($"已装：{installed}");

                if (string.IsNullOrWhiteSpace(romVersion) || string.IsNullOrWhiteSpace(installedVersion))
                {
                    RomVerdictText.Text = "读不出版本，判断不了";
                    RomFindingsBox.Text = sb.ToString();
                    return;
                }

                var compare = CompareVersion(installedVersion, romVersion);
                sb.AppendLine(compare > 0
                    ? "雫的结论：这是降级包 —— OnePlus 13 在 16.0.3.501 之后有硬件熔丝，降级会变砖。"
                    : compare == 0
                        ? "雫的结论：同版本，可以刷。"
                        : "雫的结论：升级包，可以刷。");
                if (installedVersion.StartsWith(RollbackFuseBuild, StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine("提醒：当前已在熔丝版本，绝对不要刷更旧的包。");

                RomFindingsBox.Text = sb.ToString();
                RomVerdictText.Text = compare > 0 ? "雫的结论：禁止降级" : "雫的结论：反回滚检查通过";
            }
            catch (Exception ex)
            {
                RomVerdictText.Text = "反回滚检查失败";
                RomFindingsBox.Text = ex.Message;
            }
        }

        private static string ExtractVersionName(string display)
        {
            var match = System.Text.RegularExpressions.Regex.Match(display, @"CPH2653_(\d+(?:\.\d+)+)");
            return match.Success ? match.Groups[1].Value : display;
        }

        private static int CompareVersion(string installed, string rom)
        {
            static int[] Parts(string text) => text.Split('.')
                .Select(p => int.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out var v) ? v : 0)
                .ToArray();

            var left = Parts(installed);
            var right = Parts(rom);
            for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
            {
                var a = i < left.Length ? left[i] : 0;
                var b = i < right.Length ? right[i] : 0;
                if (a != b)
                    return a.CompareTo(b);
            }
            return 0;
        }

        private void LoadDebloatList_Click(object sender, RoutedEventArgs e)
        {
            DebloatList.ItemsSource = LvdaoDebloat.CuratedList();
            DebloatCountText.Text = $"共 {LvdaoDebloat.CuratedList().Count} 项，可多选；滚轮或拖动右侧滚动条";
            RomVerdictText.Text = "精简清单载好了，可以多选。";
        }

        private async void RemoveDebloat_Click(object sender, RoutedEventArgs e)
        {
            var selected = DebloatList.SelectedItems.Cast<LvdaoDebloatPackage>().ToList();
            if (selected.Count == 0)
            {
                RomVerdictText.Text = "先在精简清单里多选几项。";
                return;
            }

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.SupportsAdb)
            {
                RomVerdictText.Text =
                    $"这个操作需要系统 ADB；当前是 {LvdaoDeviceProbe.DescribeMode(device.Mode)}。";
                return;
            }

            if (WpfMessageBox.Show($"要移除 {selected.Count} 个应用（仅当前用户，可恢复）吗？",
                    "可逆精简", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            var installed = await LvdaoAdb.ShellAsync(device.Serial, "pm list packages");
            var installedSet = installed.Output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim().Replace("package:", "", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var log = new StringBuilder();
            foreach (var item in selected)
            {
                if (!installedSet.Contains(item.Package))
                {
                    log.AppendLine($"跳过 {item.Package}（未安装）");
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(LvdaoDebloat.KeepReason(item.Package)))
                {
                    log.AppendLine($"拒绝 {item.Package}（系统必需）");
                    continue;
                }
                var result = await LvdaoAdb.ShellAsync(device.Serial,
                    $"pm uninstall -k --user 0 {item.Package}");
                var ok = result.Output.Contains("Success", StringComparison.OrdinalIgnoreCase);
                log.AppendLine(ok ? $"已移除 {item.Package}" : $"失败 {item.Package}：{result.Output.Trim()}");
                if (ok)
                    LvdaoDebloat.Remember(device.Serial, item.Package);
            }
            RomFindingsBox.Text = log.ToString();
            RomVerdictText.Text = "精简完成，可在“恢复全部”里还原。";
        }

        private async void RestoreDebloat_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.SupportsAdb)
            {
                RomVerdictText.Text =
                    $"这个操作需要系统 ADB；当前是 {LvdaoDeviceProbe.DescribeMode(device.Mode)}。";
                return;
            }

            var removed = LvdaoDebloat.RemovedByUs(device.Serial);
            if (removed.Count == 0)
            {
                RomVerdictText.Text = "本机没找到被移除应用的记录。";
                return;
            }

            var log = new StringBuilder();
            foreach (var package in removed)
            {
                var result = await LvdaoAdb.ShellAsync(device.Serial,
                    $"cmd package install-existing --user 0 {package}");
                var ok = result.Output.Contains("installed", StringComparison.OrdinalIgnoreCase)
                         || result.ExitCode == 0;
                log.AppendLine(ok ? $"已恢复 {package}" : $"失败 {package}：{result.Output.Trim()}");
                if (ok)
                    LvdaoDebloat.Forget(device.Serial, package);
            }
            RomFindingsBox.Text = log.ToString();
            RomVerdictText.Text = "恢复完成。";
        }

        private async void AssessRescue_Click(object sender, RoutedEventArgs e)
        {
            var sb = new StringBuilder();
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (device.Mode is "fastboot" or "fastbootd")
            {
                var userspace = device.Mode == "fastbootd";
                sb.AppendLine(userspace
                    ? "状态：手机在 FastbootD（Fastboot 用户空间），不是系统。"
                    : "状态：手机在 Bootloader（Fastboot），不是系统。");
                sb.AppendLine("下一步：");
                sb.AppendLine("1. 可以先重启到系统试试。");
                sb.AppendLine("2. 不行就重启到 recovery。");
                sb.AppendLine(userspace
                    ? "3. FastbootD 可以直接刷逻辑分区；物理分区请切回 Bootloader。"
                    : "3. 最稳的是刷回原厂 boot 或整包。");
            }
            else if (device.Mode == "sideload")
            {
                sb.AppendLine("状态：手机在 Recovery 的 Sideload 模式。");
                sb.AppendLine("下一步：");
                sb.AppendLine("1. 电脑端用 adb sideload 推完整 OTA 包。");
                sb.AppendLine("2. 推完自动回系统；不行再进 fastboot 刷 boot。");
            }
            else if (device.Mode == "recovery")
            {
                sb.AppendLine("状态：手机在 Recovery（ADB 可用），不是正常系统。");
                sb.AppendLine("下一步：");
                sb.AppendLine("1. 先重启到系统试试。");
                sb.AppendLine("2. 还卡就清缓存，再不行清数据。");
                sb.AppendLine("3. 最后再刷回原厂 boot 或整包。");
            }
            else if (device.SupportsAdb)
            {
                var boot = await LvdaoAdb.ShellAsync(device.Serial, "getprop sys.boot_completed");
                if (boot.Output.Trim() == "1")
                {
                    sb.AppendLine("状态：Android 正常运行，没有需要救援的。");
                    sb.AppendLine("建议：趁能开机先做一次完整分区备份。");
                }
                else
                {
                    sb.AppendLine("状态：ADB 能连上，但系统没启动完成（可能卡开机动画）。");
                    sb.AppendLine("下一步：");
                    sb.AppendLine("1. 先抓开机日志，看卡在哪一步。");
                    sb.AppendLine("2. 进 recovery 清缓存；不行再清数据。");
                    sb.AppendLine("3. 还不行就进 fastboot，刷回原厂 boot。");
                }
            }
            else
            {
                var fastboot = await LvdaoFastboot.FirstDeviceAsync();
                if (fastboot != null)
                {
                    var userspace = await LvdaoFastboot.IsUserspaceAsync(fastboot);
                    sb.AppendLine(userspace
                        ? "状态：手机在 FastbootD（Fastboot 用户空间）。"
                        : "状态：手机在 Bootloader（Fastboot）。");
                    sb.AppendLine("下一步：");
                    sb.AppendLine("1. 可以先重启到系统试试。");
                    sb.AppendLine("2. 不行就重启到 recovery。");
                    sb.AppendLine("3. 最稳的是刷回原厂 boot 或整包。");
                }
                else
                {
                    sb.AppendLine("状态：adb / fastboot 都没有响应。");
                    sb.AppendLine("排查顺序：");
                    sb.AppendLine("1. 换数据线和 USB 口（优先主板后置口）。");
                    sb.AppendLine("2. 长按 电源 + 音量上 约 10 秒强制重启。");
                    sb.AppendLine("3. 关机后长按 电源 + 音量下 进 fastboot。");
                    sb.AppendLine("4. 如果一直停在 9008（EDL），只能走官方售后授权刷机。");
                }
            }
            RescueBox.Text = sb.ToString();
        }

        private async void CaptureBootLogs_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.SupportsAdb)
            {
                RescueBox.Text =
                    $"当前是 {LvdaoDeviceProbe.DescribeMode(device.Mode)}，抓不到系统日志；先回系统或 Recovery。";
                return;
            }

            var dir = Path.Combine(_settings.OutputDirectory, "bootlogs");
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var sb = new StringBuilder();

            var jobs = new (string Name, string Command)[]
            {
                ("logcat.txt", "logcat -d -v threadtime"),
                ("dmesg.txt", "su -c dmesg"),
                ("last_kmsg.txt", "su -c cat /sys/fs/pstore/console-ramoops0"),
                ("props.txt", "getprop"),
                ("bootreason.txt", "getprop ro.boot.bootreason")
            };

            foreach (var (name, command) in jobs)
            {
                var path = Path.Combine(dir, $"{stamp}_{name}");
                var result = await LvdaoAdb.ShellAsync(device.Serial, command);
                await File.WriteAllTextAsync(path, result.Output);
                sb.AppendLine($"{name} · {LvdaoRomInspector.FormatSize(result.Output.Length)}");
            }

            RescueBox.Text = $"日志保存好了：{dir}\r\n\r\n{sb}";
        }

        private void AnalyzeBootLogs_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Title = "选择日志文件",
                Filter = "日志|*.txt;*.log|所有文件|*.*",
                InitialDirectory = Path.Combine(_settings.OutputDirectory, "bootlogs")
            };
            if (dialog.ShowDialog() != true)
                return;

            var text = File.ReadAllText(dialog.FileName);
            var findings = LvdaoBootLogAnalyzer.Analyze(text);
            if (findings.Count == 0)
            {
                RescueBox.Text = "没匹配到常见的致命错误。";
                return;
            }

            var sb = new StringBuilder();
            foreach (var finding in findings)
                sb.AppendLine($"[{finding.Severity}] {finding.Title}\r\n  {finding.Meaning}\r\n  证据：{finding.Evidence}\r\n");
            RescueBox.Text = sb.ToString();
        }
    }
}
