using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace WpfApp1
{
    public sealed record LvdaoBootImageReport(
        string Kind,
        int HeaderVersion,
        long FileLength,
        long KernelSize,
        long RamdiskSize,
        long SecondSize,
        int PageSize,
        string OsVersion,
        string CommandLine,
        long? OriginalImageSize,
        string AvbAlgorithm);

    public static class LvdaoBootImage
    {
        private const int AvbFooterSize = 64;

        public static LvdaoBootImageReport Analyze(string path)
        {
            using var stream = File.OpenRead(path);
            var length = stream.Length;
            if (length < 64)
                throw new InvalidDataException("文件太小，不是 boot / vendor_boot 镜像。");

            Span<byte> head = stackalloc byte[8];
            stream.ReadExactly(head);
            stream.Position = 0;

            var magic = Encoding.ASCII.GetString(head);
            var report = magic switch
            {
                "ANDROID!" => ReadAndroidBoot(stream, length),
                "VNDRBOOT" => ReadVendorBoot(stream, length),
                _ => throw new InvalidDataException($"未知镜像魔数：{magic}（期望 ANDROID! 或 VNDRBOOT）")
            };
            var (originalSize, algorithm) = ReadAvbFooter(path, length);
            return report with { OriginalImageSize = originalSize, AvbAlgorithm = algorithm };
        }

        private static LvdaoBootImageReport ReadAndroidBoot(FileStream stream, long length)
        {
            var header = new byte[1600];
            var read = stream.Read(header, 0, header.Length);
            if (read < 48)
                throw new InvalidDataException("boot 头不完整。");

            var version = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(40, 4));
            if (version >= 3)
            {
                var kernel = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
                var ramdisk = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12, 4));
                var osVersion = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16, 4));
                var cmdline = ReadCString(header.AsSpan(44, 1536));
                return Build("boot", version, length, kernel, ramdisk, 0, 4096, osVersion, cmdline);
            }

            var kernelV2 = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
            var ramdiskV2 = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16, 4));
            var secondV2 = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(24, 4));
            var pageSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(36, 4));
            var osV2 = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(44, 4));
            var cmdlineV2 = ReadCString(header.AsSpan(64, 512));
            return Build("boot", version, length, kernelV2, ramdiskV2, secondV2,
                pageSize is >= 512 and <= 65536 ? pageSize : 2048, osV2, cmdlineV2);
        }

        private static LvdaoBootImageReport ReadVendorBoot(FileStream stream, long length)
        {
            var header = new byte[2128];
            var read = stream.Read(header, 0, header.Length);
            if (read < 32)
                throw new InvalidDataException("vendor_boot 头不完整。");

            var version = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
            var pageSize = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12, 4));
            var kernel = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16, 4));
            var ramdisk = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20, 4));
            var cmdline = ReadCString(header.AsSpan(24, 2048));
            return Build("vendor_boot", version, length, kernel, ramdisk, 0,
                pageSize is >= 512 and <= 65536 ? pageSize : 4096, 0, cmdline);
        }

        private static LvdaoBootImageReport Build(
            string kind, int version, long length, long kernel, long ramdisk, long second,
            int pageSize, int osVersion, string cmdline)
        {
            return new LvdaoBootImageReport(
                kind, version, length, kernel, ramdisk, second, pageSize,
                FormatOsVersion(osVersion), cmdline, null, string.Empty);
        }

        private static (long? OriginalSize, string Algorithm) ReadAvbFooter(string path, long fileLength)
        {
            if (fileLength < AvbFooterSize)
                return (null, string.Empty);

            using var stream = File.OpenRead(path);
            stream.Position = fileLength - AvbFooterSize;
            var footer = new byte[AvbFooterSize];
            if (stream.Read(footer, 0, footer.Length) < footer.Length)
                return (null, string.Empty);

            if (Encoding.ASCII.GetString(footer, 0, 4) != "AVBf")
                return (null, string.Empty);

            var original = BinaryPrimitives.ReadInt64BigEndian(footer.AsSpan(12, 8));
            var vbmetaOffset = BinaryPrimitives.ReadInt64BigEndian(footer.AsSpan(20, 8));
            var vbmetaSize = BinaryPrimitives.ReadInt64BigEndian(footer.AsSpan(28, 8));
            var algorithm = ReadVbmetaAlgorithm(stream, vbmetaOffset, vbmetaSize);
            return (original > 0 ? original : null, algorithm);
        }

        private static string ReadVbmetaAlgorithm(FileStream stream, long offset, long size)
        {
            if (offset < 0 || size < 32 || offset + 32 > stream.Length)
                return string.Empty;

            var header = new byte[32];
            stream.Position = offset;
            if (stream.Read(header, 0, header.Length) < header.Length)
                return string.Empty;
            if (Encoding.ASCII.GetString(header, 0, 4) != "AVB0")
                return string.Empty;

            var type = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(28, 4));
            return type switch
            {
                0 => "NONE",
                1 => "SHA256_RSA2048",
                2 => "SHA256_RSA4096",
                3 => "SHA256_RSA8192",
                4 => "SHA512_RSA2048",
                5 => "SHA512_RSA4096",
                6 => "SHA512_RSA8192",
                _ => $"未知({type})"
            };
        }

        private static string FormatOsVersion(int packed)
        {
            if (packed <= 0)
                return "未标注";
            var a = (packed >> 25) & 0x7F;
            var b = (packed >> 18) & 0x7F;
            var c = (packed >> 11) & 0x7F;
            var year = ((packed >> 4) & 0x7F) + 2000;
            var month = packed & 0xF;
            return month is >= 1 and <= 12
                ? $"{a}.{b}.{c} ({year}-{month:00})"
                : $"{a}.{b}.{c}";
        }

        private static string ReadCString(ReadOnlySpan<byte> data)
        {
            var end = data.IndexOf((byte)0);
            if (end < 0)
                end = data.Length;
            return Encoding.UTF8.GetString(data[..end]).Trim();
        }

    }
}
