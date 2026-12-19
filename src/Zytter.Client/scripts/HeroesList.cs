using Godot;
using System.Net.Http.Json;
using Zytter.Core.Data;

namespace Zytter.Client;

/// <summary>
/// 英雄 &amp; 物品图鉴（复刻原版 HeroesList.java）：
/// 下拉选择英雄 → 立绘 + 属性 + 四技能说明；下拉选择物品 → 图标 + 价格 + 说明。
/// 英雄数据（禁用/选用/胜利次数与比率）来自服务器 /heroes/stats（离线时显示不可用）。
/// </summary>
public partial class HeroesList : Window
{
    private readonly GameDataCatalog _catalog = GameDataCatalog.LoadDefault();

    private OptionButton _heroSelect = null!;
    private OptionButton _itemSelect = null!;
    private TextureRect _heroPortrait = null!;
    private Label _heroName = null!;
    private Label _heroStats = null!;
    private Label _heroRecord = null!;
    private RichTextLabel _heroSkills = null!;
    private TextureRect _itemIcon = null!;
    private Label _itemName = null!;
    private Label _itemMeta = null!;
    private Label _itemDesc = null!;

    private int _currentHeroId = -1;
    private Dictionary<int, HeroStatDto>? _heroStatMap;
    private int _heroStatsMatches;
    private bool _heroStatsLoaded;
    private string? _heroStatsError;

    public override void _Ready()
    {
        _heroSelect = GetNode<OptionButton>("%HeroSelect");
        _itemSelect = GetNode<OptionButton>("%ItemSelect");
        _heroPortrait = GetNode<TextureRect>("%HeroPortrait");
        _heroName = GetNode<Label>("%HeroName");
        _heroStats = GetNode<Label>("%HeroStats");
        _heroRecord = GetNode<Label>("%HeroRecord");
        _heroSkills = GetNode<RichTextLabel>("%HeroSkills");
        _itemIcon = GetNode<TextureRect>("%ItemIcon");
        _itemName = GetNode<Label>("%ItemName");
        _itemMeta = GetNode<Label>("%ItemMeta");
        _itemDesc = GetNode<Label>("%ItemDesc");

        GetNode<Button>("%Close").Pressed += () => EmitSignal(SignalName.CloseRequested);

        // 英雄下拉
        _heroSelect.AddItem("请选择英雄", -1);
        foreach (var hero in _catalog.Heroes.Values.OrderBy(h => h.Id))
            _heroSelect.AddItem(hero.Name, hero.Id);
        _heroSelect.ItemSelected += index => ShowHero((int)_heroSelect.GetItemId((int)index));

        // 物品下拉
        _itemSelect.AddItem("请选择物品", -1);
        foreach (var item in _catalog.Items.Values.OrderBy(i => i.Id))
            _itemSelect.AddItem(item.Name, item.Id);
        _itemSelect.ItemSelected += index => ShowItem((int)_itemSelect.GetItemId((int)index));

        // 英雄统计来自服务器（图鉴立即可用，统计异步加载）
        _ = LoadHeroStatsAsync();
    }

    /// <summary>拉取 /heroes/stats（原版 herorating 的禁用/选用/胜利次数与比率）。</summary>
    private async Task LoadHeroStatsAsync()
    {
        if (Net.Instance.IsOffline)
        {
            _heroStatsError = "离线模式暂无统计";
            UpdateHeroRecord();
            return;
        }
        try
        {
            using var http = new System.Net.Http.HttpClient
            {
                BaseAddress = new Uri(Net.Instance.ServerUrl),
                Timeout = TimeSpan.FromSeconds(5),
            };
            var data = await http.GetFromJsonAsync<HeroStatsDto>("/heroes/stats");
            if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
            if (data is null)
            {
                _heroStatsError = "暂无数据";
            }
            else
            {
                _heroStatsMatches = data.Matches;
                _heroStatMap = data.Heroes.GroupBy(h => h.HeroId).ToDictionary(g => g.Key, g => g.First());
                _heroStatsLoaded = true;
            }
        }
        catch (System.Net.Http.HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            GD.PrintErr($"[heroes] 服务器未提供英雄统计：{ex.Message}");
            if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
            _heroStatsError = "服务器未提供英雄统计";
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[heroes] 读取英雄统计失败：{ex.Message}");
            if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
            _heroStatsError = "无法连接服务器";
        }
        UpdateHeroRecord();
    }

