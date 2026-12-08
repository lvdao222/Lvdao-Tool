using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Payload_Dumper_C_.Core;
using WpfMessageBox = System.Windows.MessageBox;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace WpfApp1
{
    public partial class LvdaoWorkbenchWindow
    {
        private static readonly HashSet<string> LogicalPartitionNames = new(
            new[]
            {
                "system", "odm", "vendor", "product", "system_ext", "system_dlkm",
                "vendor_dlkm", "odm_dlkm", "my_bigball", "my_carrier", "my_company",
                "my_engineering", "my_heytap", "my_manifest", "my_preload",
                "my_product", "my_region", "my_stock"
            },
            StringComparer.OrdinalIgnoreCase);

        private string? _selectedPartitionImage;

        private async Task RefreshVisualFlashGateAsync()
        {
            var target = await LvdaoVisualFlashProbe.ProbeAsync();
            VisualFlashGateText.Text = target.Passed
                ? $"门禁通过 · {target.Model} / {target.Codename} · {target.Mode} · 槽位 {target.CurrentSlot}"
                : $"门禁没过 · {target.Reason}";
            VisualFlashGateText.Foreground = target.Passed
                ? (System.Windows.Media.Brush)FindResource("LvdaoSuccessBrush")
                : (System.Windows.Media.Brush)FindResource("LvdaoDangerBrush");
        }

        private async void RefreshVisualFlash_Click(object sender, RoutedEventArgs e) =>
            await RefreshVisualFlashGateAsync();

        private async void LoadPartitionTable_Click(object sender, RoutedEventArgs e) =>
            await LoadPartitionTableAsync();

        private static string PartitionRole(string name, string currentSlot)
        {
            var slot = currentSlot.TrimStart('_').ToLowerInvariant();
            var baseName = System.Text.RegularExpressions.Regex.Replace(name, @"_(a|b)$", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var suffix = name.EndsWith("_a", StringComparison.OrdinalIgnoreCase) ? "a"
                : name.EndsWith("_b", StringComparison.OrdinalIgnoreCase) ? "b"
                : "";

            if (baseName is "userdata" or "metadata" or "misc" or "persist")
                return "数据 / 不要乱刷";
            if (baseName is "modemst1" or "modemst2" or "fsg" or "fsc" or "persist" or "oplus_sec")
                return "身份 / 校准，慎刷";
            if (LogicalPartitionNames.Contains(baseName))
                return "super 内逻辑分区";
            if (baseName is "boot" or "init_boot" or "vendor_boot" or "recovery" or "dtbo" or "vbmeta"
                or "vbmeta_system" or "vbmeta_vendor")
                return suffix.Length > 0
                    ? (suffix == slot ? "启动镜像 · 当前槽" : "启动镜像 · 另一槽")
                    : "启动镜像";
            if (suffix.Length > 0)
                return suffix == slot ? "当前槽" : "另一槽";
            return "共享分区";
        }

        private async Task LoadPartitionTableAsync()
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendPartitionLog("没找到 ADB 设备。");
                return;
            }

            var root = await LvdaoAdb.ShellAsync(device.Serial, "su -c id");
            if (!root.Output.Contains("uid=0", StringComparison.Ordinal))
            {
                AppendPartitionLog("Root 不可用，无法读取 /dev/block/by-name。");
                return;
            }

            const string command =
                "for f in /dev/block/by-name/*; do " +
                "n=${f##*/}; s=$(blockdev --getsize64 \"$f\" 2>/dev/null || echo 0); " +
                "echo \"$n|$f|$s\"; done";
            AppendPartitionLog("雫正在读设备分区表…");
            var result = await LvdaoAdb.ShellAsync(device.Serial, $"su -c '{command}'");
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
            {
                AppendPartitionLog(result.Output);
                AppendPartitionLog("分区表读取失败。");
                return;
            }

            _partitions.Clear();
            foreach (var raw in result.Output.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = raw.Trim().Split('|');
                if (parts.Length < 3)
                    continue;
                var name = parts[0].Trim();
                var path = parts[1].Trim();
                var size = long.TryParse(parts[2].Trim(), out var bytes) ? bytes : 0;
                if (string.IsNullOrWhiteSpace(name) || !path.StartsWith("/dev/block/", StringComparison.Ordinal))
                    continue;
                _partitions.Add(new LvdaoPartition
                {
                    Name = name,
                    BlockPath = path,
                    SizeBytes = size,
                    SizeText = FormatSize(bytes),
                    Role = PartitionRole(name, device.Slot)
                });
            }

            PartitionInfoText.Text = $"读到 {_partitions.Count} 个分区 · {device.Model} · {device.Serial}";
            AppendPartitionLog($"分区表读完了：{_partitions.Count} 项。");
        }

        private async void BackupSelectedPartition_Click(object sender, RoutedEventArgs e)
        {
            if (PartitionGrid.SelectedItem is not LvdaoPartition partition)
            {
                WpfMessageBox.Show("先在分区表里选一个分区。", "还没选分区", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendPartitionLog("未检测到 ADB 设备。");
                return;
            }

            var root = await LvdaoAdb.ShellAsync(device.Serial, "su -c id");
            if (!root.Output.Contains("uid=0", StringComparison.Ordinal))
            {
                AppendPartitionLog("Root 不可用，无法备份分区。");
                return;
            }

            if (WpfMessageBox.Show(
                    $"要读取 {partition.Name}\n{partition.BlockPath}\n\n备份成本地镜像吗？继续？",
                    "备份分区", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            var backupDir = Path.Combine(_settings.OutputDirectory, "partition-backup");
            Directory.CreateDirectory(backupDir);
            var output = Path.Combine(backupDir, $"{partition.Name}_{DateTime.Now:yyyyMMdd_HHmmss}.img");

            try
            {
                AppendPartitionLog($"雫开始备份 {partition.Name} -> {output}");
                var command = $"su -c 'dd if={partition.BlockPath} bs=4M'";
                var result = await LvdaoAdb.ExecOutToFileAsync(device.Serial, command, output, CancellationToken.None);
                if (result.ExitCode != 0)
                {
                    AppendPartitionLog(result.Error);
                    AppendPartitionLog($"备份失败，退出码 {result.ExitCode}。");
                    return;
                }

                var info = new FileInfo(output);
                var hash = await Task.Run(() => LvdaoHashing.Sha256(output));
                AppendPartitionLog($"备份完成：{info.FullName}");
                AppendPartitionLog($"大小：{FormatSize(info.Length)} · SHA256：{hash}");
                StatusText.Text = $"已备份 {partition.Name}";
            }
            catch (Exception ex)
            {
                AppendPartitionLog($"备份异常：{ex.Message}");
            }
        }

        private void BrowsePartitionImage_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Filter = "镜像文件|*.img;*.bin|所有文件|*.*",
                InitialDirectory = Directory.Exists(_settings.OutputDirectory)
                    ? _settings.OutputDirectory
                    : _settings.ProjectRoot
            };
            if (dialog.ShowDialog() == true)
            {
                _selectedPartitionImage = dialog.FileName;
                AppendPartitionLog($"选好镜像了：{dialog.FileName}");
            }
        }

        private async void HashImage_Click(object sender, RoutedEventArgs e)
        {
            var image = _selectedPartitionImage;
            if (string.IsNullOrWhiteSpace(image) || !File.Exists(image))
            {
                BrowsePartitionImage_Click(sender, e);
                image = _selectedPartitionImage;
            }
            if (string.IsNullOrWhiteSpace(image) || !File.Exists(image))
                return;

            AppendPartitionLog($"计算 SHA256：{image}");
            var hash = await Task.Run(() => LvdaoHashing.Sha256(image));
            AppendPartitionLog($"SHA256：{hash}");
        }

        private async void AnalyzeBootImage_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Title = "选择 boot / vendor_boot 镜像",
                Filter = "Boot 镜像 (*.img)|*.img|所有文件 (*.*)|*.*",
                InitialDirectory = Directory.Exists(_settings.OutputDirectory)
                    ? _settings.OutputDirectory
                    : _settings.ProjectRoot
            };
            if (dialog.ShowDialog() != true)
                return;

            await Task.Yield();
            try
            {
                var report = LvdaoBootImage.Analyze(dialog.FileName);
                AppendPartitionLog($"=== {Path.GetFileName(dialog.FileName)} ===");
                AppendPartitionLog($"类型：{report.Kind} · 头版本 {report.HeaderVersion} · 页大小 {report.PageSize}");
                AppendPartitionLog($"文件大小：{FormatSize(report.FileLength)}");
                AppendPartitionLog($"kernel：{FormatSize(report.KernelSize)} · ramdisk：{FormatSize(report.RamdiskSize)}" +
                                   (report.SecondSize > 0 ? $" · second：{FormatSize(report.SecondSize)}" : string.Empty));
                AppendPartitionLog($"系统版本：{report.OsVersion}");
                if (!string.IsNullOrWhiteSpace(report.CommandLine))
                    AppendPartitionLog($"cmdline：{report.CommandLine}");
                if (report.OriginalImageSize is { } original)
                    AppendPartitionLog($"AVB：原镜像 {FormatSize(original)} · 算法 {report.AvbAlgorithm}");
                else
                    AppendPartitionLog("AVB：未检测到 AVBf 页脚（可能是未签名或已剥离镜像）");
            }
            catch (Exception ex)
            {
                AppendPartitionLog($"分析失败：{ex.Message}");
            }
        }

        private async void FlashSelectedPartition_Click(object sender, RoutedEventArgs e)
        {
            if (PartitionGrid.SelectedItem is not LvdaoPartition partition)
            {
                WpfMessageBox.Show("请先在分区表里选择目标分区。", "未选择分区", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrWhiteSpace(_selectedPartitionImage) || !File.Exists(_selectedPartitionImage))
            {
                BrowsePartitionImage_Click(sender, e);
                if (string.IsNullOrWhiteSpace(_selectedPartitionImage) || !File.Exists(_selectedPartitionImage))
                    return;
            }

            if (WpfMessageBox.Show(
                    $"要写入的镜像：\n{_selectedPartitionImage}\n\n目标：{partition.Name}\n{partition.BlockPath}\n\n不会清 userdata。继续？",
                    "刷入分区", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            var needFastbootd = IsLogicalPartitionName(partition.Name);
            var target = await EnsureFastbootAsync(needFastbootd);
            if (target == null)
            {
                AppendPartitionLog("无法进入 Fastboot，已取消。");
                return;
            }

            if (!await LvdaoFastboot.PartitionExistsAsync(target.Serial, partition.Name))
            {
                AppendPartitionLog($"Fastboot 中不存在分区 {partition.Name}，已取消。");
                return;
            }

            AppendPartitionLog($"fastboot -s {target.Serial} flash {partition.Name} \"{_selectedPartitionImage}\"");
            var result = await LvdaoFastboot.RunAsync(
                target.Serial,
                new[] { "flash", partition.Name, _selectedPartitionImage },
                line => AppendPartitionLog(line),
                CancellationToken.None);
            AppendPartitionLog(result.Output);
            AppendPartitionLog(result.ExitCode == 0
                ? $"刷入完成：{partition.Name}"
                : $"刷入失败，退出码 {result.ExitCode}");
        }

        private void BrowseFlashSource_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Filter = "固件包|*.ofp;*.ozip;*.zip;*.bin;*.img|OFP|*.ofp;*.ozip|OTA ZIP|*.zip|payload.bin|*.bin|镜像|*.img|所有文件|*.*",
                InitialDirectory = Directory.Exists(_settings.ProjectRoot)
                    ? _settings.ProjectRoot
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            if (dialog.ShowDialog() == true)
            {
                FlashSourceBox.Text = dialog.FileName;
                VisualFlashTabs.SelectedIndex = 1;
            }
        }

        private void BrowseFlashFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = PickFolder("选择已解包散包目录", _settings.ProjectRoot);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                FlashSourceBox.Text = folder;
                VisualFlashTabs.SelectedIndex = 1;
            }
        }

        private string LocalFirmwareRoot =>
            string.IsNullOrWhiteSpace(_settings.FirmwareDirectory)
                ? Path.Combine(_settings.ProjectRoot, "firmware")
                : _settings.FirmwareDirectory;

        private void RescanLocalFirmware_Click(object sender, RoutedEventArgs e) =>
            LoadLocalFirmwareLibrary();

        private void LoadLocalFirmwareLibrary()
        {
            if (LocalFirmwareBox == null)
                return;

            LocalFirmwareBox.Items.Clear();
            if (!Directory.Exists(LocalFirmwareRoot))
            {
                LocalFirmwareBox.Items.Add(new ComboBoxItem
                {
                    Content = $"固件目录不存在：{LocalFirmwareRoot}（可在设置里改）",
                    IsEnabled = false
                });
                return;
            }

            var builds = Directory.EnumerateDirectories(LocalFirmwareRoot)
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var build in builds)
            {
                var images = Path.Combine(build, "images");
                var payload = Path.Combine(build, "payload.bin");
                string kind;
                string target;
                if (Directory.Exists(images))
                {
                    kind = "已解包";
                    target = images;
                }
                else if (HasLooseImages(build))
                {
                    kind = "已解包";
                    target = build;
                }
                else
                {
                    var extracted = FindLatestExtractedDir(build);
                    if (extracted != null)
                    {
                        kind = "已解包";
                        target = extracted;
                    }
                    else if (File.Exists(payload))
                    {
                        kind = "payload（未解包）";
                        target = payload;
                    }
                    else
                    {
                        kind = "目录";
                        target = build;
                    }
                }
                var item = new ComboBoxItem
                {
                    Content = $"{Path.GetFileName(build)} · {kind}",
                    Tag = target
                };
                LocalFirmwareBox.Items.Add(item);
            }

            if (LocalFirmwareBox.Items.Count == 0)
            {
                LocalFirmwareBox.Items.Add(new ComboBoxItem
                {
                    Content = "没有找到固件目录",
                    IsEnabled = false
                });
            }
        }

        private static bool HasLooseImages(string dir)
        {
            try
            {
                return Directory.EnumerateFiles(dir, "*.img", SearchOption.TopDirectoryOnly).Any();
            }
            catch
            {
                return false;
            }
        }

        private static string? FindLatestExtractedDir(string build)
        {
            try
            {
                return Directory.EnumerateDirectories(build)
                    .Where(HasLooseImages)
                    .OrderByDescending(path => new DirectoryInfo(path).LastWriteTime)
                    .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private static bool PathsEqual(string left, string right)
        {
            try
            {
                return string.Equals(
                    Path.GetFullPath(left).TrimEnd('\\'),
                    Path.GetFullPath(right).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsUnderRoot(string path, string root)
        {
            try
            {
                var full = Path.GetFullPath(path).TrimEnd('\\') + "\\";
                var rootFull = Path.GetFullPath(root).TrimEnd('\\') + "\\";
                return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void SelectLocalFirmware(string target)
        {
            if (LocalFirmwareBox == null)
                return;

            foreach (var item in LocalFirmwareBox.Items)
            {
                if (item is ComboBoxItem { Tag: string tag } &&
                    string.Equals(tag, target, StringComparison.OrdinalIgnoreCase))
                {
                    LocalFirmwareBox.SelectedItem = item;
                    break;
                }
            }
        }

        private void LocalFirmwareBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LocalFirmwareBox.SelectedItem is ComboBoxItem { Tag: string target } &&
                (Directory.Exists(target) || File.Exists(target)))
            {
                FlashSourceBox.Text = target;
                VisualFlashTabs.SelectedIndex = 1;
                _flashExtractDir = Directory.Exists(target) ? target : null;
                if (Directory.Exists(target))
                    FlashWorkDirBox.Text = target;
                if (ExtractFlashButton != null)
                    ExtractFlashButton.IsEnabled = !Directory.Exists(target);
                FlashPlanSummaryText.Text = "还没生成计划";
                AppendVisualFlashLog($"已选择本地固件：{target}");
            }
        }

        private void IdentifyFlashSource_Click(object sender, RoutedEventArgs e) =>
            IdentifyFlashSource();

        private void IdentifyFlashSource()
        {
            var source = FlashSourceBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(source) || (!File.Exists(source) && !Directory.Exists(source)))
            {
                AppendVisualFlashLog("先选 OFP、OTA ZIP、payload.bin、镜像或散包目录。");
                StatusText.Text = "没有固件来源";
                return;
            }

            VisualFlashTabs.SelectedIndex = 1;
            if (Directory.Exists(source))
            {
                var images = Directory.EnumerateFiles(source, "*.img", SearchOption.TopDirectoryOnly).ToList();
                _flashExtractDir = source;
                FlashWorkDirBox.Text = source;
                ExtractFlashButton.IsEnabled = false;
                AppendVisualFlashLog($"识别为散包目录：{source}");
                AppendVisualFlashLog($"目录里有 {images.Count} 个 .img；直接点“生成刷写计划”就行。");
                StatusText.Text = images.Count > 0 ? $"已识别散包目录 · {images.Count} 个镜像" : "目录里没有 .img";
                return;
            }

            _flashExtractDir = null;
            ExtractFlashButton.IsEnabled = true;
            var extension = Path.GetExtension(source).ToLowerInvariant();
            switch (extension)
            {
                case ".ofp":
                case ".ozip":
                    AppendVisualFlashLog($"识别为欧加 OFP/OZIP：{source}");
                    AppendVisualFlashLog("点“解包”才会真正解压。");
                    StatusText.Text = "已识别 OFP/OZIP";
                    break;
                case ".zip":
                    if (!ZipContainsPayload(source))
                    {
                        AppendVisualFlashLog("该 ZIP 里没有 payload.bin。卡刷包请走内核工坊，欧加线刷需要 OTA 全量包。");
                        StatusText.Text = "不是可线刷的 OTA 包";
                        ExtractFlashButton.IsEnabled = false;
                        return;
                    }
                    AppendVisualFlashLog($"识别为 OTA ZIP：{source}");
                    StatusText.Text = "已识别 OTA ZIP";
                    break;
                case ".bin":
                    AppendVisualFlashLog($"识别为 payload.bin：{source}");
                    StatusText.Text = "已识别 payload.bin";
                    break;
                case ".img":
                    AppendVisualFlashLog($"识别为单镜像：{source}");
                    StatusText.Text = "已识别单镜像";
                    break;
                default:
                    AppendVisualFlashLog($"不支持的固件格式：{extension}");
                    StatusText.Text = "不支持的固件格式";
                    ExtractFlashButton.IsEnabled = false;
                    break;
            }
        }

        private async void ExtractFlashSource_Click(object sender, RoutedEventArgs e) =>
            await ExtractFlashSourceAsync();

        private async Task ExtractFlashSourceAsync()
        {
            if (_visualFlashBusy)
            {
                AppendVisualFlashLog("已经有任务在跑了。");
                return;
            }

            var source = FlashSourceBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(source) || (!File.Exists(source) && !Directory.Exists(source)))
            {
                WpfMessageBox.Show("先选 OFP、OTA ZIP、payload.bin、镜像或散包目录。", "没有固件来源",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (Directory.Exists(source))
            {
                _flashExtractDir = source;
                ExtractFlashButton.IsEnabled = false;
                AppendVisualFlashLog("已经是散包目录，不用解包；直接点“生成刷写计划”就行。");
                StatusText.Text = "散包目录，无需解包";
                return;
            }

            _flashPrepareCts = new CancellationTokenSource();
            var ct = _flashPrepareCts.Token;
            SetVisualFlashBusy(true, "雫正在识别固件…");
            CancelPrepareButton.IsEnabled = true;
            VisualFlashTabs.SelectedIndex = 1;
            _flashPlan.Clear();

            try
            {
                var workRoot = FlashWorkDirBox.Text.Trim();
                var defaultWorkRoot = Path.Combine(Path.GetTempPath(), "LvdaoFlash");
                if (string.IsNullOrWhiteSpace(workRoot))
                {
                    workRoot = defaultWorkRoot;
                }
                else if (PathsEqual(workRoot, defaultWorkRoot))
                {
                    var sourceDir = File.Exists(source) ? Path.GetDirectoryName(source) : source;
                    if (!string.IsNullOrWhiteSpace(sourceDir) && IsUnderRoot(sourceDir!, LocalFirmwareRoot))
                        workRoot = sourceDir!;
                }
                Directory.CreateDirectory(workRoot);

                string extractDir;
                if (Directory.Exists(source))
                {
                    extractDir = source;
                    AppendVisualFlashLog($"使用散包目录：{extractDir}");
                }
                else
                {
                    extractDir = Path.Combine(workRoot, $"extract_{DateTime.Now:yyyyMMdd_HHmmss}");
                    Directory.CreateDirectory(extractDir);
                    var extension = Path.GetExtension(source).ToLowerInvariant();
                    switch (extension)
                    {
                        case ".ofp":
                        case ".ozip":
                            AppendVisualFlashLog($"识别为欧加 OFP：{source}");
                            await OppoOfpExtractor.ExtractAsync(
                                source,
                                extractDir,
                                new Progress<OfpExtractProgress>(p =>
                                {
                                    StatusText.Text = $"解包 OFP {p.Percent:0}% · {p.Message}";
                                    if (p.Percent >= 100 || p.Message.Contains("完成", StringComparison.Ordinal))
                                        AppendVisualFlashLog(p.Message);
                                }),
                                ct);
                            break;
                        case ".zip":
                            if (!ZipContainsPayload(source))
                                throw new InvalidDataException("该 ZIP 内没有 payload.bin。若是卡刷包，请直接使用内核工坊；欧加线刷需要 OTA 全量包。");
                            AppendVisualFlashLog($"识别为 OTA ZIP：{source}");
                            await ExtractPayloadAsync(source, extractDir, ct);
                            break;
                        case ".bin":
                            AppendVisualFlashLog($"识别为 payload.bin：{source}");
                            await ExtractPayloadAsync(source, extractDir, ct);
                            break;
                        case ".img":
                            var copy = Path.Combine(extractDir, Path.GetFileName(source));
                            File.Copy(source, copy, true);
                            AppendVisualFlashLog($"已复制单镜像：{copy}");
                            break;
                        default:
                            throw new InvalidDataException($"不支持的固件格式：{extension}");
                    }
                }

                _flashExtractDir = extractDir;
                await AutoMergeSuperAsync(extractDir, ct);
                FlashWorkDirBox.Text = extractDir;
                await BuildFlashPlanAsync(true);
                StatusText.Text = "固件准备好了";
                LoadLocalFirmwareLibrary();
                SelectLocalFirmware(extractDir);
            }
            catch (OperationCanceledException)
            {
                AppendVisualFlashLog("已取消解包。");
                StatusText.Text = "解包已取消";
            }
            catch (Exception ex)
            {
                AppendVisualFlashLog($"准备失败：{ex.Message}");
                StatusText.Text = "准备失败";
            }
            finally
            {
                CancelPrepareButton.IsEnabled = false;
                SetVisualFlashBusy(false, StatusText.Text);
                _flashPrepareCts?.Dispose();
                _flashPrepareCts = null;
            }
        }

        private async Task ExtractPayloadAsync(string source, string outDir, CancellationToken ct)
        {
            IRandomAccessReader? payloadReader = null;
            await using var sourceReader = await PayloadProcessing.OpenSourceAsync(source, ct);
            try
            {
                var (reader, payloadSize) = await PayloadProcessing.OpenPayloadReaderAsync(
                    sourceReader,
                    ct,
                    line => AppendVisualFlashLog(line),
                    new Progress<double>(p => StatusText.Text = $"准备 payload {p:0}%"),
                    eagerExtract: true);
                payloadReader = reader;
                AppendVisualFlashLog($"payload 大小：{FormatSize(payloadSize)}");

                var context = await PayloadProcessing.ReadManifestAsync(payloadReader, ct);
                var partitions = PayloadProcessing.GetPartitions(context);
                var names = partitions.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                AppendVisualFlashLog($"payload 包含 {partitions.Count} 个分区。");

                var progress = new Progress<(long DoneBytes, long TotalBytes)>(p =>
                {
                    var percent = p.TotalBytes > 0 ? p.DoneBytes * 100d / p.TotalBytes : 0;
                    StatusText.Text = $"解包分区 {percent:0}% · {FormatSize(p.DoneBytes)}/{FormatSize(p.TotalBytes)}";
                });

                await PayloadProcessing.ExtractPartitionsAsync(
                    context,
                    names,
                    outDir,
                    4,
                    line => AppendVisualFlashLog(line),
                    progress,
                    ct);
                AppendVisualFlashLog("payload 分区解包完成。");
            }
            finally
            {
                if (payloadReader != null && !ReferenceEquals(payloadReader, sourceReader))
                    await payloadReader.DisposeAsync();
            }
        }

        private async Task AutoMergeSuperAsync(string extractDir, CancellationToken ct)
        {
            string[] segments;
            try
            {
                segments = OfpSegmentedSuperMerger.FindSegments(extractDir).ToArray();
            }
            catch
            {
                return;
            }

            var superPath = Path.Combine(extractDir, "super.img");
            if (segments.Length < 2 || File.Exists(superPath))
                return;

            AppendVisualFlashLog($"检测到 {segments.Length} 个 super 分段，正在合并…");
            var progress = new Progress<OfpSuperMergeProgress>(p =>
            {
                StatusText.Text = $"合并 super {p.Percent:0}%";
                if (!string.IsNullOrWhiteSpace(p.Message))
                    AppendVisualFlashLog(p.Message!);
            });
            var result = await OfpSegmentedSuperMerger.MergeAsync(segments, superPath, progress, ct);
            AppendVisualFlashLog($"super 合并完成：{result.OutputPath} · {FormatSize(result.OutputLength)}");
        }

        private static bool ZipContainsPayload(string zipPath)
        {
            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                return archive.Entries.Any(e => e.FullName.EndsWith("payload.bin", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        private void CancelPrepare_Click(object sender, RoutedEventArgs e)
        {
            _flashPrepareCts?.Cancel();
            _visualFlashCts?.Cancel();
            AppendVisualFlashLog("已请求停止；正在写入的分区不会被强行中断。");
        }

        private void BrowseFlashWorkDir_Click(object sender, RoutedEventArgs e)
        {
            var folder = PickFolder("选择解包输出目录", FlashWorkDirBox.Text);
            if (!string.IsNullOrWhiteSpace(folder))
                FlashWorkDirBox.Text = folder;
        }

        private void OpenFlashWorkDir_Click(object sender, RoutedEventArgs e)
        {
            var path = FlashWorkDirBox.Text.Trim();
            if (Directory.Exists(path))
                LvdaoShell.OpenPath(path);
        }

        private async void BuildFlashPlan_Click(object sender, RoutedEventArgs e) =>
            await BuildFlashPlanAsync(true);

        private async Task BuildFlashPlanAsync(bool loadTable)
        {
            if (string.IsNullOrWhiteSpace(_flashExtractDir) || !Directory.Exists(_flashExtractDir))
            {
                AppendVisualFlashLog("先选固件并解包。");
                return;
            }

            if (loadTable && _partitions.Count == 0)
                await LoadPartitionTableAsync();

            _flashPlan.Clear();
            var images = Directory.EnumerateFiles(_flashExtractDir, "*.img", SearchOption.AllDirectories)
                .Where(path => !path.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
                .Where(path => !Path.GetFileName(path).Contains("empty", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (images.Count == 0)
            {
                AppendVisualFlashLog("目录里没有找到 .img 镜像。");
                FlashPlanSummaryText.Text = "没有可刷写镜像";
                return;
            }

            var hasSuper = images.Any(path =>
                Path.GetFileName(path).Equals("super.img", StringComparison.OrdinalIgnoreCase));
            var groups = images
                .GroupBy(path => NormalizeImageBase(Path.GetFileNameWithoutExtension(path)), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            var selectedSlot = GetSelectedSlotTag();
            var currentSlot = selectedSlot is "auto" or "both" ? await GetCurrentSlotAsync() : selectedSlot;
            var totalBytes = 0L;
            var skipped = 0;

            foreach (var group in groups)
            {
                var baseName = group.Key;
                if (baseName.StartsWith("super.", StringComparison.OrdinalIgnoreCase))
                {
                    skipped += group.Count();
                    continue;
                }

                if (hasSuper && LogicalPartitionNames.Contains(baseName))
                {
                    skipped += group.Count();
                    continue;
                }

                var image = group.OrderByDescending(path => new FileInfo(path).Length).First();
                if (group.Count() > 1)
                    AppendVisualFlashLog($"同名镜像 {baseName} 有 {group.Count()} 个，已选择最大的 {Path.GetFileName(image)}。");

                var explicitSlot = TryGetExplicitSlot(baseName, out var slotBase);
                var logical = LogicalPartitionNames.Contains(slotBase);
                var size = new FileInfo(image).Length;
                var targets = new List<string>();
                if (selectedSlot == "both" && !logical && !IsSuperImage(slotBase))
                {
                    targets.Add($"{slotBase}_a");
                    targets.Add($"{slotBase}_b");
                }
                else
                {
                    targets.Add(ResolveFlashTarget(slotBase, explicitSlot, logical, currentSlot));
                }

                foreach (var target in targets)
                {
                    var known = logical
                                || IsSuperImage(slotBase)
                                || _partitions.Count == 0
                                || _partitions.Any(p => p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
                    totalBytes += size;
                    _flashPlan.Add(new LvdaoFlashPlanItem
                    {
                        IsSelected = known,
                        Partition = slotBase,
                        Target = target,
                        FileName = Path.GetFileName(image),
                        ImagePath = image,
                        SizeText = FormatSize(size),
                        Status = known ? "待刷写" : "设备无此分区",
                        IsLogical = logical,
                        SlotAuto = selectedSlot == "auto",
                        ExplicitSlot = explicitSlot
                    });
                }
            }

            FlashPlanSummaryText.Text =
                $"{_flashPlan.Count} 项 · {FormatSize(totalBytes)} · 槽位 {currentSlot}" +
                (_flashPlan.Any(p => p.IsLogical) ? " · 需要 FastbootD" : "") +
                (skipped > 0 ? $" · 跳过 {skipped} 个分段/逻辑镜像" : "");
            AppendVisualFlashLog($"刷写计划：{_flashPlan.Count} 项，总大小 {FormatSize(totalBytes)}。");
            if (_flashPlan.Count == 0)
                AppendVisualFlashLog("没有能加入计划的分区。");
        }

        private static string NormalizeImageBase(string name)
        {
            var value = name.Trim();
            if (value.EndsWith("_a", StringComparison.OrdinalIgnoreCase) ||
                value.EndsWith("_b", StringComparison.OrdinalIgnoreCase))
                value = value[..^2];
            value = Regex.Replace(value, @"[-_]\d{8}[-_]\d{4,6}$", string.Empty);
            value = Regex.Replace(value, @"[-_]\d{10,14}$", string.Empty);
            return value;
        }

        private static bool TryGetExplicitSlot(string baseName, out string slotBase)
        {
            slotBase = NormalizeImageBase(baseName);
            var original = baseName.Trim();
            return original.EndsWith("_a", StringComparison.OrdinalIgnoreCase) ||
                   original.EndsWith("_b", StringComparison.OrdinalIgnoreCase);
        }

        private string ResolveFlashTarget(string baseName, bool explicitSlot, bool logical, string slot)
        {
            if (logical)
                return $"{baseName}_{slot}";
            if (IsSuperImage(baseName))
                return baseName;

            var slotted = $"{baseName}_{slot}";
            if (_partitions.Any(p => p.Name.Equals(slotted, StringComparison.OrdinalIgnoreCase)))
                return slotted;
            if (_partitions.Any(p => p.Name.Equals(baseName, StringComparison.OrdinalIgnoreCase)))
                return baseName;
            return slotted;
        }

        private static bool IsSuperImage(string baseName) =>
            baseName.Equals("super", StringComparison.OrdinalIgnoreCase) ||
            baseName.StartsWith("super_", StringComparison.OrdinalIgnoreCase);

        private static bool IsLogicalPartitionName(string partitionName)
        {
            var baseName = NormalizeImageBase(partitionName);
            return LogicalPartitionNames.Contains(baseName);
        }

        private string GetSelectedSlotTag()
        {
            if (FlashSlotBox.SelectedItem is ComboBoxItem item)
                return item.Tag?.ToString() ?? "auto";
            return "auto";
        }

        private async Task<string> GetCurrentSlotAsync()
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (device.IsOnline && !string.IsNullOrWhiteSpace(device.Slot))
                return device.Slot.TrimStart('_').ToLowerInvariant();

            var fastboot = await LvdaoFastboot.FirstDeviceAsync();
            if (fastboot != null)
            {
                var slot = await LvdaoFastboot.GetVarAsync(fastboot, "current-slot");
                if (slot is "a" or "b")
                    return slot;
            }
            return "a";
        }

        private void SelectAllFlashPlan_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _flashPlan)
                item.IsSelected = true;
        }

        private void SelectNoFlashPlan_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _flashPlan)
                item.IsSelected = false;
        }

        private async void StartVisualFlash_Click(object sender, RoutedEventArgs e) =>
            await StartVisualFlashAsync();

        private async Task StartVisualFlashAsync()
        {
            if (_visualFlashBusy)
            {
                AppendVisualFlashLog("已有任务在运行。");
                return;
            }

            var selected = _flashPlan.Where(p => p.IsSelected).ToList();
            if (selected.Count == 0)
            {
                WpfMessageBox.Show("刷写计划里一个分区都没勾。", "没有可刷项", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (FlashDryRunBox.IsChecked == true)
            {
                AppendVisualFlashLog("dry-run：只生成命令，不碰设备。");
                foreach (var item in selected)
                {
                    item.Status = "计划";
                    AppendVisualFlashLog($"fastboot flash {item.Target} \"{item.ImagePath}\"");
                }
                SetVisualFlashProgress(0, $"dry-run · {selected.Count} 项命令 · 不实际刷写");
                StatusText.Text = "dry-run 计划生成好了";
                return;
            }

            var gate = await LvdaoVisualFlashProbe.ProbeAsync();
            if (!gate.Passed)
            {
                WpfMessageBox.Show($"设备门禁没过：{gate.Reason}", "门禁不让刷", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var forceFastbootd = FlashForceFastbootdBox.IsChecked == true;
            var physicalCount = selected.Count(p => !p.IsLogical);
            if (forceFastbootd && physicalCount > 0)
            {
                if (WpfMessageBox.Show(
                        $"计划里有 {physicalCount} 个物理分区。\n" +
                        "FastbootD 通常只能写逻辑分区，强制进去后这些项可能失败。\n\n继续吗？",
                        "强制 FastbootD", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
            }

            if (WpfMessageBox.Show(
                    $"准备向 {gate.Model} 刷写 {selected.Count} 个分区：\n\n" +
                    string.Join("\n", selected.Take(12).Select(p => $"{p.Partition} -> {p.Target}")) +
                    (selected.Count > 12 ? $"\n…以及另外 {selected.Count - 12} 项" : "") +
                    (forceFastbootd ? "\n\n模式：强制 FastbootD" : "") +
                    "\n\n不会自动清除 userdata。继续？",
                    "欧加线刷确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            _visualFlashCts = new CancellationTokenSource();
            var ct = _visualFlashCts.Token;
            SetVisualFlashBusy(true, "雫正在准备 Fastboot…");
            SetVisualFlashProgress(0, $"准备中 · 0/{selected.Count}");
            var anyLogical = selected.Any(p => p.IsLogical);
            var needFastbootd = forceFastbootd || anyLogical;
            AppendVisualFlashLog(forceFastbootd
                ? "已勾选强制 FastbootD，正在确保设备进入 FastbootD…"
                : needFastbootd
                    ? "计划含逻辑分区，使用 FastbootD…"
                    : "计划全是物理分区，使用 Bootloader…");
            var target = await EnsureFastbootAsync(needFastbootd);
            if (target == null)
            {
                AppendVisualFlashLog("进不去需要的 Fastboot 模式，取消了。");
                SetVisualFlashBusy(false, "未进入 Fastboot");
                return;
            }

            var slot = GetSelectedSlotTag();
            if (slot == "auto")
                slot = target.CurrentSlot;
            foreach (var item in selected.Where(p => p.SlotAuto))
                item.Target = item.IsLogical ? $"{item.Partition}_{slot}" : ResolveFlashTarget(item.Partition, item.ExplicitSlot, false, slot);

            AppendVisualFlashLog($"目标设备：{target.Serial} · 模式 {(target.IsUserspace ? "FastbootD" : "Bootloader")} · 槽位 {slot}");
            foreach (var item in selected)
            {
                if (ct.IsCancellationRequested)
                    break;
                if (!await LvdaoFastboot.PartitionExistsAsync(target.Serial, item.Target))
                {
                    item.Status = "分区不存在";
                    AppendVisualFlashLog($"Fastboot 中不存在 {item.Target}，已停止。");
                    SetVisualFlashBusy(false, "刷写停下来了");
                    return;
                }
            }

            var failed = false;
            var completedCount = 0;
            var total = selected.Count;
            try
            {
                for (var i = 0; i < total; i++)
                {
                    var index = i;
                    var item = selected[index];
                    if (ct.IsCancellationRequested)
                    {
                        AppendVisualFlashLog("收到停止请求，剩下的分区不刷了。");
                        break;
                    }

                    item.Status = "刷写中";
                    StatusText.Text = $"正在刷写 {item.Target}…";
                    UpdateVisualFlashProgress(index, total, item.Target, "准备刷写", 0.02);
                    AppendVisualFlashLog($"fastboot -s {target.Serial} flash {item.Target} \"{item.ImagePath}\"");
                    var result = await LvdaoFastboot.RunAsync(
                        target.Serial,
                        new[] { "flash", item.Target, item.ImagePath },
                        line =>
                        {
                            AppendVisualFlashLog(line);
                            TrackVisualFlashOutput(index, total, item.Target, line);
                        },
                        CancellationToken.None);
                    if (result.ExitCode != 0)
                    {
                        item.Status = "失败";
                        failed = true;
                        AppendVisualFlashLog($"刷写 {item.Target} 失败，退出码 {result.ExitCode}。");
                        SetVisualFlashProgress(VisualFlashProgressBar.Value,
                            $"失败 · {index + 1}/{total} · {item.Target} · 停在 {VisualFlashProgressBar.Value:0}%");
                        break;
                    }

                    item.Status = "完成";
                    completedCount++;
                    UpdateVisualFlashProgress(index + 1, total, item.Target, "完成", 0);
                    AppendVisualFlashLog($"刷写 {item.Target} 完成。");
                }

                if (!failed && FlashAutoRebootBox.IsChecked == true && !ct.IsCancellationRequested)
                {
                    AppendVisualFlashLog("重启到系统…");
                    await LvdaoFastboot.RunAsync(target.Serial, new[] { "reboot" }, line => AppendVisualFlashLog(line), CancellationToken.None);
                }

                if (failed)
                {
                    StatusText.Text = "刷写失败";
                }
                else if (ct.IsCancellationRequested)
                {
                    SetVisualFlashProgress(VisualFlashProgressBar.Value, $"已停止 · {completedCount}/{total}");
                    StatusText.Text = "刷写停下来了";
                }
                else
                {
                    SetVisualFlashProgress(100, $"全部完成 · {total}/{total}");
                    StatusText.Text = "刷写完成";
                }

            }
            catch (Exception ex)
            {
                AppendVisualFlashLog($"刷写异常：{ex.Message}");
                SetVisualFlashProgress(VisualFlashProgressBar.Value,
                    $"异常 · 停在 {VisualFlashProgressBar.Value:0}%");
                StatusText.Text = "刷写异常";
            }
            finally
            {
                SetVisualFlashBusy(false, StatusText.Text);
                _visualFlashCts?.Dispose();
                _visualFlashCts = null;
            }
        }

        private void StopVisualFlash_Click(object sender, RoutedEventArgs e)
        {
            _flashPrepareCts?.Cancel();
            _visualFlashCts?.Cancel();
            AppendVisualFlashLog("已请求停止；当前正在写入的分区会先完成，避免半写。");
        }

        private async Task<LvdaoFastbootTarget?> EnsureFastbootAsync(bool needFastbootd)
        {
            var probe = await LvdaoVisualFlashProbe.ProbeAsync();
            if (probe.Mode == "adb")
            {
                var device = await LvdaoDeviceProbe.ProbeAsync();
                if (device.IsOnline)
                {
                    AppendVisualFlashLog(needFastbootd ? "重启到 FastbootD…" : "重启到 Bootloader…");
                    await LvdaoAdb.RunAsync(device.Serial,
                        new[] { "reboot", needFastbootd ? "fastboot" : "bootloader" },
                        line => AppendVisualFlashLog(line),
                        CancellationToken.None);
                }
            }
            else if (probe.Mode is "fastboot" or "fastbootd")
            {
                if (needFastbootd && !probe.IsUserspace)
                {
                    AppendVisualFlashLog("从 Bootloader 切换到 FastbootD…");
                    await LvdaoFastboot.RunAsync(probe.Serial, new[] { "reboot", "fastboot" },
                        line => AppendVisualFlashLog(line), CancellationToken.None);
                }
                else if (!needFastbootd && probe.IsUserspace)
                {
                    AppendVisualFlashLog("从 FastbootD 切换到 Bootloader…");
                    await LvdaoFastboot.RunAsync(probe.Serial, new[] { "reboot", "bootloader" },
                        line => AppendVisualFlashLog(line), CancellationToken.None);
                }
            }

            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline)
            {
                var device = await LvdaoFastboot.FirstDeviceAsync();
                if (device != null)
                {
                    var userspace = await LvdaoFastboot.IsUserspaceAsync(device);
                    if (needFastbootd && !userspace)
                    {
                        await Task.Delay(1500);
                        continue;
                    }
                    var slot = await LvdaoFastboot.GetVarAsync(device, "current-slot");
                    return new LvdaoFastbootTarget(device, slot is "a" or "b" ? slot : "a", userspace);
                }
                await Task.Delay(1500);
            }

            AppendVisualFlashLog("等 Fastboot 超时了。");
            return null;
        }

        private void SetVisualFlashBusy(bool busy, string status)
        {
            _visualFlashBusy = busy;
            StatusText.Text = status;
        }

        private void SetVisualFlashProgress(double value, string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => SetVisualFlashProgress(value, text)));
                return;
            }
            VisualFlashProgressBar.Value = Math.Clamp(value, 0, 100);
            VisualFlashProgressText.Text = text;
        }

        private void UpdateVisualFlashProgress(int completed, int total, string target, string phase, double fraction)
        {
            var value = total <= 0 ? 0 : Math.Clamp((completed + fraction) / total * 100, 0, 100);
            var current = Math.Clamp(completed + 1, 1, Math.Max(total, 1));
            SetVisualFlashProgress(value, $"{current}/{total} · {target} · {phase} · {value:0}%");
        }

        private void TrackVisualFlashOutput(int index, int total, string target, string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            if (line.Contains("Sending '", StringComparison.OrdinalIgnoreCase))
                UpdateVisualFlashProgress(index, total, target, "发送镜像", 0.3);
            else if (line.Contains("Writing '", StringComparison.OrdinalIgnoreCase))
                UpdateVisualFlashProgress(index, total, target, "写入分区", 0.7);
            else if (line.Contains("Finished", StringComparison.OrdinalIgnoreCase))
                UpdateVisualFlashProgress(index + 1, total, target, "完成", 0);
        }

        private void AppendVisualFlashLog(string? line)
        {
            AppendLogLine(VisualFlashLogBox, _flashLog, line);
        }

        private void AppendPartitionLog(string? line)
        {
            AppendLogLine(PartitionLogBox, _partitionLog, line);
        }

        private void AppendFileLog(string? line)
        {
            AppendLogLine(FileTransferLogBox, _fileLog, line);
        }

        private void AppendToolLog(string? line)
        {
            AppendLogLine(ToolOutputBox, _toolLog, line);
        }

        private static void AppendLogLine(System.Windows.Controls.TextBox box, StringBuilder buffer, string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            if (!box.Dispatcher.CheckAccess())
            {
                box.Dispatcher.BeginInvoke(new Action(() => AppendLogLine(box, buffer, line)));
                return;
            }

            var follow = box.VerticalOffset + box.ViewportHeight >= box.ExtentHeight - 12;
            var offset = box.VerticalOffset;
            buffer.AppendLine(line);

            if (buffer.Length > 240_000)
            {
                var text = buffer.ToString();
                var cut = text.IndexOf('\n', Math.Max(0, text.Length - 160_000));
                if (cut > 0)
                {
                    text = text[(cut + 1)..];
                    buffer.Clear().Append(text);
                }
                box.Text = buffer.ToString();
                if (follow)
                    box.ScrollToEnd();
                else
                    box.Dispatcher.BeginInvoke(new Action(() =>
                        box.ScrollToVerticalOffset(Math.Min(offset, box.ExtentHeight))),
                        System.Windows.Threading.DispatcherPriority.Background);
                return;
            }

            box.AppendText(line + Environment.NewLine);
            box.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (follow)
                    box.ScrollToEnd();
                else
                    box.ScrollToVerticalOffset(Math.Min(offset, box.ExtentHeight));
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private async void FastbootVars_Click(object sender, RoutedEventArgs e) =>
            await RunFastbootVarsAsync();

        private async Task RunFastbootVarsAsync()
        {
            AppendToolLog("> fastboot devices");
            var devices = await LvdaoFastboot.DevicesAsync();
            if (devices.Count == 0)
            {
                AppendToolLog("没找到 Fastboot 设备。先重启到 Bootloader 或 FastbootD。");
                return;
            }
            foreach (var serial in devices)
            {
                AppendToolLog($"> fastboot -s {serial} getvar all");
                var result = await LvdaoFastboot.RunAsync(serial, new[] { "getvar", "all" },
                    line => AppendToolLog(line), CancellationToken.None);
                AppendToolLog(result.Output);
            }
        }

        private async void LoadModules_Click(object sender, RoutedEventArgs e) =>
            await LoadModulesAsync();

        private async Task LoadModulesAsync()
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }
            const string command =
                "for d in /data/adb/modules/*; do [ -d \"$d\" ] || continue; " +
                "id=${d##*/}; echo \"@ID=$id\"; " +
                "[ -f \"$d/disable\" ] && echo \"@DISABLED=1\" || echo \"@DISABLED=0\"; " +
                "[ -f \"$d/remove\" ] && echo \"@REMOVE=1\" || echo \"@REMOVE=0\"; " +
                "cat \"$d/module.prop\" 2>/dev/null; echo \"@END\"; done";
            var result = await LvdaoAdb.ShellAsync(device.Serial, $"su -c '{command}'");
            if (result.ExitCode != 0)
            {
                AppendToolLog(result.Output);
                AppendToolLog($"读取模块失败，退出码 {result.ExitCode}。");
                return;
            }

            _modules.Clear();
            foreach (var module in ParseModules(result.Output))
                _modules.Add(module);

            ModuleEmptyHint.Visibility = _modules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ModuleList.Visibility = _modules.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            AppendToolLog($"读到 {_modules.Count} 个模块：启用 {_modules.Count(m => m.Enabled && !m.PendingRemove)} / " +
                          $"禁用 {_modules.Count(m => !m.Enabled)} / 待删除 {_modules.Count(m => m.PendingRemove)}");
        }

        private static IEnumerable<LvdaoModuleInfo> ParseModules(string output)
        {
            var modules = new List<LvdaoModuleInfo>();
            LvdaoModuleInfo? current = null;
            var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            void Flush()
            {
                if (current == null)
                    return;
                current.Name = props.GetValueOrDefault("name", current.Id);
                current.Version = props.GetValueOrDefault("version", "未知版本");
                current.Description = props.GetValueOrDefault("description", string.Empty);
                modules.Add(current);
                current = null;
                props.Clear();
            }

            foreach (var raw in output.Replace("\r", string.Empty).Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.StartsWith("@ID=", StringComparison.Ordinal))
                {
                    Flush();
                    current = new LvdaoModuleInfo { Id = line[4..].Trim() };
                    continue;
                }
                if (current == null)
                    continue;
                if (line.StartsWith("@DISABLED=", StringComparison.Ordinal))
                {
                    current.Enabled = line["@DISABLED=".Length..].Trim() != "1";
                    continue;
                }
                if (line.StartsWith("@REMOVE=", StringComparison.Ordinal))
                {
                    current.PendingRemove = line["@REMOVE=".Length..].Trim() == "1";
                    continue;
                }
                if (line == "@END")
                {
                    Flush();
                    continue;
                }
                var eq = line.IndexOf('=');
                if (eq > 0)
                    props[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            Flush();
            return modules;
        }

        private async void LoadModuleList_Click(object sender, RoutedEventArgs e) =>
            await LoadModulesAsync();

        private async Task SetModuleStateAsync(bool enable)
        {
            if (ModuleList.SelectedItem is not LvdaoModuleInfo module)
            {
                AppendToolLog("请先在模块列表里选择一个模块。");
                return;
            }
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }
            var dir = $"/data/adb/modules/{module.Id}";
            var command = enable
                ? $"rm -f {LvdaoAdb.Quote(dir + "/disable")} {LvdaoAdb.Quote(dir + "/remove")}"
                : $"touch {LvdaoAdb.Quote(dir + "/disable")}";
            var result = await LvdaoAdb.ShellAsync(device.Serial, $"su -c {LvdaoAdb.Quote(command)}");
            AppendToolLog(result.Output.Trim());
            AppendToolLog(result.ExitCode == 0
                ? $"{(enable ? "已启用" : "已禁用")} {module.Id}，重启后生效。"
                : $"操作失败，退出码 {result.ExitCode}。");
            if (result.ExitCode == 0)
                await LoadModulesAsync();
        }

        private async void EnableModule_Click(object sender, RoutedEventArgs e) =>
            await SetModuleStateAsync(true);

        private async void DisableModule_Click(object sender, RoutedEventArgs e) =>
            await SetModuleStateAsync(false);

        private async void InstallApk_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Title = "选择要安装的 APK",
                Filter = "Android 应用 (*.apk)|*.apk",
                InitialDirectory = Directory.Exists(_settings.ProjectRoot) ? _settings.ProjectRoot : null
            };
            if (dialog.ShowDialog() != true)
                return;

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }

            AppendToolLog($"> adb install -r \"{dialog.FileName}\"");
            var result = await LvdaoAdb.RunAsync(device.Serial,
                new[] { "install", "-r", dialog.FileName },
                line => AppendToolLog(line), CancellationToken.None);
            AppendToolLog(result.Output.Trim());
            AppendToolLog(result.ExitCode == 0 && result.Output.Contains("Success", StringComparison.OrdinalIgnoreCase)
                ? "安装完成。"
                : $"安装未成功，退出码 {result.ExitCode}。");
        }

        private async void UninstallApk_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }

            var package = ApkPackageBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(package))
            {
                AppendToolLog("包名为空，下面列出第三方应用；复制包名到输入框后再点卸载。");
                var list = await LvdaoAdb.ShellAsync(device.Serial, "pm list packages -3");
                AppendToolLog(list.Output.Trim());
                return;
            }

            if (WpfMessageBox.Show($"卸载 {package}？应用数据会一起删除。", "卸载应用",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            AppendToolLog($"> adb uninstall {package}");
            var result = await LvdaoAdb.RunAsync(device.Serial,
                new[] { "uninstall", package },
                line => AppendToolLog(line), CancellationToken.None);
            AppendToolLog(result.Output.Trim());
            AppendToolLog(result.ExitCode == 0 && result.Output.Contains("Success", StringComparison.OrdinalIgnoreCase)
                ? "卸载完成。"
                : $"卸载未成功，退出码 {result.ExitCode}。");
        }

        private async void CaptureLogcat_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }

            var dir = Path.Combine(_settings.OutputDirectory, "logcat");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"logcat_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            AppendToolLog($"> adb exec-out logcat -d -v threadtime > {path}");
            var result = await LvdaoAdb.ExecOutToFileAsync(device.Serial, "logcat -d -v threadtime", path, CancellationToken.None);
            if (result.ExitCode == 0 && File.Exists(path))
            {
                AppendToolLog($"日志已保存：{path} · {FormatSize(new FileInfo(path).Length)}");
                LvdaoShell.OpenPath(Path.GetDirectoryName(path)!);
            }
            else
            {
                AppendToolLog($"抓取失败：{result.Error}");
            }
        }

        private async void InstallSplitApk_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Title = "选择分卷 APK（可多选 .apk / .apks / .apkm）",
                Filter = "分卷应用 (*.apk;*.apks;*.apkm)|*.apk;*.apks;*.apkm|所有文件 (*.*)|*.*",
                Multiselect = true,
                InitialDirectory = Directory.Exists(_settings.ProjectRoot) ? _settings.ProjectRoot : null
            };
            if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
                return;

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }

            var files = dialog.FileNames.ToList();
            var archive = files.FirstOrDefault(f =>
                f.EndsWith(".apks", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".apkm", StringComparison.OrdinalIgnoreCase));
            if (archive != null)
            {
                var extractDir = Path.Combine(Path.GetTempPath(), "LvdaoApk", Path.GetFileNameWithoutExtension(archive));
                if (Directory.Exists(extractDir))
                    Directory.Delete(extractDir, true);
                Directory.CreateDirectory(extractDir);
                using var zip = ZipFile.OpenRead(archive);
                foreach (var entry in zip.Entries)
                {
                    if (!entry.FullName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var target = Path.Combine(extractDir, Path.GetFileName(entry.FullName));
                    entry.ExtractToFile(target, true);
                }
                files = Directory.GetFiles(extractDir, "*.apk").ToList();
                AppendToolLog($"已从 {Path.GetFileName(archive)} 解出 {files.Count} 个分卷。");
            }

            if (files.Count == 0)
            {
                AppendToolLog("没有可安装的 APK。");
                return;
            }

            AppendToolLog($"> adb install-multiple -r ({files.Count} 个分卷)");
            var args = new List<string> { "install-multiple", "-r" };
            args.AddRange(files);
            var result = await LvdaoAdb.RunAsync(device.Serial, args,
                line => AppendToolLog(line), CancellationToken.None);
            AppendToolLog(result.Output.Trim());
            AppendToolLog(result.ExitCode == 0 && result.Output.Contains("Success", StringComparison.OrdinalIgnoreCase)
                ? "分卷安装完成。"
                : $"分卷安装未成功，退出码 {result.ExitCode}。");
        }

        private async void LaunchShizuku_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }

            var package = await LvdaoAdb.ShellAsync(device.Serial, "pm list packages moe.shizuku");
            if (!package.Output.Contains("moe.shizuku", StringComparison.OrdinalIgnoreCase))
            {
                AppendToolLog("设备上没装 Shizuku。");
                return;
            }

            var result = await LvdaoAdb.ShellAsync(device.Serial,
                "sh /storage/emulated/0/Android/data/moe.shizuku.privileged.api/start.sh");
            AppendToolLog(result.Output.Trim());
            AppendToolLog(result.ExitCode == 0
                ? "Shizuku 服务启动好了。"
                : $"启动失败，退出码 {result.ExitCode}。可改在 Shizuku 应用内用无线调试启动。");
        }

        private async void IntegrityCheck_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }

            AppendToolLog("=== 完整性自检 ===");
            var serial = device.Serial;

            var id = await LvdaoAdb.ShellAsync(serial, "su -c id");
            AppendToolLog($"[Root] {FirstLine(id.Output)}");

            var boot = await LvdaoAdb.ShellAsync(serial, "getprop ro.boot.verifiedbootstate");
            var locked = await LvdaoAdb.ShellAsync(serial, "getprop ro.boot.flash.locked");
            AppendToolLog($"[AVB] verifiedbootstate={boot.Output.Trim()} flash.locked={locked.Output.Trim()}");

            var selinux = await LvdaoAdb.ShellAsync(serial, "getenforce");
            AppendToolLog($"[SELinux] {selinux.Output.Trim()}");

            var packages = await LvdaoAdb.ShellAsync(serial, "pm list packages");
            var packageSet = packages.Output;
            var manager = packageSet.Contains("resukisu", StringComparison.OrdinalIgnoreCase) ? "ReSukiSU"
                : packageSet.Contains("sukisu", StringComparison.OrdinalIgnoreCase) ? "SukiSU Ultra"
                : packageSet.Contains("baka", StringComparison.OrdinalIgnoreCase) ? "BakaSU"
                : packageSet.Contains("kernelsu", StringComparison.OrdinalIgnoreCase) ? "KernelSU"
                : packageSet.Contains("apatch", StringComparison.OrdinalIgnoreCase) ? "APatch"
                : packageSet.Contains("magisk", StringComparison.OrdinalIgnoreCase) ? "Magisk"
                : "未识别";
            AppendToolLog($"[管理器] {manager}");

            const string moduleCheck =
                "for m in brene zygisk_lsposed rezygisk hma_oss_zygisk tricky_store susfs; do " +
                "[ -d /data/adb/modules/$m ] && echo \"$m=on\" || echo \"$m=off\"; done";
            var modules = await LvdaoAdb.ShellAsync(serial, $"su -c '{moduleCheck}'");
            foreach (var line in modules.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                AppendToolLog($"[模块] {line.Trim()}");

            var kernel = await LvdaoAdb.ShellAsync(serial,
                "su -c 'zcat /proc/config.gz 2>/dev/null | grep -E \"CONFIG_(KSU|KSU_SUSFS)=\"'");
            AppendToolLog($"[内核配置] {kernel.Output.Trim().Replace('\n', ' ')}");

            var bootHash = await LvdaoAdb.ShellAsync(serial, "su -c 'sha256sum /dev/block/by-name/boot_a'");
            AppendToolLog($"[boot_a] {bootHash.Output.Trim()}");
            AppendToolLog("=== 自检结束 ===");
        }

        private async void DeleteModule_Click(object sender, RoutedEventArgs e)
        {
            if (ModuleList.SelectedItem is not LvdaoModuleInfo module)
            {
                AppendToolLog("请先在模块列表里选择一个模块。");
                return;
            }
            if (WpfMessageBox.Show(
                    $"删除模块 {module.Id}？\n\n会在模块目录写入 remove 标志，重启后由管理器清除。",
                    "删除模块", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }
            var removePath = $"/data/adb/modules/{module.Id}/remove";
            var result = await LvdaoAdb.ShellAsync(device.Serial, $"su -c {LvdaoAdb.Quote($"touch {LvdaoAdb.Quote(removePath)}")}");
            AppendToolLog(result.ExitCode == 0
                ? $"已标记删除 {module.Id}，重启后生效。"
                : $"标记删除失败，退出码 {result.ExitCode}。");
            if (result.ExitCode == 0)
                await LoadModulesAsync();
        }

        private async void LaunchScrcpy_Click(object sender, RoutedEventArgs e) =>
            await LaunchScrcpyAsync();

        private async Task LaunchScrcpyAsync()
        {
            var scrcpy = LvdaoShell.FindTool("scrcpy");
            if (scrcpy == null)
            {
                AppendToolLog("没找到 scrcpy，改成截屏预览。");
                await CaptureScreenshotAsync();
                return;
            }

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = scrcpy,
                    UseShellExecute = false,
                    CreateNoWindow = false
                };
                psi.ArgumentList.Add("-s");
                psi.ArgumentList.Add(device.Serial);
                psi.ArgumentList.Add("--window-title");
                psi.ArgumentList.Add("滤叨 · OnePlus 13");
                Process.Start(psi);
                AppendToolLog("scrcpy 启动好了。");
            }
            catch (Exception ex)
            {
                AppendToolLog($"启动 scrcpy 失败：{ex.Message}");
            }
        }

        private async void CaptureScreenshot_Click(object sender, RoutedEventArgs e) =>
            await CaptureScreenshotAsync();

        private async Task CaptureScreenshotAsync()
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendToolLog("未检测到 ADB 设备。");
                return;
            }
            var dir = Path.Combine(_settings.OutputDirectory, "screenshots");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"screen_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            var result = await LvdaoAdb.ExecOutToFileAsync(device.Serial, "exec-out screencap -p", path, CancellationToken.None);
            if (result.ExitCode == 0 && File.Exists(path))
            {
                AppendToolLog($"截屏保存好了：{path}");
                LvdaoShell.OpenPath(path);
            }
            else
            {
                AppendToolLog($"截屏失败：{result.Error}");
            }
        }

        private async void RebootFastbootd_Click(object sender, RoutedEventArgs e) =>
            await RebootDeviceAsync("fastboot", "FastbootD");

        private async void RebootBootloader_Click(object sender, RoutedEventArgs e) =>
            await RebootDeviceAsync("bootloader", "Bootloader");

        private async void RebootSystem_Click(object sender, RoutedEventArgs e) =>
            await RebootDeviceAsync("", "系统");

        private async Task RebootDeviceAsync(string target, string label)
        {
            if (WpfMessageBox.Show($"确认重启到 {label}？", "重启确认",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (device.Mode is "fastboot" or "fastbootd")
            {
                var args = string.IsNullOrWhiteSpace(target) ? new[] { "reboot" } : new[] { "reboot", target };
                var result = await LvdaoFastboot.RunAsync(device.Serial, args,
                    line => AppendToolLog(line), CancellationToken.None);
                AppendToolLog(result.Output);
                AppendToolLog($"已请求重启到 {label}。");
                return;
            }

            if (device.SupportsAdb)
            {
                var args = string.IsNullOrWhiteSpace(target) ? new[] { "reboot" } : new[] { "reboot", target };
                var result = await LvdaoAdb.RunAsync(device.Serial, args, line => AppendToolLog(line), CancellationToken.None);
                AppendToolLog(result.Output);
                AppendToolLog($"已请求重启到 {label}。");
                return;
            }

            var fastboot = await LvdaoFastboot.FirstDeviceAsync();
            if (fastboot != null)
            {
                var args = string.IsNullOrWhiteSpace(target) ? new[] { "reboot" } : new[] { "reboot", target };
                var result = await LvdaoFastboot.RunAsync(fastboot, args, line => AppendToolLog(line), CancellationToken.None);
                AppendToolLog(result.Output);
                AppendToolLog($"已请求重启到 {label}。");
                return;
            }

            AppendToolLog("未检测到设备喵。");
        }

        private void BrowseSuperMergeDir_Click(object sender, RoutedEventArgs e)
        {
            var folder = PickFolder("选择 super 分段所在目录", SuperMergeDirBox.Text);
            if (!string.IsNullOrWhiteSpace(folder))
                SuperMergeDirBox.Text = folder;
        }

        private async void MergeSuper_Click(object sender, RoutedEventArgs e)
        {
            var dir = SuperMergeDirBox.Text.Trim();
            if (!Directory.Exists(dir))
            {
                AppendToolLog("请选择存在的 super 分段目录。");
                return;
            }

            string[] segments;
            try
            {
                segments = OfpSegmentedSuperMerger.FindSegments(dir).ToArray();
            }
            catch (Exception ex)
            {
                AppendToolLog($"找不到连续分段：{ex.Message}");
                return;
            }

            var output = Path.Combine(dir, "super.img");
            if (File.Exists(output))
                output = Path.Combine(dir, "super.merged.img");
            if (WpfMessageBox.Show($"将合并 {segments.Length} 个分段到\n{output}\n\n继续？", "合并 super",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                var progress = new Progress<OfpSuperMergeProgress>(p =>
                {
                    StatusText.Text = $"合并 super {p.Percent:0}%";
                    if (!string.IsNullOrWhiteSpace(p.Message))
                        AppendToolLog(p.Message);
                });
                var result = await OfpSegmentedSuperMerger.MergeAsync(segments, output, progress);
                AppendToolLog($"合并完成：{result.OutputPath} · {FormatSize(result.OutputLength)} · {result.SegmentCount} 段");
            }
            catch (Exception ex)
            {
                AppendToolLog($"合并失败：{ex.Message}");
            }
        }

        private async void ListDeviceDir_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendFileLog("未检测到 ADB 设备。");
                return;
            }
            var path = DevicePathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(path))
                path = "/sdcard/";
            AppendFileLog($"> adb shell ls -la {path}");
            var result = await LvdaoAdb.ShellAsync(device.Serial, $"ls -la {LvdaoAdb.Quote(path)}");
            AppendFileLog(result.Output);
            _deviceFiles.Clear();
            var current = path.EndsWith("/", StringComparison.Ordinal) ? path : path + "/";
            foreach (var line in result.Output.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.TrimEnd();
                if (trimmed.StartsWith("total ", StringComparison.OrdinalIgnoreCase))
                    continue;
                var fields = Regex.Split(trimmed.TrimStart(), @"\s+");
                if (fields.Length < 8)
                    continue;
                var name = string.Join(' ', fields.Skip(7));
                var isDirectory = trimmed.StartsWith("d", StringComparison.Ordinal);
                var isLink = trimmed.StartsWith("l", StringComparison.Ordinal);
                _deviceFiles.Add(new LvdaoDeviceFile
                {
                    Text = trimmed,
                    Name = name,
                    FullPath = isDirectory && !isLink ? current + name.TrimEnd('/') : current + name,
                    IsDirectory = isDirectory,
                    Kind = isDirectory ? "目录" : isLink ? "链接" : "文件",
                    SizeText = fields[4],
                    TimeText = fields.Length >= 7 ? $"{fields[5]} {fields[6]}" : string.Empty
                });
            }
        }

        private void DeviceFileList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (DeviceFileList.SelectedItem is not LvdaoDeviceFile entry)
                return;
            if (entry.IsDirectory)
            {
                DevicePathBox.Text = entry.FullPath + "/";
                ListDeviceDir_Click(sender, e);
            }
            else
            {
                DevicePathBox.Text = entry.FullPath;
            }
        }

        private async void PullDeviceFile_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendFileLog("未检测到 ADB 设备。");
                return;
            }
            var remote = DevicePathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(remote))
                remote = "/sdcard/";
            var local = LocalFilePathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(local) || Directory.Exists(local))
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = Path.GetFileName(remote.TrimEnd('/', '\\')),
                    InitialDirectory = Directory.Exists(local) ? local : _settings.ProjectRoot
                };
                if (dialog.ShowDialog() != true)
                    return;
                local = dialog.FileName;
            }
            AppendFileLog($"> adb pull {remote} {local}");
            var result = await LvdaoAdb.RunAsync(device.Serial, new[] { "pull", remote, local },
                line => AppendFileLog(line), CancellationToken.None);
            AppendFileLog(result.Output);
            AppendFileLog(result.ExitCode == 0 ? "拉取完成。" : $"拉取失败，退出码 {result.ExitCode}");
        }

        private async void PushDeviceFile_Click(object sender, RoutedEventArgs e)
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                AppendFileLog("未检测到 ADB 设备。");
                return;
            }
            var local = LocalFilePathBox.Text.Trim();
            if (!File.Exists(local))
            {
                var dialog = new WpfOpenFileDialog { InitialDirectory = _settings.ProjectRoot };
                if (dialog.ShowDialog() != true)
                    return;
                local = dialog.FileName;
                LocalFilePathBox.Text = local;
            }
            var remote = DevicePathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(remote))
                remote = "/sdcard/";
            if (remote.EndsWith("/", StringComparison.Ordinal))
                remote += Path.GetFileName(local);
            AppendFileLog($"> adb push {local} {remote}");
            var result = await LvdaoAdb.RunAsync(device.Serial, new[] { "push", local, remote },
                line => AppendFileLog(line), CancellationToken.None);
            AppendFileLog(result.Output);
            AppendFileLog(result.ExitCode == 0 ? "推送完成。" : $"推送失败，退出码 {result.ExitCode}");
        }

        private string? PickFolder(string title, string initial)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = title,
                SelectedPath = Directory.Exists(initial) ? initial : _settings.ProjectRoot
            };
            return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                ? dialog.SelectedPath
                : null;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0)
                return "—";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double value = bytes;
            var unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return $"{value:0.##} {units[unit]}";
        }

        private static string FirstLine(string text) =>
            text.Replace("\r", string.Empty)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim() ?? string.Empty;
    }

    public sealed class LvdaoFlashPlanItem : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private string _status = "待刷写";

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public string Partition { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string ImagePath { get; set; } = string.Empty;
        public string SizeText { get; set; } = string.Empty;
        public bool IsLogical { get; set; }
        public bool SlotAuto { get; set; }
        public bool ExplicitSlot { get; set; }

        public string Status
        {
            get => _status;
            set
            {
                if (_status == value)
                    return;
                _status = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record LvdaoFastbootTarget(string Serial, string CurrentSlot, bool IsUserspace);

    public sealed class LvdaoDeviceFile
    {
        public string Text { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string SizeText { get; set; } = string.Empty;
        public string TimeText { get; set; } = string.Empty;
        public bool IsDirectory { get; set; }
    }

    public sealed class LvdaoModuleInfo
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool Enabled { get; set; }
        public bool PendingRemove { get; set; }

        public string Status => PendingRemove ? "待删除" : Enabled ? "启用中" : "已禁用";

        public System.Windows.Media.Brush StatusBrush => PendingRemove
            ? System.Windows.Media.Brushes.IndianRed
            : Enabled
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x3F, 0xAE, 0x7A))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6B, 0x70, 0x80));
    }

    public sealed record LvdaoVisualFlashTarget(
        bool Passed,
        string Reason,
        string Mode,
        string Serial,
        string Model,
        string Codename,
        string CurrentSlot,
        bool IsUserspace);

    public static class LvdaoVisualFlashProbe
    {
        public static async Task<LvdaoVisualFlashTarget> ProbeAsync()
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (device.IsOnline)
            {
                var slot = string.IsNullOrWhiteSpace(device.Slot)
                    ? "a"
                    : device.Slot.TrimStart('_').ToLowerInvariant();
                if (device.FastbootInfoUnavailable)
                {
                    return new LvdaoVisualFlashTarget(false,
                        "Fastboot 已连接，但 getvar 超时；重插数据线，或重启到 Bootloader / FastbootD 再试",
                        "fastboot-unknown", device.Serial, "", "", "a", false);
                }

                if (device.Mode is "fastboot" or "fastbootd")
                {
                    var passedFastboot = LvdaoDeviceProbe.IsSupportedCodename(device.Codename)
                                         || device.Model.Contains("CPH2653", StringComparison.OrdinalIgnoreCase);
                    return new LvdaoVisualFlashTarget(
                        passedFastboot,
                        passedFastboot
                            ? $"{LvdaoDeviceProbe.DescribeMode(device.Mode)} · product={device.Codename}"
                            : $"{LvdaoDeviceProbe.DescribeMode(device.Mode)} 读到 {device.Model} / {device.Codename}，对不上",
                        device.Mode,
                        device.Serial,
                        device.Model,
                        device.Codename,
                        slot is "a" or "b" ? slot : "a",
                        device.Mode == "fastbootd");
                }

                if (device.Mode == "sideload")
                {
                    return new LvdaoVisualFlashTarget(false,
                        "Sideload 模式不能线刷，先退出 Recovery 再进 Fastboot",
                        "sideload", device.Serial, "", "", "a", false);
                }

                var passed = device.Model.Equals("CPH2653", StringComparison.OrdinalIgnoreCase)
                             && LvdaoDeviceProbe.IsSupportedCodename(device.Codename);
                return new LvdaoVisualFlashTarget(
                    passed,
                    passed
                        ? $"{LvdaoDeviceProbe.DescribeMode(device.Mode)} · {device.Model} / {device.Codename}"
                        : $"{LvdaoDeviceProbe.DescribeMode(device.Mode)} 型号 {device.Model} / 代号 {device.Codename} 对不上",
                    "adb",
                    device.Serial,
                    device.Model,
                    device.Codename,
                    slot,
                    false);
            }

            var fastboot = await LvdaoFastboot.FirstDeviceAsync();
            if (fastboot != null)
            {
                var product = await LvdaoFastboot.GetVarAsync(fastboot, "product");
                var isUserspace = await LvdaoFastboot.IsUserspaceAsync(fastboot);
                var slot = await LvdaoFastboot.GetVarAsync(fastboot, "current-slot");
                var passed = LvdaoDeviceProbe.IsSupportedCodename(product)
                             || product.Contains("CPH2653", StringComparison.OrdinalIgnoreCase);
                return new LvdaoVisualFlashTarget(
                    passed,
                    passed ? $"product={product}" : $"product={product} 不是 sun / CPH2653",
                    "fastboot",
                    fastboot,
                    "CPH2653",
                    product,
                    slot is "a" or "b" ? slot : "a",
                    isUserspace);
            }

            return new LvdaoVisualFlashTarget(false, "未检测到设备喵", "none", "", "", "", "a", false);
        }
    }

    public static class LvdaoHashing
    {
        public static string Sha256(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
    }

    public static class LvdaoAdb
    {
        public static string? Find() => LvdaoShell.FindTool("adb");

        public static string Quote(string value) =>
            "'" + value.Replace("'", "'\\''") + "'";

        public static Task<(int ExitCode, string Output)> RunAsync(
            string serial,
            IEnumerable<string> args,
            Action<string>? onLine = null,
            CancellationToken ct = default)
        {
            var adb = Find() ?? "adb";
            var list = new List<string>();
            if (!string.IsNullOrWhiteSpace(serial))
            {
                list.Add("-s");
                list.Add(serial);
            }
            list.AddRange(args);
            return LvdaoProcess.RunAsync(adb, list, onLine, ct);
        }

        public static Task<(int ExitCode, string Output)> ShellAsync(
            string serial,
            string command,
            Action<string>? onLine = null,
            CancellationToken ct = default) =>
            RunAsync(serial, new[] { "shell", command }, onLine, ct);

        public static async Task<(int ExitCode, string Error)> ExecOutToFileAsync(
            string serial,
            string command,
            string outputPath,
            CancellationToken ct)
        {
            var adb = Find() ?? "adb";
            var psi = new ProcessStartInfo
            {
                FileName = adb,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(serial);
            psi.ArgumentList.Add("exec-out");
            psi.ArgumentList.Add(command);

            using var process = new Process { StartInfo = psi };
            var error = new StringBuilder();
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                    error.AppendLine(e.Data);
            };
            process.Start();
            process.BeginErrorReadLine();
            await using (var file = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                await process.StandardOutput.BaseStream.CopyToAsync(file, 1 << 20, ct);
            }
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, error.ToString());
        }
    }

    public static class LvdaoFastboot
    {
        public static string? Find() => LvdaoShell.FindTool("fastboot");

        public static Task<(int ExitCode, string Output)> RunAsync(
            string? serial,
            IEnumerable<string> args,
            Action<string>? onLine = null,
            CancellationToken ct = default)
        {
            var fastboot = Find();
            if (fastboot == null)
                return Task.FromResult((1, string.Empty));
            var list = new List<string>();
            if (!string.IsNullOrWhiteSpace(serial))
            {
                list.Add("-s");
                list.Add(serial);
            }
            list.AddRange(args);
            return LvdaoProcess.RunAsync(fastboot, list, onLine, ct);
        }

        public static async Task<IReadOnlyList<string>> DevicesAsync()
        {
            if (Find() == null)
                return Array.Empty<string>();
            var result = await RunAsync(null, new[] { "devices" });
            return Regex.Matches(result.Output, @"^\s*(?<serial>\S+)\s+fastboot\s*$",
                    RegexOptions.Multiline | RegexOptions.IgnoreCase)
                .Cast<Match>()
                .Select(m => m.Groups["serial"].Value.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static async Task<string?> FirstDeviceAsync()
        {
            var devices = await DevicesAsync();
            return devices.FirstOrDefault();
        }

        public static async Task<Dictionary<string, string>> GetAllVarsAsync(string? serial)
        {
            var result = await RunAsync(serial, new[] { "getvar", "all" });
            var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in result.Output.Replace("\r", "").Split('\n'))
            {
                var match = Regex.Match(raw,
                    @"^\s*(?:\(bootloader\)\s*)?([A-Za-z0-9_.\-]+)\s*:\s*(.*)$");
                if (!match.Success)
                    continue;
                var key = match.Groups[1].Value.Trim();
                var value = match.Groups[2].Value.Trim();
                if (key.Length == 0 || value.StartsWith("not found", StringComparison.OrdinalIgnoreCase))
                    continue;
                vars.TryAdd(key, value);
            }
            return vars;
        }

        public static async Task<string> GetVarAsync(string? serial, string name)
        {
            var result = await RunAsync(serial, new[] { "getvar", name });
            var match = Regex.Match(result.Output, $@"{Regex.Escape(name)}\s*:\s*(?<value>[^\r\n]+)",
                RegexOptions.IgnoreCase);
            return match.Success ? match.Groups["value"].Value.Trim() : string.Empty;
        }

        public static async Task<bool> IsUserspaceAsync(string? serial)
        {
            var value = await GetVarAsync(serial, "is-userspace");
            return value.Equals("yes", StringComparison.OrdinalIgnoreCase);
        }

        public static async Task<bool> PartitionExistsAsync(string? serial, string partition)
        {
            var result = await RunAsync(serial, new[] { "getvar", $"partition-size:{partition}" });
            if (result.Output.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
                result.Output.Contains("unknown", StringComparison.OrdinalIgnoreCase))
                return false;
            return Regex.IsMatch(result.Output,
                $@"partition-size:{Regex.Escape(partition)}\s*:",
                RegexOptions.IgnoreCase);
        }
    }

    public static class LvdaoProcess
    {
        public static async Task<(int ExitCode, string Output)> RunAsync(
            string fileName,
            IEnumerable<string> args,
            Action<string>? onLine = null,
            CancellationToken ct = default)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);

            using var process = new Process { StartInfo = psi };
            var output = new StringBuilder();
            void Append(string? line)
            {
                if (line == null)
                    return;
                lock (output)
                    output.AppendLine(line);
                onLine?.Invoke(line);
            }
            process.OutputDataReceived += (_, e) => Append(e.Data);
            process.ErrorDataReceived += (_, e) => Append(e.Data);
            try
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                await process.WaitForExitAsync(ct);
                process.WaitForExit();
                return (process.ExitCode, output.ToString());
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(true);
                }
                catch
                {
                }
                return (-1, output.ToString());
            }
            catch (Exception ex)
            {
                return (-1, output + ex.Message);
            }
        }
    }
}
