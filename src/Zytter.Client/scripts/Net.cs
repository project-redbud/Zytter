using System.Text.Json;
using Godot;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Zytter.Core.Data;

namespace Zytter.Client;

/// <summary>
/// 网络 + 音频单例（Autoload）：持有大厅/对局/聊天三条 SignalR 连接、账户会话与 BGM/音效播放。
/// 旧版客户端 5 条 TCP 长连接 + 明文密码序列化；新版 3 条 Hub 连接 + Bearer 令牌。
/// </summary>
public partial class Net : Node
{
    public static Net Instance { get; private set; } = null!;

    /// <summary>官方服务器地址（登录界面默认隐式连接；切换第三方服务器时可手动输入覆盖）。</summary>
    public const string OfficialServerUrl = "https://zytterserver.redbud.fun";

    private string _serverUrl = OfficialServerUrl;

    /// <summary>服务器地址（自动去除首尾空白与末尾斜杠：避免拼出 //hubs/... 被服务器/反代返回 404）。</summary>
    public string ServerUrl
    {
        get => _serverUrl;
        set => _serverUrl = NormalizeServerUrl(value);
    }

    /// <summary>规范化服务器地址（去空白、去末尾所有斜杠）。</summary>
    public static string NormalizeServerUrl(string? url)
    {
        string s = (url ?? "").Trim();
        while (s.EndsWith('/'))
            s = s[..^1];
        return s;
    }

    /// <summary>是否为官方服务器地址（忽略大小写与末尾斜杠）。</summary>
    public static bool IsOfficialServerUrl(string? url) =>
        string.Equals(NormalizeServerUrl(url), OfficialServerUrl, StringComparison.OrdinalIgnoreCase);

    public string Token { get; set; } = "";
    public string Username { get; set; } = "";

    public IGameHub? Lobby { get; private set; }
    public IGameHub? Battle { get; private set; }
    public IGameHub? Chat { get; private set; }

    /// <summary>离线模式：不连接服务器，单人练习由 <see cref="OfflineHost"/> 在进程内驱动。</summary>
    public bool IsOffline { get; private set; }

    private OfflineHost _offline = null!;

    /// <summary>匹配成功后的对局信息。</summary>
    public Guid RoomId { get; set; }

    public string Side { get; set; } = "A";

    /// <summary>本方出战英雄名单（由 B/P 禁选结果决定）。</summary>
    public int[] Roster { get; set; } = { 1, 2, 3 };

    /// <summary>机器人模式：--bot 命令行参数启用（无头自动对战测试用）。</summary>
    public bool IsBot { get; set; }

    /// <summary>BGM/音效开关：--nobgm（或原版 -bgmoff）参数关闭；无头机器人模式自动关闭。</summary>
    public bool BgmEnabled { get; set; } = true;

    private bool _connectionLostHandled;
    private string _loginNotice = "";

    /// <summary>取走并清空「连接断开」提示（登录界面显示用）。</summary>
    public string ConsumeLoginNotice()
    {
        string message = _loginNotice;
        _loginNotice = "";
        return message;
    }

    // ==================== 音频（复刻原版 BGM.java 播放逻辑） ====================

    private AudioStreamPlayer _bgm = null!;
    private readonly AudioStreamPlayer[] _sfx = new AudioStreamPlayer[4];
    private int _sfxIndex;

    /// <summary>BGM 模式：lobby=main1↔main2 轮换 / draft=heroselect 循环 / battle=fight1~3 随机轮换 / 其他=单曲循环。</summary>
    private string _bgmMode = "";
    private string? _pendingLoopMode; // 待切曲目：当前 BGM 播完后再切换（不中途掐歌）
    private bool _mainTrackToggle;
    private int _fightTrack; // 0=fight1 1=fight2 2=fight3
    private readonly List<int> _fightQueue = new(); // 本组剩余待播战斗曲目（整组洗牌后依次播完）
    private bool _fightHasPlayed; // 是否已播过战斗曲（用于跨组排除上一首）

