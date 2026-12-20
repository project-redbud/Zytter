using Godot;
using System.IO;
using System.Text;

namespace Zytter.Client;

/// <summary>
/// 对局日志导出：写入 zytter-{时间}.txt（UTF-8 无 BOM）。
/// 桌面端优先保存到系统桌面，失败回退「文档」与 user://；
/// Android 端优先通过 MediaStore 写入公共「下载」目录（文件管理器可直接看到），
/// 失败时回退应用外部文件目录（Android/data/包名/files/...）与 user://。
/// </summary>
public static class MatchLogExport
{
    /// <summary>导出文件名：zytter-{yyyyMMdd-HHmmss}.txt。</summary>
    public static string FileName(DateTime now) => $"zytter-{now:yyyyMMdd-HHmmss}.txt";

    /// <summary>写文件；成功返回 true 并给出完整路径（或 Android 公共下载目录提示），失败返回 false 与错误信息。</summary>
    public static bool TryExport(string content, out string savedPath, out string error)
    {
        savedPath = "";
        error = "";
        string fileName = FileName(DateTime.Now);
        byte[] bytes = new UTF8Encoding(false).GetBytes(content);

        if (OS.GetName() == "Android")
            return TryExportAndroid(fileName, content, bytes, out savedPath, out error);

        var dirs = new List<string>();
        string desktop = OS.GetSystemDir(OS.SystemDir.Desktop);
        if (!string.IsNullOrWhiteSpace(desktop)) dirs.Add(desktop);
        string docs = OS.GetSystemDir(OS.SystemDir.Documents);
        if (!string.IsNullOrWhiteSpace(docs)) dirs.Add(docs);
        dirs.Add(ProjectSettings.GlobalizePath("user://"));

        if (TryWriteToDirs(dirs, fileName, content, out savedPath, out error))
            return true;
        return false;
    }

    // ==================== Android ====================

    private static bool TryExportAndroid(string fileName, string content, byte[] bytes, out string savedPath, out string error)
    {
        savedPath = "";
        error = "";

        // 1) MediaStore Downloads（公共下载目录，无需存储权限，Android 10+ 文件管理器可见）
        if (TryExportViaMediaStore(fileName, bytes, out savedPath, out string mediaError))
            return true;
        error = mediaError;

        // 2) 回退：应用外部目录（Android/data/包名/files/...，部分文件管理器可见）→ 公共下载目录（旧系统可写）→ user://
        var dirs = new List<string>();
        string? externalFiles = TryGetAndroidExternalDir();
        if (!string.IsNullOrWhiteSpace(externalFiles)) dirs.Add(externalFiles);
        string sharedDownloads = OS.GetSystemDir(OS.SystemDir.Downloads, true);
        if (!string.IsNullOrWhiteSpace(sharedDownloads)) dirs.Add(sharedDownloads);
        string appDownloads = OS.GetSystemDir(OS.SystemDir.Downloads, false);
        if (!string.IsNullOrWhiteSpace(appDownloads) && !dirs.Contains(appDownloads)) dirs.Add(appDownloads);
        dirs.Add(ProjectSettings.GlobalizePath("user://"));

        string fallbackError = "";
        if (TryWriteToDirs(dirs, fileName, content, out savedPath, out fallbackError))
            return true;
        if (!string.IsNullOrEmpty(fallbackError)) error = fallbackError;
        return false;
    }

    /// <summary>
    /// 通过 JavaClassWrapper 调用 Android MediaStore.Downloads 写入公共下载目录。
    /// 任何一步失败（无 AndroidRuntime / API 不支持 / Java 异常）都返回 false 交回退逻辑处理。
    /// </summary>
    private static bool TryExportViaMediaStore(string fileName, byte[] bytes, out string savedPath, out string error)
    {
        savedPath = "";
        error = "";
        try
        {
            var downloadsClass = JavaClassWrapper.Wrap("android.provider.MediaStore$Downloads");
            if (downloadsClass is null)
            {
                error = "MediaStore 不可用";
                return false;
            }

            // 公共下载集合 URI
            Variant collectionUri = downloadsClass.Get("EXTERNAL_CONTENT_URI");
            if (collectionUri.AsGodotObject() is null)
            {
                error = "MediaStore 下载目录 URI 不可用";
                return false;
            }

            var valuesClass = JavaClassWrapper.Wrap("android.content.ContentValues");
            Variant valuesVariant = valuesClass.Call("ContentValues");
            var values = valuesVariant.AsGodotObject();
            if (values is null)
            {
                error = "ContentValues 创建失败";
                return false;
            }
            values.Call("put", "display_name", fileName);
            values.Call("put", "mime_type", "text/plain");
            values.Call("put", "relative_path", "Download");
            ThrowIfJavaException("ContentValues.put");

            var androidRuntime = Engine.GetSingleton("AndroidRuntime");
            if (androidRuntime is null)
            {
                error = "AndroidRuntime 不可用";
                return false;
            }
            var activity = androidRuntime.Call("getActivity").AsGodotObject();
            if (activity is null)
            {
                error = "无法获取 Activity";
                return false;
            }
            var resolver = activity.Call("getContentResolver").AsGodotObject();
            if (resolver is null)
            {
                error = "无法获取 ContentResolver";
                return false;
            }

            Variant inserted = resolver.Call("insert", collectionUri, valuesVariant);
            ThrowIfJavaException("ContentResolver.insert");
            var uri = inserted.AsGodotObject();
            if (uri is null)
            {
                error = "MediaStore 创建下载文件失败";
                return false;
            }

            Variant opened = resolver.Call("openOutputStream", inserted);
            ThrowIfJavaException("ContentResolver.openOutputStream");
            var stream = opened.AsGodotObject();
            if (stream is null)
            {
                error = "无法打开下载输出流";
                return false;
            }

            stream.Call("write", Variant.From(bytes));
            stream.Call("flush");
            stream.Call("close");
            ThrowIfJavaException("OutputStream.write");

            string downloadDir = OS.GetSystemDir(OS.SystemDir.Downloads, true);
            savedPath = string.IsNullOrWhiteSpace(downloadDir)
                ? $"下载/{fileName}"
                : Path.Combine(downloadDir, fileName);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void ThrowIfJavaException(string stage)
    {
        var exception = JavaClassWrapper.GetException();
        if (exception is not null)
            throw new InvalidOperationException($"Android Java 调用异常（{stage}）");
    }

    private static string? TryGetAndroidExternalDir()
    {
        try
        {
            var androidRuntime = Engine.GetSingleton("AndroidRuntime");
            var activity = androidRuntime?.Call("getActivity").AsGodotObject();
            var context = activity?.Call("getApplicationContext").AsGodotObject();
            var file = context?.Call("getExternalFilesDir", "Download").AsGodotObject();
            string? path = file?.Call("getAbsolutePath").AsString();
            if (!string.IsNullOrWhiteSpace(path))
                return path;
        }
        catch
        {
            // 忽略：交给后续回退目录
        }
        return null;
    }

    // ==================== 文件写入 ====================

    private static bool TryWriteToDirs(IEnumerable<string> dirs, string fileName, string content, out string savedPath, out string error)
    {
        savedPath = "";
        error = "";
        var utf8NoBom = new UTF8Encoding(false);
        foreach (string dir in dirs)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                Directory.CreateDirectory(dir);
                string path = Path.GetFullPath(Path.Combine(dir, fileName));
                File.WriteAllText(path, content, utf8NoBom);
                savedPath = path;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }
        return false;
    }
}
