# 学园激斗事件簿 · 官方网站（静态站点）

本目录是一个零依赖、可直接部署的静态官网，目标域名为 **https://zytter.redbud.fun**。

## 目录结构

```
site/
├─ index.html               # 单页官网（玩法指南 / 英雄图鉴 / 商店物品 / 赛季天梯 / 开始游戏）
├─ changelog.html           # 版本公告（当前版本 2.0 公告 + 原版历史版本日志与重制版记录）
├─ favicon.png
├─ robots.txt
├─ sitemap.xml
├─ assets/
│  ├─ css/style.css        # 粉白主题样式（响应式）
│  ├─ js/data.js           # 由游戏核心数据生成的英雄/物品/Buff 数据
│  ├─ js/app.js            # 英雄筛选、详情弹窗、物品切换、滚动动画等交互
│  └─ img/                 # 客户端美术素材（背景、图标、12 英雄立绘、物品图标）
└─ tools/gen-data.py       # 数据生成脚本
```

## 部署

把 `site/` 目录内的**全部文件**原样上传到静态托管（Nginx / OSS / Cloudflare Pages / Vercel 等），
将站点根目录指向本目录，并把域名 `zytter.redbud.fun` 解析到托管服务即可；无需任何构建步骤或服务端程序。

本地预览：

```bash
cd site
python -m http.server 8080
# 打开 http://localhost:8080/
```

## 更新数据

英雄、技能、物品与状态数据来自 `src/Zytter.Core/Data/*.json`。
游戏数据变更后，在仓库根目录执行：

```bash
python site/tools/gen-data.py
```

即可重新生成 `site/assets/js/data.js`（英雄立绘 / 物品图标如新增，也从
`src/Zytter.Client/assets/heroes` 与 `src/Zytter.Client/assets/items` 复制到 `site/assets/img/`）。

## 赛季信息

首页大标题、赛季排行标题、赛季名称与持续时间与游戏内保持一致：

- 首页大标题：`[S1] 启程赛季`
- 赛季排行标题：`学园激斗事件簿`
- 赛季名称：`启程赛季`
- 赛季持续时间：`2026年12月1日至2027年11月30日`

游戏内这些字段由服务器数据库 `SiteConfigs` 表实时提供；官网为静态页面，
赛季更替时请同步修改 `site/index.html` 与 `site/assets/js/data.js` 中的 `meta` 字段。
