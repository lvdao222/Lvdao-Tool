using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WpfApp1;

public sealed record LvdaoUsbDevice(
    string InstanceId,
    string Description,
    string ClassName,
    string DriverName,
    string Status,
    bool IsAndroid,
    bool IsProblem);

public sealed record LvdaoDriverReport(
    string Summary,
    bool AndroidPresent,
    bool AndroidHealthy,
    IReadOnlyList<LvdaoUsbDevice> Devices,
    IReadOnlyList<string> DriverPackages);

public static class LvdaoDriverSetup
{
    public const string GoogleUsbDriverUrl = "https://dl.google.com/android/repository/usb_driver_r13-windows.zip";
    public const string OnePlusSupportUrl = "https://www.oneplus.com/support";

    private static readonly string[] AndroidIdHints =
    {
        "VID_22D9", "VID_05C6", "VID_18D1", "VID_2A70", "VID_0E8D",
        "VID_04E8", "VID_2717", "VID_12D1", "VID_1004"
    };

    public static string? FindBundledDriverInf()
    {
        foreach (var root in CandidateRoots())
        {
            var inf = Path.Combine(root, "drivers", "oneplus13", "android_winusb.inf");
            if (File.Exists(inf))
                return inf;
        }
        return null;
    }

    public static string EnsureBundledDriverDirectory()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LvdaoToolBox", "drivers", "oneplus13");
        Directory.CreateDirectory(root);
        return root;
    }

    public static IEnumerable<string> CandidateRoots()
    {
        yield return AppContext.BaseDirectory;
        yield return Directory.GetCurrentDirectory();

        var exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe))
            yield return Path.GetDirectoryName(exe)!;
    }

    public static async Task<LvdaoDriverReport> InspectAsync()
    {
        var devices = new List<LvdaoUsbDevice>();
        var output = await RunAsync("cmd.exe", "/c chcp 65001>nul & pnputil /enum-devices /connected");
        foreach (var block in SplitDeviceBlocks(output))
        {
            var instance = ReadField(block, "Instance ID");
            if (string.IsNullOrWhiteSpace(instance))
                continue;

            var description = ReadField(block, "Device Description");
            var className = ReadField(block, "Class Name");
            var driver = ReadField(block, "Driver Name");
            var status = ReadField(block, "Status");
            var combined = $"{instance} {description} {className} {driver}";
            var isAndroid = instance.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)
                            && AndroidIdHints.Any(h => combined.Contains(h, StringComparison.OrdinalIgnoreCase));
            if (!isAndroid)
                continue;

            var problem = status.Contains("Problem", StringComparison.OrdinalIgnoreCase)
                          || status.Contains("Unknown", StringComparison.OrdinalIgnoreCase);
            devices.Add(new LvdaoUsbDevice(instance, description, className, driver, status, true, problem));
        }

        var packages = await ListAndroidDriverPackagesAsync();
        var adb = await RunAsync("adb.exe", "devices");
        var adbOnline = Regex.IsMatch(adb, @"\bdevice\b\s*$", RegexOptions.Multiline);
        var androidPresent = devices.Count > 0;
        var healthy = adbOnline && devices.All(d => !d.IsProblem);

        var summary = healthy
            ? "ADB 在线，Android USB 驱动工作正常"
            : adbOnline
                ? "ADB 在线，但设备仍在使用通用 USB 驱动"
                : androidPresent
                    ? "检测到 Android 设备，但 ADB 不在线，可能需要装驱动"
                    : "没有检测到 Android USB 设备";

        return new LvdaoDriverReport(summary, androidPresent, healthy, devices, packages);
    }

    public static async Task<(bool Ok, string Log)> InstallAsync(string? infPath, bool includeSubdirs)
    {
        infPath ??= FindBundledDriverInf();
        if (string.IsNullOrWhiteSpace(infPath) || !File.Exists(infPath))
            return (false, "找不到随包驱动 android_winusb.inf。\r\n请先用“下载官方驱动”或“选择 INF”。");

        var workDir = Path.Combine(Path.GetTempPath(), "LvdaoDriver");
        if (Directory.Exists(workDir))
            Directory.Delete(workDir, true);
        Directory.CreateDirectory(workDir);

        var sourceDir = Path.GetDirectoryName(infPath)!;
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            var dest = Path.Combine(workDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, true);
        }

        var workInf = Path.Combine(workDir, Path.GetFileName(infPath));
        var args = new List<string> { "/add-driver", workInf, "/install" };
        if (includeSubdirs)
            args.Insert(2, "/subdirs");

        var log = new StringBuilder();
        log.AppendLine($"> pnputil {string.Join(" ", args.Select(Quote))}");
        var (code, output) = await RunWithCodeAsync("pnputil.exe", string.Join(" ", args.Select(Quote)));
        log.Append(output);
        if (code == 0)
        {
            await RunAsync("pnputil.exe", "/scan-devices");
            log.AppendLine("驱动已导入；已触发一次设备重新扫描。");
            return (true, log.ToString());
        }

        log.AppendLine($"pnputil 退出码 {code}。");
        if (IsAccessDenied(output))
            log.AppendLine("权限不足：安装驱动需要以管理员身份运行本工具。");
        return (false, log.ToString());
    }

    public static bool IsAccessDenied(string text) =>
        text.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
        || text.Contains("拒绝访问", StringComparison.Ordinal)
        || text.Contains("requires elevation", StringComparison.OrdinalIgnoreCase)
        || text.Contains("administrator privileges", StringComparison.OrdinalIgnoreCase)
        || text.Contains("0x5", StringComparison.OrdinalIgnoreCase);

    public static async Task<(bool Ok, string Log)> RestartAdbAsync()
    {
        var log = new StringBuilder();
        var (killCode, killOutput) = await RunWithCodeAsync("adb.exe", "kill-server");
        log.AppendLine($"> adb kill-server\r\n{killOutput}");
        await Task.Delay(300);
        var (startCode, startOutput) = await RunWithCodeAsync("adb.exe", "start-server");
        log.AppendLine($"> adb start-server\r\n{startOutput}");
        await Task.Delay(700);
        var devices = await RunAsync("adb.exe", "devices -l");
        log.AppendLine("> adb devices -l");
        log.Append(devices);
        return (killCode == 0 && startCode == 0, log.ToString());
    }

    public static async Task<(bool Ok, string Log)> ExportLocalDriverAsync(string destination)
    {
        Directory.CreateDirectory(destination);
        var repository = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "DriverStore", "FileRepository");
        if (!Directory.Exists(repository))
            return (false, "找不到 DriverStore。");

        var matches = Directory.EnumerateDirectories(repository, "android_winusb.inf_*")
            .Select(dir => new
            {
                Dir = dir,
                Inf = Path.Combine(dir, "android_winusb.inf"),
                Cat = Directory.EnumerateFiles(dir, "*.cat").FirstOrDefault()
            })
            .Where(x => File.Exists(x.Inf) && x.Cat != null)
            .OrderByDescending(x => new FileInfo(x.Inf).Length)
            .ToList();

        if (matches.Count == 0)
            return (false, "本机 DriverStore 里没有 Google android_winusb 驱动包。");

        var best = matches[0];
        File.Copy(best.Inf, Path.Combine(destination, "android_winusb.inf"), true);
        File.Copy(best.Cat!, Path.Combine(destination, Path.GetFileName(best.Cat!)), true);
        return (true, $"已导出：{best.Dir}");
    }

    private static async Task<IReadOnlyList<string>> ListAndroidDriverPackagesAsync()
    {
        var output = await RunAsync("cmd.exe", "/c chcp 65001>nul & pnputil /enum-drivers");
        var result = new List<string>();
        foreach (var block in output.Split("\r\n\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (!block.Contains("android_winusb.inf", StringComparison.OrdinalIgnoreCase))
                continue;
            var published = ReadField(block, "Published Name");
            var provider = ReadField(block, "Provider Name");
            if (!string.IsNullOrWhiteSpace(published))
                result.Add($"{published} · {provider}");
        }
        return result;
    }

    private static IEnumerable<string> SplitDeviceBlocks(string output) =>
        output.Replace("\r\n", "\n")
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries);

    private static string ReadField(string block, string name)
    {
        var match = Regex.Match(block, $@"^\s*{Regex.Escape(name)}\s*:\s*(.+)$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }

    private static async Task<string> RunAsync(string fileName, string arguments)
    {
        var (_, output) = await RunWithCodeAsync(fileName, arguments);
        return output;
    }

    private static async Task<(int Code, string Output)> RunWithCodeAsync(string fileName, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var process = Process.Start(psi);
            if (process == null)
                return (-1, $"无法启动 {fileName}");
            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, output + error);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static string Quote(string value) =>
        value.Contains(' ') ? $"\"{value}\"" : value;
}
