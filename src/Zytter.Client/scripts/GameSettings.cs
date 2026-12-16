using Godot;

namespace Zytter.Client;

public enum GameWindowMode
{
    Fullscreen,
    Borderless,
}

/// <summary>
/// 玩家设置持久化（user://settings.cfg）：窗口模式（全屏/无边框窗口）、分辨率、
/// 主/音乐/音效音量。Boot 时由 Net._Ready 调用 Initialize 恢复显示与音量。
/// </summary>
public static class GameSettings
{
    public const string MasterBus = "Master";
    public const string MusicBus = "Music";
    public const string SfxBus = "Sfx";

    private const string SettingsPath = "user://settings.cfg";

    public static readonly Vector2I[] Resolutions =
    {
        new(1280, 720),
        new(1366, 768),
        new(1600, 900),
        new(1920, 1080),
        new(2560, 1440),
    };

    public static GameWindowMode WindowMode { get; private set; } = GameWindowMode.Borderless;
    public static bool HasSavedDisplay { get; private set; }
    public static Vector2I Resolution { get; private set; } = new(1366, 768);
    public static double MasterVolume { get; private set; } = 100;
    public static double MusicVolume { get; private set; } = 100;
    public static double SfxVolume { get; private set; } = 100;

    /// <summary>启动时调用：读取设置、确保音频总线存在并应用音量/窗口状态。</summary>
    public static void Initialize()
    {
        Load();
        EnsureAudioBuses();
        ApplyAudio();
        if (HasSavedDisplay)
            ApplyDisplay();
    }

    public static void Load()
    {
        var config = new ConfigFile();
        if (config.Load(SettingsPath) != Error.Ok)
        {
            // 首次运行：不改动当前窗口，仅记录当前状态供设置界面展示
            WindowMode = CurrentDisplayMode();
            return;
        }

        string mode = config.GetValue("display", "mode", "").AsString();
        if (mode is "fullscreen" or "borderless")
        {
            HasSavedDisplay = true;
            WindowMode = mode == "fullscreen" ? GameWindowMode.Fullscreen : GameWindowMode.Borderless;
        }
        else
        {
            WindowMode = CurrentDisplayMode();
        }

        int w = config.GetValue("display", "width", 1366).AsInt32();
        int h = config.GetValue("display", "height", 768).AsInt32();
        if (w >= 640 && h >= 360)
            Resolution = new Vector2I(w, h);

        MasterVolume = Mathf.Clamp(config.GetValue("audio", "master", 100.0).AsDouble(), 0, 100);
        MusicVolume = Mathf.Clamp(config.GetValue("audio", "music", 100.0).AsDouble(), 0, 100);
        SfxVolume = Mathf.Clamp(config.GetValue("audio", "sfx", 100.0).AsDouble(), 0, 100);
    }

    public static void Save()
    {
        try
        {
            var config = new ConfigFile();
            config.SetValue("display", "mode", WindowMode == GameWindowMode.Fullscreen ? "fullscreen" : "borderless");
            config.SetValue("display", "width", Resolution.X);
            config.SetValue("display", "height", Resolution.Y);
            config.SetValue("audio", "master", MasterVolume);
            config.SetValue("audio", "music", MusicVolume);
            config.SetValue("audio", "sfx", SfxVolume);
            config.Save(SettingsPath);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"保存设置失败：{ex.Message}");
        }
    }

    public static GameWindowMode CurrentDisplayMode()
    {
        if (DisplayServer.GetName() == "headless")
            return GameWindowMode.Borderless;
        return DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Fullscreen
            ? GameWindowMode.Fullscreen
            : GameWindowMode.Borderless;
    }

    public static Vector2I CurrentWindowSize()
    {
        if (DisplayServer.GetName() == "headless")
            return Resolution;
        return DisplayServer.WindowGetSize();
    }

    public static void SetWindowMode(GameWindowMode mode)
    {
        WindowMode = mode;
        HasSavedDisplay = true;
        ApplyDisplay();
        Save();
    }

    public static void SetResolution(Vector2I resolution)
    {
        Resolution = resolution;
        HasSavedDisplay = true;
        if (WindowMode == GameWindowMode.Borderless)
            ApplyDisplay();
        Save();
    }

    public static void SetMasterVolume(double value)
    {
        MasterVolume = Mathf.Clamp(value, 0, 100);
        ApplyAudio();
        Save();
    }

    public static void SetMusicVolume(double value)
    {
        MusicVolume = Mathf.Clamp(value, 0, 100);
        ApplyAudio();
        Save();
    }

    public static void SetSfxVolume(double value)
    {
        SfxVolume = Mathf.Clamp(value, 0, 100);
        ApplyAudio();
        Save();
    }

    /// <summary>应用窗口模式与分辨率（headless 机器人模式跳过）。</summary>
    public static void ApplyDisplay()
    {
        if (DisplayServer.GetName() == "headless")
            return;

        if (WindowMode == GameWindowMode.Fullscreen)
        {
            DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen);
            return;
        }

        DisplayServer.WindowSetMode(DisplayServer.WindowMode.Windowed);
        DisplayServer.WindowSetFlag(DisplayServer.WindowFlags.Borderless, true);
        DisplayServer.WindowSetSize(Resolution);
        Vector2I screen = DisplayServer.ScreenGetSize();
        Vector2I pos = new(
            Mathf.Max(0, (screen.X - Resolution.X) / 2),
            Mathf.Max(0, (screen.Y - Resolution.Y) / 2));
        DisplayServer.WindowSetPosition(pos);
    }

    private static void EnsureAudioBuses()
    {
        EnsureBus(MusicBus);
        EnsureBus(SfxBus);
    }

    private static void EnsureBus(string name)
    {
        if (AudioServer.GetBusIndex(name) >= 0)
            return;
        AudioServer.AddBus();
        int index = AudioServer.BusCount - 1;
        AudioServer.SetBusName(index, name);
        AudioServer.SetBusSend(index, MasterBus);
    }

    public static void ApplyAudio()
    {
        SetBusVolume(MasterBus, MasterVolume);
        SetBusVolume(MusicBus, MusicVolume);
        SetBusVolume(SfxBus, SfxVolume);
    }

    private static void SetBusVolume(string busName, double percent)
    {
        int index = AudioServer.GetBusIndex(busName);
        if (index < 0)
            return;
        if (percent <= 0.01)
        {
            AudioServer.SetBusMute(index, true);
            return;
        }
        AudioServer.SetBusMute(index, false);
        AudioServer.SetBusVolumeDb(index, Mathf.LinearToDb((float)(percent / 100.0)));
    }
}