    public override void _Ready()
    {
        Instance = this;

        // 读取玩家设置（窗口模式/分辨率/音量）并确保 Music/Sfx 音频总线存在
        GameSettings.Initialize();

        // 离线单人练习宿主（常驻，仅在离线模式下启用固定节拍驱动）
        _offline = new OfflineHost { Name = "OfflineHost" };
        AddChild(_offline);

        // 命令行参数：--nobgm / -bgmoff 关闭音频；--bot 进入无头机器人模式
        var args = OS.GetCmdlineUserArgs();
        BgmEnabled = !args.Contains("--nobgm") && !args.Contains("-bgmoff") && !args.Contains("--bot");

        _bgm = new AudioStreamPlayer { Bus = GameSettings.MusicBus };
        AddChild(_bgm);
        _bgm.Finished += OnBgmFinished;
        for (int i = 0; i < _sfx.Length; i++)
        {
            _sfx[i] = new AudioStreamPlayer { Bus = GameSettings.SfxBus };
            AddChild(_sfx[i]);
        }

        LoadSession();

        // 开发/自动化测试：--server=http://127.0.0.1:17717 覆盖默认官方服务器或已保存地址
        string? serverArg = args.FirstOrDefault(a => a.StartsWith("--server=", StringComparison.Ordinal));
        if (serverArg is not null)
            ServerUrl = serverArg["--server=".Length..];
    }

    // ==================== 会话持久化（记住登录状态） ====================

    private const string SessionPath = "user://session.json";

    private void LoadSession()
    {
        try
        {
            if (!Godot.FileAccess.FileExists(SessionPath)) return;
            using var file = Godot.FileAccess.Open(SessionPath, Godot.FileAccess.ModeFlags.Read);
            var json = Json.ParseString(file.GetAsText()).AsGodotDictionary();
            ServerUrl = json.ContainsKey("serverUrl") ? (string)json["serverUrl"] : ServerUrl;
            Token = json.ContainsKey("token") ? (string)json["token"] : "";
            Username = json.ContainsKey("username") ? (string)json["username"] : "";
        }
        catch (Exception ex)
        {
            GD.PrintErr($"读取会话失败：{ex.Message}");
        }
    }

    /// <summary>登录/注册成功后保存会话（游戏结束回主界面不掉登录，重启进程也能恢复）。</summary>
    public void SaveSession()
    {
        try
        {
            var dict = new Godot.Collections.Dictionary
            {
                ["serverUrl"] = ServerUrl,
                ["token"] = Token,
                ["username"] = Username,
            };
            using var file = Godot.FileAccess.Open(SessionPath, Godot.FileAccess.ModeFlags.Write);
            file.StoreString(Json.Stringify(dict));
        }
        catch (Exception ex)
        {
            GD.PrintErr($"保存会话失败：{ex.Message}");
        }
    }

    private static AudioStream? LoadAudio(string file)
    {
        var path = $"res://assets/bgm/{file}";
        return ResourceLoader.Exists(path) ? GD.Load<AudioStream>(path) : null;
    }

    private void PlayBgmFile(string file)
    {
        if (!BgmEnabled) return;
        var stream = LoadAudio($"{file}.mp3");
        if (stream is null) return;
        _bgm.Stream = stream;
        _bgm.Play();
    }

    /// <summary>大厅 BGM：main1 → main2 → main1 循环（原版 playerlist 0/1 互切）。
    /// 幂等：若当前已在循环播放大厅 BGM，则不再从头重播（避免从其它界面返回主菜单时重播）。</summary>
    public void PlayLobbyBgm()
    {
        _pendingLoopMode = null;
        if (_bgmMode == "lobby" && _bgm.Playing) return;
        _bgmMode = "lobby";
        _mainTrackToggle = false;
        PlayBgmFile("main1");
    }

    /// <summary>禁选 BGM：heroselect 单曲循环（原版 setBGM(2)）。</summary>
    public void PlayDraftBgm()
    {
        _pendingLoopMode = null;
        _bgmMode = "draft";
        PlayBgmFile("heroselect");
    }

