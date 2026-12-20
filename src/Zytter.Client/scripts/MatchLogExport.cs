using Godot;
using System.IO;
using System.Text;

namespace Zytter.Client;

/// <summary>
/// 对局日志导出：写入 zytter-{时间}.txt（UTF-8 无 BOM）。
/// 桌面端优先保存到系统桌面，失败回退「文档」与 user://；
/// Android 端优先通过 MediaStore 写入公共「下载」目录（/storage/emulated/0/Download，
/// 文件管理器 / ES 浏览器可直接看到），失败时依次回退公共 Download 直写、应用外部目录与 user://，
/// 并把 MediaStore 失败原因通过 error（非致命提示）回传，便于界面显示与排查。
/// </summary>
public static class MatchLogExport
{
    /// <summary>导出文件名：zytter-{yyyyMMdd-HHmmss}.txt。</summary>
    public static string FileName(DateTime now) => $"zytter-{now:yyyyMMdd-HHmmss}.txt";

    /// <summary>
    /// 写文件；成功返回 true 并给出完整路径。error 仅作提示：主路径（桌面/公共下载）成功时为空，
    /// 回退到备用目录时给出原因；失败时给出错误信息。
    /// </summary>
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

        // 1) MediaStore Downloads：写入 /storage/emulated/0/Download（无需存储权限，Android 10+ 文件管理器可见）
        var trace = new List<string>();
        if (TryExportViaMediaStore(fileName, bytes, trace, out savedPath))
            return true;

        // 2) 回退：公共 Download 直写（旧系统/已授所有文件权限）→ 应用外部目录（Android/data/...，部分管理器不可见）→ user://
        var dirs = new List<string>();
        string shared = OS.GetSystemDir(OS.SystemDir.Downloads, true);
        if (!string.IsNullOrWhiteSpace(shared)) dirs.Add(shared);
        string? externalFiles = TryGetAndroidExternalDir(trace);
        if (!string.IsNullOrWhiteSpace(externalFiles)) dirs.Add(externalFiles);
        string appDownloads = OS.GetSystemDir(OS.SystemDir.Downloads, false);
        if (!string.IsNullOrWhiteSpace(appDownloads) && !dirs.Contains(appDownloads)) dirs.Add(appDownloads);
        dirs.Add(ProjectSettings.GlobalizePath("user://"));

