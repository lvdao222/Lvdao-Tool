# 来源、修改与第三方声明

本仓库是 **滤叨工具箱（Lvdao ToolBox）**，一个针对 OnePlus 13（`CPH2653` / `sun`）的本地修改版。

## 上游

- 项目：[Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox)
- 版权：Copyright (C) Smart-Paocai 及上游贡献者
- 许可：GNU General Public License v3.0（见 [LICENSE](LICENSE)）

## 修改声明

依 GPL-3.0 第 5 条，本仓库明确标注为**修改版本**（修改日期：2026-12-07 起持续修改）：

- 新增独立工作台窗口 `LvdaoWorkbenchWindow`，导航收敛为单设备流程。
- 程序集与可执行文件由 `VioletToolBox` 改名为 `LvdaoTool`（`LvdaoTool.exe`）。
- 图标改为 `scripts/make-icons.ps1` 程序化生成的原创图形，不再使用上游美术资源。
- 隐藏旧版紫罗兰窗口入口与多语言切换，删除不再维护的其它语言 README 与本地化提交脚本。
- 内核工坊改为“确认目录 + 勾选配置生成 `config.local.sh`”，不直接改写原 `config.sh`。
- 默认本地路径全部置空，由使用者在设置页自行选择。

上游代码仍保留在原路径与命名空间（`WpfApp1`、`VioletToolBox/`）中，便于对照与合并。

## 名称与商标

改名仅用于区分本修改版与上游，**不表示上游作者对本项目的认可或背书**。
上游未在 GPL-3.0 之外附加名称保留条款，因此改名本身不构成许可违约；
但上游项目名与作者署名仍按上文保留。

## 第三方组件

私人完整版还包含以下第三方二进制，各自遵循其上游许可，不在本仓库 GPL-3.0 覆盖范围内：

| 内容 | 上游 |
| --- | --- |
| `KernelPatch/` | KernelPatch 上游发布页 |
| `LKM_Patch/*/kernelsu.ko` | KernelSU / SukiSU / ReSukiSU 发布页 |
| `QSaharaServer.exe`、`fh_loader.exe` | 高通工具包（授权需自行确认） |
| `drivers/oneplus13/` | [Krutonium/UnifL_ADB_USB_Project](https://github.com/Krutonium/UnifL_ADB_USB_Project) |

只含源码的公开仓库不分发上述二进制：<https://github.com/lvdao222/Lvdao-Tool>

## 分发要求

分发本程序的二进制时，必须同时提供对应的完整源码（GPL-3.0 第 6 条），
并保留本文件、`LICENSE` 与上游署名。