    /// <summary>战斗 BGM：一组 fight1/2/3 随机排列依次播完（组内不重复），整组放完后再洗牌下一组。</summary>
    public void PlayBattleBgm()
    {
        _pendingLoopMode = null;
        _bgmMode = "battle";
        _fightQueue.Clear();
        _fightHasPlayed = false;
        PlayNextFightTrack();
    }

    /// <summary>
    /// 播放下一首战斗曲。一组 = fight1/2/3 的随机完整排列（组内每曲恰好播一次）；
    /// 一组播完后重新洗牌，且新组首曲不与刚放完的曲目相同（跨组也不连播同一首）。
    /// </summary>
    private void PlayNextFightTrack()
    {
        if (_fightQueue.Count == 0)
        {
            var pool = new List<int> { 0, 1, 2 };
            for (int i = pool.Count - 1; i > 0; i--)
            {
                int j = GD.RandRange(0, i);
                (pool[i], pool[j]) = (pool[j], pool[i]);
            }
            if (_fightHasPlayed && pool[0] == _fightTrack)
                (pool[0], pool[1]) = (pool[1], pool[0]);
            _fightQueue.AddRange(pool);
        }
        _fightTrack = _fightQueue[0];
        _fightQueue.RemoveAt(0);
        _fightHasPlayed = true;
        PlayBgmFile(FightFileName(_fightTrack));
    }

    /// <summary>
    /// 单曲循环 BGM（lastbattle/lastonehero/willwin/win/lose）。
    /// 复刻原版 BGM.setBGM 语义：只登记目标曲目；若当前 BGM 正在播放，必须等当前曲目
    /// 播完才在 OnBgmFinished 中切换，击杀/条件判定不得中途掐断歌曲。
    /// </summary>
    public void PlayLoopBgm(string name)
    {
        if (!BgmEnabled || !_bgm.Playing)
        {
            _bgmMode = name;
            _pendingLoopMode = null;
            PlayBgmFile(name);
            return;
        }
        _pendingLoopMode = name;
    }

    private static string FightFileName(int track) => track switch
    {
        0 => "fight1",
        1 => "fight2",
        _ => "fight3",
    };

    private void OnBgmFinished()
    {
        if (!BgmEnabled) return;
        // 当前曲目自然播放结束：若期间有新的循环曲目请求（击杀条件/胜负），此时才切换
        if (_pendingLoopMode is not null)
        {
            _bgmMode = _pendingLoopMode;
            _pendingLoopMode = null;
            PlayBgmFile(_bgmMode);
            return;
        }
        switch (_bgmMode)
        {
            case "lobby":
                // main1 → main2 → main1 循环
                _mainTrackToggle = !_mainTrackToggle;
                PlayBgmFile(_mainTrackToggle ? "main2" : "main1");
                break;

            case "battle":
                // 按开局洗好的整组随机序列播下一首，一整组（fight1/2/3 各一次）放完才重新随机
                PlayNextFightTrack();
                break;

            default:
                // 单曲循环（heroselect/lastbattle/lastonehero/willwin/win/lose）
                PlayBgmFile(_bgmMode);
                break;
        }
    }

    public void StopBgm() => _bgm.Stop();

    /// <summary>播放一次性音效（atk/magic/dead/kill/win/lose/gamematchisready/startmatch）。</summary>
    public void PlaySfx(string name)
    {
        if (!BgmEnabled) return;
        var stream = LoadAudio($"{name}.mp3");
        if (stream is null) return;
        var player = _sfx[_sfxIndex];
        _sfxIndex = (_sfxIndex + 1) % _sfx.Length;
        player.Stream = stream;
        player.Play();
    }

    // ==================== 连接 ====================

