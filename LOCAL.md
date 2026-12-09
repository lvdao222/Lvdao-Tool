# 滤叨工具箱（本地版）

只服务一台 OnePlus 13：`CPH2653` / `sun`（Fastboot 里是 `dodge`）/ `CPH2653_17.0.1.202(EX01)` / Android 17。

本仓库是 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) 的本地 fork，保留上游 GPL-3.0 许可，不向上游提 PR。上游 WPF 外壳仍在，新的工作台是独立窗口；旧版工具通过侧栏“打开旧版工具”进入。

源码公开仓库：<https://github.com/lvdao222/Lvdao-Tool>（只含源码，不含第三方二进制）。本目录是私人完整版，保留 `KernelPatch/`、`LKM_Patch/`、`drivers/`、EDL 工具和发布产物。

## 启动

重复启动只会把已有窗口拉到前台，不会开第二个进程。

```powershell
$env:PATH="$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"
dotnet build 'VioletToolBox\SmartTool.csproj' -c Debug -v minimal
Start-Process 'VioletToolBox\bin\Debug\net8.0-windows\win-x64\LvdaoTool.exe'
```

工作台启动时会设置 `LVDAO_LOCAL_NO_UPDATE=1`，避免旧版工具在打开时自动拉起更新程序。

## 入口

- `总览`：设备门禁、真实内核身份、Root / 模块、最近产物、精选项目。
- `设备`：19 项设备信息（双击任意行复制、可另存 txt）、快捷重启（系统 / Fastboot / FastbootD / Recovery / 9008 EDL）、更多重启指令（Sideload、Bootloader、关机、自定义 adb shell）、工具自检（adb / fastboot / WSL / 构建脚本 / 内核配置 / 随包驱动 / 设备门禁 / Root / AVB）。
- `内核工坊`：勾选功能开关，生成 `config.local.sh`，驱动原 `build.sh`。
- `刷入与救砖`：选择 boot 镜像、备份、刷入、自检、救砖，外加刷前体检（ROM 体检 / 反回滚 / 可逆精简）与救援引导。
- `可视刷写`：原生分区表、分区备份/刷写、OFP/OTA/payload 解包、欧加线刷计划与执行。
- `文件传输`：原生 ADB 列目录、拉取、推送，双击目录可进入。
- `精选工具`：把外部项目里好用的方法接成本地一键动作（固件库、分卷安装、模块管理、完整性自检、boot 解析、日志、Shizuku、super 合并、ROM 体检、反回滚、可逆精简、救援引导、开机日志诊断、分区角色）。
- `精选项目`：只做仓库索引，点卡片跳转到对应页面或本地功能。
- `驱动与连接`：检测 OnePlus 13 的 USB 实例、驱动包与 ADB 状态；一键导入随包驱动、选择 INF、下载 Google 官方驱动、重启 ADB、导出本机驱动。
- `文档`：只索引你自己选择的本地 Markdown 目录，默认不指向任何路径，仓库不带文档。
- `设置`：工程根目录、构建目录、产物目录、WSL 发行版、内核原厂镜像目录和门禁 OOS 版本。

## 驱动

