using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WpfApp1
{
    public sealed record LvdaoRomFinding(string Status, string Area, string Text);

    public sealed record LvdaoRomReport(
        string Path,
        string Kind,
        string Product,
        string Version,
        string SecurityPatch,
        string Build,
        long PayloadSize,
        string PayloadHash,
        string PayloadHashExpected,
        IReadOnlyList<string> Images,
        IReadOnlyList<string> MissingCore,
        IReadOnlyList<LvdaoRomFinding> Findings)
    {
        public bool Failed => Findings.Any(f => f.Status == "fail");
    }

    public static class LvdaoRomInspector
    {
        private static readonly string[] CorePhysical = { "boot", "vendor_boot", "dtbo", "vbmeta" };
        private static readonly string[] CoreLogical = { "system", "system_ext", "product", "vendor", "odm" };

        private static readonly Dictionary<string, byte[][]> Magics = new(StringComparer.OrdinalIgnoreCase)
        {
            ["boot"] = new[] { "ANDROID!"u8.ToArray() },
            ["init_boot"] = new[] { "ANDROID!"u8.ToArray() },
            ["recovery"] = new[] { "ANDROID!"u8.ToArray() },
            ["vendor_boot"] = new[] { "VNDRBOOT"u8.ToArray() },
            ["vbmeta"] = new[] { "AVB0"u8.ToArray() },
            ["vbmeta_system"] = new[] { "AVB0"u8.ToArray() },
            ["vbmeta_vendor"] = new[] { "AVB0"u8.ToArray() },
            ["dtbo"] = new[] { new byte[] { 0xD7, 0xB7, 0xAB, 0x1E } }
        };

        public static LvdaoRomReport Inspect(string path, IProgress<string>? progress = null)
        {
            var findings = new List<LvdaoRomFinding>();
            if (Directory.Exists(path))
                return InspectFolder(path, findings, progress);

            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".zip" or ".ozip" or ".ofp")
                return InspectZip(path, findings, progress);
            if (Path.GetFileName(path).Equals("payload.bin", StringComparison.OrdinalIgnoreCase))
                return InspectPayload(path, findings, progress);
            if (extension == ".img")
                return InspectSingleImage(path, findings);

            findings.Add(new("fail", "格式", $"认不出的格式：{extension}。支持 OTA ZIP、payload.bin、散包目录和单镜像。"));
            return new LvdaoRomReport(path, "unknown", "", "", "", "", 0, "", "",
                Array.Empty<string>(), Array.Empty<string>(), findings);
        }

        private static LvdaoRomReport InspectFolder(string path, List<LvdaoRomFinding> findings, IProgress<string>? progress)
        {
            var images = Directory.EnumerateFiles(path, "*.img", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).Contains("empty", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Where(n => n != null)
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (images.Count == 0)
                findings.Add(new("fail", "完整性", "目录里没有 .img 镜像。"));
            else
                findings.Add(new("ok", "完整性", $"找到 {images.Count} 个镜像。"));

            var bases = images.Select(n => BaseName(Path.GetFileNameWithoutExtension(n))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = CorePhysical.Where(n => !bases.Contains(n)).ToList();
            if (missing.Count == 0)
                findings.Add(new("ok", "核心分区", "boot / vendor_boot / dtbo / vbmeta 都在。"));
            else
                findings.Add(new("warn", "核心分区", $"缺少 {string.Join(", ", missing)}；散包可能只含部分分区。"));

            if (!bases.Contains("super") && CoreLogical.Any(n => !bases.Contains(n)))
                findings.Add(new("info", "逻辑分区", "没有 super.img，逻辑分区需要靠 payload 或单独镜像提供。"));

            var badMagic = new List<string>();
            foreach (var name in images)
            {
                progress?.Report($"检查 {name}");
                var baseName = BaseName(Path.GetFileNameWithoutExtension(name));
                if (!Magics.TryGetValue(baseName, out var expected))
                    continue;
                var file = Directory.EnumerateFiles(path, name, SearchOption.AllDirectories).FirstOrDefault();
                if (file == null)
                    continue;
                if (!HasMagic(file, expected))
                    badMagic.Add(name);
            }
            if (badMagic.Count == 0)
                findings.Add(new("ok", "镜像头", "boot / vbmeta / dtbo 等魔数正常。"));
            else
                findings.Add(new("fail", "镜像头", $"这些文件头不对，可能损坏或改名错误：{string.Join(", ", badMagic)}"));

            return new LvdaoRomReport(path, "folder", "", "", "", "", 0, "", "",
                images, missing, findings);
        }

        private static LvdaoRomReport InspectZip(string path, List<LvdaoRomFinding> findings, IProgress<string>? progress)
        {
            try
            {
                using var archive = ZipFile.OpenRead(path);
                var metadata = ReadEntryText(archive, "META-INF/com/android/metadata");
                var props = ReadEntryText(archive, "payload_properties.txt");
                var payloadEntry = archive.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith("payload.bin", StringComparison.OrdinalIgnoreCase));

                if (payloadEntry == null)
                {
                    findings.Add(new("fail", "格式", "ZIP 里没有 payload.bin，可能不是全量 OTA。"));
                    return new LvdaoRomReport(path, "zip", "", "", "", "", 0, "", "",
                        Array.Empty<string>(), Array.Empty<string>(), findings);
                }

                var meta = ParseKeyValues(metadata);
                var propMap = ParseKeyValues(props);
                var product = meta.GetValueOrDefault("product_name", meta.GetValueOrDefault("pre-device", ""));
                var version = meta.GetValueOrDefault("version_name", meta.GetValueOrDefault("ota_version", ""));
                var patch = meta.GetValueOrDefault("post-security-patch-level", meta.GetValueOrDefault("security_patch", ""));
                var build = meta.GetValueOrDefault("post-build", "");
                var otaType = meta.GetValueOrDefault("ota-type", "");

                findings.Add(new("info", "机型", string.IsNullOrWhiteSpace(product) ? "元数据里没有 product_name" : product));
                findings.Add(new("info", "版本", string.IsNullOrWhiteSpace(version) ? "未标注" : version));
                findings.Add(new("info", "安全补丁", string.IsNullOrWhiteSpace(patch) ? "未标注" : patch));
                if (!string.IsNullOrWhiteSpace(build))
                    findings.Add(new("info", "构建", build));
                if (!string.IsNullOrWhiteSpace(otaType))
                    findings.Add(new(otaType.Contains("AB", StringComparison.OrdinalIgnoreCase) ? "ok" : "warn",
                        "OTA 类型", otaType));

                var expectedSize = ParseLong(propMap.GetValueOrDefault("FILE_SIZE"));
                if (expectedSize > 0 && expectedSize != payloadEntry.Length)
                    findings.Add(new("fail", "payload 大小", $"元数据 {expectedSize} 字节，实际 {payloadEntry.Length} 字节。"));
                else if (expectedSize > 0)
                    findings.Add(new("ok", "payload 大小", $"{FormatSize(payloadEntry.Length)} 与元数据一致。"));

                var expectedHash = propMap.GetValueOrDefault("FILE_HASH", "");
                var hash = progress == null ? "" : HashEntry(payloadEntry, progress);
                if (!string.IsNullOrWhiteSpace(expectedHash) && !string.IsNullOrWhiteSpace(hash))
                {
                    var actual = Convert.ToBase64String(Convert.FromHexString(hash));
                    findings.Add(new(actual == expectedHash ? "ok" : "fail", "payload 哈希",
                        actual == expectedHash ? "SHA-256 与 payload_properties 一致。" : "SHA-256 不一致，包可能损坏。"));
                }
                else if (!string.IsNullOrWhiteSpace(expectedHash))
                {
                    findings.Add(new("info", "payload 哈希", $"元数据记录 {expectedHash[..Math.Min(12, expectedHash.Length)]}…，需要深度校验。"));
                }

                return new LvdaoRomReport(path, "zip", product, version, patch, build,
                    payloadEntry.Length, hash, expectedHash,
                    Array.Empty<string>(), Array.Empty<string>(), findings);
            }
            catch (Exception ex)
            {
                findings.Add(new("fail", "读取", ex.Message));
                return new LvdaoRomReport(path, "zip", "", "", "", "", 0, "", "",
                    Array.Empty<string>(), Array.Empty<string>(), findings);
            }
        }

        private static LvdaoRomReport InspectPayload(string path, List<LvdaoRomFinding> findings, IProgress<string>? progress)
        {
            var info = new FileInfo(path);
            findings.Add(new("info", "大小", FormatSize(info.Length)));
            var propsPath = Path.Combine(info.DirectoryName ?? "", "payload_properties.txt");
            string hash = "";
            string expected = "";
            if (File.Exists(propsPath))
            {
                var props = ParseKeyValues(File.ReadAllText(propsPath));
                expected = props.GetValueOrDefault("FILE_HASH", "");
                var expectedSize = ParseLong(props.GetValueOrDefault("FILE_SIZE"));
                if (expectedSize > 0 && expectedSize != info.Length)
                    findings.Add(new("fail", "payload 大小", $"元数据 {expectedSize} 字节，实际 {info.Length} 字节。"));
                else if (expectedSize > 0)
                    findings.Add(new("ok", "payload 大小", "与 payload_properties.txt 一致。"));
            }
            else
            {
                findings.Add(new("warn", "元数据", "同目录没有 payload_properties.txt，无法比对哈希。"));
            }

            if (progress != null)
            {
                hash = HashFile(path, progress);
                if (!string.IsNullOrWhiteSpace(expected))
                {
                    var actual = Convert.ToBase64String(Convert.FromHexString(hash));
                    findings.Add(new(actual == expected ? "ok" : "fail", "payload 哈希",
                        actual == expected ? "SHA-256 一致。" : "SHA-256 不一致，文件可能损坏。"));
                }
            }

            return new LvdaoRomReport(path, "payload", "", "", "", "", info.Length, hash, expected,
                Array.Empty<string>(), Array.Empty<string>(), findings);
        }

        private static LvdaoRomReport InspectSingleImage(string path, List<LvdaoRomFinding> findings)
        {
            var name = BaseName(Path.GetFileNameWithoutExtension(path));
            findings.Add(new("info", "镜像", $"{name} · {FormatSize(new FileInfo(path).Length)}"));
            if (Magics.TryGetValue(name, out var expected) && !HasMagic(path, expected))
                findings.Add(new("fail", "镜像头", "文件头与分区类型不符。"));
            else
                findings.Add(new("ok", "镜像头", "格式正常。"));
            return new LvdaoRomReport(path, "image", "", "", "", "", new FileInfo(path).Length, "", "",
                new[] { Path.GetFileName(path) }, Array.Empty<string>(), findings);
        }

        public static bool HasMagic(string path, byte[][] candidates)
        {
            try
            {
                using var stream = File.OpenRead(path);
                var buffer = new byte[8];
                var read = stream.Read(buffer, 0, buffer.Length);
                return candidates.Any(c => read >= c.Length && buffer.AsSpan(0, c.Length).SequenceEqual(c));
            }
            catch
            {
                return false;
            }
        }

        public static string HashFile(string path, IProgress<string>? progress = null)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            var buffer = new byte[8 << 20];
            long done = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                sha.TransformBlock(buffer, 0, read, null, 0);
                done += read;
                if (done % (256L << 20) < buffer.Length)
                    progress?.Report($"{done * 100.0 / stream.Length:0}%");
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        }

        private static string HashEntry(ZipArchiveEntry entry, IProgress<string> progress)
        {
            using var stream = entry.Open();
            using var sha = SHA256.Create();
            var buffer = new byte[8 << 20];
            long done = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                sha.TransformBlock(buffer, 0, read, null, 0);
                done += read;
                if (done % (512L << 20) < buffer.Length)
                    progress.Report($"{done * 100.0 / entry.Length:0}%");
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        }

        private static string ReadEntryText(ZipArchive archive, string suffix)
        {
            var entry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return string.Empty;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static Dictionary<string, string> ParseKeyValues(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Replace("\r", "").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                var eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                map[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            return map;
        }

        private static long ParseLong(string? text) =>
            long.TryParse(text, out var value) ? value : 0;

        public static string BaseName(string name) =>
            Regex.Replace(name, @"_(a|b)$", "", RegexOptions.IgnoreCase);

        public static string FormatSize(long bytes)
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
    }
}
