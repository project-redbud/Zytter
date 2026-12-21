using Godot;
using Microsoft.AspNetCore.SignalR.Client;
using System.Threading.Tasks;

namespace Zytter.Client;

/// <summary>
/// 登录界面（原版 Login）：服务器地址 + 凭据 + 注册入口。
/// 已有会话时直接进入大厅（与"记住登录"一致）；<c>--bot</c> 无头机器人模式自动注册并匹配。
/// </summary>
public partial class Login : Control
{
    private LineEdit _serverUrl = null!;
    private LineEdit _username = null!;
    private LineEdit _password = null!;
    private Button _enterGame = null!;
    private Button _registerLink = null!;
    private Button _offlineLink = null!;
    private Button _blogLink = null!;
    private Button _quitLink = null!;
    private Button _copyrightLink = null!;
    private Button _officialServer = null!;
    private Button _manualServer = null!;
    private Control _serverRow = null!;
    private Label _officialInfo = null!;
    private Label _status = null!;

    /// <summary>是否官方服务器模式（true=隐式连接官方地址；false=手动输入第三方地址）。</summary>
    private bool _officialMode = true;

    /// <summary>上次手动填写的第三方服务器地址（在官方/第三方之间切换时保留）。</summary>
    private string _manualUrl = "http://127.0.0.1:17717";

    private const string DefaultManualUrl = "http://127.0.0.1:17717";

    public override void _Ready()
    {
        // 登录界面始终属于在线上下文：若曾处于离线模式（异常返回等）先退出离线状态
        if (Net.Instance.IsOffline)
            Net.Instance.ExitOfflineMode();

        _serverUrl = GetNode<LineEdit>("%ServerUrl");
        _username = GetNode<LineEdit>("%Username");
        _password = GetNode<LineEdit>("%Password");
        _enterGame = GetNode<Button>("%EnterGame");
        _registerLink = GetNode<Button>("%RegisterLink");
        _offlineLink = GetNode<Button>("%OfflineLink");
        _blogLink = GetNode<Button>("%BlogLink");
        _quitLink = GetNode<Button>("%QuitLink");
        _copyrightLink = GetNode<Button>("%CopyrightLink");
        _officialServer = GetNode<Button>("%OfficialServer");
        _manualServer = GetNode<Button>("%ManualServer");
        _serverRow = GetNode<Control>("%ServerRow");
        _officialInfo = GetNode<Label>("%OfficialServerInfo");
        _status = GetNode<Label>("%Status");

        _enterGame.Pressed += OnLoginPressed;
        _registerLink.Pressed += OnRegisterLinkPressed;
        _offlineLink.Pressed += OnOfflinePressed;
        _blogLink.Pressed += () => OS.ShellOpen("https://zytter.redbud.fun");
        _quitLink.Pressed += () => GetTree().Quit();
        _copyrightLink.Pressed += () => OS.ShellOpen("https://zytter.redbud.fun");

        // 服务器选项：官方服务器（默认，隐式连接）/ 第三方服务器（手动输入地址）
        _officialServer.Toggled += pressed => { if (pressed) OnServerModeSelected(true); };
        _manualServer.Toggled += pressed => { if (pressed) OnServerModeSelected(false); };

        // 初始模式：默认官方；若上次保存的是第三方地址，则进入手动模式并回填
        string savedUrl = Net.NormalizeServerUrl(Net.Instance.ServerUrl);
        bool startOfficial = savedUrl.Length == 0 || Net.IsOfficialServerUrl(savedUrl);
        _manualUrl = startOfficial ? DefaultManualUrl : savedUrl;
        _officialMode = startOfficial;
        _serverUrl.Text = _manualUrl;
        _officialServer.SetPressedNoSignal(startOfficial);
        _manualServer.SetPressedNoSignal(!startOfficial);
        ApplyServerMode(startOfficial);
        _username.Text = Net.Instance.Username;
        string notice = Net.Instance.ConsumeLoginNotice();
        if (notice.Length > 0)
            _status.Text = notice;

        // 机器人模式：--bot --botname=xxx 自动注册并匹配（验证用，不进大厅 UI）
        // 优先于会话恢复，避免残留会话导致机器人不匹配
        var args = OS.GetCmdlineUserArgs();
        if (args.Contains("--bot"))
        {
            Net.Instance.IsBot = true;
            string botName = args.FirstOrDefault(a => a.StartsWith("--botname="))?["--botname=".Length..]
                             ?? $"bot_{Guid.NewGuid():N}"[..12];
            _username.Text = botName;
            _password.Text = "botpassword";
            _ = BotLoopAsync();
            return;
        }

        // 已有会话：先向服务器验证令牌有效性（修复"自动登录 401"：服务器重启后旧令牌失效，
        // 此时取消自动登录并停留本界面，而不是带着失效会话进入主界面到处 401）
        if (!string.IsNullOrEmpty(Net.Instance.Token))
        {
            _ = ValidateSessionAsync();
            return;
        }
    }

