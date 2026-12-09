# 滤叨工具箱（Lvdao ToolBox）

<img src="VioletToolBox/logo2.ico" width="112" alt="Lvdao ToolBox Logo">

面向 OnePlus 13（`CPH2653` / `sun`）的本地内核与刷机工作台。它是
[Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) 的 fork：
保留上游 WPF 外壳与 GPL-3.0 许可，把入口收敛到一台设备真正需要的流程，并重写了工作台界面。

## 许可与署名

- 本仓库整体沿用上游的 **GNU GPL-3.0**，见 [LICENSE](LICENSE)。
- 上游项目：<https://github.com/Smart-Paocai/VioletToolBox>，原作者 Smart-Paocai 及贡献者。
- 本 fork 的修改同样以 GPL-3.0 发布；分发二进制时必须同时提供对应源码。
- `VioletToolBox/` 下部分旧版代码（如 `oujiaflash.cs`、`OppoOfpExtractor.cs`）来自上游，版权归原作者。
- 修改内容、可执行文件改名与第三方组件归属见 [NOTICE.md](NOTICE.md)。

## 功能

工作台入口：`总览` / `设备` / `内核工坊` / `刷入与救砖` / `可视刷写` / `文件传输` /
`精选工具` / `精选项目` / `文档` / `设置` / `驱动与连接`。

- `内核工坊`：先确认工程目录，再勾选配置生成 `config.local.sh` 覆盖层并调用原 `build.sh`。
  编译需要配合 [lvdao222/oneplus13-a17-kernel-docs](https://github.com/lvdao222/oneplus13-a17-kernel-docs)
  的文档与补丁；那个仓库**不是可直接 fork 编译的源码树**，需自行准备内核源码、toolchain 与 `build.sh`。
  构建产物按 `release\out\<时间戳>-<驱动短哈希>\` 归档，可直接刷的 `boot` / `AK3` / `ZRAM` /
  管理器 APK 在包根目录，`Image`、`config`、`vmlinux.symvers`、校验和在 `other\`。
- `设备`：设备信息、快捷重启、更多重启指令、工具自检。
- `可视刷写`：分区表、备份/刷写、OFP/OTA/payload 解包、欧加线刷计划。
- `文档`：**只索引你自己选择的本地 Markdown 目录**，仓库不附带任何文档。

## 构建

重复启动只会把已有窗口拉到前台，不会开第二个进程。

需要 .NET 8 SDK（Windows）：

```powershell
dotnet build VioletToolBox\SmartTool.csproj -c Debug
```

首次运行在 `设置` 里填工程根目录、构建目录、产物目录、WSL 发行版、内核原厂镜像目录和门禁 OOS 版本；这些只写入
`%LOCALAPPDATA%\LvdaoToolBox\settings.json`。

## 二进制与数据（重要）

本公开仓库**只包含源码**。以下第三方二进制/资源不随源码分发，请从各自上游获取：

| 内容 | 用途 | 上游 |
| --- | --- | --- |
| `KernelPatch/`（`kptools.exe`、`msys-2.0.dll` 等） | KernelPatch 修补 | KernelPatch 上游发布页 |
| `LKM_Patch/*/kernelsu.ko` | KernelSU LKM 模块 | KernelSU / SukiSU / ReSukiSU 发布页 |
| `QSaharaServer.exe`、`fh_loader.exe` | 高通 EDL 刷写 | 高通工具包（授权需自行确认） |
| `drivers/oneplus13/` | Universal ADB Driver | [Krutonium/UnifL_ADB_USB_Project](https://github.com/Krutonium/UnifL_ADB_USB_Project) |
| 文档 | 个人构建记录 | 由使用者自行选择目录 |

缺少这些文件时，对应功能会提示缺失，不影响其余页面。

## 免责声明

刷机、改内核、写分区都有变砖风险。请自行备份，确认设备型号与固件后再操作。
本项目按 GPL-3.0 “无任何担保”条款提供。
