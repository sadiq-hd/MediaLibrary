namespace MediaLibrary.Services;

public static class UploadPathGuard
{
    public static string SafeDirectory(string root, string? folder)
    {
        var parts = (folder ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var path = Path.GetFullPath(root);
        foreach (var part in parts)
        {
            if (part is "." or ".." || part.StartsWith('.') || part.Length > 120 ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':'))
                throw new ArgumentException("اسم المجلد غير صالح");
            path = Path.Combine(path, part);
            if (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Symbolic links are not allowed in upload destinations");
        }
        var normalized = Path.GetFullPath(path);
        var basePath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (normalized != basePath && !normalized.StartsWith(basePath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("المجلد خارج نطاق المكتبة");
        return normalized;
    }

    public static string SafeName(string raw)
    {
        var name = raw.Replace('\\', '/').Split('/').LastOrDefault() ?? "";
        if (string.IsNullOrWhiteSpace(name) || name.Length > 220 || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(':'))
            throw new ArgumentException("اسم الملف غير صالح");
        return name;
    }
}