    public static HubConnection BuildConnection(string serverUrl, string hub)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl($"{NormalizeServerUrl(serverUrl)}/hubs/{hub}", options => options.Transports = HttpTransportType.WebSockets)
            .WithKeepAliveInterval(TimeSpan.FromSeconds(5))
            .WithServerTimeout(TimeSpan.FromSeconds(15))
            .AddJsonProtocol(options =>
                options.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase)
            .Build();
        connection.HandshakeTimeout = TimeSpan.FromSeconds(10);
        return connection;
    }

    /// <summary>连接异常（服务器关闭/网络断开/握手超时）判断；业务规则拒绝属于 HubException 不算。</summary>
    public static bool IsConnectivityError(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is Microsoft.AspNetCore.SignalR.HubException) return false;
            if (e is System.Net.Http.HttpRequestException
                or System.Net.Sockets.SocketException
                or System.Net.WebSockets.WebSocketException
                or TimeoutException
                or System.IO.IOException
                or InvalidOperationException)
                return true;
        }
        return false;
    }

    /// <summary>主动上报连接丢失（如加入对局/匹配时服务器已关闭），统一退回登录界面。</summary>
    public void NotifyServerLost(string? message = null)
    {
        if (!string.IsNullOrEmpty(message))
            _loginNotice = message;
        CallDeferred(nameof(OnServerDisconnected), "client");
    }

    private Task OnHubClosed(string hubName, IGameHub connection, Exception? exception)
    {
        if (IsOffline) return Task.CompletedTask; // 离线模式下释放旧在线连接不应触发回登录
        // 只处理当前生效的连接：已被替换/主动重连释放的旧连接延迟触发 Closed 时直接忽略
        bool isCurrent = hubName switch
        {
            "大厅" => ReferenceEquals(Lobby, connection),
            "对局" => ReferenceEquals(Battle, connection),
            "聊天" => ReferenceEquals(Chat, connection),
            _ => false,
        };
        if (!isCurrent) return Task.CompletedTask;
        GD.PrintErr($"{hubName}连接断开：{exception?.Message}");
        CallDeferred(nameof(OnHubConnectionLost), hubName);
        return Task.CompletedTask;
    }

    /// <summary>连接意外断开：对局/禁选界面留在原界面进入重连（托管继续），其它界面回登录页。</summary>
    private void OnHubConnectionLost(string hubName)
    {
        if (IsOffline || _connectionLostHandled) return;
        var scene = GetTree().CurrentScene;
        if (scene is Battle battle)
        {
            battle.OnHubConnectionLost(hubName);
            return;
        }
        if (scene is Draft draft)
        {
            draft.OnHubConnectionLost(hubName);
            return;
        }
        OnServerDisconnected(hubName);
    }

    /// <summary>
    /// 对局/禁选重连：丢弃旧连接并重新建立大厅、对局、聊天三条连接。
    /// 调用方需在新连接上重新注册事件处理器（旧连接上的处理器已随连接释放）。
    /// </summary>
    public async Task ReconnectGameAsync()
    {
        if (IsOffline) return;
        var lobby = Lobby;
        var battle = Battle;
        var chat = Chat;
        Lobby = null;
        Battle = null;
        Chat = null;
        await DisposeQuietlyAsync(lobby);
        await DisposeQuietlyAsync(battle);
        await DisposeQuietlyAsync(chat);
        _connectionLostHandled = false;
        await EnsureLobbyAsync();
        await EnsureBattleAsync();
        await EnsureChatAsync();
    }

    /// <summary>服务器掉线：清除失效会话并退回登录界面（多 Hub 同时关闭只处理一次）。</summary>
    private void OnServerDisconnected(string source)
    {
        if (IsOffline) return;
        if (_connectionLostHandled) return;
        var tree = GetTree();
        if (tree.CurrentScene is Login)
            return;
        _connectionLostHandled = true;
        Token = "";
        Username = "";
        SaveSession();
        Lobby = null;
        Battle = null;
        Chat = null;
        if (string.IsNullOrEmpty(_loginNotice))
            _loginNotice = "与服务器的连接已断开，请重新登录。";
        tree.ChangeSceneToFile("res://scenes/Login.tscn");
    }

    /// <summary>
    /// 建立并启动一个 Hub 连接：仅在连接已处于 Connected 时复用；
    /// 启动失败（服务器不可达/地址错误/超时）时必须释放并清空引用，否则残留的未连接对象
    /// 会让后续点击直接抛 "InvokeCoreAsync cannot be called if the connection is not active"。
    /// </summary>
    private async Task<IGameHub> OpenConnectionAsync(IGameHub? existing, string serverUrl, string hub, string hubName)
    {
        if (existing is not null && existing.State == HubConnectionState.Connected)
            return existing;
        if (existing is not null)
        {
            try { await existing.DisposeAsync(); }
            catch { /* 旧连接已失效，忽略释放异常 */ }
        }
        var connection = new SignalRGameHub(BuildConnection(serverUrl, hub));
        connection.Closed += ex => OnHubClosed(hubName, connection, ex);
        try
        {
            await connection.StartAsync();
            return connection;
        }
        catch
        {
            try { await connection.DisposeAsync(); }
            catch { /* 忽略 */ }
            throw;
        }
    }

    // ==================== 离线模式 ====================

    /// <summary>进入离线模式：不连接服务器，主界面仅开放本地图鉴与单人练习。</summary>
    public void EnterOfflineMode()
    {
        if (IsOffline) return;
        // 先置位离线标记：随后释放可能存在的在线连接时，Closed 回调会被忽略
        IsOffline = true;
        var lobby = Lobby;
        var battle = Battle;
        var chat = Chat;
        Lobby = null;
        Battle = null;
        Chat = null;
        _ = DisposeQuietlyAsync(lobby);
        _ = DisposeQuietlyAsync(battle);
        _ = DisposeQuietlyAsync(chat);
        Token = "";
        Username = "离线玩家";
        RoomId = Guid.Empty;
        Side = "A";
        _connectionLostHandled = false;
        _offline.Reset();
    }

    /// <summary>退出离线模式回到登录界面（不主动改写磁盘上的在线会话文件）。</summary>
    public void ExitOfflineMode()
    {
        if (!IsOffline) return;
        IsOffline = false;
        _offline.Reset();
        Lobby = null;
        Battle = null;
        Chat = null;
        Token = "";
        Username = "";
        RoomId = Guid.Empty;
        Side = "A";
    }

    /// <summary>开始离线单人练习（本地禁选 + 本地权威战斗 + AI 对手），返回房间信息供界面跳转。</summary>
    public MatchFoundDto StartOfflinePractice()
    {
        if (!IsOffline) EnterOfflineMode();
        var found = _offline.StartPractice();
        RoomId = found.RoomId;
        Side = found.Side;
        return found;
    }

    private static async Task DisposeQuietlyAsync(IGameHub? hub)
    {
        if (hub is null) return;
        try { await hub.DisposeAsync(); }
        catch { /* 忽略 */ }
    }

    public async Task EnsureLobbyAsync()
    {
        if (IsOffline)
        {
            Lobby = _offline.LobbyHub;
            _connectionLostHandled = false;
            return;
        }
        Lobby = await OpenConnectionAsync(Lobby, ServerUrl, "lobby", "大厅");
        _connectionLostHandled = false;
    }

    public async Task EnsureBattleAsync()
    {
        if (IsOffline)
        {
            Battle = _offline.BattleHub;
            return;
        }
        Battle = await OpenConnectionAsync(Battle, ServerUrl, "battle", "对局");
    }

    public async Task EnsureChatAsync()
    {
        if (IsOffline)
        {
            Chat = _offline.ChatHub;
            return;
        }
        Chat = await OpenConnectionAsync(Chat, ServerUrl, "chat", "聊天");
    }

    // ==================== 静态资源工具 ====================

    /// <summary>英雄头像（大图）路径。</summary>
    public static string HeroPortrait(int heroId)
    {
        var catalog = GameDataCatalog.LoadDefault();
        return $"res://assets/heroes/{catalog.GetHero(heroId).Ename}.jpg";
    }

    /// <summary>禁选小头像路径。</summary>
    public static string HeroSelect(int heroId)
    {
        var catalog = GameDataCatalog.LoadDefault();
        return $"res://assets/selects/{catalog.GetHero(heroId).Ename}.jpg";
    }

    /// <summary>技能图标路径（无该技能返回空串）。</summary>
    public static string SkillIcon(int heroId, SkillSlot slot)
    {
        var catalog = GameDataCatalog.LoadDefault();
        var hero = catalog.GetHero(heroId);
        var skill = catalog.GetSkill(hero, slot);
        if (skill is null) return "";
        string file = slot.ToString().ToLower();
        return $"res://assets/skills/{hero.Ename}/{file}.png";
    }

    /// <summary>
    /// 道具图标路径（原版 Store.java 的图标映射，按物品 ID）。
    /// 二阶红月神杖（27）复用红月神杖图标。
    /// </summary>
    public static string ItemIcon(int itemId)
    {
        var file = itemId switch
        {
            1 => "ys",       // 回合延时
            2 => "hp1",      // 回复药
            3 => "hp2",      // 中回复药
            4 => "hp3",      // 大回复药
            5 => "fs1",      // 复苏胶囊
            6 => "fs2",      // 高级复苏胶囊
            7 => "mp1",      // 魔力填充剂I
            8 => "mp2",      // 魔力填充剂II
            9 => "mp3",      // 魔力填充剂III
            10 => "xdl",     // 行动力胶囊
            11 => "skys",    // 双抗药贴
            12 => "qhys",    // 强化药水
            13 => "zysz",    // 紫月神杖
            14 => "hysz",    // 红月神杖
            15 => "zzqy",    // 长剑-朝醉青烟
            16 => "sofa",    // 鹰角弓
            17 => "lszbs",   // 狩猎者匕首
            18 => "xinye",   // 新叶传教者手札
            19 => "pjzm",    // 破军之矛
            20 => "wdln",    // 维多利娜长袍
            21 => "sydp",    // 圣月斗篷
            22 => "jrzzd",   // 坚韧者之盾
            23 => "shzj",    // 守护之戒
            24 => "txj",     // 耐久光环
            25 => "hh",      // 学生会的会徽
            26 => "yyzs",    // 夜宴之声
            27 => "hysz",    // 二阶红月神杖（复用红月图标）
            _ => "",
        };
        if (file.Length == 0) return "";
        string path = $"res://assets/items/{file}.jpg";
        return ResourceLoader.Exists(path) ? path : "";
    }

    /// <summary>Buff 图标路径（按 buff id 映射原版图标；无匹配返回空串）。</summary>
    public static string BuffIcon(string buffId)
    {
        var file = buffId switch
        {
            "liberation" or "cloud_top" or "anthem_atk" or "rift_atk" or "power_potion" => "atkup.png",
            "exploitation" => "defdown.png",
            "star_fall" => "mdfdown.png",
            "slaughter_wind" or "ap_capsule" => "speedup.png",
            "flash_plus_mdf" or "tide_choice_mdf" or "resist_patch_mdf" => "mdfup.png",
            "tide_choice_def" or "resist_patch_def" or "anthem_def" => "defup.png",
            "first_move" => "appup.png",
            "mp_filler_iii" => "hpadd.png",
            "revival" => "magicimmunity.png",
            "wind_barrier_stun" or "ice_cross" => "allunable.png",
            "wind_barrier_lim" => "limited.png",
            "round_square" or "rift" => "atkunable.png",
            "love_flower_enemy" => "magicunable.png",
            "flash" or "flash_plus" => "evade.png",
            "heart_realm" => "hpadd.png",
            "oracle" => "limited.png",
            _ => "",
        };
        if (file.Length == 0) return "";
        string path = $"res://assets/buffs/{file}";
        return ResourceLoader.Exists(path) ? path : "";
    }
}
