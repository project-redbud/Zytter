using Godot;

namespace Zytter.Client;

/// <summary>
/// 设置窗口（模态 Window）：窗口模式（全屏/无边框窗口）、分辨率、主/音乐/音效音量。
/// 所有更改即时生效并写入 user://settings.cfg。
/// </summary>
public partial class SettingsWindow : Window
{
    private bool _loading;

    public override void _Ready()
    {
        var modeSelect = GetNode<OptionButton>("%ModeSelect");
        var resolutionSelect = GetNode<OptionButton>("%ResolutionSelect");
        var masterSlider = GetNode<HSlider>("%MasterSlider");
        var musicSlider = GetNode<HSlider>("%MusicSlider");
        var sfxSlider = GetNode<HSlider>("%SfxSlider");
        var masterValue = GetNode<Label>("%MasterValue");
        var musicValue = GetNode<Label>("%MusicValue");
        var sfxValue = GetNode<Label>("%SfxValue");

        _loading = true;

        modeSelect.AddItem("全屏", 0);
        modeSelect.AddItem("无边框窗口", 1);
        modeSelect.Selected = GameSettings.WindowMode == GameWindowMode.Fullscreen ? 0 : 1;

        // 分辨率列表：固定常用档位；若当前窗口尺寸不在列表内则追加，保证可显示当前值
        var resolutions = new List<Vector2I>(GameSettings.Resolutions);
        var currentRes = GameSettings.HasSavedDisplay ? GameSettings.Resolution : GameSettings.CurrentWindowSize();
        if (!resolutions.Contains(currentRes))
            resolutions.Insert(0, currentRes);
        for (int i = 0; i < resolutions.Count; i++)
            resolutionSelect.AddItem($"{resolutions[i].X} × {resolutions[i].Y}", i);
        int resIndex = resolutions.IndexOf(GameSettings.Resolution);
        if (resIndex < 0)
            resIndex = resolutions.IndexOf(currentRes);
        resolutionSelect.Selected = Mathf.Max(0, resIndex);

        masterSlider.Value = GameSettings.MasterVolume;
        musicSlider.Value = GameSettings.MusicVolume;
        sfxSlider.Value = GameSettings.SfxVolume;
        masterValue.Text = $"{Mathf.RoundToInt(GameSettings.MasterVolume)}%";
        musicValue.Text = $"{Mathf.RoundToInt(GameSettings.MusicVolume)}%";
        sfxValue.Text = $"{Mathf.RoundToInt(GameSettings.SfxVolume)}%";

        _loading = false;

        modeSelect.ItemSelected += index =>
        {
            if (_loading) return;
            GameSettings.SetWindowMode(index == 0 ? GameWindowMode.Fullscreen : GameWindowMode.Borderless);
            if (index == 1)
                GameSettings.ApplyDisplay();
        };

        resolutionSelect.ItemSelected += index =>
        {
            if (_loading) return;
            int i = resolutionSelect.GetItemId((int)index);
            if (i >= 0 && i < resolutions.Count)
                GameSettings.SetResolution(resolutions[i]);
        };

        masterSlider.ValueChanged += value =>
        {
            masterValue.Text = $"{Mathf.RoundToInt(value)}%";
            if (_loading) return;
            GameSettings.SetMasterVolume(value);
        };
        musicSlider.ValueChanged += value =>
        {
            musicValue.Text = $"{Mathf.RoundToInt(value)}%";
            if (_loading) return;
            GameSettings.SetMusicVolume(value);
        };
        sfxSlider.ValueChanged += value =>
        {
            sfxValue.Text = $"{Mathf.RoundToInt(value)}%";
            if (_loading) return;
            GameSettings.SetSfxVolume(value);
        };

        GetNode<Button>("%Close").Pressed += () => EmitSignal(SignalName.CloseRequested);
    }
}