    /// <summary>旧版 HeroesList「英雄数据」面板文案：根据近期 N 场比赛统计禁用/选用/胜利次数及比率。</summary>
    private void UpdateHeroRecord()
    {
        if (_currentHeroId <= 0)
        {
            _heroRecord.Text = "";
            return;
        }
        if (!_heroStatsLoaded)
        {
            _heroRecord.Text = _heroStatsError is not null
                ? $"英雄数据：{_heroStatsError}"
                : "英雄数据：读取中……";
            return;
        }
        if (_heroStatMap is null || !_heroStatMap.TryGetValue(_currentHeroId, out var s))
        {
            _heroRecord.Text = "英雄数据：暂无统计";
            return;
        }
        _heroRecord.Text =
            $"根据近期 {_heroStatsMatches} 场比赛所整理的英雄统计数据\n" +
            $"禁用次数：{s.Ban}（{FormatRate(s.BanRate)}） ｜ 选用次数：{s.Pick}（{FormatRate(s.PickRate)}）\n" +
            $"胜利次数：{s.Win}（{FormatRate(s.WinRate)}）";
    }

    /// <summary>比率 0~1 → 百分比（沿用旧版 #0.# 一位小数、整数不带 .0）。</summary>
    private static string FormatRate(double rate) =>
        (rate * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "%";

    private void ShowHero(int heroId)
    {
        if (heroId <= 0)
        {
            _currentHeroId = -1;
            _heroName.Text = "请选择英雄";
            _heroStats.Text = "";
            _heroRecord.Text = "";
            _heroSkills.Text = "";
            _heroPortrait.Texture = null;
            return;
        }

        _currentHeroId = heroId;
        UpdateHeroRecord();
        var hero = _catalog.GetHero(heroId);

        string portrait = Net.HeroPortrait(heroId);
        _heroPortrait.Texture = ResourceLoader.Exists(portrait) ? GD.Load<Texture2D>(portrait) : null;

        _heroName.Text = $"{hero.Name}（{hero.Ename}）";
        _heroStats.Text = $"生命 {hero.Hp} ｜ 魔法 {hero.Mp}\n" +
                          $"攻击 {hero.Atk} ｜ 护甲 {hero.Def} ｜ 魔抗 {hero.Adf}\n" +
                          $"行动力 {hero.Move} ｜ 每回合回蓝 {hero.Remp}\n" +
                          (hero.Crystal ? "✨ 可激活结晶之力（上场 5 回合或累计 20 魔法伤害）" : "");

        var skills = new System.Text.StringBuilder();
        foreach (var slot in new[] { SkillSlot.Q, SkillSlot.W, SkillSlot.E, SkillSlot.R })
        {
            var skill = _catalog.GetSkill(hero, slot);
            if (skill is null) continue;
            string icon = Net.SkillIcon(heroId, slot);
            string iconText = ResourceLoader.Exists(icon) ? "[img]" + icon + "[/img] " : $"[b]{slot}[/b] ";
            skills.AppendLine(iconText + $"{skill.Name}（{skill.Mp} 蓝）");
            skills.AppendLine($"[color=#b9bcc9]{UiHelpers.Wrap(skill.Describe, 34)}[/color]");
            skills.AppendLine();
        }
        _heroSkills.Text = skills.ToString();
    }

    private void ShowItem(int itemId)
    {
        if (itemId <= 0)
        {
            _itemName.Text = "请选择物品";
            _itemMeta.Text = "";
            _itemDesc.Text = "";
            _itemIcon.Texture = null;
            return;
        }

        var item = _catalog.GetItem(itemId);

        string icon = Net.ItemIcon(itemId);
        _itemIcon.Texture = ResourceLoader.Exists(icon) ? GD.Load<Texture2D>(icon) : null;

        _itemName.Text = item.Name;
        string kind = item.Kind == ItemKind.Consumable ? "消耗品" : "装备";
        _itemMeta.Text = $"{item.Gold} 金币 ｜ {kind}";
        // 不再按固定 30 半角硬换行：交给 Label 按右侧面板实际宽度自动换行，避免右侧留白
        _itemDesc.Text = item.Describe;
    }
}
