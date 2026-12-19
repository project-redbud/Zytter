using Godot;
using System.IO;
using System.Text;

namespace Zytter.Client;

/// <summary>
/// 对局日志导出：写入 zytter-{时间}.txt（UTF-8 无 BOM）。
/// 桌面端优先保存到系统桌面，失败/移动端回退到应用数据目录（user://）。
/// </summary>
public static class MatchLogExport
{
    /// <summary>导出文件名：zytter-{yyyyMMdd-HHmmss}.txt。</summary>
    public static string FileName(DateTime now) => $"zytter-{now:yyyyMMdd-HHmmss}.txt";

    /// <summary>写文件；成功返回 true 并给出完整路径，失败返回 false 与错误信息。</summary>
    public static bool TryExport(string content, out string savedPath, out string error)
    {
        savedPath = "";
        error = "";
        string fileName = FileName(DateTime.Now);

        var dirs = new List<string>();
        if (!OS.HasFeature("mobile"))
        {
            string desktop = OS.GetSystemDir(OS.SystemDir.Desktop);
            if (!string.IsNullOrWhiteSpace(desktop)) dirs.Add(desktop);
            string docs = OS.GetSystemDir(OS.SystemDir.Documents);
            if (!string.IsNullOrWhiteSpace(docs)) dirs.Add(docs);
        }
        dirs.Add(ProjectSettings.GlobalizePath("user://"));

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
