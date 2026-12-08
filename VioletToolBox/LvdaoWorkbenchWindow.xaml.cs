using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Payload_Dumper_C_.Core;
using WpfBrush = System.Windows.Media.Brush;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfMessageBox = System.Windows.MessageBox;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace WpfApp1
{
    public partial class LvdaoWorkbenchWindow : Window
    {
        private const string DeviceModel = "CPH2653";
        private const string DeviceCodename = "sun";

        private readonly LvdaoLocalSettings _settings;
        private readonly ObservableCollection<LvdaoDocument> _documents = new();
        private readonly ObservableCollection<LvdaoArtifact> _artifacts = new();
        private readonly ObservableCollection<LvdaoIdentityRow> _identityRows = new();
        private readonly ObservableCollection<LvdaoIdentityRow> _rootRows = new();
        private readonly ObservableCollection<LvdaoProject> _projects = new();
        private readonly ObservableCollection<LvdaoKitTool> _toolkit = new();
        private readonly ObservableCollection<LvdaoPartition> _partitions = new();
        private readonly ObservableCollection<LvdaoFlashPlanItem> _flashPlan = new();
        private readonly ObservableCollection<LvdaoDeviceFile> _deviceFiles = new();
        private readonly ObservableCollection<LvdaoModuleInfo> _modules = new();
        private readonly List<LvdaoConfigField> _manifestFields = new();
        private readonly List<LvdaoConfigField> _driverFields = new();
        private readonly List<LvdaoConfigField> _managerFields = new();
        private readonly List<LvdaoConfigField> _patchFields = new();
        private readonly List<LvdaoConfigField> _zramFields = new();
        private readonly List<LvdaoConfigField> _buildFields = new();
        private readonly List<LvdaoConfigField> _allConfigFields = new();
        private readonly StringBuilder _buildLog = new();
        private readonly StringBuilder _flashLog = new();
        private readonly StringBuilder _partitionLog = new();
        private readonly StringBuilder _fileLog = new();
        private readonly StringBuilder _toolLog = new();
        private Process? _buildProcess;
        private bool _buildStoppedByUser;
        private static readonly Regex BuildStepProgressRegex = new(
            @"\[\s*(\d+)\s*/\s*(\d+)\s*\]\s*(.*?)\s+(\d{1,3})\s*%",
            RegexOptions.Compiled);
        private MainWindow? _legacyWindow;
        private CancellationTokenSource? _flashPrepareCts;
        private CancellationTokenSource? _visualFlashCts;
        private string? _flashExtractDir;
        private bool _visualFlashBusy;
        private string? _selectedDocPath;
        private bool _loadingConfig;
        private bool _cleanupRunning;
        private bool _cleanupCompleted;
        private readonly DispatcherTimer _devicePollTimer;
        private bool _devicePollInProgress;
        private int _disconnectedPolls;
        private string _lastDeviceSignature = "";
        private System.Windows.Controls.CheckBox? _flashSelectAllBox;

        public LvdaoWorkbenchWindow()
        {
            Environment.SetEnvironmentVariable("LVDAO_LOCAL_NO_UPDATE", "1");
            InitializeComponent();
            _settings = LvdaoLocalSettings.Load();
            _flashSelectAllBox = new System.Windows.Controls.CheckBox
            {
                IsThreeState = false,
                ToolTip = "全选 / 取消全选",
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                IsEnabled = false,
                Margin = new Thickness(0, 0, 6, 0)
            };
            _flashSelectAllBox.Click += FlashSelectAllBox_Click;
            var flashHeader = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            };
            flashHeader.Children.Add(_flashSelectAllBox);
            flashHeader.Children.Add(new TextBlock
            {
                Text = "刷写",
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            });
            FlashPlanGrid.Columns[0].Header = flashHeader;
            _flashPlan.CollectionChanged += FlashPlan_CollectionChanged;
            _devicePollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _devicePollTimer.Tick += DevicePollTimer_Tick;
            InitializeAllConfigFields();

            IdentityList.ItemsSource = _identityRows;
            RootList.ItemsSource = _rootRows;
            ArtifactList.ItemsSource = _artifacts;
            OverviewArtifactsGrid.ItemsSource = _artifacts;
            DocList.ItemsSource = _documents;
            ProjectList.ItemsSource = _projects;
            ToolkitList.ItemsSource = _toolkit;
            PartitionGrid.ItemsSource = _partitions;
            FlashPlanGrid.ItemsSource = _flashPlan;
            DeviceFileList.ItemsSource = _deviceFiles;
            ModuleList.ItemsSource = _modules;
            FlashWorkDirBox.Text = Path.Combine(Path.GetTempPath(), "LvdaoFlash");
            SuperMergeDirBox.Text = _settings.OutputDirectory;
            LoadLocalFirmwareLibrary();

            LoadSettingsIntoUi();
            DebloatList.ItemsSource = LvdaoDebloat.CuratedList();
            LoadProjects();
            LoadToolkit();
            LoadDocuments();
            LoadConfigIntoUi();
            try
            {
                LoadArtifacts();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"加载产物失败：{ex}");
            }

            NavList.SelectedIndex = 0;
            Loaded += async (_, _) => await RefreshOverviewAsync();
            Loaded += async (_, _) => await RefreshDriverStatusAsync();
            Closing += LvdaoWorkbenchWindow_Closing;
            _devicePollTimer.Start();
        }

        private async void DevicePollTimer_Tick(object? sender, EventArgs e) =>
            await PollDeviceAsync();

        private async Task PollDeviceAsync()
        {
            if (_devicePollInProgress || _cleanupRunning || _visualFlashBusy || _buildProcess != null
                || _flashPrepareCts != null || _visualFlashCts != null)
                return;
            if (!IsVisible || WindowState == WindowState.Minimized)
                return;

            _devicePollInProgress = true;
            try
            {
                var device = await LvdaoDeviceProbe.ProbeAsync();
                if (!device.IsOnline)
                {
                    _disconnectedPolls++;
                    if (_disconnectedPolls < 3)
                        return;

                    var offlineSignature = DeviceSignature(device);
                    if (offlineSignature == _lastDeviceSignature)
                        return;

                    _lastDeviceSignature = offlineSignature;
                    await RefreshOverviewAsync();
                    if (DevicePage.Visibility == Visibility.Visible)
                        await RefreshDeviceInfoAsync();
                    if (FlashPage.Visibility == Visibility.Visible)
                        await RefreshFlashGateAsync();
                    if (VisualFlashPage.Visibility == Visibility.Visible)
                        await RefreshVisualFlashGateAsync();
                    return;
                }

                _disconnectedPolls = 0;
                var signature = DeviceSignature(device);
                if (signature == _lastDeviceSignature)
                    return;

                await Task.Delay(1000);
                await RefreshOverviewAsync();
                if (DevicePage.Visibility == Visibility.Visible)
                    await RefreshDeviceInfoAsync();
                if (FlashPage.Visibility == Visibility.Visible)
                    await RefreshFlashGateAsync();
                if (VisualFlashPage.Visibility == Visibility.Visible)
                    await RefreshVisualFlashGateAsync();
            }
            catch
            {
            }
            finally
            {
                _devicePollInProgress = false;
            }
        }

        private static string DeviceSignature(LvdaoDeviceInfo device) =>
            $"{device.IsOnline}|{device.Mode}|{device.Serial}|{device.Firmware}|{device.Slot}";

        private void FlashPlan_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems != null)
            {
                foreach (LvdaoFlashPlanItem item in e.NewItems)
                    item.PropertyChanged += FlashPlanItem_PropertyChanged;
            }
            if (e.OldItems != null)
            {
                foreach (LvdaoFlashPlanItem item in e.OldItems)
                    item.PropertyChanged -= FlashPlanItem_PropertyChanged;
            }
            UpdateFlashSelectAllState();
        }

        private void FlashPlanItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LvdaoFlashPlanItem.IsSelected))
                UpdateFlashSelectAllState();
        }

        private void FlashSelectAllBox_Click(object sender, RoutedEventArgs e)
        {
            var select = _flashSelectAllBox?.IsChecked == true;
            foreach (var item in _flashPlan)
                item.IsSelected = select;
            UpdateFlashSelectAllState();
        }

        private void UpdateFlashSelectAllState()
        {
            if (_flashSelectAllBox == null)
                return;
            _flashSelectAllBox.IsEnabled = _flashPlan.Count > 0;
            _flashSelectAllBox.IsChecked = _flashPlan.Count > 0 && _flashPlan.All(item => item.IsSelected);
        }

        private async void LvdaoWorkbenchWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (_cleanupCompleted)
                return;
            if (_cleanupRunning)
            {
                e.Cancel = true;
                return;
            }

            if (_buildProcess != null || _visualFlashBusy || _flashPrepareCts != null)
            {
                var answer = WpfMessageBox.Show(
                    "还有编译或刷写任务在跑。关闭会中止任务并清理现场，继续吗？",
                    "确认关闭", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }

            e.Cancel = true;
            _cleanupRunning = true;
            _devicePollTimer.Stop();
            Hide();
            Window? cleanupDialog = null;
            try
            {
                cleanupDialog = ShowCleanupDialog();
                await Task.Delay(180);

                _flashPrepareCts?.Cancel();
                _visualFlashCts?.Cancel();
                try
                {
                    if (_buildProcess != null)
                        _buildProcess.Kill(entireProcessTree: true);
                }
                catch
                {
                }

                await LvdaoDeviceProbe.WaitForIdleAsync(TimeSpan.FromSeconds(3));
                for (var pass = 0; pass < 2; pass++)
                {
                    await KillProcessesAsync("adb", "scrcpy", "scrcpy-server");
                    await Task.Delay(350);
                }
                DeleteToolTempDirectories();
                await Task.Delay(250);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"关闭清理失败：{ex.Message}");
            }
            finally
            {
                cleanupDialog?.Close();
                _cleanupCompleted = true;
                _cleanupRunning = false;
                Close();
            }
        }

        private Window ShowCleanupDialog()
        {
            var dialog = new Window
            {
                Title = "正在清理",
                Width = 320,
                Height = 150,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false,
                Topmost = true,
                Content = new StackPanel
                {
                    Margin = new Thickness(22),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "雫正在清理工具痕迹，稍等喵…",
                            FontSize = 14,
                            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                            Margin = new Thickness(0, 16, 0, 16)
                        },
                        new System.Windows.Controls.ProgressBar
                        {
                            IsIndeterminate = true,
                            Height = 14
                        }
                    }
                }
            };
            dialog.Show();
            return dialog;
        }

        private static async Task KillProcessesAsync(params string[] names)
        {
            foreach (var name in names)
            {
                Process[] processes;
                try
                {
                    processes = Process.GetProcessesByName(name);
                }
                catch
                {
                    continue;
                }

                foreach (var process in processes)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                        await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(1200));
                    }
                    catch
                    {
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
        }

        private static void DeleteToolTempDirectories()
        {
            foreach (var name in new[] { "LvdaoFlash", "LvdaoApk", "LvdaoDriver" })
            {
                var path = Path.Combine(Path.GetTempPath(), name);
                try
                {
                    if (Directory.Exists(path))
                        Directory.Delete(path, true);
                }
                catch
                {
                }
            }
        }

        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (NavList.SelectedItem is not ListBoxItem item)
                return;

            var tag = item.Tag?.ToString() ?? "overview";
            OverviewPage.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
            DevicePage.Visibility = tag == "device" ? Visibility.Visible : Visibility.Collapsed;
            KernelPage.Visibility = tag == "kernel" ? Visibility.Visible : Visibility.Collapsed;
            FlashPage.Visibility = tag == "flash" ? Visibility.Visible : Visibility.Collapsed;
            VisualFlashPage.Visibility = tag == "partition" ? Visibility.Visible : Visibility.Collapsed;
            FilesPage.Visibility = tag == "files" ? Visibility.Visible : Visibility.Collapsed;
            ToolkitPage.Visibility = tag == "toolkit" ? Visibility.Visible : Visibility.Collapsed;
            ProjectsPage.Visibility = tag == "projects" ? Visibility.Visible : Visibility.Collapsed;
            DocsPage.Visibility = tag == "docs" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
            DriverPage.Visibility = tag == "driver" ? Visibility.Visible : Visibility.Collapsed;

            PageTitleText.Text = tag switch
            {
                "overview" => "总览",
                "device" => "设备",
                "kernel" => "内核工坊",
                "flash" => "刷入与救砖",
                "partition" => "可视刷写",
                "files" => "文件传输",
                "toolkit" => "精选工具",
                "projects" => "精选项目",
                "docs" => "文档",
                "settings" => "设置",
                "driver" => "驱动与连接",
                _ => "总览"
            };

            PageSubtitleText.Text = tag switch
            {
                "overview" => "只伺候 CPH2653 的本地内核工作台 · 雫的地盘",
                "device" => "设备信息、快捷重启和自检",
                "kernel" => "勾选配置、生成覆盖层，再驱动原 build.sh",
                "flash" => "先备份再写入；门禁不过不准刷",
                "partition" => "分区备份、OFP/OTA/payload 解包与欧加线刷",
                "files" => "直接调用本机 adb，默认从 /sdcard/ 开始",
                "toolkit" => "把别人的好方法接成本地一键动作",
                "projects" => "只做索引，不改别人的仓库",
                "docs" => "只索引你挑的本地文档，雫不会乱翻",
                "settings" => "路径、WSL 发行版和本地状态",
                "driver" => "驱动的事交给雫",
                _ => string.Empty
            };

            if (tag == "overview")
            {
                OverviewScroll.ScrollToTop();
                _ = RefreshOverviewAsync();
            }
            else if (tag == "device")
            {
                DeviceScroll.ScrollToTop();
                _ = RefreshDeviceInfoAsync();
                _ = RefreshDriverStatusAsync();
            }
            else if (tag == "kernel")
            {
                UpdateKernelSetupVisibility();
            }
            else if (tag == "flash")
                _ = RefreshFlashGateAsync();
            else if (tag == "partition")
                _ = RefreshVisualFlashGateAsync();
            else if (tag == "driver")
                _ = RefreshDriverStatusAsync();
        }

        private void Chrome_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
                return;
            }
            if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
                DragMove();
        }

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState.Minimized;

        private void MaximizeWindow_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;

        private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

        private async void RefreshCurrentPage_Click(object sender, RoutedEventArgs e)
        {
            await RefreshOverviewAsync();
            await RefreshFlashGateAsync();
            if (DriverPage.Visibility == Visibility.Visible)
                await RefreshDriverStatusAsync();
            if (DevicePage.Visibility == Visibility.Visible)
                await RefreshDeviceInfoAsync();
        }

        private async void ReconnectDevice_Click(object sender, RoutedEventArgs e)
        {
            StatusText.Text = "雫正在重连 ADB…";
            var adb = LvdaoShell.FindTool("adb");
            if (adb != null)
            {
                await LvdaoShell.RunAsync(adb, "reconnect offline");
                await Task.Delay(1500);
            }
            await RefreshOverviewAsync();
            if (DriverPage.Visibility == Visibility.Visible)
                await RefreshDriverStatusAsync();
        }

        private async Task RefreshOverviewAsync()
        {
            StatusText.Text = "雫正在找设备…";
            var device = await LvdaoDeviceProbe.ProbeAsync();
            _lastDeviceSignature = DeviceSignature(device);
            var gate = LvdaoDeviceProbe.EvaluateGate(device, EffectiveOosVersion());
            var identity = await LvdaoDeviceProbe.ProbeIdentityAsync(device);

            SidebarDeviceText.Text = device.IsOnline
                ? device.FastbootInfoUnavailable
                    ? "Fastboot · 信息读取失败"
                    : $"{device.Model} · {LvdaoDeviceProbe.DescribeMode(device.Mode)}"
                : "还没连上";
            SidebarKernelText.Text = identity.Summary;

            OverviewDeviceName.Text = device.IsOnline
                ? device.FastbootInfoUnavailable
                    ? "Fastboot 设备 · 信息读取失败"
                    : $"{device.Model} · {device.Codename}"
                : "没找到设备";
            var deviceFirmware = string.IsNullOrWhiteSpace(device.Firmware)
                ? "固件号未读（需回系统确认）"
                : device.Firmware;
            var deviceAndroid = string.IsNullOrWhiteSpace(device.AndroidVersion)
                ? "--"
                : device.AndroidVersion;
            var deviceSlot = string.IsNullOrWhiteSpace(device.Slot) ? "--" : device.Slot;
            OverviewDeviceDetail.Text = device.IsOnline
                ? $"{deviceFirmware}\nAndroid {deviceAndroid} · 槽位 {deviceSlot} · 序列号 {device.Serial}"
                : "插好 USB，确认调试开着哦。";
            OverviewModeText.Text = LvdaoDeviceProbe.DescribeMode(device.Mode).ToUpperInvariant();
            OverviewGateText.Text = gate.Passed
                ? $"门禁：通过 · {gate.Reason}"
                : $"门禁：未通过 · {gate.Reason}";
            OverviewGateText.Foreground = gate.Passed
                ? (WpfBrush)FindResource("LvdaoSuccessBrush")
                : (WpfBrush)FindResource("LvdaoDangerBrush");

            _identityRows.Clear();
            foreach (var row in identity.Rows)
                _identityRows.Add(row);

            _rootRows.Clear();
            _rootRows.Add(new LvdaoIdentityRow("Root", identity.RootGranted ? "可用（su -c id）" : "不可用"));
            _rootRows.Add(new LvdaoIdentityRow("管理器", identity.Manager));
            _rootRows.Add(new LvdaoIdentityRow("模块数", identity.ModuleCount.ToString()));
            _rootRows.Add(new LvdaoIdentityRow("boot_a 哈希", identity.BootHash));

            LoadArtifacts();
            StatusText.Text = $"上次检测 {DateTime.Now:HH:mm:ss}";
        }

        private async Task RefreshFlashGateAsync()
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            var gate = LvdaoDeviceProbe.EvaluateGate(device, EffectiveOosVersion());
            FlashGateText.Text = gate.Passed
                ? $"通过 · {device.Model} / {device.Codename} / {device.Firmware}"
                : $"未通过 · {gate.Reason}";
            FlashGateText.Foreground = gate.Passed
                ? (WpfBrush)FindResource("LvdaoSuccessBrush")
                : (WpfBrush)FindResource("LvdaoDangerBrush");
        }

        private void LoadSettingsIntoUi()
        {
            ProjectRootBox.Text = _settings.ProjectRoot;
            BuildDirBox.Text = _settings.BuildDirectory;
            OutputDirBox.Text = _settings.OutputDirectory;
            WslDistroBox.Text = _settings.WslDistro;
            FirmwareDirBox.Text = _settings.FirmwareDirectory;
            StockImagesDirBox.Text = _settings.StockImagesParent;
            OosVersionBox.Text = _settings.OosVersion;
            DocSourceText.Text = _settings.DocsDirectory;
            UpdateStockImagesHint();
        }

        private string EffectiveOosVersion()
        {
            var value = OosVersionBox?.Text.Trim();
            if (string.IsNullOrWhiteSpace(value))
                value = _settings.OosVersion;
            if (!string.IsNullOrWhiteSpace(value))
                return value.TrimStart('v', 'V');

            var parent = StockImagesDirBox?.Text.Trim();
            if (string.IsNullOrWhiteSpace(parent))
                parent = _settings.StockImagesParent;
            if (string.IsNullOrWhiteSpace(parent))
                return string.Empty;
            var name = Path.GetFileName(parent.TrimEnd('\\', '/'));
            return Regex.IsMatch(name, @"^\d+(?:\.\d+)+$") ? name : string.Empty;
        }

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            _settings.ProjectRoot = ProjectRootBox.Text.Trim();
            _settings.BuildDirectory = BuildDirBox.Text.Trim();
            _settings.OutputDirectory = OutputDirBox.Text.Trim();
            _settings.WslDistro = WslDistroBox.Text.Trim();
            _settings.FirmwareDirectory = FirmwareDirBox.Text.Trim();
            _settings.StockImagesParent = StockImagesDirBox.Text.Trim();
            _settings.OosVersion = OosVersionBox.Text.Trim();
            _settings.Save();
            LoadLocalFirmwareLibrary();
            DocSourceText.Text = _settings.DocsDirectory;
            UpdateStockImagesHint();
            LoadDocuments();
            LoadArtifacts();
            LoadConfigIntoUi();
            UpdateKernelSetupVisibility();
            StatusText.Text = "设置保存好了～";
        }

        private void ChooseStockImagesDir_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "选择原厂镜像的上级目录",
                Multiselect = false
            };
            if (Directory.Exists(StockImagesDirBox.Text.Trim()))
                dialog.InitialDirectory = StockImagesDirBox.Text.Trim();
            if (dialog.ShowDialog(this) == true)
            {
                StockImagesDirBox.Text = dialog.FolderName;
                UpdateStockImagesHint();
            }
        }

        private void StockImagesDirBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded)
                return;
            UpdateStockImagesHint();
            if (!_loadingConfig)
                UpdateConfigPreview();
        }

        private void UpdateStockImagesHint()
        {
            if (StockImagesHint == null || StockImagesDirBox == null)
                return;

            var input = StockImagesDirBox.Text.Trim();
            if (input.Length == 0)
            {
                StockImagesHint.Text =
                    "填包含 images 的上级目录（例如 D:\\OOS\\17.0.1.202），雫会自动找 boot.img；留空则沿用 config.sh。";
                StockImagesHint.Foreground = (WpfBrush)FindResource("LvdaoTextSecondaryBrush");
                return;
            }

            var stock = LvdaoStockImages.Resolve(input);
            if (stock == null)
            {
                StockImagesHint.Text = $"没在 {input} 下找到 images\\boot.img；可以再往上一层选固件根目录。";
                StockImagesHint.Foreground = (WpfBrush)FindResource("LvdaoDangerBrush");
                return;
            }

            StockImagesHint.Text = $"已识别：{stock.ImagesDirectory}\\boot.img\n构建时自动写入 STOCK_BOOT / STOCK_IMAGES";
            StockImagesHint.Foreground = (WpfBrush)FindResource("LvdaoSuccessBrush");
        }

        private void LoadConfigIntoUi()
        {
            if (string.IsNullOrWhiteSpace(_settings.BuildDirectory))
            {
                ConfigPreviewBox.Text = "还没选内核工程目录。先去上面指一下 kernel-docs 的 release\\build 吧。";
                return;
            }

            var configPath = Path.Combine(_settings.BuildDirectory, "config.sh");
            if (!File.Exists(configPath))
            {
                ConfigPreviewBox.Text = $"找不到 {configPath}";
                return;
            }

            _loadingConfig = true;
            var values = LvdaoConfigOverlay.ParseBashConfig(File.ReadAllText(configPath));
            FeatBbg.IsChecked = IsEnabled(values, "FEAT_BBG", "1");
            FeatNetfilter.IsChecked = IsEnabled(values, "FEAT_NETFILTER", "1");
            FeatCcm.IsChecked = IsEnabled(values, "FEAT_CCM", "1");
            FeatUnicode.IsChecked = IsEnabled(values, "FEAT_UNICODE_BYPASS", "1");
            FeatHmbird.IsChecked = IsEnabled(values, "FEAT_SCHED_HMBIRD", "1");
            FeatDroidSpaces.IsChecked = IsEnabled(values, "FEAT_DROID_SPACES", "1");
            FeatSusfs.IsChecked = IsEnabled(values, "FEAT_SUSFS", "1");
            FeatRekernel.IsChecked = IsEnabled(values, "FEAT_REKERNEL", "1");
            FeatZramLz4kd.IsChecked = IsEnabled(values, "FEAT_ZRAM_LZ4KD", "1");
            FeatZramLz4k.IsChecked = IsEnabled(values, "FEAT_ZRAM_LZ4K", "0");

            KernelSuffixBox.Text = values.GetValueOrDefault("KERNEL_SUFFIX", "4k");
            BuildTimeBox.Text = values.GetValueOrDefault("BUILD_TIME", "auto");
            BuildUserBox.Text = values.GetValueOrDefault("BUILD_USER_NAME", "lvdao222");
            BuildJobsBox.Text = values.GetValueOrDefault("BUILD_JOBS", "6");
            var managerOverride = values.GetValueOrDefault("MANAGER_VERSION_OVERRIDE", "");
            ManagerResignToggle.IsChecked = !string.IsNullOrWhiteSpace(managerOverride);
            ManagerVersionBox.Text = managerOverride;
            ManagerVersionBox.IsEnabled = ManagerResignToggle.IsChecked == true;
            LoadAllConfigFields(values);
            _loadingConfig = false;
            UpdateConfigPreview();
        }

        private static bool IsEnabled(IReadOnlyDictionary<string, string> values, string key, string fallback) =>
            values.GetValueOrDefault(key, fallback).Trim() == "1";

        private void ConfigInput_Changed(object sender, RoutedEventArgs e)
        {
            if (!_loadingConfig)
                UpdateConfigPreview();
        }

        private LvdaoConfigOverlay BuildOverlay()
        {
            var overlay = new LvdaoConfigOverlay
            {
                Values =
                {
                    ["FEAT_BBG"] = FeatBbg.IsChecked == true ? "1" : "0",
                    ["FEAT_NETFILTER"] = FeatNetfilter.IsChecked == true ? "1" : "0",
                    ["FEAT_CCM"] = FeatCcm.IsChecked == true ? "1" : "0",
                    ["FEAT_UNICODE_BYPASS"] = FeatUnicode.IsChecked == true ? "1" : "0",
                    ["FEAT_SCHED_HMBIRD"] = FeatHmbird.IsChecked == true ? "1" : "0",
                    ["FEAT_DROID_SPACES"] = FeatDroidSpaces.IsChecked == true ? "1" : "0",
                    ["FEAT_SUSFS"] = FeatSusfs.IsChecked == true ? "1" : "0",
                    ["FEAT_REKERNEL"] = FeatRekernel.IsChecked == true ? "1" : "0",
                    ["FEAT_ZRAM_LZ4KD"] = FeatZramLz4kd.IsChecked == true ? "1" : "0",
                    ["FEAT_ZRAM_LZ4K"] = FeatZramLz4k.IsChecked == true ? "1" : "0",
                    ["KERNEL_SUFFIX"] = KernelSuffixBox.Text.Trim(),
                    ["BUILD_USER_NAME"] = BuildUserBox.Text.Trim(),
                    ["BUILD_JOBS"] = BuildJobsBox.Text.Trim()
                }
            };

            var rawTime = BuildTimeBox.Text.Trim();
            if (rawTime.Length == 0)
                overlay.Values["BUILD_TIME"] = "auto";
            else if (rawTime != "-1")
                overlay.Values["BUILD_TIME"] = rawTime.Equals("F", StringComparison.OrdinalIgnoreCase)
                    ? DateTime.UtcNow.ToString("yyyyMMdd-HHmm")
                    : rawTime;

            if (ManagerResignToggle.IsChecked == true)
            {
                var version = ManagerVersionBox.Text.Trim();
                if (version.Length > 0)
                    overlay.Values["MANAGER_VERSION_OVERRIDE"] = version;
            }
            else
            {
                overlay.Values["MANAGER_VERSION_OVERRIDE"] = "";
            }

            foreach (var field in _allConfigFields)
                overlay.Values[field.Key] = field.Value;

            var stockInput = StockImagesDirBox?.Text.Trim();
            if (string.IsNullOrWhiteSpace(stockInput))
                stockInput = _settings.StockImagesParent;
            var stock = LvdaoStockImages.Resolve(stockInput);
            if (stock != null)
            {
                overlay.Values["STOCK_BOOT"] = LvdaoPaths.ToWslPath(stock.BootImage);
                overlay.Values["STOCK_IMAGES"] = LvdaoPaths.ToWslPath(stock.ImagesDirectory);
            }

            return overlay;
        }

        private void ManagerResign_Changed(object sender, RoutedEventArgs e)
        {
            if (ManagerVersionBox != null)
                ManagerVersionBox.IsEnabled = ManagerResignToggle.IsChecked == true;
            if (!_loadingConfig)
                UpdateConfigPreview();
        }

        private static LvdaoConfigField TextField(string key, string label, string hint = "") =>
            new() { Key = key, Label = label, Hint = hint, Kind = "text" };

        private static LvdaoConfigField ToggleField(string key, string label, string hint = "") =>
            new() { Key = key, Label = label, Hint = hint, Kind = "toggle" };

        private static LvdaoConfigField ComboField(string key, string label, string[] options, string hint = "") =>
            new() { Key = key, Label = label, Hint = hint, Kind = "combo", Options = options };

        private void InitializeAllConfigFields()
        {
            _manifestFields.AddRange(new[]
            {
                TextField("MANIFEST_REPO", "清单仓库"),
                TextField("MANIFEST_BRANCH", "清单分支"),
                TextField("MANIFEST_XML", "清单 XML"),
                TextField("MANIFEST_COMMIT", "清单 commit", "留空 = 用最新"),
                TextField("COMMON_COMMIT", "common commit", "留空 = 不锁定"),
                TextField("SYNC_JOBS", "repo sync 并发"),
                ToggleField("SHALLOW_SYNC", "浅同步")
            });

            _driverFields.AddRange(new[]
            {
                TextField("BAKASU_REPO", "BakaSU 仓库"),
                TextField("BAKASU_MANAGER_BRANCH", "管理器分支"),
                TextField("BAKASU_BRANCH", "驱动分支"),
                TextField("BAKASU_COMMIT", "驱动 commit", "留空 = 自动跟最新 CI"),
                TextField("BAKASU_CI_MAX_ATTEMPTS", "CI 最多尝试次数"),
                ComboField("KSU_VERSION_MODE", "驱动版本模式", new[] { "ci", "manual" }, "ci = 与 CI 同源；manual = 用下面的版本号"),
                TextField("KSU_VERSION_OVERRIDE", "手动版本号", "仅 manual 模式生效"),
                TextField("KSU_FULL_NAME_FORMAT", "完整版本名")
            });

            _managerFields.AddRange(new[]
            {
                ComboField("MANAGER_FETCH", "APK 来源", new[] { "ci", "release", "local", "none" }),
                TextField("MANAGER_APK_URL", "APK 下载地址", "release 模式可选"),
                TextField("MANAGER_APK", "本地 APK 路径", "local 模式使用"),
                TextField("GITHUB_TOKEN", "GitHub Token"),
                TextField("GITHUB_TOKEN_FILE", "Token 文件路径"),
                TextField("MANAGER_KEYSTORE", "签名 keystore 路径"),
                TextField("MANAGER_KEYSTORE_PASS", "keystore 密码"),
                TextField("MANAGER_KEY_ALIAS", "key alias"),
                TextField("MANAGER_KEY_PASS", "key 密码")
            });

            _patchFields.AddRange(new[]
            {
                TextField("SUSFS_SOURCE", "SUSFS 来源", "latest 或指定版本"),
                ToggleField("SUSFS_USE_DEV", "SUSFS 开发分支"),
                TextField("SUSFS_REPO", "SUSFS 仓库"),
                TextField("SUSFS_BRANCH", "SUSFS 分支"),
                TextField("SUSFS_COMMIT", "SUSFS commit", "留空 = 最新"),
                TextField("SUSFS_MAX_ROLLBACK", "SUSFS 最大回退"),
                TextField("SUSFS_CLONE_DEPTH", "SUSFS clone 深度"),
                TextField("SUSFS_VERSION_EXPECT", "SUSFS 期望版本"),
                TextField("REKERNEL_REPO", "Re-Kernel 仓库"),
                TextField("REKERNEL_BRANCH", "Re-Kernel 分支"),
                TextField("REKERNEL_COMMIT", "Re-Kernel commit"),
                TextField("BBG_REPO", "BBG 仓库"),
                ToggleField("BBG_BLOCK_BOOT", "BBG 阻止 boot"),
                ToggleField("BBG_BLOCK_RECOVERY", "BBG 阻止 recovery")
            });

            _zramFields.AddRange(new[]
            {
                ToggleField("FEAT_ZRAM_LZ4K_OPLUS", "ZRAM LZ4K_OPLUS"),
                TextField("ZRAM_DEF_COMP", "ZRAM 默认算法", "留空 = 脚本自动选"),
                TextField("ZRAM_SIZE", "ZRAM 大小（字节）"),
                TextField("KPM_MODE", "KPM 模式"),
                TextField("KPN_TOOLS_DIR", "KPN 工具目录")
            });

            _buildFields.AddRange(new[]
            {
                TextField("ARTIFACT_PREFIX", "产物前缀"),
                TextField("BUILD_RETRY", "编译失败重试次数"),
                TextField("PROGRESS_UNITS", "进度单元总数", "留空 = 3100"),
                ToggleField("RUN_ABI_GATE", "ABI 门禁"),
                ToggleField("MAKE_AK3", "打包 AK3"),
                ToggleField("MAKE_BOOT_IMG", "打包 boot.img"),
                ToggleField("KEEP_BUILD_LOG", "保留构建日志"),
                TextField("WORK_DIR", "WSL 工作目录"),
                TextField("OUTPUT_DIR", "WSL 输出目录")
            });

            _allConfigFields.AddRange(_manifestFields);
            _allConfigFields.AddRange(_driverFields);
            _allConfigFields.AddRange(_managerFields);
            _allConfigFields.AddRange(_patchFields);
            _allConfigFields.AddRange(_zramFields);
            _allConfigFields.AddRange(_buildFields);

            foreach (var field in _allConfigFields)
                field.PropertyChanged += (_, _) =>
                {
                    if (!_loadingConfig)
                        UpdateConfigPreview();
                };

            ManifestConfigList.ItemsSource = _manifestFields;
            DriverConfigList.ItemsSource = _driverFields;
            ManagerConfigList.ItemsSource = _managerFields;
            PatchConfigList.ItemsSource = _patchFields;
            ZramConfigList.ItemsSource = _zramFields;
            BuildConfigList.ItemsSource = _buildFields;
        }

        private void LoadAllConfigFields(IReadOnlyDictionary<string, string> values)
        {
            foreach (var field in _allConfigFields)
            {
                var value = values.GetValueOrDefault(field.Key, "");
                if (string.IsNullOrWhiteSpace(value) && field.Options.Count > 0)
                    value = field.Options[0];
                field.Value = value;
            }
        }

        private void UpdateConfigPreview()
        {
            if (string.IsNullOrWhiteSpace(_settings.BuildDirectory))
            {
                ConfigPreviewBox.Text = "还没选内核工程目录。";
                return;
            }
            ConfigPreviewBox.Text = BuildOverlay().Render(Path.Combine(_settings.BuildDirectory, "config.sh"));
        }

        private void SaveConfigOverlay_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_settings.BuildDirectory))
            {
                UpdateKernelSetupVisibility();
                StatusText.Text = "先选内核工程目录哦";
                return;
            }
            var overlay = BuildOverlay();
            var configPath = Path.Combine(_settings.BuildDirectory, "config.sh");
            var path = Path.Combine(_settings.BuildDirectory, "config.local.sh");
            var diff = overlay.RenderDiff(configPath);
            var backup = path + ".bak";
            if (File.Exists(path))
                File.Copy(path, backup, true);
            File.WriteAllText(path, overlay.Render(configPath), new UTF8Encoding(false));
            ConfigPreviewBox.Text = diff;
            StatusText.Text = $"写好了：{path}（备份 {Path.GetFileName(backup)}）";
        }

        private async void DryRunBuild_Click(object sender, RoutedEventArgs e) => await RunBuildAsync(true);

        private async void StartBuild_Click(object sender, RoutedEventArgs e) => await RunBuildAsync(false);

        private void StopBuild_Click(object sender, RoutedEventArgs e)
        {
            if (_buildProcess is { HasExited: false })
            {
                try
                {
                    _buildProcess.Kill(true);
                    _buildStoppedByUser = true;
                    BuildStatusText.Text = "收到，正在停";
                }
                catch (Exception ex)
                {
                    BuildStatusText.Text = $"停不下来：{ex.Message}";
                }
            }
        }

        private async Task RunBuildAsync(bool dryRun)
        {
            if (_buildProcess is { HasExited: false })
            {
                BuildStatusText.Text = "已经有一个构建在跑了";
                return;
            }

            if (string.IsNullOrWhiteSpace(_settings.BuildDirectory))
            {
                UpdateKernelSetupVisibility();
                BuildStatusText.Text = "先选内核工程目录哦";
                return;
            }

            var overlayPath = Path.Combine(_settings.BuildDirectory, "config.local.sh");
            SaveConfigOverlay_Click(this, new RoutedEventArgs());

            var script = Path.Combine(_settings.BuildDirectory, "build.sh");
            if (!File.Exists(script))
            {
                BuildStatusText.Text = $"找不到 {script}";
                return;
            }

            BuildProgressBar.Value = 0;
            BuildProgressBar.IsIndeterminate = false;
            BuildProgressText.Text = "准备中…";
            _buildStoppedByUser = false;

            var args = new List<string>
            {
                "-d", _settings.WslDistro, "--", "bash", "-lc",
                $"cd {LvdaoPaths.ShellQuote(LvdaoPaths.ToWslPath(_settings.BuildDirectory))} && stdbuf -oL -eL bash build.sh --config {LvdaoPaths.ShellQuote(LvdaoPaths.ToWslPath(overlayPath))}" + (dryRun ? " --dry-run" : "")
            };

            _buildLog.Clear();
            _buildLog.AppendLine($"> wsl {string.Join(" ", args)}");
            BuildStatusText.Text = dryRun ? "雫在跑 dry-run…" : "雫在编译…";

            var psi = new ProcessStartInfo
            {
                FileName = "wsl.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in args)
                psi.ArgumentList.Add(arg);

            try
            {
                _buildProcess = Process.Start(psi);
                if (_buildProcess == null)
                {
                    BuildStatusText.Text = "启动不了 wsl.exe";
                    return;
                }

                _buildProcess.OutputDataReceived += (_, ev) => AppendBuildLog(ev.Data);
                _buildProcess.ErrorDataReceived += (_, ev) => AppendBuildLog(ev.Data);
                _buildProcess.BeginOutputReadLine();
                _buildProcess.BeginErrorReadLine();

                await _buildProcess.WaitForExitAsync();
                var code = _buildProcess.ExitCode;
                BuildStatusText.Text = _buildStoppedByUser
                    ? "已停止"
                    : code == 0
                        ? (dryRun ? "dry-run 通过～" : "编译完成喵")
                        : $"编译失败，退出码 {code}";
                if (code == 0)
                {
                    BuildProgressBar.Value = 100;
                    BuildProgressText.Text = "完成 · 100%";
                }
                else if (_buildStoppedByUser)
                {
                    BuildProgressText.Text = $"已停止，停在 {BuildProgressBar.Value:0}%";
                }
                else
                {
                    BuildProgressText.Text = $"失败，停在 {BuildProgressBar.Value:0}%";
                }
                LoadArtifacts();
            }
            catch (Exception ex)
            {
                BuildStatusText.Text = $"启动构建失败：{ex.Message}";
                _buildLog.AppendLine(ex.ToString());
            }
            finally
            {
                _buildProcess?.Dispose();
                _buildProcess = null;
            }
        }

        private void AppendBuildLog(string? line)
        {
            if (line == null)
                return;
            Dispatcher.Invoke(() =>
            {
                AppendLogLine(ConfigPreviewBox, _buildLog, line);

                var match = BuildStepProgressRegex.Match(line);
                if (match.Success
                    && int.TryParse(match.Groups[1].Value, out var step)
                    && int.TryParse(match.Groups[2].Value, out var total)
                    && int.TryParse(match.Groups[4].Value, out var percent))
                {
                    var name = match.Groups[3].Value.Trim();
                    BuildProgressBar.Value = Math.Clamp(percent, 0, 100);
                    BuildProgressText.Text = $"{step}/{total} 步 · {name} · {percent}%";
                }
            });
        }

        private void LoadArtifacts()
        {
            _artifacts.Clear();
            if (!Directory.Exists(_settings.OutputDirectory))
                return;

            var root = new DirectoryInfo(_settings.OutputDirectory);
            var files = new List<FileInfo>();
            try
            {
                files.AddRange(root.GetFiles("*", SearchOption.TopDirectoryOnly));
                foreach (var package in root.EnumerateDirectories()
                             .Where(d => Regex.IsMatch(d.Name, @"^\d{8}-\d{4}-[0-9a-fA-F]{7,40}$")))
                {
                    files.AddRange(package.GetFiles("*", SearchOption.TopDirectoryOnly));
                }
            }
            catch
            {
            }

            var latest = files
                .Where(f => f.Name.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
                         || f.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                         || f.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTime)
                .Take(40);

            foreach (var file in latest)
            {
                _artifacts.Add(new LvdaoArtifact
                {
                    Name = Path.GetRelativePath(root.FullName, file.FullName),
                    FullPath = file.FullName,
                    Size = $"{file.Length / 1024d / 1024d:F1} MB",
                    Time = file.LastWriteTime.ToString("MM-dd HH:mm")
                });
            }
        }

        private void ArtifactList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (ArtifactList.SelectedItem is LvdaoArtifact artifact)
                LvdaoShell.OpenPath(artifact.FullPath);
        }

        private void OpenOutputFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Directory.Exists(_settings.OutputDirectory))
                LvdaoShell.OpenPath(_settings.OutputDirectory);
        }

        private void OpenNotice_Click(object sender, RoutedEventArgs e)
        {
            var notice = Path.Combine(AppContext.BaseDirectory, "NOTICE.md");
            if (File.Exists(notice))
            {
                LvdaoShell.OpenPath(notice);
                return;
            }

            var license = Path.Combine(AppContext.BaseDirectory, "LICENSE");
            if (File.Exists(license))
                LvdaoShell.OpenPath(license);
            else
                WpfMessageBox.Show("找不到 NOTICE.md 或 LICENSE。源码与许可见 https://github.com/lvdao222/Lvdao-Tool",
                    "许可与署名", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OpenUpstreamRepo_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://github.com/Smart-Paocai/VioletToolBox",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"打开失败：{ex.Message}", "上游仓库", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BrowseFlashImage_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new WpfOpenFileDialog
            {
                Filter = "boot 镜像|*.img|所有文件|*.*",
                InitialDirectory = Directory.Exists(_settings.OutputDirectory)
                    ? _settings.OutputDirectory
                    : _settings.ProjectRoot
            };
            if (dialog.ShowDialog() == true)
                FlashImageBox.Text = dialog.FileName;
        }

        private async void BackupBoot_Click(object sender, RoutedEventArgs e) =>
            await RunFlashScriptAsync(new[] { "-Mode", "Backup" });

        private async void VerifyDevice_Click(object sender, RoutedEventArgs e) =>
            await RunFlashScriptAsync(new[] { "-Mode", "Verify" });

        private async void RescueBoot_Click(object sender, RoutedEventArgs e)
        {
            if (WpfMessageBox.Show("要刷回原厂 boot 吗？只写 boot 分区，不碰 userdata。", "救砖确认",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            await RunFlashScriptAsync(new[] { "-Mode", "Rescue", "-Yes" });
        }

        private async void FlashBoot_Click(object sender, RoutedEventArgs e)
        {
            var image = FlashImageBox.Text.Trim();
            if (!File.Exists(image))
            {
                WpfMessageBox.Show("先选一个存在的 boot 镜像。", "刷不了", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var device = await LvdaoDeviceProbe.ProbeAsync();
            var gate = LvdaoDeviceProbe.EvaluateGate(device, EffectiveOosVersion());
            if (!gate.Passed)
            {
                WpfMessageBox.Show($"设备门禁没过：{gate.Reason}", "门禁不让刷", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (WpfMessageBox.Show($"准备把\n{image}\n写进 {device.Model} 的 boot 分区。\n\n会先备份当前 boot。继续吗？",
                    "刷入确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            await RunFlashScriptAsync(new[] { "-Mode", "Flash", "-Image", image });
        }

        private async Task RunFlashScriptAsync(IReadOnlyList<string> arguments)
        {
            var script = Path.Combine(_settings.ProjectRoot, "release", "flash", "flash.ps1");
            if (!File.Exists(script))
            {
                FlashLogBox.Text = $"找不到 {script}";
                return;
            }

            FlashLogBox.Text += $"\n> powershell -File \"{script}\" {string.Join(" ", arguments)}\n";
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(script);
            foreach (var argument in arguments)
                psi.ArgumentList.Add(argument);

            try
            {
                using var process = Process.Start(psi);
                if (process == null)
                    return;
                var output = await process.StandardOutput.ReadToEndAsync();
                var error = await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                FlashLogBox.Text += output + error + $"\n退出码 {process.ExitCode}\n";
                FlashLogBox.ScrollToEnd();
            }
            catch (Exception ex)
            {
                FlashLogBox.Text += ex.Message + "\n";
            }
        }

        private void LoadDocuments()
        {
            _documents.Clear();
            var root = _settings.DocsDirectory;
            if (DocsEmptyHint != null)
                DocsEmptyHint.Visibility = string.IsNullOrWhiteSpace(root) ? Visibility.Visible : Visibility.Collapsed;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                DocList.ItemsSource = null;
                return;
            }

            var files = Directory.EnumerateFiles(root, "*.md", SearchOption.TopDirectoryOnly)
                .Concat(Directory.Exists(Path.Combine(root, "release", "docs"))
                    ? Directory.EnumerateFiles(Path.Combine(root, "release", "docs"), "*.md", SearchOption.TopDirectoryOnly)
                    : Enumerable.Empty<string>())
                .Where(path => !path.EndsWith("HANDOFF_v2.md", StringComparison.OrdinalIgnoreCase)
                            && !path.EndsWith("HANDOFF_v3.md", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => Path.GetFileName(path));

            foreach (var path in files)
            {
                _documents.Add(new LvdaoDocument
                {
                    Title = Path.GetFileNameWithoutExtension(path),
                    Path = path,
                    Relative = Path.GetRelativePath(root, path)
                });
            }

            if (DocList.SelectedItem == null && _documents.Count > 0)
                DocList.SelectedIndex = 0;
        }

        private void ChooseDocsDirectory_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "选择本地 Markdown 文档目录"
            };
            if (Directory.Exists(_settings.DocsDirectory))
                dialog.InitialDirectory = _settings.DocsDirectory;
            if (dialog.ShowDialog() != true)
                return;

            _settings.DocsRoot = dialog.FolderName;
            _settings.Save();
            DocSourceText.Text = _settings.DocsDirectory;
            LoadDocuments();
        }

        private void LoadToolkit()
        {
            _toolkit.Clear();
            _toolkit.Add(new LvdaoKitTool(
                "本地固件库",
                "刷写 / 解包",
                "自动扫描固件目录下已解包的 OTA，选一个版本就能直接生成刷写计划，不用再手填路径。",
                "payload-dumper-go / OTA 解包思路",
                "打开固件库",
                "firmware"));
            _toolkit.Add(new LvdaoKitTool(
                "分卷 APK 安装",
                "应用安装",
                "把 .apks / .apkm 拆成多卷后用 install-multiple 一次装上，Aefyr/SAI 的做法。",
                "Aefyr/SAI",
                "选择分卷安装",
                "split-apk"));
            _toolkit.Add(new LvdaoKitTool(
                "模块启停与清理",
                "模块管理",
                "直接读 /data/adb/modules，按 disable / remove 标志启停或标记删除，不用记命令。",
                "Magisk / KernelSU 模块规范",
                "管理设备模块",
                "module-manage"));
            _toolkit.Add(new LvdaoKitTool(
                "完整性自检",
                "隐藏与完整性",
                "一次查 Root、AVB、SELinux、管理器、SUSFS 内核配置和 boot 哈希，刷完先看这里。",
                "TrickyStore / Play Integrity 排查思路",
                "运行完整性自检",
                "integrity"));
            _toolkit.Add(new LvdaoKitTool(
                "boot 镜像解析",
                "镜像分析",
                "读 boot / vendor_boot 头、kernel 与 ramdisk 大小、AVB 算法和原镜像长度，不用开 Linux。",
                "avbroot / AnyKernel3",
                "解析 boot 镜像",
                "boot-analyze"));
            _toolkit.Add(new LvdaoKitTool(
                "日志抓取",
                "诊断",
                "一条命令把 logcat 拉回本地并按时间命名，排障时不用再手敲 adb。",
                "platform-tools",
                "抓取 logcat",
                "logcat"));
            _toolkit.Add(new LvdaoKitTool(
                "Shizuku 启动",
                "提权",
                "通过 start.sh 拉起 Shizuku 服务，给需要 ADB 权限的应用临时用。",
                "RikkaApps/Shizuku",
                "启动 Shizuku",
                "shizuku"));
            _toolkit.Add(new LvdaoKitTool(
                "Super 分段合并",
                "刷写",
                "把 OFP 解出来的 super.1 / super.2… 合并回完整 super.img。",
                "FastbootEnhance 思路",
                "合并 super",
                "super"));
            _toolkit.Add(new LvdaoKitTool(
                "ROM 体检",
                "刷前检查",
                "查机型、版本、安全补丁、payload 大小与哈希、核心分区和镜像头；有问题先拦住，别刷到一半才发现。",
                "OPxFlasher 的 Verify ROM",
                "体检 ROM 包",
                "rom-inspect"));
            _toolkit.Add(new LvdaoKitTool(
                "反回滚检查",
                "刷前检查",
                "拿 ROM 版本和你手机的已装版本比，降级包直接标红；OnePlus 13 降级会爆硬件熔丝。",
                "OPxFlasher 的 ARB guard",
                "检查会不会降级",
                "arb"));
            _toolkit.Add(new LvdaoKitTool(
                "可逆精简",
                "系统瘦身",
                "按 ColorOS 常见预装清单多选移除，只影响当前用户，系统分区不动，随时能恢复。",
                "OP Debloater / OPxFlasher",
                "打开精简清单",
                "debloat"));
            _toolkit.Add(new LvdaoKitTool(
                "救援引导",
                "救砖",
                "先判断手机在系统、recovery、fastboot 还是 9008，再给对应的下一步，不用瞎试。",
                "OPxFlasher 的 Rescue",
                "判断当前状态",
                "rescue"));
            _toolkit.Add(new LvdaoKitTool(
                "开机日志诊断",
                "救砖",
                "抓 logcat / dmesg / last_kmsg，按内核崩溃、校验失败、挂载失败等规则指出卡在哪。",
                "OPxFlasher 的 Boot diagnostics",
                "抓日志并分析",
                "bootlogs"));
            _toolkit.Add(new LvdaoKitTool(
                "分区角色标注",
                "分区",
                "读分区表时标出当前槽、另一槽、super 逻辑分区和身份/校准分区，少刷错地方。",
                "OPxFlasher 的 Partition explorer",
                "读取分区表",
                "partition-role"));
        }

        private void ToolkitCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: LvdaoKitTool tool })
                RunToolkitAction(tool.Action);
        }

        private void RunToolkitAction(string action)
        {
            switch (action)
            {
                case "firmware":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 1;
                    RescanLocalFirmware_Click(this, new RoutedEventArgs());
                    break;
                case "split-apk":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    InstallSplitApk_Click(this, new RoutedEventArgs());
                    break;
                case "module-manage":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    _ = LoadModulesAsync();
                    break;
                case "integrity":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    IntegrityCheck_Click(this, new RoutedEventArgs());
                    break;
                case "boot-analyze":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 0;
                    AnalyzeBootImage_Click(this, new RoutedEventArgs());
                    break;
                case "logcat":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    CaptureLogcat_Click(this, new RoutedEventArgs());
                    break;
                case "shizuku":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    LaunchShizuku_Click(this, new RoutedEventArgs());
                    break;
                case "super":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    break;
                case "rom-inspect":
                    SelectNavigation("flash");
                    BrowseRomInspect_Click(this, new RoutedEventArgs());
                    break;
                case "arb":
                    SelectNavigation("flash");
                    CheckAntiRollback_Click(this, new RoutedEventArgs());
                    break;
                case "debloat":
                    SelectNavigation("flash");
                    LoadDebloatList_Click(this, new RoutedEventArgs());
                    break;
                case "rescue":
                    SelectNavigation("flash");
                    AssessRescue_Click(this, new RoutedEventArgs());
                    break;
                case "bootlogs":
                    SelectNavigation("flash");
                    CaptureBootLogs_Click(this, new RoutedEventArgs());
                    break;
                case "partition-role":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 0;
                    _ = LoadPartitionTableAsync();
                    break;
            }
        }

        private void LoadProjects()
        {
            _projects.Clear();
            var path = Path.Combine(AppContext.BaseDirectory, "Data", "curated-projects.json");
            if (!File.Exists(path))
                path = Path.Combine(AppContext.BaseDirectory, "curated-projects.json");
            if (!File.Exists(path))
                return;

            try
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var projects = JsonSerializer.Deserialize<List<LvdaoProject>>(File.ReadAllText(path), options)
                               ?? new List<LvdaoProject>();
                foreach (var project in projects)
                {
                    if (string.IsNullOrWhiteSpace(project.ActionLabel))
                        project.ActionLabel = project.Action switch
                        {
                            "kernel" => "打开本地内核工坊",
                            "docs" => "打开本地文档",
                            "payload" => "打开 payload 解包",
                            "ofp" => "打开 OFP 解包",
                            "partition" => "打开分区工具",
                            "fastboot" => "打开 fastboot 工具",
                            "modules" => "读取设备模块",
                            "scrcpy" => "启动 scrcpy",
                            "super" => "打开 Super 合并",
                            "files" => "打开文件传输",
                            "module-manage" => "管理设备模块",
                            "apk" => "安装 APK",
                            "split-apk" => "分卷安装",
                            "shizuku" => "启动 Shizuku",
                            "logcat" => "抓取 logcat",
                            "integrity" => "运行完整性自检",
                            "kernel-info" => "查看内核身份",
                            "boot-analyze" => "解析 boot 镜像",
                            "build" => "打开本地构建",
                            _ => string.Empty
                        };
                    _projects.Add(project);
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = $"精选项目加载失败：{ex.Message}";
            }
        }

        private void ProjectCard_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: LvdaoProject project })
                RunProjectAction(project);
        }

        private void RunProjectAction(LvdaoProject project)
        {
            switch (project.Action?.Trim().ToLowerInvariant())
            {
                case "kernel":
                    SelectNavigation("kernel");
                    break;
                case "docs":
                    SelectNavigation("docs");
                    if (!string.IsNullOrWhiteSpace(_settings.DocsDirectory))
                    {
                        var name = Path.GetFileNameWithoutExtension(project.Url);
                        var match = _documents.FirstOrDefault(doc =>
                            string.Equals(doc.Title, name, StringComparison.OrdinalIgnoreCase));
                        if (match != null)
                            DocList.SelectedItem = match;
                    }
                    break;
                case "payload":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 1;
                    BrowseFlashSource_Click(this, new RoutedEventArgs());
                    break;
                case "ofp":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 1;
                    BrowseFlashSource_Click(this, new RoutedEventArgs());
                    break;
                case "partition":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 0;
                    _ = LoadPartitionTableAsync();
                    break;
                case "fastboot":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    _ = RunFastbootVarsAsync();
                    break;
                case "modules":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    _ = LoadModulesAsync();
                    break;
                case "module-manage":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    _ = LoadModulesAsync();
                    break;
                case "apk":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    InstallApk_Click(this, new RoutedEventArgs());
                    break;
                case "split-apk":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    InstallSplitApk_Click(this, new RoutedEventArgs());
                    break;
                case "shizuku":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    LaunchShizuku_Click(this, new RoutedEventArgs());
                    break;
                case "logcat":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    CaptureLogcat_Click(this, new RoutedEventArgs());
                    break;
                case "integrity":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    IntegrityCheck_Click(this, new RoutedEventArgs());
                    break;
                case "boot-analyze":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 0;
                    AnalyzeBootImage_Click(this, new RoutedEventArgs());
                    break;
                case "kernel-info":
                    SelectNavigation("kernel");
                    _ = ShowKernelIdentityAsync();
                    break;
                case "build":
                    SelectNavigation("kernel");
                    break;
                case "scrcpy":
                    _ = LaunchScrcpyAsync();
                    break;
                case "super":
                    SelectNavigation("partition");
                    VisualFlashTabs.SelectedIndex = 2;
                    if (Directory.Exists(project.Url))
                        SuperMergeDirBox.Text = project.Url;
                    break;
                case "files":
                    SelectNavigation("files");
                    break;
                default:
                    LvdaoShell.OpenPath(project.Url);
                    break;
            }
        }

        private async void ShowKernelIdentity_Click(object sender, RoutedEventArgs e) =>
            await ShowKernelIdentityAsync();

        private async Task ShowKernelIdentityAsync()
        {
            var device = await LvdaoDeviceProbe.ProbeAsync();
            if (!device.IsOnline)
            {
                BuildStatusText.Text = "没找到 ADB 设备。";
                return;
            }

            BuildStatusText.Text = "雫正在读内核身份…";
            var identity = await LvdaoDeviceProbe.ProbeIdentityAsync(device);
            var sb = new StringBuilder();
            sb.AppendLine($"内核身份：{identity.Summary}");
            sb.AppendLine($"Root：{(identity.RootGranted ? "已授权" : "还没授权")} · 管理器：{identity.Manager}");
            sb.AppendLine($"模块数：{identity.ModuleCount}");
            foreach (var row in identity.Rows)
                sb.AppendLine($"{row.Label}：{row.Value}");
            ConfigPreviewBox.Text = sb.ToString();
            BuildStatusText.Text = "内核身份刷新好了。";
        }

        private void SelectNavigation(string tag)
        {
            foreach (var entry in NavList.Items.OfType<ListBoxItem>())
            {
                if (string.Equals(entry.Tag?.ToString(), tag, StringComparison.Ordinal))
                {
                    NavList.SelectedItem = entry;
                    return;
                }
            }
        }

        private void ProjectSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ProjectList == null || ProjectSearchHint == null)
                return;

            var query = ProjectSearchBox.Text.Trim();
            ProjectSearchHint.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
            ProjectList.ItemsSource = string.IsNullOrEmpty(query)
                ? _projects
                : _projects.Where(p =>
                    p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || p.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || p.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || p.Why.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void DocSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (DocList == null || DocSearchHint == null)
                return;

            var query = DocSearchBox.Text.Trim();
            DocSearchHint.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
            DocList.ItemsSource = string.IsNullOrEmpty(query)
                ? _documents
                : _documents.Where(d => d.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                                      || d.Relative.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void DocList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DocList.SelectedItem is not LvdaoDocument document)
                return;
            _selectedDocPath = document.Path;
            DocTitleText.Text = document.Title;
            DocViewer.Document = LvdaoMarkdown.ToFlowDocument(File.ReadAllText(document.Path));
        }

        private void OpenDocExternal_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_selectedDocPath))
                LvdaoShell.OpenPath(_selectedDocPath);
        }

        private void OpenLegacyTools_Click(object sender, RoutedEventArgs e) => OpenLegacyView("home");

        private void OpenLegacyFlash_Click(object sender, RoutedEventArgs e) => OpenLegacyView("partition");

        private void OpenLegacyView(string view)
        {
            if (_legacyWindow is { IsLoaded: true })
            {
                _legacyWindow.ShowLegacyView(view);
                _legacyWindow.Activate();
                return;
            }

            _legacyWindow = new MainWindow
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                SuppressAppShutdown = true
            };
            _legacyWindow.Closed += (_, _) => _legacyWindow = null;
            _legacyWindow.Show();
            _legacyWindow.ShowLegacyView(view);
        }
    }

    public sealed record LvdaoKitTool(
        string Name,
        string Category,
        string Description,
        string SourceName,
        string ActionLabel,
        string Action);

    public sealed class LvdaoIdentityRow
    {
        public LvdaoIdentityRow(string label, string value)
        {
            Label = label;
            Value = value;
        }

        public string Label { get; }
        public string Value { get; }
    }

    public sealed class LvdaoArtifact
    {
        public string Name { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public string Size { get; set; } = string.Empty;
        public string Time { get; set; } = string.Empty;
    }

    public sealed class LvdaoPartition
    {
        public string Name { get; set; } = string.Empty;
        public string BlockPath { get; set; } = string.Empty;
        public string SizeText { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Role { get; set; } = string.Empty;
    }

    public sealed class LvdaoDocument
    {
        public string Title { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Relative { get; set; } = string.Empty;
    }

    public sealed class LvdaoProject
    {
        public string Name { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string License { get; set; } = string.Empty;
        public string Risk { get; set; } = string.Empty;
        public string Why { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string ActionLabel { get; set; } = string.Empty;
    }

    public sealed class LvdaoLocalSettings
    {
        public string ProjectRoot { get; set; } = "";
        public string BuildDirectory { get; set; } = "";
        public string OutputDirectory { get; set; } = "";
        public string WslDistro { get; set; } = "Ubuntu-24.04";
        public string FirmwareDirectory { get; set; } = "";
        public string StockImagesParent { get; set; } = "";
        public string OosVersion { get; set; } = "";
        public string DocsRoot { get; set; } = "";
        public string DocsDirectory => DocsRoot;

        private static string SettingsPath =>
            System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LvdaoToolBox", "settings.json");

        public static LvdaoLocalSettings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                    return JsonSerializer.Deserialize<LvdaoLocalSettings>(File.ReadAllText(SettingsPath))
                           ?? new LvdaoLocalSettings();
            }
            catch
            {
            }
            return new LvdaoLocalSettings();
        }

        public void Save()
        {
            var dir = System.IO.Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    public sealed class LvdaoConfigField : INotifyPropertyChanged
    {
        private string _value = "";

        public string Key { get; init; } = "";
        public string Label { get; init; } = "";
        public string Hint { get; init; } = "";
        public string Kind { get; init; } = "text";
        public IReadOnlyList<string> Options { get; init; } = Array.Empty<string>();

        public string Value
        {
            get => _value;
            set
            {
                var next = value ?? "";
                if (_value == next)
                    return;
                _value = next;
                OnPropertyChanged(nameof(Value));
                OnPropertyChanged(nameof(IsOn));
                OnPropertyChanged(nameof(SelectedOption));
            }
        }

        public bool IsOn
        {
            get => _value.Trim() == "1";
            set => Value = value ? "1" : "0";
        }

        public string? SelectedOption
        {
            get => Options.Count == 0 ? null : (Options.Contains(_value) ? _value : Options[0]);
            set
            {
                if (!string.IsNullOrEmpty(value))
                    Value = value;
            }
        }

        public Visibility TextVisibility => Kind == "text" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ToggleVisibility => Kind == "toggle" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ComboVisibility => Kind == "combo" ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class LvdaoConfigOverlay
    {
        public Dictionary<string, string> Values { get; } = new();

        public string Render(string baseConfigPath)
        {
            var sb = new StringBuilder();
            sb.AppendLine("#!/usr/bin/env bash");
            sb.AppendLine("# Generated by LvdaoToolBox. Do not edit by hand.");
            sb.AppendLine("# 先加载原配置，再覆盖本页勾选项；原 config.sh 不会被修改。");
            sb.AppendLine($"source {LvdaoPaths.ShellQuote(LvdaoPaths.ToWslPath(baseConfigPath))} || {{");
            sb.AppendLine($"  echo \"读不到基础配置: {LvdaoPaths.ToWslPath(baseConfigPath)}\" >&2");
            sb.AppendLine("  exit 2");
            sb.AppendLine("}");
            sb.AppendLine();
            foreach (var pair in Values)
                sb.AppendLine($"{pair.Key}={Quote(pair.Value)}");
            return sb.ToString().Replace("\r\n", "\n");
        }

        public string RenderDiff(string originalPath)
        {
            var current = File.Exists(originalPath)
                ? ParseBashConfig(File.ReadAllText(originalPath))
                : new Dictionary<string, string>();
            var sb = new StringBuilder();
            sb.AppendLine("# 配置差异（原文件 -> 覆盖层）");
            foreach (var pair in Values)
            {
                current.TryGetValue(pair.Key, out var old);
                if (old == pair.Value)
                    continue;
                sb.AppendLine($"- {pair.Key}={old}");
                sb.AppendLine($"+ {pair.Key}={pair.Value}");
            }
            return sb.Length == 0 ? "# 没有差异" : sb.ToString();
        }

        public static Dictionary<string, string> ParseBashConfig(string text)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in Regex.Matches(text, @"^\s*([A-Z0-9_]+)=(.*)$", RegexOptions.Multiline))
            {
                var value = match.Groups[2].Value.Trim();
                if (value.StartsWith("'") && value.EndsWith("'") && value.Length >= 2)
                    value = value[1..^1].Replace("'\\''", "'");
                else if (value.StartsWith("\"") && value.EndsWith("\"") && value.Length >= 2)
                    value = value[1..^1];
                else
                {
                    var comment = Regex.Match(value, @"\s+#");
                    if (comment.Success)
                        value = value[..comment.Index].TrimEnd();
                }
                result[match.Groups[1].Value] = value;
            }
            return result;
        }

        private static string Quote(string value) =>
            "'" + value.Replace("'", "'\\''") + "'";
    }

    public sealed record LvdaoDeviceInfo(
        bool IsOnline,
        string Mode,
        string Serial,
        string Model,
        string Codename,
        string Firmware,
        string AndroidVersion,
        string Slot,
        string BootloaderState)
    {
        public bool SupportsAdb => Mode is "adb" or "recovery";
        public bool FastbootInfoUnavailable =>
            Mode == "fastboot-unknown"
            || (Mode is "fastboot" or "fastbootd"
                && string.IsNullOrWhiteSpace(Model)
                && string.IsNullOrWhiteSpace(Codename));
    }

    public sealed record LvdaoGateResult(bool Passed, string Reason);

    public sealed record LvdaoIdentityResult(
        string Summary,
        bool RootGranted,
        string Manager,
        int ModuleCount,
        string BootHash,
        IReadOnlyList<LvdaoIdentityRow> Rows);

    public static class LvdaoDeviceProbe
    {
        private const string FirmwarePrefix = "CPH2653_17.";
        private static readonly SemaphoreSlim ProbeLock = new(1, 1);

        public static async Task WaitForIdleAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                await ProbeLock.WaitAsync(cts.Token);
                ProbeLock.Release();
            }
            catch (OperationCanceledException)
            {
            }
        }

        public static bool IsSupportedCodename(string? codename) =>
            !string.IsNullOrWhiteSpace(codename)
            && (codename.Equals("sun", StringComparison.OrdinalIgnoreCase)
                || codename.Equals("dodge", StringComparison.OrdinalIgnoreCase));

        public static async Task<LvdaoDeviceInfo> ProbeAsync()
        {
            await ProbeLock.WaitAsync();
            try
            {
                return await ProbeCoreAsync();
            }
            finally
            {
                ProbeLock.Release();
            }
        }

        private static async Task<LvdaoDeviceInfo> ProbeCoreAsync()
        {
            var adb = LvdaoShell.FindTool("adb");
            if (adb != null)
            {
                var devices = await LvdaoShell.RunAsync(adb, "devices -l");
                var lines = devices.Split('\n')
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var line = lines.FirstOrDefault(l => Regex.IsMatch(l, @"^\S+\s+(device|recovery)(\s|$)"));
                if (line != null)
                {
                    var parts = Regex.Split(line, @"\s+");
                    var serial = parts[0].Trim();
                    var adbState = parts[1].Trim();
                    var props = await ReadPropsAsync(serial);
                    var model = props.GetValueOrDefault("ro.product.model", "");
                    var codename = props.GetValueOrDefault("ro.product.board", "");
                    if (string.IsNullOrWhiteSpace(codename))
                        codename = props.GetValueOrDefault("ro.product.device", "");
                    var firmware = props.GetValueOrDefault("ro.build.display.id", "");
                    var android = props.GetValueOrDefault("ro.build.version.release", "");
                    var slot = props.GetValueOrDefault("ro.boot.slot_suffix", "");
                    var boot = props.GetValueOrDefault("ro.boot.verifiedbootstate", "");
                    var bootmode = props.GetValueOrDefault("ro.bootmode", "");
                    if (string.IsNullOrWhiteSpace(bootmode))
                        bootmode = props.GetValueOrDefault("ro.boot.mode", "");
                    var bootCompleted = props.GetValueOrDefault("sys.boot_completed", "");
                    var inRecovery = adbState.Equals("recovery", StringComparison.OrdinalIgnoreCase)
                        || bootmode.Contains("recovery", StringComparison.OrdinalIgnoreCase)
                        || (bootCompleted != "1" && firmware.Contains("recovery", StringComparison.OrdinalIgnoreCase));
                    return new LvdaoDeviceInfo(true, inRecovery ? "recovery" : "adb", serial,
                        model, codename, firmware, android, slot, boot);
                }

                var sideload = lines.FirstOrDefault(l => Regex.IsMatch(l, @"^\S+\s+sideload(\s|$)"));
                if (sideload != null)
                {
                    var serial = Regex.Split(sideload, @"\s+")[0].Trim();
                    return new LvdaoDeviceInfo(true, "sideload", serial, "", "", "", "", "", "");
                }

                var pending = lines.FirstOrDefault(l =>
                    Regex.IsMatch(l, @"^\S+\s+(unauthorized|offline|authorizing|connecting)(\s|$)"));
                if (pending != null)
                {
                    var parts = Regex.Split(pending, @"\s+");
                    return new LvdaoDeviceInfo(false, parts[1].ToLowerInvariant(), parts[0].Trim(),
                        "", "", "", "", "", "");
                }
            }

            var fastbootDevices = await LvdaoFastboot.DevicesAsync();
            var fastbootSerial = fastbootDevices.FirstOrDefault();
            if (fastbootSerial != null)
            {
                var vars = await LvdaoFastboot.GetAllVarsAsync(fastbootSerial);
                if (string.IsNullOrWhiteSpace(vars.GetValueOrDefault("product", ""))
                    && string.IsNullOrWhiteSpace(vars.GetValueOrDefault("is-userspace", "")))
                    return new LvdaoDeviceInfo(true, "fastboot-unknown", fastbootSerial,
                        "", "", "", "", "", "");
                var product = vars.GetValueOrDefault("product", "");
                var variant = vars.GetValueOrDefault("variant", "");
                var userspace = vars.GetValueOrDefault("is-userspace", "");
                var slot = vars.GetValueOrDefault("current-slot", "");
                var unlocked = vars.GetValueOrDefault("unlocked", "");
                var secure = vars.GetValueOrDefault("secure", "");
                var model = product.StartsWith("CPH", StringComparison.OrdinalIgnoreCase)
                    ? product
                    : IsSupportedCodename(product) ? "CPH2653"
                    : string.IsNullOrWhiteSpace(variant) ? product : variant;
                var codename = product;
                if (string.IsNullOrWhiteSpace(codename))
                    codename = vars.GetValueOrDefault("ro.product.device", "");
                var boot = unlocked.Equals("yes", StringComparison.OrdinalIgnoreCase) ? "unlocked"
                    : unlocked.Equals("no", StringComparison.OrdinalIgnoreCase) ? "locked"
                    : secure.Equals("yes", StringComparison.OrdinalIgnoreCase) ? "locked"
                    : secure.Equals("no", StringComparison.OrdinalIgnoreCase) ? "unlocked"
                    : "";
                var fastbootMode = userspace.Equals("yes", StringComparison.OrdinalIgnoreCase)
                    ? "fastbootd"
                    : "fastboot";
                return new LvdaoDeviceInfo(true, fastbootMode, fastbootSerial,
                    model, codename, "", "", slot, boot);
            }

            return new LvdaoDeviceInfo(false, "none", "", "", "", "", "", "", "");
        }

        public static LvdaoGateResult EvaluateGate(LvdaoDeviceInfo device, string? expectedOosVersion = null)
        {
            if (!device.IsOnline)
            {
                var reason = device.Mode switch
                {
                    "unauthorized" => "ADB 设备还没授权，先在手机上点允许调试",
                    "offline" => "ADB 设备离线了，重新插拔数据线试试",
                    "authorizing" => "ADB 正在授权，稍等几秒再刷新",
                    _ => "未检测到设备喵"
                };
                return new LvdaoGateResult(false, reason);
            }

            if (device.FastbootInfoUnavailable)
                return new LvdaoGateResult(false,
                    "Fastboot 已连接，但 getvar 超时（读不到 product / is-userspace）；重插数据线，或重启到 Bootloader / FastbootD 再试");

            if (device.Mode is "fastboot" or "fastbootd")
            {
                var looksRight = IsSupportedCodename(device.Codename)
                    || device.Model.Contains("CPH2653", StringComparison.OrdinalIgnoreCase);
                return looksRight
                    ? new LvdaoGateResult(true,
                        $"{device.Mode} 模式 · {device.Model} / {device.Codename} · 固件号需回系统确认")
                    : new LvdaoGateResult(false,
                        $"{device.Mode} 模式读到 {device.Model} / {device.Codename}，无法确认是 CPH2653；请回系统核对");
            }

            if (device.Mode is "sideload")
                return new LvdaoGateResult(false, "Sideload 模式读不到系统属性；回系统确认型号后再操作");

            if (!string.Equals(device.Model, "CPH2653", StringComparison.OrdinalIgnoreCase))
                return new LvdaoGateResult(false, $"型号是 {device.Model}，不是 CPH2653");
            if (!IsSupportedCodename(device.Codename))
                return new LvdaoGateResult(false, $"代号是 {device.Codename}，不是 sun / dodge");

            var expected = expectedOosVersion?.Trim().TrimStart('v', 'V') ?? string.Empty;
            var actual = ExtractOosVersion(device.Firmware);
            var expectedMajor = expected.Split('.')[0];
            if (expected.Length > 0)
            {
                if (!string.IsNullOrWhiteSpace(device.AndroidVersion)
                    && expectedMajor.Length > 0
                    && !device.AndroidVersion.Equals(expectedMajor, StringComparison.OrdinalIgnoreCase))
                    return new LvdaoGateResult(false,
                        $"Android {device.AndroidVersion}，设置里的 OOS 版本是 {expected}");

                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    return new LvdaoGateResult(false,
                        $"固件是 {device.Firmware}（数字版本 {actual}），设置里的 OOS 版本是 {expected}");
            }
            else if (!device.Firmware.StartsWith(FirmwarePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return new LvdaoGateResult(false,
                    $"固件是 {device.Firmware}，不是 CPH2653 的 Android 17 包");
            }

            return new LvdaoGateResult(true, $"{device.Model} / {device.Codename} / {device.Firmware}");
        }

        private static string ExtractOosVersion(string firmware)
        {
            var match = Regex.Match(firmware ?? string.Empty,
                @"CPH2653_([0-9]+(?:\.[0-9]+)+)", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.TrimEnd('.') : string.Empty;
        }

        public static string DescribeMode(string mode) => mode switch
        {
            "adb" => "系统（ADB）",
            "recovery" => "Recovery（ADB）",
            "sideload" => "Recovery（Sideload）",
            "fastboot" => "Fastboot（Bootloader）",
            "fastbootd" => "FastbootD（用户空间）",
            "fastboot-unknown" => "Fastboot（信息读取失败）",
            "unauthorized" => "ADB 未授权",
            "offline" => "ADB 离线",
            "authorizing" => "ADB 授权中",
            _ => "未连接"
        };

        public static async Task<LvdaoIdentityResult> ProbeIdentityAsync(LvdaoDeviceInfo device)
        {
            await ProbeLock.WaitAsync();
            try
            {
                return await ProbeIdentityCoreAsync(device);
            }
            finally
            {
                ProbeLock.Release();
            }
        }

        private static async Task<LvdaoIdentityResult> ProbeIdentityCoreAsync(LvdaoDeviceInfo device)
        {
            if (!device.IsOnline)
            {
                return new LvdaoIdentityResult("还没连上", false, "还没读到", 0, "—",
                    new[] { new LvdaoIdentityRow("状态", "还没连上") });
            }

            if (device.Mode is not ("adb" or "recovery"))
            {
                var modeName = DescribeMode(device.Mode);
                return new LvdaoIdentityResult($"{modeName}，读不到 Root", false, "读不到", 0, "—",
                    new[]
                    {
                        new LvdaoIdentityRow("连接类型", modeName),
                        new LvdaoIdentityRow("设备", string.IsNullOrWhiteSpace(device.Model) ? device.Serial : device.Model),
                        new LvdaoIdentityRow("Root", "该模式读不到 /data"),
                        new LvdaoIdentityRow("固件", "回系统后再确认")
                    });
            }

            var adb = LvdaoShell.FindTool("adb") ?? "adb";
            var serialArg = string.IsNullOrWhiteSpace(device.Serial) ? string.Empty : $"-s {device.Serial} ";
            var root = await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c id\"");
            var rootGranted = root.Contains("uid=0", StringComparison.Ordinal);
            var packages = await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"pm list packages\"");
            var manager = packages.Contains("resukisu", StringComparison.OrdinalIgnoreCase) ? "ReSukiSU"
                : packages.Contains("sukisu", StringComparison.OrdinalIgnoreCase) ? "SukiSU Ultra"
                : packages.Contains("baka", StringComparison.OrdinalIgnoreCase) ? "BakaSU"
                : packages.Contains("kernelsu", StringComparison.OrdinalIgnoreCase) ? "KernelSU"
                : packages.Contains("apatch", StringComparison.OrdinalIgnoreCase) ? "APatch"
                : packages.Contains("magisk", StringComparison.OrdinalIgnoreCase) ? "Magisk"
                : "未识别";
            if (manager == "未识别")
            {
                var ksuDir = await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c 'ls /data/adb/ksu 2>/dev/null'\"");
                if (!string.IsNullOrWhiteSpace(ksuDir))
                    manager = "KernelSU 系（/data/adb/ksu）";
            }

            var moduleOutput = rootGranted
                ? await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c 'ls /data/adb/modules 2>/dev/null'\"")
                : string.Empty;
            var modules = moduleOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;

            var rekernel = rootGranted
                ? await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c 'grep -c rekernel /proc/kallsyms'\"")
                : string.Empty;
            var config = rootGranted
                ? await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c 'zcat /proc/config.gz 2>/dev/null | grep -E \\\"CONFIG_(KSU|KSU_SUSFS|REKERNEL|BBG|HMBIRD_SCHED|TCP_CONG_BBR3|NTSYNC)=\\\"'\"")
                : string.Empty;
            var hmbird = rootGranted
                ? await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c 'ls /proc/hmbird_sched 2>/dev/null | wc -l'\"")
                : string.Empty;
            var zram = rootGranted
                ? await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c 'cat /sys/block/zram0/comp_algorithm'\"")
                : string.Empty;
            var bootHash = rootGranted
                ? await LvdaoShell.RunAsync(adb, $"{serialArg}shell \"su -c 'sha256sum /dev/block/by-name/boot_a'\"")
                : string.Empty;

            var rekernelCount = ParseInt(rekernel);
            var hmbirdCount = ParseInt(hmbird);
            var zramActive = zram.Contains("[lz4kd]", StringComparison.OrdinalIgnoreCase);
            var hash = bootHash.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "—";
            var summary = rekernelCount > 0
                ? "自定义内核（Re-Kernel 符号存在）"
                : zramActive
                    ? "自定义内核（lz4kd 已注册）"
                    : "未确认";

            var rows = new List<LvdaoIdentityRow>
            {
                new("Re-Kernel 符号", rekernelCount.ToString()),
                new("HMBIRD 节点", hmbirdCount.ToString()),
                new("zram 算法", string.IsNullOrWhiteSpace(zram) ? "—" : zram.Trim()),
                new("关键配置", string.IsNullOrWhiteSpace(config) ? "—" : config.Trim().Replace("\n", "  ")),
                new("boot_a SHA256", hash),
                new("门禁型号", device.Model),
                new("固件", device.Firmware)
            };

            return new LvdaoIdentityResult(summary, rootGranted, manager, modules, hash, rows);
        }

        private static async Task<Dictionary<string, string>> ReadPropsAsync(string serial)
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            var keys = new[]
            {
                "ro.product.model",
                "ro.product.board",
                "ro.product.device",
                "ro.build.display.id",
                "ro.build.version.release",
                "ro.boot.slot_suffix",
                "ro.boot.verifiedbootstate",
                "ro.bootmode",
                "ro.boot.mode",
                "sys.boot_completed"
            };
            var command = string.Join("; ", keys.Select(k => $"echo {k}=$(getprop {k})"));
            var output = await LvdaoShell.RunAsync(
                LvdaoShell.FindTool("adb") ?? "adb",
                $"-s {serial} shell \"{command}\"");
            foreach (var raw in output.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var index = raw.IndexOf('=');
                if (index <= 0)
                    continue;
                props[raw[..index].Trim()] = raw[(index + 1)..].Trim();
            }
            return props;
        }

        private static int ParseInt(string text) =>
            int.TryParse(text.Trim(), out var value) ? value : 0;
    }

    public static class LvdaoShell
    {
        public static string? FindTool(string name)
        {
            var fromPath = Environment.GetEnvironmentVariable("PATH")?
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(dir => Path.Combine(dir.Trim(), name + ".exe"))
                .FirstOrDefault(File.Exists);
            if (fromPath != null)
                return fromPath;

            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "platform-tools", name + ".exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "platform-tools", name + ".exe"),
                $@"D:\platform-tools\{name}.exe",
                $@"C:\platform-tools\{name}.exe"
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public static async Task<string> RunAsync(string fileName, string arguments)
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

        public static void OpenPath(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }
    }

    public static class LvdaoPaths
    {
        public static string ShellQuote(string value) =>
            "'" + value.Replace("'", "'\\''") + "'";

        public static string ToWslPath(string windowsPath)
        {
            if (string.IsNullOrWhiteSpace(windowsPath))
                return windowsPath;
            var normalized = windowsPath.Replace('\\', '/');
            if (normalized.Length >= 2 && normalized[1] == ':')
                return $"/mnt/{char.ToLowerInvariant(normalized[0])}{normalized[2..]}";
            return normalized;
        }
    }

    public sealed record LvdaoStockImageInfo(string BootImage, string ImagesDirectory);

    public static class LvdaoStockImages
    {
        public static LvdaoStockImageInfo? Resolve(string? input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return null;

            var dir = input.Trim().Trim('"');
            try
            {
                if (!Directory.Exists(dir))
                    return null;

                var direct = Candidates(dir).FirstOrDefault(c => File.Exists(c.BootImage));
                if (direct != null)
                    return direct;

                var children = Directory.EnumerateDirectories(dir)
                    .OrderByDescending(VersionKey)
                    .ThenByDescending(Directory.GetLastWriteTime);
                foreach (var child in children)
                {
                    var found = Candidates(child).FirstOrDefault(c => File.Exists(c.BootImage));
                    if (found != null)
                        return found;
                }
            }
            catch
            {
            }
            return null;
        }

        private static IEnumerable<LvdaoStockImageInfo> Candidates(string dir)
        {
            yield return new LvdaoStockImageInfo(
                Path.Combine(dir, "images", "boot.img"), Path.Combine(dir, "images"));
            yield return new LvdaoStockImageInfo(
                Path.Combine(dir, "boot.img"), dir);
        }

        private static Version VersionKey(string path) =>
            Version.TryParse(Path.GetFileName(path), out var version) ? version : new Version(0, 0);
    }

    public static class LvdaoMarkdown
    {
        public static FlowDocument ToFlowDocument(string markdown)
        {
            var doc = new FlowDocument
            {
                FontFamily = new WpfFontFamily("Microsoft YaHei UI"),
                FontSize = 13,
                PagePadding = new Thickness(0),
                ColumnWidth = 10000
            };

            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index].TrimEnd();
                if (line.Length == 0)
                {
                    doc.Blocks.Add(new Paragraph(new Run("")) { Margin = new Thickness(0, 4, 0, 4) });
                    continue;
                }

                var level = line.TakeWhile(c => c == '#').Count();
                if (level > 0)
                {
                    var text = line[level..].Trim();
                    var paragraph = new Paragraph(new Run(text))
                    {
                        FontSize = level == 1 ? 24 : level == 2 ? 19 : 16,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, level == 1 ? 10 : 18, 0, 6)
                    };
                    doc.Blocks.Add(paragraph);
                    continue;
                }

                if (line.TrimStart().StartsWith("```"))
                {
                    doc.Blocks.Add(new Paragraph(new Run(line))
                    {
                        FontFamily = new WpfFontFamily("Consolas"),
                        Background = (WpfBrush)System.Windows.Application.Current.FindResource("LvdaoCodeBrush"),
                        Padding = new Thickness(8),
                        Margin = new Thickness(0, 2, 0, 2)
                    });
                    continue;
                }

                if (line.TrimStart().StartsWith("|"))
                {
                    var tableLines = new List<string>();
                    while (index < lines.Length && lines[index].TrimStart().StartsWith("|"))
                    {
                        tableLines.Add(lines[index].Trim());
                        index++;
                    }
                    index--;
                    doc.Blocks.Add(CreateTable(tableLines));
                    continue;
                }

                var body = Regex.Replace(line, @"\[([^\]]+)\]\(([^)]+)\)", "$1");
                body = Regex.Replace(body, @"`([^`]+)`", "$1");
                body = body.Replace("**", string.Empty).Replace("__", string.Empty);
                doc.Blocks.Add(new Paragraph(new Run(body.TrimStart('-', ' ')))
                {
                    Margin = new Thickness(line.TrimStart().StartsWith("- ") ? 12 : 0, 2, 0, 2)
                });
            }

            return doc;
        }

        private static Table CreateTable(IReadOnlyList<string> tableLines)
        {
            var rows = tableLines
                .Where(l => !Regex.IsMatch(l, @"^\|[\s:\-|]+\|$"))
                .Select(l => l.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray())
                .Where(cells => cells.Length > 0)
                .ToList();

            var table = new Table
            {
                CellSpacing = 0,
                BorderBrush = (WpfBrush)System.Windows.Application.Current.FindResource("LvdaoCardBorderBrush"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 6, 0, 8)
            };
            if (rows.Count == 0)
                return table;

            var columns = rows.Max(r => r.Length);
            for (var c = 0; c < columns; c++)
                table.Columns.Add(new TableColumn());

            var group = new TableRowGroup();
            for (var r = 0; r < rows.Count; r++)
            {
                var row = new TableRow();
                if (r == 0)
                    row.Background = (WpfBrush)System.Windows.Application.Current.FindResource("LvdaoCodeBrush");
                for (var c = 0; c < columns; c++)
                {
                    var text = c < rows[r].Length ? rows[r][c] : string.Empty;
                    text = Regex.Replace(text, @"`([^`]+)`", "$1").Replace("**", string.Empty);
                    row.Cells.Add(new TableCell(new Paragraph(new Run(text))
                    {
                        Margin = new Thickness(0),
                        FontSize = 12,
                        FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal
                    })
                    {
                        Padding = new Thickness(6, 4, 6, 4),
                        BorderBrush = (WpfBrush)System.Windows.Application.Current.FindResource("LvdaoCardBorderBrush"),
                        BorderThickness = new Thickness(0, 0, 1, 1)
                    });
                }
                group.Rows.Add(row);
            }
            table.RowGroups.Add(group);
            return table;
        }
    }
}
