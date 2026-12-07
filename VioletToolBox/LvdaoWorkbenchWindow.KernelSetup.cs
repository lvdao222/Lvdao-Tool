using System.Diagnostics;
using System.IO;
using System.Windows;

namespace WpfApp1;

public partial class LvdaoWorkbenchWindow
{
    public const string KernelDocsRepoUrl = "https://github.com/lvdao222/oneplus13-a17-kernel-docs";

    private void UpdateKernelSetupVisibility()
    {
        var ready = IsKernelSetupReady();
        KernelSetupPanel.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        KernelWorkPanel.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready)
            LoadKernelSetupBoxes();
    }

    private bool IsKernelSetupReady()
    {
        var build = _settings.BuildDirectory;
        return !string.IsNullOrWhiteSpace(build)
               && File.Exists(Path.Combine(build, "build.sh"))
               && File.Exists(Path.Combine(build, "config.sh"));
    }

    private void LoadKernelSetupBoxes()
    {
        KernelRootBox.Text = _settings.ProjectRoot;
        KernelBuildDirBox.Text = _settings.BuildDirectory;
        KernelOutputDirBox.Text = _settings.OutputDirectory;
        KernelWslBox.Text = _settings.WslDistro;
        KernelSetupStatus.Text = IsKernelSetupReady()
            ? "目录已就绪"
            : "尚未选择目录。先按 kernel-docs 的文档搭好源码树，再选 release\\build。";
    }

    private void BrowseKernelRoot_Click(object sender, RoutedEventArgs e) =>
        PickFolder(KernelRootBox, "选择自己搭好的内核工程根目录", suggestBuild: true);

    private void BrowseKernelBuildDir_Click(object sender, RoutedEventArgs e) =>
        PickFolder(KernelBuildDirBox, "选择包含 build.sh 与 config.sh 的目录");

    private void BrowseKernelOutputDir_Click(object sender, RoutedEventArgs e) =>
        PickFolder(KernelOutputDirBox, "选择产物目录");

    private void PickFolder(System.Windows.Controls.TextBox target, string title, bool suggestBuild = false)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
        if (Directory.Exists(target.Text))
            dialog.InitialDirectory = target.Text;
        if (dialog.ShowDialog() != true)
            return;

        target.Text = dialog.FolderName;
        if (!suggestBuild)
            return;

        var release = Path.Combine(dialog.FolderName, "release");
        if (Directory.Exists(Path.Combine(release, "build")))
            KernelBuildDirBox.Text = Path.Combine(release, "build");
        if (Directory.Exists(Path.Combine(release, "out")))
            KernelOutputDirBox.Text = Path.Combine(release, "out");
    }

    private void CheckKernelDirs_Click(object sender, RoutedEventArgs e)
    {
        ApplyKernelSetupBoxes();
        var build = _settings.BuildDirectory;
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(build))
            problems.Add("还没有选择构建脚本目录");
        else
        {
            if (!File.Exists(Path.Combine(build, "build.sh")))
                problems.Add($"缺少 {Path.Combine(build, "build.sh")}");
            if (!File.Exists(Path.Combine(build, "config.sh")))
                problems.Add($"缺少 {Path.Combine(build, "config.sh")}");
        }

        if (string.IsNullOrWhiteSpace(_settings.WslDistro))
            problems.Add("WSL 发行版为空");

        KernelSetupStatus.Text = problems.Count == 0
            ? "检查通过：build.sh 与 config.sh 都存在"
            : string.Join("；", problems);
    }

    private void ConfirmKernelDirs_Click(object sender, RoutedEventArgs e)
    {
        ApplyKernelSetupBoxes();
        if (!IsKernelSetupReady())
        {
            CheckKernelDirs_Click(sender, e);
            return;
        }

        _settings.Save();
        LoadConfigIntoUi();
        UpdateKernelSetupVisibility();
        StatusText.Text = "内核工程已就绪";
    }

    private void ApplyKernelSetupBoxes()
    {
        _settings.ProjectRoot = KernelRootBox.Text.Trim();
        _settings.BuildDirectory = KernelBuildDirBox.Text.Trim();
        _settings.OutputDirectory = KernelOutputDirBox.Text.Trim();
        _settings.WslDistro = KernelWslBox.Text.Trim();
    }

    private void OpenKernelDocsRepo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = KernelDocsRepoUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            KernelSetupStatus.Text = $"打开失败：{ex.Message}";
        }
    }
}
