#!/usr/bin/env python3
"""从 Zytter.Core/Data/*.json 生成官网静态数据 site/assets/js/data.js。

用法（仓库根目录）：
    python site/tools/gen-data.py
"""
from __future__ import annotations

import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "src" / "Zytter.Core" / "Data"
OUT = ROOT / "site" / "assets" / "js" / "data.js"

# 物品 id -> 图标文件名（与客户端 Net.ItemIcon 保持一致）
ITEM_ICONS = {
    1: "ys", 2: "hp1", 3: "hp2", 4: "hp3", 5: "fs1", 6: "fs2",
    7: "mp1", 8: "mp2", 9: "mp3", 10: "xdl", 11: "skys", 12: "qhys",
    13: "zysz", 14: "hysz", 15: "zzqy", 16: "sofa", 17: "lszbs", 18: "xinye",
    19: "pjzm", 20: "wdln", 21: "sydp", 22: "jrzzd", 23: "shzj", 24: "txj",
    25: "hh", 26: "yyzs", 27: "hysz",
}

# 装备槽位分类（来自游戏内装备定位）
EQUIP_SLOTS = {
    13: "武器", 14: "武器", 15: "武器", 16: "武器", 17: "武器", 18: "武器", 19: "武器",
    20: "防具", 21: "防具", 22: "防具",
    23: "饰品", 24: "饰品", 25: "饰品", 26: "饰品", 27: "武器",
}

SLOTS = ("Q", "W", "E", "R")


def load(name: str):
    return json.loads((DATA / name).read_text(encoding="utf-8"))


def main() -> None:
    heroes_raw = load("heroes.json")
    skills_raw = load("skills.json")
    items_raw = load("items.json")
    buffs_raw = load("buffs.json")

    skills_by_id = {s["id"]: s for s in skills_raw}

    heroes = []
    for h in heroes_raw:
        skills = []
        for slot in SLOTS:
            sid = h.get(slot.lower())
            if sid is None:
                continue
            s = skills_by_id[sid]
            skills.append(
                {
                    "slot": slot,
                    "id": s["id"],
                    "name": s["name"],
                    "mp": s["mp"],
                    "target": s["target"],
                    "describe": s["describe"],
                }
            )
        heroes.append(
            {
                "id": h["id"],
                "name": h["name"],
                "ename": h["ename"],
                "hp": h["hp"],
                "mp": h["mp"],
                "atk": h["atk"],
                "def": h["def"],
                "adf": h["adf"],
                "move": h["move"],
                "remp": h["remp"],
                "crystal": bool(h["crystal"]),
                "portrait": f"assets/img/heroes/{h['ename']}.jpg",
                "skills": skills,
            }
        )

    items = []
    for it in items_raw:
        iid = it["id"]
        items.append(
            {
                "id": iid,
                "name": it["name"],
                "gold": it["gold"],
                "kind": it["kind"],
                "effect": it["effect"],
                "describe": it["describe"],
                "stats": it.get("stats", {}),
                "slot": EQUIP_SLOTS.get(iid, "消耗品" if it["kind"] == "consumable" else "装备"),
                "icon": f"assets/img/items/{ITEM_ICONS[iid]}.jpg",
            }
        )

    buffs = [{"id": b["id"], "name": b["name"], "desc": b["desc"]} for b in buffs_raw]

    payload = {
        "heroes": heroes,
        "items": items,
        "buffs": buffs,
        "meta": {
            "version": "2.0-remake",
            "site": "https://zytter.redbud.fun",
            "seasonTitle": "学园激斗事件簿",
            "seasonName": "启程赛季",
            "seasonHomeTitle": "[S1] 启程赛季",
            "seasonStart": "2026-12-01",
            "seasonEnd": "2027-11-30",
            "seasonDuration": "2026年12月1日至2027年11月30日",
            "generatedFrom": "src/Zytter.Core/Data/*.json",
        },
    }

    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(
        "// 由 site/tools/gen-data.py 自动生成，数据来源：src/Zytter.Core/Data/*.json\n"
        "// 若游戏数据更新，请运行：python site/tools/gen-data.py\n"
        "window.ZYTTER_DATA = "
        + json.dumps(payload, ensure_ascii=False, indent=2)
        + ";\n",
        encoding="utf-8",
    )
    print(f"wrote {OUT.relative_to(ROOT)}: {len(heroes)} heroes, {len(items)} items, {len(buffs)} buffs")


if __name__ == "__main__":
    main()
