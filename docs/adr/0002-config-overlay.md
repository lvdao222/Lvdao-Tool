# 用配置覆盖层驱动原 build.sh

工程根目录下的 `release\build\build.sh` 是构建流程的唯一事实来源。可视化配置不直接改写 `config.sh`，而是生成 `config.local.sh`，先加载原配置再覆盖本次改动，并通过 `build.sh --config` 传入。保存前备份原文件并显示 diff，避免 UI 与脚本行为分叉，也让每次构建都能回滚。

## Consequences

- `config.local.sh` 必须加入 `.gitignore`，避免把本地路径和密钥误提交。
- UI 只负责变量值和校验，不复制 `build.sh` 的构建逻辑。
