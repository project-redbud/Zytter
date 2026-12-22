// 由 site/tools/gen-data.py 自动生成，数据来源：src/Zytter.Core/Data/*.json
// 若游戏数据更新，请运行：python site/tools/gen-data.py
window.ZYTTER_DATA = {
  "heroes": [
    {
      "id": 1,
      "name": "奕阳",
      "ename": "yy",
      "hp": 31,
      "mp": 18,
      "atk": 6,
      "def": 2,
      "adf": 2,
      "move": 4,
      "remp": 3,
      "crystal": true,
      "portrait": "assets/img/heroes/yy.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 1,
          "name": "烈日之箭",
          "mp": 5,
          "target": "enemy",
          "describe": "从0～9中抽取幸运数字。\n若该数字小于或等于对方当前生命值的个位数，那么对对方造成灼烧，每回合造成5点魔法伤害，持续3回合。\n该效果影响的回合数可以叠加。\n【激活结晶之力】100%生效。"
        },
        {
          "slot": "W",
          "id": 2,
          "name": "暗影之刺",
          "mp": 5,
          "target": "enemy",
          "describe": "从0～9中抽取幸运数字。\n若该数字小于或等于你的行动力的个位数，那么对对方造成10点魔法伤害。"
        },
        {
          "slot": "E",
          "id": 3,
          "name": "屠杀之风",
          "mp": 5,
          "target": "self",
          "describe": "从0～9中抽取幸运数字。\n若该数字小于或等于你的当前生命值的个位数，那么使烈日之箭和暗影之刺获得3点魔法伤害加成，并提高你2点行动力，持续4回合。\n该效果影响的回合数可以叠加。\n【激活结晶之力】魔法伤害加成+3。"
        }
      ]
    },
    {
      "id": 2,
      "name": "刘晓释",
      "ename": "lxs",
      "hp": 28,
      "mp": 3,
      "atk": 6,
      "def": 3,
      "adf": 2,
      "move": 6,
      "remp": 1,
      "crystal": false,
      "portrait": "assets/img/heroes/lxs.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 4,
          "name": "界限突破",
          "mp": 2,
          "target": "self",
          "describe": "永久提升1点魔法上限和魔法回复，魔法值立即回复1点。"
        },
        {
          "slot": "W",
          "id": 5,
          "name": "解放真名",
          "mp": 3,
          "target": "self",
          "describe": "消耗等同于最大魔法值的魔法值，提升2点攻击力和1点护甲，持续10回合，效果可叠加。"
        },
        {
          "slot": "E",
          "id": 6,
          "name": "魔王怒",
          "mp": 4,
          "target": "enemy",
          "describe": "10%几率秒杀对方，秒杀成功后立即回复全部魔法值，秒杀概率重置为10%。\n每使用一次魔王怒都将增加5%秒杀概率。"
        }
      ]
    },
    {
      "id": 3,
      "name": "杨圣诺",
      "ename": "ysn",
      "hp": 34,
      "mp": 12,
      "atk": 7,
      "def": 2,
      "adf": 1,
      "move": 7,
      "remp": 2,
      "crystal": false,
      "portrait": "assets/img/heroes/ysn.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 7,
          "name": "新星冲刺",
          "mp": 5,
          "target": "enemy",
          "describe": "对对方造成7点魔法伤害，下个回合偷取对方至多3点物理护甲。"
        },
        {
          "slot": "W",
          "id": 8,
          "name": "星辰陨落",
          "mp": 5,
          "target": "enemy",
          "describe": "减少对方2点魔法防御持续2回合，你获得一次使用Q技能的机会。\n该效果影响的回合数可叠加。"
        }
      ]
    },
    {
      "id": 4,
      "name": "罗天杰",
      "ename": "ltj",
      "hp": 33,
      "mp": 5,
      "atk": 5,
      "def": 1,
      "adf": 3,
      "move": 6,
      "remp": 1,
      "crystal": false,
      "portrait": "assets/img/heroes/ltj.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 12,
          "name": "暴怒",
          "mp": 3,
          "target": "enemy",
          "describe": "该回合增加4点攻击力并对对方进行一次普攻。"
        },
        {
          "slot": "W",
          "id": 13,
          "name": "闪现",
          "mp": 2,
          "target": "self",
          "describe": "增加60%闪避普通攻击（在伤害结算前，闪避该攻击）的概率，持续3回合。该效果不叠加。"
        },
        {
          "slot": "E",
          "id": 14,
          "name": "断骨剑",
          "mp": 5,
          "target": "enemy",
          "describe": "以损失7点生命值为代价，造成对方（3*你的普攻伤害）点物理伤害，\n但至少为对方保留2点生命值。（该技能在回合数为2及以上时才能使用）"
        }
      ]
    },
    {
      "id": 5,
      "name": "张枫",
      "ename": "zf",
      "hp": 29,
      "mp": 15,
      "atk": 8,
      "def": 3,
      "adf": 0,
      "move": 4,
      "remp": 2,
      "crystal": false,
      "portrait": "assets/img/heroes/zf.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 9,
          "name": "一秒十三刀",
          "mp": 10,
          "target": "enemy",
          "describe": "对对方造成攻击力等值的魔法伤害。"
        },
        {
          "slot": "W",
          "id": 10,
          "name": "风之结界",
          "mp": 10,
          "target": "enemy",
          "describe": "造成对方下一回合【完全行动不能】，同时有70%几率使对方在【完全行动不能】后的下一个回合【行动受限】。\n如果该技能造成对方【行动受限】，那么在其【完全行动不能】的回合将不能再继续使用风之结界。"
        },
        {
          "slot": "E",
          "id": 11,
          "name": "审判之斩",
          "mp": 15,
          "target": "enemy",
          "describe": "对对方造成其已损失生命值80%的魔法伤害。"
        }
      ]
    },
    {
      "id": 6,
      "name": "郈与却",
      "ename": "hyq",
      "hp": 36,
      "mp": 20,
      "atk": 4,
      "def": 1,
      "adf": 2,
      "move": 3,
      "remp": 4,
      "crystal": true,
      "portrait": "assets/img/heroes/hyq.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 15,
          "name": "先入为主",
          "mp": 5,
          "target": "self",
          "describe": "提高30%魔法穿透，持续3回合。该效果影响的回合数可叠加。\n【激活结晶之力】魔法穿透变为伤害增强。"
        },
        {
          "slot": "W",
          "id": 16,
          "name": "强力剥削",
          "mp": 5,
          "target": "enemy",
          "describe": "剥夺对方4点物理护甲，持续3回合。影响的回合数可叠加。"
        },
        {
          "slot": "E",
          "id": 17,
          "name": "星月奇迹",
          "mp": 8,
          "target": "enemy",
          "describe": "对对方造成8点魔法伤害。\n【激活结晶之力】无视行动力且+6点魔法伤害（+2点魔法消耗）。"
        },
        {
          "slot": "R",
          "id": 18,
          "name": "云霄之巅",
          "mp": 10,
          "target": "enemy",
          "describe": "无视行动力对对方造成10点魔法伤害，下2回合你提升4点攻击力。\n【激活结晶之力】下2回合额外+2点攻击力和行动力（+2点魔法消耗）。"
        }
      ]
    },
    {
      "id": 7,
      "name": "谢悠涵",
      "ename": "xyh",
      "hp": 26,
      "mp": 18,
      "atk": 4,
      "def": 1,
      "adf": 4,
      "move": 1,
      "remp": 3,
      "crystal": false,
      "portrait": "assets/img/heroes/xyh.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 19,
          "name": "洁净之灵",
          "mp": 0,
          "target": "special",
          "describe": "被动：受到伤害时，洁净点+1，最多获得8点洁净点。\n主动使用分两种情况，并消耗等同于洁净点的魔法值。该技能无视行动力。\n单数回合：抛掉所有洁净点，在该回合结束时将获得洁净点+4的生命回复。\n双数回合：抛掉所有洁净点，对对方造成等同于洁净点的真实伤害。"
        },
        {
          "slot": "W",
          "id": 20,
          "name": "天圆地方",
          "mp": 10,
          "target": "enemy",
          "describe": "使对方受到10点魔法伤害，并使对方下个回合【战斗不能】。"
        },
        {
          "slot": "E",
          "id": 21,
          "name": "时光沙漏",
          "mp": 15,
          "target": "self",
          "describe": "在下3个回合内免疫所有伤害（除了魔王怒），并且在时光沙漏结束时将这些伤害的160%以魔法伤害的形式回敬给对方。\n一旦你遭受【战斗】、【行动】类控制，时光沙漏立即结束，且160%的比例降低至80%。\n该技能效果生效时无法再次使用。（该技能在回合数为3及以上时才能使用）"
        }
      ]
    },
    {
      "id": 8,
      "name": "张可汐",
      "ename": "zkx",
      "hp": 27,
      "mp": 14,
      "atk": 3,
      "def": 2,
      "adf": 0,
      "move": 2,
      "remp": 3,
      "crystal": false,
      "portrait": "assets/img/heroes/zkx.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 22,
          "name": "冰雪十字",
          "mp": 5,
          "target": "enemy",
          "describe": "对对方造成4点魔法伤害，并使对方下个回合【完全行动不能】。\n当张可汐造成2次超过7点的魔法伤害时，冰雪十字的魔法消耗就会+1，最多提高至10点。"
        },
        {
          "slot": "W",
          "id": 23,
          "name": "冰之羽翼",
          "mp": 5,
          "target": "self",
          "describe": "免疫所有物理伤害（在伤害结算时，免疫该伤害），持续3回合。\n当冰之羽翼累计为张可汐免疫20点甚至更高伤害时，羽翼将破碎，免疫效果消失。羽翼破碎或结束时会为张可汐回复积累伤害60%的生命值。\n每次使用此技能时仅叠加持续的回合数。"
        },
        {
          "slot": "E",
          "id": 24,
          "name": "汐之抉择",
          "mp": 8,
          "target": "special",
          "describe": "为冰雪十字和汐之抉择效果二提供永久的2点魔法伤害加成。\n随机触发以下效果（该技能在回合数为3及以上时才能使用）：\n1）下两回合内，提供冰雪十字4点魔法伤害加成；\n2）对方受到8点魔法伤害；\n3）提升4点双抗，持续3回合。"
        }
      ]
    },
    {
      "id": 9,
      "name": "郑心予",
      "ename": "zxy",
      "hp": 29,
      "mp": 20,
      "atk": 3,
      "def": 2,
      "adf": 2,
      "move": 3,
      "remp": 4,
      "crystal": true,
      "portrait": "assets/img/heroes/zxy.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 25,
          "name": "礼赞",
          "mp": 2,
          "target": "self",
          "describe": "下一次造成魔法伤害时将减少对方相当于其最大魔法值42%的魔法值。（仅双数回合可以使用）\n【激活结晶之力】魔法消耗减少2点。"
        },
        {
          "slot": "W",
          "id": 26,
          "name": "流星",
          "mp": 9,
          "target": "enemy",
          "describe": "造成对方12点魔法伤害。（仅单数回合可以使用）\n【激活结晶之力】三选一：\n1）+8点魔法伤害；\n2）去除单数回合使用限制；\n3）魔法消耗减少2点。"
        },
        {
          "slot": "E",
          "id": 27,
          "name": "予恋之花",
          "mp": 2,
          "target": "self",
          "describe": "在受到物理伤害时，该伤害减少80%；同时限制对方仅能使用普攻，持续2回合。该效果影响的回合数可叠加。\n若予恋之花在该回合为你减少了承受伤害，那么回合结束你将无法获得魔法回复。\n【激活结晶之力】魔法消耗减少2点。"
        },
        {
          "slot": "R",
          "id": 28,
          "name": "心源神域",
          "mp": 12,
          "target": "self",
          "describe": "回合开始前，你至多回复与你当前魔法值等值的生命值（保底是当前魔法值的一半），持续2回合。\n该效果影响的回合数可叠加。\n【激活结晶之力】魔法消耗减少2点。"
        }
      ]
    },
    {
      "id": 10,
      "name": "刘珂明",
      "ename": "lm",
      "hp": 30,
      "mp": 7,
      "atk": 7,
      "def": 2,
      "adf": 1,
      "move": 5,
      "remp": 1,
      "crystal": false,
      "portrait": "assets/img/heroes/lm.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 29,
          "name": "剑舞",
          "mp": 6,
          "target": "enemy",
          "describe": "对对方进行2次普攻，第二次普攻造成的伤害减半。"
        },
        {
          "slot": "W",
          "id": 30,
          "name": "月光剑",
          "mp": 6,
          "target": "enemy",
          "describe": "造成对方最大生命值45%的物理伤害，在该回合结束时你无法获得魔法回复。"
        }
      ]
    },
    {
      "id": 11,
      "name": "苏璟静",
      "ename": "sjj",
      "hp": 26,
      "mp": 20,
      "atk": 4,
      "def": 2,
      "adf": 3,
      "move": 6,
      "remp": 3,
      "crystal": true,
      "portrait": "assets/img/heroes/sjj.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 31,
          "name": "闪现+",
          "mp": 8,
          "target": "self",
          "describe": "增加80%闪避普通攻击（在伤害结算前，闪避该攻击）的概率并提升2点魔法防御，持续2回合。\n该技能无视行动力且效果不叠加。\n【激活结晶之力】+1持续回合且回合数允许叠加。"
        },
        {
          "slot": "W",
          "id": 32,
          "name": "裂缝",
          "mp": 8,
          "target": "enemy",
          "describe": "下个回合你提升3点攻击力，并使对方【战斗不能】。该效果不叠加。"
        },
        {
          "slot": "E",
          "id": 33,
          "name": "光炽剑",
          "mp": 8,
          "target": "self",
          "describe": "下一次普通攻击造成伤害时会使得你回复3点生命值并造成额外的6点魔法伤害。不可叠加。\n【激活结晶之力】+3点魔法伤害且+2生命回复。"
        },
        {
          "slot": "R",
          "id": 34,
          "name": "公主号令",
          "mp": 10,
          "target": "self",
          "describe": "召唤3名禁卫军。\n在你受到伤害时，牺牲1名禁卫军来为你抵挡至多4点伤害，剩余部分由你继续承受。\n禁卫军数量可叠加。禁卫军不能抵挡魔王怒的秒杀、紫月神杖和二阶红月神杖的伤害。"
        }
      ]
    },
    {
      "id": 12,
      "name": "维多利娜",
      "ename": "w",
      "hp": 35,
      "mp": 10,
      "atk": 6,
      "def": 1,
      "adf": 2,
      "move": 7,
      "remp": 2,
      "crystal": false,
      "portrait": "assets/img/heroes/w.jpg",
      "skills": [
        {
          "slot": "Q",
          "id": 35,
          "name": "神谕",
          "mp": 5,
          "target": "enemy",
          "describe": "随机指定一个规则。对方在下一回合必须遵守此规则，否则将永久失去1点物理护甲。"
        },
        {
          "slot": "W",
          "id": 36,
          "name": "圣歌",
          "mp": 8,
          "target": "self",
          "describe": "增加3点攻击力和2点护甲，持续3回合。永久提升1点魔法回复。该效果可以叠加。"
        }
      ]
    }
  ],
  "items": [
    {
      "id": 1,
      "name": "回合延时道具",
      "gold": 3,
      "kind": "consumable",
      "effect": "round_extend",
      "describe": "总回合数+5（不放入道具盒，商店回合中即买即用，每局限购1次）。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/ys.jpg"
    },
    {
      "id": 2,
      "name": "回复药",
      "gold": 1,
      "kind": "consumable",
      "effect": "potion_small",
      "describe": "回复2点生命值（不放入道具盒，商店回合中即买即用，每局限购3次）。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/hp1.jpg"
    },
    {
      "id": 3,
      "name": "中回复药",
      "gold": 2,
      "kind": "consumable",
      "effect": "potion_mid",
      "describe": "回复6点生命值和30%魔法值。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/hp2.jpg"
    },
    {
      "id": 4,
      "name": "大回复药",
      "gold": 3,
      "kind": "consumable",
      "effect": "potion_large",
      "describe": "回复11点生命值和60%魔法值。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/hp3.jpg"
    },
    {
      "id": 5,
      "name": "复苏胶囊",
      "gold": 3,
      "kind": "consumable",
      "effect": "revive",
      "describe": "复苏类道具：解除全部不良效果（烈日之箭灼烧、新星冲刺被偷护甲、强力剥削减甲、冰雪十字/天圆地方/裂缝/风之结界控制、予恋之花普攻限制、神谕的规则），并在下一回合内免受【完全行动不能】、【行动受限】、【战斗不能】、【施法不能】、【攻击不能】的控制。回合开始前可用。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/fs1.jpg"
    },
    {
      "id": 6,
      "name": "高级复苏胶囊",
      "gold": 5,
      "kind": "consumable",
      "effect": "revive_plus",
      "describe": "复苏类道具：回复5点生命值并解除全部不良效果（烈日之箭灼烧、新星冲刺被偷护甲、强力剥削减甲、冰雪十字/天圆地方/裂缝/风之结界控制、予恋之花普攻限制、神谕的规则），并在下一回合内免受【完全行动不能】、【行动受限】、【战斗不能】、【施法不能】、【攻击不能】的控制。回合开始前可用。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/fs2.jpg"
    },
    {
      "id": 7,
      "name": "魔力填充剂I",
      "gold": 1,
      "kind": "consumable",
      "effect": "mp_filler_1",
      "describe": "回复7点魔法值。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/mp1.jpg"
    },
    {
      "id": 8,
      "name": "魔力填充剂II",
      "gold": 2,
      "kind": "consumable",
      "effect": "mp_filler_2",
      "describe": "回复全部的魔法值。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/mp2.jpg"
    },
    {
      "id": 9,
      "name": "魔力填充剂III",
      "gold": 4,
      "kind": "consumable",
      "effect": "mp_filler_3",
      "describe": "回复全部的魔法值并在下两回合内增加2点魔法回复。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/mp3.jpg"
    },
    {
      "id": 10,
      "name": "行动力胶囊",
      "gold": 3,
      "kind": "consumable",
      "effect": "ap_capsule",
      "describe": "下2回合内提升4点行动力。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/xdl.jpg"
    },
    {
      "id": 11,
      "name": "双抗药贴",
      "gold": 4,
      "kind": "consumable",
      "effect": "resist_patch",
      "describe": "下2回合内提升4点双抗。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/skys.jpg"
    },
    {
      "id": 12,
      "name": "强化药水",
      "gold": 4,
      "kind": "consumable",
      "effect": "power_potion",
      "describe": "下2回合内增加4点攻击力。",
      "stats": {},
      "slot": "消耗品",
      "icon": "assets/img/items/qhys.jpg"
    },
    {
      "id": 13,
      "name": "紫月神杖",
      "gold": 9,
      "kind": "equipment",
      "effect": "ziyue_staff",
      "describe": "增加2点行动力和2点魔法回复。\n唯一被动：技能伤害附带持续性伤害特效。\n当技能造成伤害时将在该回合和下一回合的结束阶段对对方造成4点魔法伤害，效果可叠加。",
      "stats": {
        "xdl": 2,
        "mpp": 2
      },
      "slot": "武器",
      "icon": "assets/img/items/zysz.jpg"
    },
    {
      "id": 14,
      "name": "红月神杖",
      "gold": 6,
      "kind": "equipment",
      "effect": "hongyue_staff",
      "describe": "增加3点攻击力和1点魔法回复。\n购买两次该物品将其升级为二阶红月神杖。获得唯一被动：每次造成伤害都将附加对方最大生命值14%的魔法伤害。",
      "stats": {
        "atk": 3,
        "mpp": 1
      },
      "slot": "武器",
      "icon": "assets/img/items/hysz.jpg"
    },
    {
      "id": 15,
      "name": "长剑-朝醉青烟",
      "gold": 10,
      "kind": "equipment",
      "effect": "longsword",
      "describe": "增加5点攻击力和30%物理穿透。",
      "stats": {
        "atk": 5,
        "adp": 0.3
      },
      "slot": "武器",
      "icon": "assets/img/items/zzqy.jpg"
    },
    {
      "id": 16,
      "name": "鹰角弓",
      "gold": 4,
      "kind": "equipment",
      "effect": "eagle_bow",
      "describe": "增加42%的普通攻击伤害。",
      "stats": {},
      "slot": "武器",
      "icon": "assets/img/items/sofa.jpg"
    },
    {
      "id": 17,
      "name": "狩猎者匕首",
      "gold": 8,
      "kind": "equipment",
      "effect": "hunter_dagger",
      "describe": "增加4点攻击力和20%物理穿透。",
      "stats": {
        "atk": 4,
        "adp": 0.2
      },
      "slot": "武器",
      "icon": "assets/img/items/lszbs.jpg"
    },
    {
      "id": 18,
      "name": "新叶传教者手札",
      "gold": 8,
      "kind": "equipment",
      "effect": "preacher_notes",
      "describe": "增加40%魔法穿透和3点魔法回复。",
      "stats": {
        "app": 0.4,
        "mpp": 3
      },
      "slot": "武器",
      "icon": "assets/img/items/xinye.jpg"
    },
    {
      "id": 19,
      "name": "破军之矛",
      "gold": 12,
      "kind": "equipment",
      "effect": "pojun_spear",
      "describe": "增加3点攻击力。唯一被动：造成物理伤害时，使对方在回合结束时的魔法回复效果失效。冷却时间2回合。",
      "stats": {
        "atk": 3
      },
      "slot": "武器",
      "icon": "assets/img/items/pjzm.jpg"
    },
    {
      "id": 20,
      "name": "维多利娜长袍",
      "gold": 3,
      "kind": "equipment",
      "effect": "vicky_robe",
      "describe": "增加3点物理护甲。",
      "stats": {
        "def": 3
      },
      "slot": "防具",
      "icon": "assets/img/items/wdln.jpg"
    },
    {
      "id": 21,
      "name": "圣月斗篷",
      "gold": 4,
      "kind": "equipment",
      "effect": "moon_cloak",
      "describe": "增加3点魔法防御。",
      "stats": {
        "adf": 3
      },
      "slot": "防具",
      "icon": "assets/img/items/sydp.jpg"
    },
    {
      "id": 22,
      "name": "坚韧者之盾",
      "gold": 7,
      "kind": "equipment",
      "effect": "tough_shield",
      "describe": "唯一被动：增加25%物理伤害减免。",
      "stats": {},
      "slot": "防具",
      "icon": "assets/img/items/jrzzd.jpg"
    },
    {
      "id": 23,
      "name": "守护之戒",
      "gold": 9,
      "kind": "equipment",
      "effect": "guard_ring",
      "describe": "增加4点生命回复。",
      "stats": {
        "hpp": 4
      },
      "slot": "饰品",
      "icon": "assets/img/items/shzj.jpg"
    },
    {
      "id": 24,
      "name": "耐久光环",
      "gold": 9,
      "kind": "equipment",
      "effect": "endurance_aura",
      "describe": "增加4点魔法回复。",
      "stats": {
        "mpp": 4
      },
      "slot": "饰品",
      "icon": "assets/img/items/txj.jpg"
    },
    {
      "id": 25,
      "name": "学生会的会徽",
      "gold": 6,
      "kind": "equipment",
      "effect": "student_badge",
      "describe": "增加3点行动力。唯一被动：造成魔法伤害时，回复自身该伤害值30%的生命值。",
      "stats": {
        "xdl": 3
      },
      "slot": "饰品",
      "icon": "assets/img/items/hh.jpg"
    },
    {
      "id": 26,
      "name": "夜宴之声",
      "gold": 8,
      "kind": "equipment",
      "effect": "night_banquet",
      "describe": "可抵挡3次【完全行动不能】、【行动受限】和【战斗不能】这3个强控制效果，次数耗尽时该装备将会消失。",
      "stats": {},
      "slot": "饰品",
      "icon": "assets/img/items/yyzs.jpg"
    },
    {
      "id": 27,
      "name": "二阶红月神杖",
      "gold": 12,
      "kind": "equipment",
      "effect": "hongyue_staff_2",
      "describe": "增加3点攻击力和1点魔法回复。唯一被动：每次造成伤害都将附加对方最大生命值14%的魔法伤害。",
      "stats": {
        "atk": 3,
        "mpp": 1
      },
      "slot": "武器",
      "icon": "assets/img/items/hysz.jpg"
    }
  ],
  "buffs": [
    {
      "id": "burn",
      "name": "烈日之箭",
      "desc": "持续受到来自灼烧的魔法伤害。"
    },
    {
      "id": "slaughter_wind",
      "name": "屠杀之风",
      "desc": "为该英雄提供魔法伤害加成和2点行动力。"
    },
    {
      "id": "liberation",
      "name": "解放真名",
      "desc": "每层解放真名都会为该英雄提升2点攻击力和1点护甲。"
    },
    {
      "id": "star_rush_steal",
      "name": "新星冲刺",
      "desc": "该英雄窃取了对方的物理护甲（仅下个回合生效）。"
    },
    {
      "id": "star_rush_stolen",
      "name": "新星冲刺",
      "desc": "该英雄的物理护甲被对方窃取（仅下个回合生效）。"
    },
    {
      "id": "star_fall",
      "name": "星辰陨落",
      "desc": "该英雄的魔法防御减低了2点。"
    },
    {
      "id": "wind_barrier_stun",
      "name": "风之结界",
      "desc": "该英雄完全行动不能。"
    },
    {
      "id": "wind_barrier_lim",
      "name": "风之结界",
      "desc": "该英雄行动受限。"
    },
    {
      "id": "flash",
      "name": "闪现",
      "desc": "该英雄具有60%闪避普通攻击的概率。"
    },
    {
      "id": "flash_plus",
      "name": "闪现+",
      "desc": "该英雄具有80%闪避普通攻击的概率。"
    },
    {
      "id": "flash_plus_mdf",
      "name": "闪现+",
      "desc": "该英雄的魔法防御提升了2点。"
    },
    {
      "id": "first_move",
      "name": "先入为主",
      "desc": "该英雄的魔法穿透或技能伤害提升了。"
    },
    {
      "id": "exploitation",
      "name": "强力剥削",
      "desc": "该英雄的物理护甲降低了4点。"
    },
    {
      "id": "cloud_top",
      "name": "云霄之巅",
      "desc": "该英雄的攻击力提升了4点。"
    },
    {
      "id": "round_square",
      "name": "天圆地方",
      "desc": "该英雄战斗不能。"
    },
    {
      "id": "hourglass",
      "name": "时光沙漏",
      "desc": "该英雄完全免疫任何伤害。"
    },
    {
      "id": "ice_cross",
      "name": "冰雪十字",
      "desc": "该英雄完全行动不能。"
    },
    {
      "id": "ice_wings",
      "name": "冰之羽翼",
      "desc": "该英雄完全免疫物理伤害。"
    },
    {
      "id": "tide_choice",
      "name": "汐之抉择",
      "desc": "每层汐之抉择都会为该英雄提供2点魔法伤害加成。"
    },
    {
      "id": "tide_choice_q",
      "name": "汐之抉择",
      "desc": "汐之抉择的效果一为冰雪十字提供了4点魔法伤害加成。"
    },
    {
      "id": "tide_choice_mdf",
      "name": "汐之抉择",
      "desc": "该英雄的魔法防御提升了4点。"
    },
    {
      "id": "tide_choice_def",
      "name": "汐之抉择",
      "desc": "该英雄的物理护甲提升了4点。"
    },
    {
      "id": "praise",
      "name": "礼赞",
      "desc": "该英雄下一次造成魔法伤害时会减少对方相当于其最大魔法值42%的魔法值。"
    },
    {
      "id": "love_flower_user",
      "name": "予恋之花",
      "desc": "该英雄能够减免其受到的80%物理伤害。"
    },
    {
      "id": "love_flower_enemy",
      "name": "予恋之花",
      "desc": "该英雄施法不能。"
    },
    {
      "id": "heart_realm",
      "name": "心源神域",
      "desc": "该英雄能在回合开始时回复生命值。"
    },
    {
      "id": "rift",
      "name": "裂缝",
      "desc": "该英雄战斗不能。"
    },
    {
      "id": "rift_atk",
      "name": "裂缝",
      "desc": "该英雄的攻击力提升了3点。"
    },
    {
      "id": "light_sword",
      "name": "光炽剑",
      "desc": "该英雄下一次普通攻击造成伤害时会附带魔法伤害。"
    },
    {
      "id": "princess_order",
      "name": "公主号令",
      "desc": "该英雄受到伤害时会有禁卫军为其抵挡至多4点伤害。"
    },
    {
      "id": "oracle",
      "name": "神谕",
      "desc": "该英雄必须遵守神谕，否则就会流失1点物理护甲。"
    },
    {
      "id": "anthem_atk",
      "name": "圣歌",
      "desc": "该英雄的攻击力提升了3点。"
    },
    {
      "id": "anthem_def",
      "name": "圣歌",
      "desc": "该英雄的物理护甲提升了2点。"
    },
    {
      "id": "revival",
      "name": "复苏",
      "desc": "下一回合内免受【完全行动不能】、【行动受限】、【战斗不能】、【施法不能】、【攻击不能】的控制（无法抵挡【魔王怒】）。"
    },
    {
      "id": "mp_filler_iii",
      "name": "魔力填充剂III",
      "desc": "该英雄将额外获得2点魔法回复。"
    },
    {
      "id": "ap_capsule",
      "name": "行动力胶囊",
      "desc": "该英雄的行动力提升了4点。"
    },
    {
      "id": "resist_patch_mdf",
      "name": "双抗药贴",
      "desc": "该英雄的魔法防御提升了4点。"
    },
    {
      "id": "resist_patch_def",
      "name": "双抗药贴",
      "desc": "该英雄的物理护甲提升了4点。"
    },
    {
      "id": "power_potion",
      "name": "强化药水",
      "desc": "该英雄的攻击力提升了4点。"
    }
  ],
  "meta": {
    "version": "2.0-remake",
    "site": "https://zytter.redbud.fun",
    "seasonTitle": "学园激斗事件簿",
    "seasonName": "启程赛季",
    "seasonHomeTitle": "[S1] 启程赛季",
    "seasonStart": "2026-12-01",
    "seasonEnd": "2027-11-30",
    "seasonDuration": "2026年12月1日至2027年11月30日",
    "generatedFrom": "src/Zytter.Core/Data/*.json"
  }
};