    /// <summary>自动登录前验证会话令牌并登记在线；失效/重复登录/无法连接则清除会话并停留登录界面。</summary>
    private async Task ValidateSessionAsync()
    {
        _status.Text = "正在验证登录状态……";
        try
        {
            using var http = new System.Net.Http.HttpClient
            {
                BaseAddress = new Uri(Net.Instance.ServerUrl),
                Timeout = TimeSpan.FromSeconds(5),
            };
            using var resp = await http.GetAsync($"/season/me?token={Uri.EscapeDataString(Net.Instance.Token)}");
            if (!resp.IsSuccessStatusCode)
            {
                ClearSession("登录状态已失效，请重新登录。");
                return;
            }

            // 重复登录检测：同账号已被其他客户端占用 → 取消自动登录，停留本界面
            try
            {
                await Net.Instance.EnsureLobbyAsync();
                bool claimed = await Net.Instance.Lobby!.InvokeAsync<bool>("ClaimOnline", Net.Instance.Token);
                if (!claimed)
                {
                    ClearSession("该账号已在其他客户端登录，请勿重复登录。");
                    return;
                }
            }
            catch
            {
                ClearSession("无法连接服务器，请检查服务器地址。");
                return;
            }

            await TryResumeActiveGameAsync();
        }
        catch
        {
            ClearSession("无法连接服务器，请检查服务器地址。");
        }
    }

    /// <summary>
    /// 登录成功后检测是否还有进行中的禁选/对局：有则直接接回对应房间（关闭游戏重开也能接回），
    /// 否则进入主界面。
    /// </summary>
    private async Task TryResumeActiveGameAsync()
    {
        string target = "res://scenes/MainMenu.tscn";
        try
        {
            if (!IsInsideTree()) return;
            await Net.Instance.EnsureLobbyAsync();
            var active = await Net.Instance.Lobby!.InvokeAsync<ActiveGameDto?>("GetActiveGame", Net.Instance.Token)
                .WaitAsync(TimeSpan.FromSeconds(5));
            if (active is not null && !string.IsNullOrEmpty(active.Kind) && active.RoomId != Guid.Empty)
            {
                Net.Instance.RoomId = active.RoomId;
                Net.Instance.Side = active.Side;
                target = active.Kind switch
                {
                    "draft" => "res://scenes/Draft.tscn",
                    "battle" => "res://scenes/Battle.tscn",
                    _ => "res://scenes/MainMenu.tscn",
                };
            }
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[login] 检测进行中对局失败：{ex.Message}");
        }
        if (IsInsideTree())
            GetTree().ChangeSceneToFile(target);
    }

    private void ClearSession(string message)
    {
        Net.Instance.Token = "";
        Net.Instance.Username = "";
        Net.Instance.SaveSession();
        _status.Text = message;
    }

