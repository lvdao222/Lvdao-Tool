using System.IO;
using System.Text.RegularExpressions;

namespace WpfApp1
{
    public sealed record LvdaoDebloatPackage(string Package, string Group, string Note, string KeepReason);

    public static class LvdaoDebloat
    {
        private static readonly HashSet<string> Keep = new(StringComparer.OrdinalIgnoreCase)
        {
            "android",
            "com.android.systemui",
            "com.android.settings",
            "com.android.phone",
            "com.android.shell",
            "com.android.server.telecom",
            "com.android.packageinstaller",
            "com.google.android.packageinstaller",
            "com.android.permissioncontroller",
            "com.google.android.permissioncontroller",
            "com.android.externalstorage",
            "com.android.inputdevices",
            "com.android.keychain",
            "com.android.location.fused",
            "com.android.se",
            "com.android.bluetooth",
            "com.android.nfc",
            "com.android.ons",
            "com.android.wallpaperbackup",
            "com.android.localtransport",
            "com.android.dynsystem",
            "com.android.devicelock"
        };

        private static readonly string[] KeepPrefixes =
        {
            "com.android.providers.",
            "com.android.networkstack",
            "com.google.android.networkstack",
            "com.android.wifi.",
            "com.google.android.wifi.",
            "com.android.ims",
            "com.android.carrierconfig",
            "com.android.connectivity.",
            "com.google.android.connectivity.",
            "com.android.modulemetadata",
            "com.android.mtp",
            "com.android.bluetooth"
        };

        private static readonly string[] ColorOsGroups =
        {
            "com.heytap.speechassist",
            "com.coloros.activation",
            "com.coloros.bootreg",
            "com.heytap.habit.analysis",
            "com.oplus.logkit",
            "com.oplus.logtrial",
            "com.oplus.olc",
            "com.oplus.onetrace",
            "com.oplus.statistics.rom",
            "com.opos.ads",
            "com.oppo.ctautoregist",
            "com.android.browser",
            "com.coloros.browser",
            "com.heytap.browser",
            "com.facebook.appmanager",
            "com.facebook.services",
            "com.facebook.system",
            "com.netflix.partner.activation",
            "com.oplus.crashbox",
            "com.android.traceur",
            "com.heytap.themestore",
            "com.heytap.market",
            "com.heytap.music",
            "com.heytap.video",
            "com.oplus.games",
            "com.oplus.omoji",
            "com.coloros.weather2",
            "com.coloros.alarmclock",
            "com.coloros.calendar",
            "com.coloros.note",
            "com.coloros.gallery3d",
            "com.oplus.linker",
            "com.oplus.synergy",
            "com.heytap.accessory",
            "com.oplus.healthservice",
            "com.coloros.healthcheck",
            "com.oplus.eyeprotect",
            "com.oplus.battery"
        };

        public static string KeepReason(string package)
        {
            if (Keep.Contains(package))
                return "系统必需";
            if (KeepPrefixes.Any(p => package.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                return "系统组件";
            return string.Empty;
        }

        public static bool IsValidPackage(string package) =>
            Regex.IsMatch(package, @"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+$");

        public static IReadOnlyList<LvdaoDebloatPackage> CuratedList()
        {
            var list = new List<LvdaoDebloatPackage>();
            foreach (var package in ColorOsGroups)
            {
                var group = package switch
                {
                    "com.heytap.speechassist" => "AI 与语音",
                    "com.coloros.activation" or "com.coloros.bootreg" or "com.heytap.habit.analysis"
                        or "com.oplus.statistics.rom" or "com.opos.ads" or "com.oppo.ctautoregist"
                        or "com.oplus.crashbox" or "com.android.traceur" or "com.oplus.logkit"
                        or "com.oplus.logtrial" or "com.oplus.olc" or "com.oplus.onetrace" => "广告与统计",
                    "com.android.browser" or "com.coloros.browser" or "com.heytap.browser" => "浏览器",
                    "com.facebook.appmanager" or "com.facebook.services" or "com.facebook.system"
                        or "com.netflix.partner.activation" => "预装合作方",
                    "com.heytap.themestore" or "com.heytap.market" => "商店",
                    "com.heytap.music" or "com.heytap.video" or "com.coloros.weather2"
                        or "com.coloros.alarmclock" or "com.coloros.calendar" or "com.coloros.note"
                        or "com.coloros.gallery3d" => "自带应用",
                    "com.oplus.linker" or "com.oplus.synergy" or "com.heytap.accessory" => "互联",
                    _ => "其他"
                };
                list.Add(new LvdaoDebloatPackage(package, group, "用户级移除，可恢复", KeepReason(package)));
            }
            return list;
        }

        public static string UndoFilePath(string serial)
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LvdaoToolBox", "debloat");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"removed-{serial}.txt");
        }

        public static IReadOnlyList<string> RemovedByUs(string serial)
        {
            var path = UndoFilePath(serial);
            if (!File.Exists(path))
                return Array.Empty<string>();
            return File.ReadAllLines(path)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static void Remember(string serial, string package)
        {
            var path = UndoFilePath(serial);
            var current = RemovedByUs(serial).ToList();
            if (current.Contains(package, StringComparer.OrdinalIgnoreCase))
                return;
            current.Add(package);
            File.WriteAllLines(path, current);
        }

        public static void Forget(string serial, string package)
        {
            var path = UndoFilePath(serial);
            var current = RemovedByUs(serial)
                .Where(p => !p.Equals(package, StringComparison.OrdinalIgnoreCase))
                .ToList();
            File.WriteAllLines(path, current);
        }
    }
}