随包驱动是 [Krutonium/UnifL_ADB_USB_Project](https://github.com/Krutonium/UnifL_ADB_USB_Project) 的 Universal ADB Driver，放在 `VioletToolBox/drivers/oneplus13/`，发布后位于 `drivers/oneplus13/`。它的 `android_winusb.inf` 覆盖一加 `VID_22D9` 的 `2767` / `2769` 等 PID，`androidwinusb86.cat` / `androidwinusba64.cat` 的签名已验证有效。

安装通过 `pnputil /add-driver <inf> /install /subdirs` 完成，会改动系统驱动库，需要管理员权限；`/install` 失败并返回 `Access is denied` 时，工具会提示以管理员身份重启。检测只枚举 Android USB 设备，不会把蓝牙耳机之类的设备混进列表。也可以从“驱动与连接”下载 Google 官方 USB 驱动：`https://dl.google.com/android/repository/usb_driver_r13-windows.zip`。

## 绿色版

发布目录 `dist/Lvdao-Tool/` 可直接拷贝运行，`LvdaoTool.exe` 是 self-contained .NET 8 单文件，其余是运行期资源：

- `drivers/oneplus13/`：随包 ADB 驱动
- `Data/curated-projects.json`：精选项目清单
- `KernelPatch/`、`LKM_Patch/`：内核工坊脚本
- `images/`、`wx.png`、`zfb.png`：界面素材
- `exe/fix_usb3.bat`：USB3 修复脚本

## 配置覆盖层

首次进入 `内核工坊` 会先显示确认页：[lvdao222/oneplus13-a17-kernel-docs](https://github.com/lvdao222/oneplus13-a17-kernel-docs)
只提供编译文档、踩坑记录、功能补丁和 `config.sh`，**不是 fork 下来就能直接编译的完整源码树**。
需要自己拉 OnePlusOSS 内核源码、打补丁、备好 toolchain，并在 `release\build` 下准备 `build.sh` 与 `config.sh`。
确认页由你自己选择工程根目录、构建脚本目录（`release\build`）和产物目录，默认路径为空；
选好并确认后才进入勾选配置的工坊界面。本工具只生成配置覆盖并调用 `build.sh`，不替你搭源码树。

`内核工坊` 不直接修改 `config.sh`。它生成 `config.local.sh`，先 `source` 原 `config.sh`，再覆盖勾选项，然后调用：

```bash
bash build.sh --config config.local.sh
```

构建产物按 `release\out\<时间戳>-<驱动短哈希>\` 归档：可直接刷的 `boot` / `AK3` / `ZRAM` / 管理器 APK
在包根目录，`Image`、`config`、`vmlinux.symvers`、`SHA256SUMS` 在 `other\`。`BUILD_TIME` 默认 `auto`。

因此原配置里的源码锁、并发、ZRAM 容量、签名等参数都会保留。`--dry-run` 只打印计划，不会编译。

## 门禁

危险操作前会校验三项：

- 型号 `CPH2653`
- 代号 `sun`（系统 `ro.product.board`）或 `dodge`（Fastboot / FastbootD 的 product）
- 固件数字版本与设置里的「OOS 版本」一致，忽略 `CN / EU / EX01` 等区域后缀

设备短暂掉线时点“重连设备”，会执行 `adb reconnect offline` 后重新探测。

## 设备页与重启

`设备` 页是旧版首页设备信息与快捷重启的原生重写：

- 设备信息一次性批量 `getprop`，再补 `uname -r`、`/proc/version`、`getenforce`、`/proc/cpuinfo`，共 19 项；双击任意行复制，或另存为 UTF-8 txt。
- 快捷重启优先 `adb reboot ...`；adb 返回 no devices / error 时，自动等 2 秒改试对应 `fastboot` 命令。
- `9008 (EDL)` 与“更多重启指令”里的高危项会先弹确认；自定义命令按 `adb shell <command>` 执行，不做二次改写。
- 工具自检读取本机真实状态：`adb` / `fastboot` 路径、WSL 发行版（按 UTF-16 读取 `wsl -l -q`）、`release\build\build.sh`、`release\build\config.sh`、随包驱动、设备门禁、`su -c id`、`ro.boot.verifiedbootstate`。

## 可视刷写与欧加线刷

`可视刷写` 不再跳旧窗口，分成三块：

- `分区工具`：通过 `su` 读取 `/dev/block/by-name`，备份走 `adb exec-out` 二进制流；刷入前会二次确认，并且只写选中的分区。
- `欧加线刷`：支持 OFP/OZIP、OTA ZIP、`payload.bin`、已解包散包目录和单个 `.img`。OFP 复用 `OppoOfpExtractor`，payload 复用 `Payload_Dumper_C#`，super 分段复用 `OfpSegmentedSuperMerger`。
- `设备工具`：模块列表与启停/删除、APK 与分卷安装、卸载、logcat 抓取、完整性自检、Shizuku 启动、fastboot 变量、scrcpy/截屏、重启入口、super 分段合并。

这是精简安全版，不是把上游 `oujiaflash.cs` 的厂商脚本逐行搬过来。默认勾选“只生成命令，不实际刷写”；真正执行时会检查设备门禁、目标分区是否存在，并按分区顺序调用 `fastboot flash`。不会自动清 userdata，只有显式勾选“完成后重启到系统”才会重启。

构建产物如 `boot-20991314-5200.img` 会归一化为分区 `boot`，再按当前槽位生成 `boot_a` / `boot_b`。

## 精选项目

清单在 `VioletToolBox/Data/curated-projects.json`，共 48 条，按 `一加 13 内核 / Root 与管理器 / 内核增强 / 隐藏与完整性 / 构建与自动化 / 刷机与救砖 / 设备工具 / 本地文档` 分类。每条都逐个核验过仓库可访问。SUSFS 的 GitLab 源和本地文档也按可达性保留。

带 `action` 的卡片不再只开网页，而是直接落到本地功能：

- `kernel-info` → 内核工坊并刷新真实内核身份
- `build` → 内核工坊构建页
- `integrity` → 设备工具里的完整性自检（Root / AVB / SELinux / 管理器 / 内核配置 / boot 哈希）
- `module-manage` → 模块管理（读取、启用、禁用、删除）
- `apk` / `split-apk` → 安装 APK / 分卷安装
- `shizuku` → 启动 Shizuku
- `boot-analyze` → 解析 boot / vendor_boot 的头部、kernel/ramdisk 大小与 AVB 信息
- `payload` / `ofp` → 欧加线刷解包
- `partition` → 分区工具
- `fastboot` / `modules` / `scrcpy` → 设备工具对应动作
- `docs` → 本地文档
- `files` → 文件传输

没有 `action` 的卡片仍打开官方页面，不自动下载。

已核验不存在或不应收录的仓库没有写入清单，例如 `sunshine0523/MiuiX`、`chiteroman/PlayIntegrityFix`、`nekomanga/neko`、`KagurazakaNyaa/op13-kernel`。SUSFS 在 GitHub 上同名仓库已 404，清单里指向实际使用的 GitLab 源。

## 已知限制

- 明文 keystore 密码按本地使用场景保留，不做额外处理。
- `刷入与救砖` 依赖工程根目录下的 `release\flash\flash.ps1`；`可视刷写` 使用工作台内置的 adb/fastboot 流程。
- 文档渲染是轻量 Markdown：标题、列表、代码块、表格和链接文本；复杂 HTML 不渲染。
- 完整性自检里的模块名按本机实际目录匹配（`brene`、`zygisk_lsposed`、`rezygisk`、`hma_oss_zygisk`、`tricky_store`、`susfs`）；换设备需调整。
- boot 解析只读文件头与 AVB 页脚，不做解包或重签名。
- 刷前体检里的 ROM 解析参考 [OPxFlasher](https://github.com/ox1d3x3/OPxFlasher)（GPL-3.0）的思路，重新用 C# 实现，没有直接引用其代码；反回滚只比较版本号，不读高通熔丝值。
- 可逆精简用 `pm uninstall -k --user 0`，记录写在 `%LOCALAPPDATA%\LvdaoToolBox\debloat\removed-<序列号>.txt`，可用“恢复全部”还原。
- 旧版紫罗兰窗口已隐藏入口，只保留代码；作为工作台子窗口打开时关闭不会再带走主窗口。
