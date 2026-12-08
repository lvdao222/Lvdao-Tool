using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using WpfMessageBox = System.Windows.MessageBox;

namespace WpfApp1;

public sealed record LvdaoDeviceField(string Label, string Value);

public sealed record LvdaoCheckRow(string Name, string State, string Detail, bool Passed);

public partial class LvdaoWorkbenchWindow
{
    private bool _deviceBusy;
    private readonly List<LvdaoCheckRow> _selfCheckRows = new();

    private async Task RefreshDeviceInfoAsync()
    {
        if (DeviceInfoList == null || _deviceBusy)
            return;
        _deviceBusy = true;
        try
        {
            DeviceInfoHint.Text = "雫正在读设备信息…";
            var fields = new List<LvdaoDeviceField>();
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                fields.Add(new LvdaoDeviceField("设备状态", "还没连上"));
                fields.Add(new LvdaoDeviceField("连接类型", LvdaoDeviceProbe.DescribeMode(device.Mode)));
                if (!string.IsNullOrWhiteSpace(device.Serial))
                    fields.Add(new LvdaoDeviceField("设备序列号", device.Serial));
                var hint = device.Mode switch
                {
                    "unauthorized" => "手机上点「允许 USB 调试」，再回来刷新",
                    "offline" => "设备离线了，换根线或重新插拔，再刷新 ADB",
                    "authorizing" => "正在授权，等几秒再刷新",
                    _ => "插好数据线；系统、Recovery、Fastboot 都可以识别"
                };
                fields.Add(new LvdaoDeviceField("提示", hint));
                DeviceInfoList.ItemsSource = fields;
                DeviceInfoHint.Text = device.Mode == "none"
                    ? "未检测到设备喵"
                    : $"{LvdaoDeviceProbe.DescribeMode(device.Mode)}，还没握手成功";
                return;
            }

            if (device.Mode is "fastboot" or "fastbootd" or "fastboot-unknown" or "sideload")
            {
                fields.Add(new LvdaoDeviceField("设备状态", "已连接"));
                fields.Add(new LvdaoDeviceField("连接类型", LvdaoDeviceProbe.DescribeMode(device.Mode)));
                fields.Add(new LvdaoDeviceField("设备序列号", device.Serial));
                fields.Add(new LvdaoDeviceField("设备型号", string.IsNullOrWhiteSpace(device.Model) ? "--" : device.Model));
                fields.Add(new LvdaoDeviceField("设备代号", string.IsNullOrWhiteSpace(device.Codename) ? "--" : device.Codename));
                fields.Add(new LvdaoDeviceField("当前槽位",
                    device.Slot is "a" or "b" ? $"{device.Slot.ToUpperInvariant()} 槽位"
                    : device.Slot.EndsWith("_a", StringComparison.OrdinalIgnoreCase) ? "A 槽位"
                    : device.Slot.EndsWith("_b", StringComparison.OrdinalIgnoreCase) ? "B 槽位"
                    : "--"));
                fields.Add(new LvdaoDeviceField("解锁状态", device.BootloaderState switch
                {
                    "unlocked" => "已解锁",
                    "locked" => "未解锁",
                    _ => "--"
                }));
                fields.Add(new LvdaoDeviceField("提示", device.FastbootInfoUnavailable
                    ? "Fastboot 已连接，但 getvar 超时；重插数据线，或重启到 Bootloader / FastbootD 再试"
                    : device.Mode == "sideload"
                        ? "Sideload 只能推包；型号和固件要回系统确认"
                        : "该模式读不到 Android 属性；回到系统后再看固件与 Root"));
                DeviceInfoList.ItemsSource = fields;
                DeviceInfoHint.Text = $"读到 {fields.Count} 项 · {LvdaoDeviceProbe.DescribeMode(device.Mode)} · {DateTime.Now:HH:mm:ss}";
                return;
            }

            var adb = LvdaoShell.FindTool("adb") ?? "adb";
            var serial = device.Serial;
            var props = await ReadPropsAsync(serial,
                "ro.product.model", "ro.product.name", "ro.product.board", "ro.product.device",
                "ro.build.version.release", "ro.build.version.sdk", "ro.build.display.id",
                "ro.build.version.incremental", "ro.boot.slot_suffix", "ro.boot.verifiedbootstate",
                "ro.boot.flash.locked", "ro.boot.unlocked", "ro.product.cpu.abi",
                "ro.board.platform", "ro.soc.manufacturer", "ro.soc.model");

            var kernel = (await LvdaoShell.RunAsync(adb, $"-s {serial} shell uname -r")).Trim();
            var procVersion = await LvdaoShell.RunAsync(adb, $"-s {serial} shell cat /proc/version");
            var buildDate = ExtractBuildDate(procVersion);
            var selinuxRaw = (await LvdaoShell.RunAsync(adb, $"-s {serial} shell getenforce")).Trim();
            var cpuInfo = await LvdaoShell.RunAsync(adb, $"-s {serial} shell cat /proc/cpuinfo");
            var abi = props.GetValueOrDefault("ro.product.cpu.abi", "");
            var soc = props.GetValueOrDefault("ro.soc.model", "");
            var platform = props.GetValueOrDefault("ro.board.platform", "");
            var unlocked = props.GetValueOrDefault("ro.boot.unlocked", "");
            var flashLocked = props.GetValueOrDefault("ro.boot.flash.locked", "");
            var slot = props.GetValueOrDefault("ro.boot.slot_suffix", "");

            var unlockText = unlocked == "1" ? "已解锁"
                : unlocked == "0" ? "未解锁"
                : flashLocked == "0" ? "已解锁"
                : flashLocked == "1" ? "未解锁"
                : "--";

            fields.Add(new LvdaoDeviceField("设备状态", "已连接"));
            fields.Add(new LvdaoDeviceField("连接类型", LvdaoDeviceProbe.DescribeMode(device.Mode)));
            fields.Add(new LvdaoDeviceField("设备序列号", serial));
            fields.Add(new LvdaoDeviceField("设备名称", props.GetValueOrDefault("ro.product.model", device.Model)));
            fields.Add(new LvdaoDeviceField("设备代号", props.GetValueOrDefault("ro.product.board", device.Codename)));
            fields.Add(new LvdaoDeviceField("产品名", props.GetValueOrDefault("ro.product.name", "--")));
            fields.Add(new LvdaoDeviceField("安卓版本", props.GetValueOrDefault("ro.build.version.release", device.AndroidVersion)));
            fields.Add(new LvdaoDeviceField("SDK", props.GetValueOrDefault("ro.build.version.sdk", "--")));
            fields.Add(new LvdaoDeviceField("A/B 分区", slot == "_a" ? "A 槽位" : slot == "_b" ? "B 槽位" : "--"));
            fields.Add(new LvdaoDeviceField("解锁状态", unlockText));
            fields.Add(new LvdaoDeviceField("SELinux", NormalizeSelinux(selinuxRaw)));
            fields.Add(new LvdaoDeviceField("版本信息", props.GetValueOrDefault("ro.build.display.id", device.Firmware)));
            fields.Add(new LvdaoDeviceField("增量版本", props.GetValueOrDefault("ro.build.version.incremental", "--")));
            fields.Add(new LvdaoDeviceField("内核版本", string.IsNullOrWhiteSpace(kernel) ? "--" : kernel));
            fields.Add(new LvdaoDeviceField("构建日期", string.IsNullOrWhiteSpace(buildDate) ? "--" : buildDate));
            fields.Add(new LvdaoDeviceField("CPU 厂家", CpuVendor(cpuInfo, props.GetValueOrDefault("ro.soc.manufacturer", ""))));
            fields.Add(new LvdaoDeviceField("CPU 代号", CpuCode(cpuInfo, platform, soc)));
            fields.Add(new LvdaoDeviceField("CPU 架构", string.IsNullOrWhiteSpace(abi) ? "--" : abi));
            fields.Add(new LvdaoDeviceField("操作系统", Environment.OSVersion.VersionString));

            DeviceInfoList.ItemsSource = fields;
            DeviceInfoHint.Text = $"读到 {fields.Count} 项 · {DateTime.Now:HH:mm:ss} · 点任意一行可复制";
        }
        catch (Exception ex)
        {
            DeviceInfoHint.Text = $"读取失败：{ex.Message}";
        }
        finally
        {
            _deviceBusy = false;
        }
    }

    private void DeviceInfoList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DeviceInfoList.SelectedItem is not LvdaoDeviceField field)
            return;
        try
        {
            System.Windows.Clipboard.SetText($"{field.Label}: {field.Value}");
            DeviceInfoHint.Text = $"已复制 {field.Label}";
        }
        catch
        {
        }
    }

    private void SaveDeviceInfo_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceInfoList.ItemsSource is not IEnumerable<LvdaoDeviceField> fields)
            return;

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FileName = $"CPH2653-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
        };
        if (dialog.ShowDialog() != true)
            return;

        var sb = new StringBuilder();
        foreach (var field in fields)
            sb.AppendLine($"{field.Label}: {field.Value}");
        File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
        DeviceInfoHint.Text = $"保存好了：{dialog.FileName}";
    }

    private async void RebootDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string target })
            return;

        var (label, adbArgs, fastbootArgs, warn) = target switch
        {
            "system" => ("重启到系统", "reboot", "reboot", ""),
            "fastboot" => ("重启到 Fastboot", "reboot bootloader", "reboot-bootloader", ""),
            "fastbootd" => ("重启到 FastbootD", "reboot fastboot", "reboot fastboot", ""),
            "recovery" => ("重启到 Recovery", "reboot recovery", "reboot recovery", ""),
            "edl" => ("重启到 9008 (EDL)", "reboot edl", "oem edl", "EDL 会直接进底层下载模式，屏幕会黑掉。"),
            "poweroff" => ("关机", "shell reboot -p", "", ""),
            "sideload" => ("重启到 Sideload", "reboot sideload", "", "Sideload 要 Recovery 支持，普通重启可能直接回系统。"),
            _ => ("重启", "reboot", "reboot", "")
        };

        if (!string.IsNullOrEmpty(warn) &&
            WpfMessageBox.Show($"{warn}\n\n继续执行“{label}”？", label,
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await RunRebootAsync(label, adbArgs, fastbootArgs);
    }

    private async Task RunRebootAsync(string label, string adbArgs, string fastbootArgs)
    {
        if (DeviceActionLog == null)
            return;

        DeviceActionLog.Text = $"雫正在执行：{label}…\r\n";
        var adb = LvdaoShell.FindTool("adb");
        if (adb == null)
        {
            DeviceActionLog.Text += "没找到 adb。先装驱动，或把 platform-tools 放进 PATH。\r\n";
            return;
        }

        var output = await LvdaoShell.RunAsync(adb, adbArgs);
        DeviceActionLog.Text += $"> adb {adbArgs}\r\n{output}".TrimEnd() + "\r\n";
        var failed = output.Contains("no devices", StringComparison.OrdinalIgnoreCase)
                     || output.Contains("not found", StringComparison.OrdinalIgnoreCase)
                     || output.Contains("error", StringComparison.OrdinalIgnoreCase);
        if (failed && !string.IsNullOrWhiteSpace(fastbootArgs))
        {
            var fastboot = LvdaoShell.FindTool("fastboot");
            if (fastboot != null)
            {
                await Task.Delay(2000);
                var fbOutput = await LvdaoShell.RunAsync(fastboot, fastbootArgs);
                DeviceActionLog.Text += $"> fastboot {fastbootArgs}\r\n{fbOutput}".TrimEnd() + "\r\n";
                failed = fbOutput.Contains("error", StringComparison.OrdinalIgnoreCase)
                         || fbOutput.Contains("not found", StringComparison.OrdinalIgnoreCase);
            }
        }

        DeviceActionLog.Text += failed
            ? "命令报错了，设备可能不在对应模式。\r\n"
            : $"{label} 指令已发送。\r\n";
        DeviceActionHint.Text = $"{label} · {DateTime.Now:HH:mm:ss}";
    }

    private async void RefreshDevice_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDeviceInfoAsync();
        await RefreshDriverStatusAsync();
        DeviceActionHint.Text = $"设备状态刷新好了 · {DateTime.Now:HH:mm:ss}";
    }

    private async void RunRebootCommand_Click(object sender, RoutedEventArgs e)
    {
        if (RebootCommandBox.SelectedItem is not System.Windows.Controls.ComboBoxItem item)
            return;
        var command = item.Tag?.ToString() ?? "reboot";
        var label = item.Content?.ToString() ?? command;
        await RunRawRebootCommandAsync(label, command);
    }

    private async void RunCustomReboot_Click(object sender, RoutedEventArgs e)
    {
        var command = CustomRebootBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(command))
        {
            DeviceActionHint.Text = "先在输入框写一条 adb shell 命令，比如 reboot edl";
            return;
        }
        await RunRawRebootCommandAsync(command, command);
    }

    private async Task RunRawRebootCommandAsync(string label, string command)
    {
        if (DeviceActionLog == null)
            return;
        var device = await LvdaoDeviceProbe.ProbeAsync();
        if (!device.IsOnline)
        {
            DeviceActionLog.Text = "没找到 ADB 设备，执行不了。\r\n";
            return;
        }

        var result = await LvdaoAdb.ShellAsync(device.Serial, command);
        DeviceActionLog.Text = $"> adb shell {command}\r\n{result.Output}".TrimEnd() + "\r\n";
        DeviceActionHint.Text = result.ExitCode == 0
            ? $"{label} 已发送 · {DateTime.Now:HH:mm:ss}"
            : $"{label} 失败，退出码 {result.ExitCode}";
    }

    private async void RunToolSelfCheck_Click(object sender, RoutedEventArgs e)
    {
        if (SelfCheckList == null)
            return;

        _selfCheckRows.Clear();
        SelfCheckList.ItemsSource = null;
        SelfCheckSummary.Text = "雫正在自检…";
        SelfCheckLog.Text = string.Empty;

        void Add(string name, string state, string detail, bool passed)
        {
            _selfCheckRows.Add(new LvdaoCheckRow(name, state, detail, passed));
            SelfCheckList.ItemsSource = null;
            SelfCheckList.ItemsSource = _selfCheckRows;
        }

        var adb = LvdaoShell.FindTool("adb");
        Add("adb", adb == null ? "缺失" : "可用", adb ?? "PATH 与常见目录都没找到 adb.exe", adb != null);

        var fastboot = LvdaoShell.FindTool("fastboot");
        Add("fastboot", fastboot == null ? "缺失" : "可用", fastboot ?? "没找到 fastboot.exe，救砖功能用不了", fastboot != null);

        var wsl = await ReadWslDistrosAsync();
        var distro = _settings.WslDistro;
        var wslOk = wsl.Contains(distro, StringComparison.OrdinalIgnoreCase);
        Add("WSL", wslOk ? "可用" : "异常",
            wslOk ? $"{distro} 已安装" : string.IsNullOrWhiteSpace(wsl) ? "wsl.exe 无输出" : wsl.Trim().Replace("\n", " "),
            wslOk);

        var buildScript = Path.Combine(_settings.BuildDirectory, "build.sh");
        if (!File.Exists(buildScript))
            buildScript = Path.Combine(_settings.ProjectRoot, "build.sh");
        Add("构建脚本", File.Exists(buildScript) ? "存在" : "缺失", buildScript, File.Exists(buildScript));

        var config = Path.Combine(_settings.BuildDirectory, "config.sh");
        Add("内核配置", File.Exists(config) ? "存在" : "缺失", config, File.Exists(config));

        var driver = LvdaoDriverSetup.FindBundledDriverInf();
        Add("随包驱动", driver == null ? "缺失" : "存在", driver ?? "drivers/oneplus13/android_winusb.inf 不存在", driver != null);

        var device = await LvdaoDeviceProbe.ProbeAsync();
        Add("ADB 设备", device.IsOnline ? "在线" : "还没连上",
            device.IsOnline ? $"{device.Model} · {device.Serial}" : "没找到已授权的设备", device.IsOnline);

        if (device.IsOnline)
        {
            var gate = LvdaoDeviceProbe.EvaluateGate(device, EffectiveOosVersion());
            Add("设备门禁", gate.Passed ? "通过" : "未通过", gate.Reason, gate.Passed);

            var root = await LvdaoAdb.ShellAsync(device.Serial, "su -c id");
            var rootOk = root.Output.Contains("uid=0", StringComparison.Ordinal);
            Add("Root", rootOk ? "可用" : "不可用", FirstLine(root.Output), rootOk);

            var boot = await LvdaoAdb.ShellAsync(device.Serial, "getprop ro.boot.verifiedbootstate");
            Add("AVB 状态", boot.Output.Trim(), "verifiedbootstate", true);
        }

        var ok = _selfCheckRows.Count(r => r.Passed);
        SelfCheckSummary.Text = $"自检完成喵：{ok}/{_selfCheckRows.Count} 项通过 · {DateTime.Now:HH:mm:ss}";
        SelfCheckLog.Text = string.Join("\r\n", _selfCheckRows.Select(r => $"[{(r.Passed ? "OK" : "!!")}] {r.Name}: {r.State} — {r.Detail}"));
    }

    private static async Task<Dictionary<string, string>> ReadPropsAsync(string serial, params string[] keys)
    {
        var adb = LvdaoShell.FindTool("adb") ?? "adb";
        var command = string.Join("; ", keys.Select(k => $"echo {k}=$(getprop {k})"));
        var output = await LvdaoShell.RunAsync(adb, $"-s {serial} shell \"{command}\"");
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in output.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = raw.IndexOf('=');
            if (index > 0)
                props[raw[..index].Trim()] = raw[(index + 1)..].Trim();
        }
        return props;
    }

    private static async Task<string> ReadWslDistrosAsync()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "wsl.exe",
                Arguments = "-l -q",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.Unicode
            };
            using var process = Process.Start(psi);
            if (process == null)
                return string.Empty;
            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return output + error;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ExtractBuildDate(string procVersion)
    {
        var match = System.Text.RegularExpressions.Regex.Match(procVersion, @"#\d+\s+SMP.*?(\w{3}\s+\w{3}\s+\d+\s+\d{2}:\d{2}:\d{2}\s+\w+\s+\d{4})");
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string NormalizeSelinux(string value) => value.Trim() switch
    {
        "Enforcing" => "严格模式",
        "Permissive" => "宽容模式",
        "Disabled" => "已关闭",
        var other when string.IsNullOrWhiteSpace(other) => "--",
        var other => other
    };

    private static string CpuVendor(string cpuInfo, string socManufacturer)
    {
        var text = $"{cpuInfo} {socManufacturer}";
        if (text.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase))
            return "高通骁龙";
        if (text.Contains("MediaTek", StringComparison.OrdinalIgnoreCase))
            return "联发科";
        if (text.Contains("Samsung", StringComparison.OrdinalIgnoreCase))
            return "三星";
        return string.IsNullOrWhiteSpace(socManufacturer) ? "--" : socManufacturer;
    }

    private static string CpuCode(string cpuInfo, string platform, string soc)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            $"{cpuInfo} {platform} {soc}", @"\b(SM\d{3,5}|MT\d{3,5})\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (match.Success)
            return match.Value.ToUpperInvariant();
        return string.IsNullOrWhiteSpace(platform) ? (string.IsNullOrWhiteSpace(soc) ? "--" : soc) : platform;
    }
}
