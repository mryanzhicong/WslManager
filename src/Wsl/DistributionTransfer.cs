using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace WslManager.Wsl;

internal static class DistributionTransfer
{
    internal static bool IsVhdFile(string path) =>
        path.Trim().EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase);

    internal static string SuggestDistributionName(string sourceFilePath)
    {
        string file = Path.GetFileName(sourceFilePath.Trim());
        if (string.IsNullOrWhiteSpace(file)) return "";
        if (file.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) file = file[..^7];
        else if (file.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        else if (file.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        else if (file.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase)) file = file[..^5];
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(file.Where(c => !char.IsControl(c) && !invalid.Contains(c) && c != '/' && c != '\\').ToArray()).Trim();
        return cleaned is "." or ".." ? "" : cleaned;
    }

    internal static string? ValidateDistributionName(string name, IEnumerable<string> existingNames)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0) return "请输入发行版名称。";
        if (trimmed is "." or ".." || trimmed != name) return "发行版名称首尾不能包含空格，也不能为 . 或 ..。";
        char[] invalid = Path.GetInvalidFileNameChars();
        if (trimmed.Any(c => char.IsControl(c) || invalid.Contains(c) || c == '/' || c == '\\'))
            return "发行版名称不能包含路径分隔符或特殊非法字符。";
        if (existingNames.Any(existing => string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase)))
            return $"已存在名为“{trimmed}”的发行版，请更换名称。";
        return null;
    }

    internal static string? ValidateImportTarget(string installDirectory)
    {
        string trimmed = installDirectory.Trim();
        if (trimmed.Length == 0) return "请选择安装目录。";
        if (!Path.IsPathFullyQualified(trimmed)) return "安装目录必须是完整路径。";
        if (File.Exists(trimmed)) return "所选安装路径是一个已有文件，请选择文件夹。";
        if (Directory.Exists(trimmed))
        {
            if (File.Exists(Path.Combine(trimmed, "ext4.vhdx")) || Directory.Exists(Path.Combine(trimmed, "rootfs")))
                return "该目录已包含发行版数据，请选择空目录或新建子目录。";
        }
        return null;
    }

    internal static string[] BuildExportArguments(string name, string destinationPath, int? version)
    {
        string target = destinationPath.Trim();
        if (target.Length == 0 || !Path.IsPathFullyQualified(target))
            throw new ArgumentException("导出目标文件路径无效。");
        bool vhd = IsVhdFile(target);
        if (vhd && version == 1)
            throw new InvalidOperationException("WSL 1 发行版仅支持导出为 .tar 格式，不支持 .vhdx。");
        return vhd
            ? new[] { "--export", name, target, "--vhd" }
            : new[] { "--export", name, target };
    }

    internal static string[] BuildImportArguments(string name, string installDirectory, string sourceFilePath)
    {
        string targetDir = installDirectory.Trim();
        string source = sourceFilePath.Trim();
        if (source.Length == 0 || !Path.IsPathFullyQualified(source))
            throw new ArgumentException("导入源文件路径无效。");
        if (targetDir.Length == 0 || !Path.IsPathFullyQualified(targetDir))
            throw new ArgumentException("安装目录路径无效。");
        return IsVhdFile(source)
            ? new[] { "--import", name, targetDir, source, "--vhd" }
            : new[] { "--import", name, targetDir, source };
    }

    internal static string[] BuildCompactArguments(string name, int? version)
    {
        if (version == 1)
            throw new InvalidOperationException("WSL 1 发行版没有 VHDX 虚拟磁盘，不支持压缩磁盘。");
        return new[] { "--manage", name, "--compact" };
    }

    internal static string FormatCompactSummary(long? beforeBytes, long? afterBytes)
    {
        if (beforeBytes is long before && afterBytes is long after)
        {
            long saved = before - after;
            return saved > 0
                ? $"压缩完成，{FormatBytes(before)} → {FormatBytes(after)}（释放 {FormatBytes(saved)}）"
                : $"压缩完成，当前占用 {FormatBytes(after)}（无可回收空间）";
        }
        return afterBytes is long current ? $"压缩完成，当前占用 {FormatBytes(current)}" : "压缩完成";
    }

    internal static string SuggestInstallRoot(IEnumerable<Distribution> distributions)
    {
        foreach (var distribution in distributions)
        {
            try
            {
                string path = DistributionAccess.InstallationPath(distribution);
                string? parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                    return parent;
            }
            catch (Exception) { }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WSL");
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return string.Format(CultureInfo.InvariantCulture, "{0:F1} KB", bytes / 1024.0);
        if (bytes < 1024L * 1024 * 1024) return string.Format(CultureInfo.InvariantCulture, "{0:F1} MB", bytes / (1024.0 * 1024.0));
        return string.Format(CultureInfo.InvariantCulture, "{0:F2} GB", bytes / (1024.0 * 1024.0 * 1024.0));
    }
}
