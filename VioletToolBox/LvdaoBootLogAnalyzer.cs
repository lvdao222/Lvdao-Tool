using System.Text.RegularExpressions;

namespace WpfApp1
{
    public sealed record LvdaoLogFinding(string Severity, string Title, string Meaning, string Evidence, int Count);

    public static class LvdaoBootLogAnalyzer
    {
        private sealed record Rule(string Severity, string Title, string Meaning, string[] Patterns);

        private static readonly Rule[] Rules =
        {
            new("问题", "内核崩溃（kernel panic）",
                "内核遇到致命错误。刷机后出现，通常是 boot / init_boot / vendor_boot / dtbo 与当前系统不匹配。",
                new[] { @"Kernel panic - not syncing", @"\bkernel BUG at\b" }),
            new("问题", "校验启动发现分区被改动",
                "dm-verity / AVB 拒绝了某个分区，内容和签名对不上。常见于刷了别的版本的镜像。",
                new[] { @"dm[-_]verity.*(corrupt|error|fail)", @"avb_slot_verify.*(ERROR|FAIL)", @"[Vv]erification failed", @"AVB.*rollback index" }),
            new("问题", "system / vendor 挂载失败",
                "第一阶段的 init 找不到 system / vendor / product，通常是 super 布局不对或逻辑分区缺失。",
                new[] { @"[Ff]ailed to mount (required partitions|/system|/vendor|/product)", @"fs_mgr.*[Cc]ould not find .* in super", @"Failed to create logical partition" }),
            new("问题", "/data 打不开",
                "Android 无法挂载或解锁 /data。跨版本、跨地区后通常需要清数据。",
                new[] { @"[Ff]ailed to mount /data", @"[Ff]ailed to (decrypt|unlock) (user|/data)", @"vold.*(FBE|encryption).*(fail|error)", @"Keymaster.*(fail|error)|KeyMint.*(fail|error)" }),
            new("问题", "zygote 反复崩溃",
                "启动应用的 zygote 一直挂掉。常见于 Root / Xposed / LSPosed 模块，或系统文件版本混杂。",
                new[] { @"Service 'zygote\d*' .*(received signal|exited with status)", @"[Zz]ygote.*died" }),
            new("问题", "system_server 崩溃",
                "Android 核心进程致命错误。常见于模块、删掉了系统依赖的应用，或系统文件不匹配。",
                new[] { @"FATAL EXCEPTION IN SYSTEM PROCESS", @"\*\*\* WATCHDOG KILLING SYSTEM PROCESS" }),
            new("警告", "系统更新没合并完成",
                "Virtual A/B 的 snapuserd / update_engine 报错。让系统把更新跑完，或重刷整包。",
                new[] { @"snapuserd.*(error|fail)", @"[Mm]erge (failed|error)", @"update_engine.*(ERROR|error code)" }),
            new("警告", "基带崩溃",
                "调制解调器异常重启。改地区后常见，通常是 oplusstanvbk / my_region 和手机不匹配。",
                new[] { @"subsys.*modem.*(crash|fatal|restart)", @"modem.*(crashed|SSR|fatal error)", @"mss.*fatal" }),
            new("警告", "被移除的系统应用仍被依赖",
                "有组件在调用已经移除的系统应用。用“恢复全部”把精简项还原即可。",
                new[] { @"Unable to find (app|package).*for (intent|component)", @"package .* is not installed for user 0" })
        };

        public static IReadOnlyList<LvdaoLogFinding> Analyze(string text)
        {
            var lines = text.Replace("\r", "").Split('\n');
            var results = new List<LvdaoLogFinding>();
            foreach (var rule in Rules)
            {
                var regex = new Regex(string.Join("|", rule.Patterns.Select(p => $"(?:{p})")),
                    RegexOptions.IgnoreCase | RegexOptions.Compiled);
                string? first = null;
                var count = 0;
                foreach (var line in lines)
                {
                    if (!regex.IsMatch(line))
                        continue;
                    count++;
                    first ??= line.Trim();
                }
                if (count > 0)
                    results.Add(new LvdaoLogFinding(rule.Severity, rule.Title, rule.Meaning, first!, count));
            }
            return results.OrderByDescending(r => r.Severity == "问题").ToList();
        }
    }
}