    /// <summary>无头机器人：注册 → 匹配 → 接受比赛（双方确认）→ 自动进入禁选场景。</summary>
    private async Task BotLoopAsync()
    {
        try
        {
            GD.Print($"[bot] 启动，用户名 {_username.Text}");
            await Net.Instance.EnsureLobbyAsync();
            var result = await Net.Instance.Lobby!.InvokeAsync<AuthResult>("Register", _username.Text.Trim(), _password.Text);
            if (!result.Success)
            {
                result = await Net.Instance.Lobby!.InvokeAsync<AuthResult>("Login", _username.Text.Trim(), _password.Text);
            }
            Net.Instance.Token = result.Token!;
            Net.Instance.Username = result.Username ?? _username.Text;
            GD.Print($"[bot] 登录成功，开始匹配");

            // 处理程序须在 AcceptMatch 之前注册（服务器可能立即回 MatchConfirmed，避免竞态丢失）
            var subs = new List<IDisposable>();
            try
            {
                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    foreach (var s in subs) s.Dispose();
                    subs.Clear();

                    var matchTcs = new TaskCompletionSource<MatchFoundDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var confirmTcs = new TaskCompletionSource<MatchConfirmedDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                    subs.Add(Net.Instance.Lobby!.On<MatchFoundDto>("MatchFound", m =>
                    {
                        GD.Print($"[bot] 匹配成功 room={m.RoomId} side={m.Side}");
                        matchTcs.TrySetResult(m);
                        return Task.CompletedTask;
                    }));
                    subs.Add(Net.Instance.Lobby!.On<MatchConfirmedDto>("MatchConfirmed", m =>
                    {
                        GD.Print($"[bot] 双方已确认比赛 room={m.RoomId}");
                        confirmTcs.TrySetResult(m);
                        return Task.CompletedTask;
                    }));
                    subs.Add(Net.Instance.Lobby!.On<MatchCancelledDto>("MatchCancelled", m =>
                    {
                        GD.Print($"[bot] 比赛取消：{m.Reason}");
                        cancelTcs.TrySetResult(true);
                        return Task.CompletedTask;
                    }));

                    await Net.Instance.Lobby!.InvokeAsync("EnqueueMatch", new EnqueueMatchRequest(Net.Instance.Token, new[] { 1, 2, 3 }));
                    var found = await matchTcs.Task.WaitAsync(TimeSpan.FromSeconds(120));

                    // 接受比赛：处理程序已注册，双方确认会立即送达
                    await Net.Instance.Lobby!.InvokeAsync("AcceptMatch", found.RoomId, Net.Instance.Token);

                    var done = await Task.WhenAny(
                        confirmTcs.Task,
                        cancelTcs.Task,
                        Task.Delay(TimeSpan.FromSeconds(20)));
                    if (done == confirmTcs.Task && confirmTcs.Task.IsCompletedSuccessfully
                        && confirmTcs.Task.Result.RoomId == found.RoomId)
                    {
                        Net.Instance.RoomId = found.RoomId;
                        Net.Instance.Side = found.Side;
                        GetTree().ChangeSceneToFile("res://scenes/Draft.tscn");
                        return;
                    }
                    GD.Print($"[bot] 确认未达成（第 {attempt} 次），重新匹配");
                }
            }
            finally
            {
                foreach (var s in subs) s.Dispose();
            }
            GD.PrintErr("[bot] 多次匹配均未确认，退出");
            GetTree().Quit(1);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[bot] 失败：{ex}");
            GetTree().Quit(1);
        }
    }

    /// <summary>切换服务器选项：官方=隐藏地址并隐式连接；第三方=展开地址输入并保留上次填写值。</summary>
    private void OnServerModeSelected(bool official)
    {
        if (official == _officialMode)
        {
            ApplyServerMode(official);
            return;
        }
        if (official)
        {
            string manual = Net.NormalizeServerUrl(_serverUrl.Text);
            if (manual.Length > 0) _manualUrl = manual;
        }
        else
        {
            _serverUrl.Text = _manualUrl;
            _serverUrl.GrabFocus();
            _serverUrl.SelectAll();
        }
        ApplyServerMode(official);
    }

    /// <summary>应用服务器选项的界面表现，并同步当前生效的服务器地址（供注册页继承）。</summary>
    private void ApplyServerMode(bool official)
    {
        _officialMode = official;
        _serverRow.Visible = !official;
        _officialInfo.Visible = official;
        if (official)
        {
            Net.Instance.ServerUrl = Net.OfficialServerUrl;
        }
        else
        {
            string manual = Net.NormalizeServerUrl(_serverUrl.Text);
            if (manual.Length > 0)
            {
                _manualUrl = manual;
                Net.Instance.ServerUrl = manual;
            }
        }
    }

    /// <summary>提交当前服务器选择：官方直接使用官方地址；第三方校验 http/https 地址并回显规范化结果。</summary>
    private bool CommitServerSelection()
    {
        if (_officialMode)
        {
            Net.Instance.ServerUrl = Net.OfficialServerUrl;
            return true;
        }
        string manual = Net.NormalizeServerUrl(_serverUrl.Text);
        bool valid = Uri.TryCreate(manual, UriKind.Absolute, out var uri)
                     && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                     && !string.IsNullOrEmpty(uri.Host);
        if (!valid) return false;
        _manualUrl = manual;
        Net.Instance.ServerUrl = manual;
        _serverUrl.Text = manual; // 回显规范化后的地址（去掉末尾斜杠）
        return true;
    }

    private void OnRegisterLinkPressed()
    {
        if (!CommitServerSelection())
        {
            _status.Text = "请输入正确的第三方服务器地址（例如 https://your-server.example.com）。";
            return;
        }
        GetTree().ChangeSceneToFile("res://scenes/Register.tscn");
    }

    /// <summary>离线模式：不连接服务器，直接进入本地主界面使用单人练习（人机对战）。</summary>
    private void OnOfflinePressed()
    {
        Net.Instance.EnterOfflineMode();
        GetTree().ChangeSceneToFile("res://scenes/MainMenu.tscn");
    }

    private async void OnLoginPressed()
    {
        SetBusy(true, "正在登录……");
        try
        {
            if (!CommitServerSelection())
            {
                _status.Text = "请输入正确的第三方服务器地址（例如 https://your-server.example.com）。";
                return;
            }
            await Net.Instance.EnsureLobbyAsync();
            var result = await Net.Instance.Lobby!.InvokeAsync<AuthResult>("Login", _username.Text.Trim(), _password.Text);
            if (result.Success)
            {
                Net.Instance.Token = result.Token!;
                Net.Instance.Username = result.Username ?? _username.Text.Trim();
                Net.Instance.SaveSession();
                await TryResumeActiveGameAsync();
            }
            else
            {
                _status.Text = $"登录失败：{result.Error}";
            }
        }
        catch (Exception ex)
        {
            // SignalR/HttpClient 常把真正原因放在 InnerException（如 Connection refused / timeout）
            string detail = ex.InnerException is null
                ? ex.Message
                : $"{ex.Message}（{ex.InnerException.Message}）";
            _status.Text = Net.IsConnectivityError(ex)
                ? $"无法连接服务器，请检查服务器地址或网络。\n{detail}"
                : $"登录失败：{detail}";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _enterGame.Disabled = busy;
        _registerLink.Disabled = busy;
        _officialServer.Disabled = busy;
        _manualServer.Disabled = busy;
        if (message is not null) _status.Text = message;
    }
}
