# 设备门禁与真实内核身份分离

`/proc/version` 会被 SUSFS 的 `SPOOF_UNAME` 伪装成原厂串，不能用来判断当前内核。设备门禁只校验型号、代号和固件版本；内核身份则用 `kallsyms` 中的 Re-Kernel 符号、`/proc/config.gz` 的关键配置、`/proc/hmbird_sched`、zram 算法和 `boot_a` 回读哈希共同判定。两者分开，避免把“伪装后的版本串”当成“设备不对”或“内核已刷入”。

## Consequences

- 总览页必须同时展示门禁结果和身份证据，不能只显示一个版本号。
- 刷入前的门禁失败时直接阻止写入；身份不明确时只警告并要求二次确认。
