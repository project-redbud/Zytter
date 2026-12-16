using Godot;
using Zytter.Core.Data;

namespace Zytter.Client;

/// <summary>
/// 复刻原版 BalanceGame / Records 的「对阵面板」：
/// 顶部 玩家1 vs 玩家2，两侧 PICK×3 + BAN×2 英雄头像，中间 击杀 / 死亡 / 平均伤害 / Rating / Elo(+/-) 对比表。
/// 结算窗与历史战绩窗共用。
/// </summary>
public static class MatchView
{
    private static readonly Color Warm = new(0.914f, 0.588f, 0.478f, 1f);
    private static readonly Color Cool = new(0.941f, 0.502f, 0.502f, 1f);
    private static readonly Color Teal = new(0.373f, 0.62f, 0.627f, 1f);
    private static readonly Color Ink = new(0.32f, 0.22f, 0.3f, 1f);

    public static Control Build(MatchRecordDto r)
    {
        var root = new HBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        root.AddThemeConstantOverride("separation", 12);

        var leftPanel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        root.AddChild(leftPanel);
        var leftBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        leftBox.AddThemeConstantOverride("separation", 10);
        leftPanel.AddChild(leftBox);

        // 顶部：玩家1 VS 玩家2
        var namesRow = new HBoxContainer();
        namesRow.AddChild(MakeNameLabel(r.P1Name, Warm));
        var vs = MakeLabel("VS.", Teal, 28);
        vs.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        vs.HorizontalAlignment = HorizontalAlignment.Center;
        namesRow.AddChild(vs);
        namesRow.AddChild(MakeNameLabel(r.P2Name, Cool));
        leftBox.AddChild(namesRow);

        // 主体：左玩家侧 | 中央数据表 | 右玩家侧
        var body = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 10);
        leftBox.AddChild(body);
        body.AddChild(MakeSidePanel(r.P1Picks, r.P1Bans, Warm));
        body.AddChild(MakeStatsTable(r));
        body.AddChild(MakeSidePanel(r.P2Picks, r.P2Bans, Cool));

        return root;
    }

    private static Label MakeNameLabel(string name, Color color)
    {
        var label = MakeLabel(name, color, 26);
        label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.AutowrapMode = TextServer.AutowrapMode.Arbitrary;
        return label;
    }

    private static Label MakeLabel(string text, Color color, int fontSize)
    {
        var label = new Label { Text = text };
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeFontSizeOverride("font_size", fontSize);
        return label;
    }

    private static Control MakeSidePanel(int[] picks, int[] bans, Color accent)
    {
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(216, 0) };
        box.AddThemeConstantOverride("separation", 4);

        var pickTitle = MakeLabel("P I C K", accent, 16);
        pickTitle.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(pickTitle);
        box.AddChild(MakeIconRow(picks, 3, 58));

        var banTitle = MakeLabel("B A N", accent, 16);
        banTitle.HorizontalAlignment = HorizontalAlignment.Center;
        box.AddChild(banTitle);
        box.AddChild(MakeIconRow(bans, 2, 52));
        return box;
    }

    private static HBoxContainer MakeIconRow(int[] heroIds, int count, int size)
    {
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 6);
        for (int i = 0; i < count; i++)
        {
            int heroId = i < heroIds.Length ? heroIds[i] : 0;
            var rect = new TextureRect
            {
                CustomMinimumSize = new Vector2(size, size),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            };
            if (heroId > 0)
            {
                string path = Net.HeroPortrait(heroId);
                if (ResourceLoader.Exists(path))
                    rect.Texture = GD.Load<Texture2D>(path);
            }
            else
            {
                var empty = MakeLabel("—", new Color(0.7f, 0.62f, 0.68f, 1f), 18);
                empty.HorizontalAlignment = HorizontalAlignment.Center;
                empty.VerticalAlignment = VerticalAlignment.Center;
                empty.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                empty.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
                var holder = new PanelContainer { CustomMinimumSize = new Vector2(size, size) };
                holder.AddChild(empty);
                row.AddChild(holder);
                continue;
            }
            row.AddChild(rect);
        }
        return row;
    }

    private static Control MakeStatsTable(MatchRecordDto r)
    {
        var box = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        };
        box.AddThemeConstantOverride("separation", 8);

        string eloA = r.P1Placements > 0 ? "定级赛" : MatchRecordsApi.Signed(r.P1EloDelta);
        string eloB = r.P2Placements > 0 ? "定级赛" : MatchRecordsApi.Signed(r.P2EloDelta);

        AddStatRow(box, "击杀", r.P1Kills.ToString(), r.P2Kills.ToString());
        AddStatRow(box, "死亡", r.P1Deaths.ToString(), r.P2Deaths.ToString());
        AddStatRow(box, "平均伤害", MatchRecordsApi.Fmt(r.P1Adr), MatchRecordsApi.Fmt(r.P2Adr));
        AddStatRow(box, "Rating", MatchRecordsApi.Fmt(r.P1Rating), MatchRecordsApi.Fmt(r.P2Rating));
        AddStatRow(box, "Elo(+/-)", eloA, eloB);
        return box;
    }

    private static void AddStatRow(VBoxContainer box, string title, string left, string right)
    {
        var row = new HBoxContainer();
        var l = MakeLabel(left, Teal, 18);
        l.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        l.HorizontalAlignment = HorizontalAlignment.Right;
        var c = MakeLabel(title, Ink, 16);
        c.CustomMinimumSize = new Vector2(104, 0);
        c.HorizontalAlignment = HorizontalAlignment.Center;
        var rr = MakeLabel(right, Teal, 18);
        rr.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        rr.HorizontalAlignment = HorizontalAlignment.Left;
        row.AddChild(l);
        row.AddChild(c);
        row.AddChild(rr);
        box.AddChild(row);
    }
}