        string writeError = "";
        if (TryWriteToDirs(dirs, fileName, content, out savedPath, out writeError))
        {
            // 回退成功：把 MediaStore 失败原因作为非致命提示回传（状态栏显示），便于真机排查
            error = "未写入公共下载：" + ShortTrace(trace);
            GD.PrintErr($"[export] MediaStore 失败（{string.Join("；", trace)}），已回退：{savedPath}");
            return true;
        }
        error = string.IsNullOrEmpty(writeError)
            ? "未写入公共下载：" + ShortTrace(trace)
            : $"写入失败（{writeError}）；未写入公共下载：{ShortTrace(trace)}";
        GD.PrintErr($"[export] 导出失败：{error}｜MediaStore：{string.Join("；", trace)}");
        return false;
    }

    /// <summary>
    /// 通过 JavaClassWrapper 调用 Android MediaStore.Downloads 写入公共下载目录。
    /// 任一步失败都会往 trace 追加「步骤:原因」，返回 false 交回退逻辑处理。
    /// </summary>
    private static bool TryExportViaMediaStore(string fileName, byte[] bytes, List<string> trace, out string savedPath)
    {
        savedPath = "";
        string stage = "Wrap";
        try
        {
            // MediaStore.Downloads（Android 10+ 的公共下载集合，内部类用 $ 分隔）
            var downloadsClass = JavaClassWrapper.Wrap("android.provider.MediaStore$Downloads");
            if (downloadsClass is null)
            {
                trace.Add("Wrap(MediaStore$Downloads)=null");
                return false;
            }

            // 下载集合 URI：优先静态字段 EXTERNAL_CONTENT_URI，失败再依次尝试 getContentUri / Uri.parse
            stage = "获取 URI";
            Variant collectionUri = downloadsClass.Get("EXTERNAL_CONTENT_URI");
            string uriSource = "EXTERNAL_CONTENT_URI";
            if (collectionUri.AsGodotObject() is null)
            {
                uriSource = "getContentUri";
                collectionUri = downloadsClass.Call("getContentUri", "external_primary");
            }
            if (collectionUri.AsGodotObject() is null)
            {
                uriSource = "Uri.parse";
                var uriClass = JavaClassWrapper.Wrap("android.net.Uri");
                if (uriClass is not null)
                    collectionUri = uriClass.Call("parse", "content://media/external_primary/downloads");
            }
            if (collectionUri.AsGodotObject() is null)
            {
                trace.Add("获取下载目录 URI 失败");
                return false;
            }

            // ContentValues：display_name / mime_type / relative_path=Download/
            stage = "创建 ContentValues";
            var valuesClass = JavaClassWrapper.Wrap("android.content.ContentValues");
            Variant valuesVariant = valuesClass?.Call("ContentValues") ?? default;
            var values = valuesVariant.AsGodotObject();
            if (values is null)
            {
                trace.Add("创建 ContentValues 失败");
                return false;
            }

            stage = "写入 ContentValues";
            if (!PutValue(values, "display_name", fileName, trace)
                || !PutValue(values, "mime_type", "text/plain", trace)
                || !PutValue(values, "relative_path", "Download/", trace))
                return false;

            // Activity / ContentResolver（AndroidRuntime 内置插件）
            stage = "获取 Activity";
            var androidRuntime = Engine.GetSingleton("AndroidRuntime");
            var activity = androidRuntime?.Call("getActivity").AsGodotObject();
            if (activity is null)
            {
                trace.Add("无法获取 Activity");
                return false;
            }
            stage = "获取 ContentResolver";
            var resolver = activity.Call("getContentResolver").AsGodotObject();
            if (resolver is null)
            {
                trace.Add("无法获取 ContentResolver");
                return false;
            }

            // 在公共下载目录登记新文件
            stage = "insert";
            Variant inserted = resolver.Call("insert", collectionUri, valuesVariant);
            if (TakeJavaException() is { } insertEx)
            {
                trace.Add($"insert 异常：{insertEx}");
                return false;
            }
            var uri = inserted.AsGodotObject();
            if (uri is null)
            {
                trace.Add("insert 返回空 URI");
                return false;
            }

            // 打开输出流（先单参数，失败再用 "w" 模式重试）
            stage = "openOutputStream";
            Variant opened = resolver.Call("openOutputStream", inserted);
            string? openEx = TakeJavaException();
            if (openEx is not null || opened.AsGodotObject() is null)
            {
                opened = resolver.Call("openOutputStream", inserted, "w");
                openEx = TakeJavaException();
            }
            var stream = opened.AsGodotObject();
            if (openEx is not null || stream is null)
            {
                trace.Add($"无法打开输出流（{openEx ?? "null"}）");
                return false;
            }

            // 写入 UTF-8 字节并关闭
            stage = "write";
            try
            {
                Variant payload = bytes; // byte[] → PackedByteArray（OutputStream.write(byte[])）
                stream.Call("write", payload);
                if (TakeJavaException() is { } writeEx)
                {
                    trace.Add($"write 异常：{writeEx}");
                    return false;
                }
                stream.Call("flush");
                _ = TakeJavaException();
            }
            finally
            {
                try { stream.Call("close"); } catch { /* ignore */ }
            }

            string downloadDir = OS.GetSystemDir(OS.SystemDir.Downloads, true);
            if (string.IsNullOrWhiteSpace(downloadDir))
                downloadDir = "/storage/emulated/0/Download";
            savedPath = Path.Combine(downloadDir, fileName);
            _ = uriSource;
            GD.Print($"[export] MediaStore 写入成功：{savedPath}（URI 来源 {uriSource}）");
            return true;
        }
        catch (Exception ex)
        {
            trace.Add($"{stage} 异常：{ex.Message}");
            GD.PrintErr($"[export] MediaStore 异常（{stage}）：{ex}");
            return false;
        }
    }

    private static bool PutValue(GodotObject contentValues, string key, string value, List<string> trace)
    {
        contentValues.Call("put", key, value);
        if (TakeJavaException() is { } ex)
        {
            trace.Add($"put({key}) 异常：{ex}");
            return false;
        }
        return true;
    }

    /// <summary>取出并消费最近一次 Java 异常（返回可读文本；无异常返回 null）。</summary>
    private static string? TakeJavaException()
    {
        var ex = JavaClassWrapper.GetException();
        if (ex is null) return null;
        string text = "JavaException";
        try
        {
            string s = ex.Call("toString").AsString();
            if (!string.IsNullOrWhiteSpace(s)) text = s;
        }
        catch
        {
            // 仅诊断用途
        }
        return Shorten(text, 64);
    }

    private static string ShortTrace(List<string> trace)
    {
        if (trace.Count == 0) return "未知原因";
        string joined = string.Join("；", trace);
        return Shorten(joined, 90);
    }

    private static string Shorten(string text, int max)
    {
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : text[..(max - 1)] + "…";
    }

    private static string? TryGetAndroidExternalDir(List<string> trace)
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
