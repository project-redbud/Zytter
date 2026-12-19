/* 学园激斗事件簿 · Zytter 官网交互
   数据来自 assets/js/data.js（由 site/tools/gen-data.py 生成） */
(function () {
  "use strict";

  const DATA = window.ZYTTER_DATA || { heroes: [], items: [], buffs: [] };

  const $ = (sel, root) => (root || document).querySelector(sel);
  const $$ = (sel, root) => Array.from((root || document).querySelectorAll(sel));

  function esc(value) {
    return String(value == null ? "" : value)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  const TARGET_LABEL = {
    enemy: "目标：敌方",
    self: "目标：自身",
    special: "特殊技能",
  };

  const STAT_LABEL = {
    hp: "生命",
    mp: "魔法",
    atk: "攻击",
    def: "护甲",
    adf: "魔防",
    remp: "魔回",
    move: "行动力",
    xdl: "行动力",
    hpp: "生命回复",
    mpp: "魔法回复",
    adp: "物理穿透",
    app: "魔法穿透",
  };

  const PERCENT_STATS = { adp: true, app: true };

  /* ==================== 英雄图鉴 ==================== */

  const heroState = { filter: "all", query: "" };

  function heroMatchesFilter(h) {
    switch (heroState.filter) {
      case "crystal":
        return h.crystal;
      case "fast":
        return h.move >= 6;
      case "tank":
        return h.hp >= 33;
      case "caster":
        return h.mp >= 15;
      default:
        return true;
    }
  }

  function heroMatchesQuery(h) {
    const q = heroState.query.trim().toLowerCase();
    if (!q) return true;
    const haystack = [h.name, h.ename]
      .concat(h.skills.map((s) => s.name + " " + s.describe))
      .join(" ")
      .toLowerCase();
    return haystack.includes(q);
  }

  function heroCardHtml(h) {
    const slots = h.skills
      .map((s) => `<span class="skill-slot" data-slot="${esc(s.slot)}">${esc(s.slot)}</span>`)
      .join("");
    const skillNames = h.skills.map((s) => s.name).join(" / ");
    return `
      <button class="hero-item" type="button" data-hero="${h.id}" aria-label="查看 ${esc(h.name)} 的英雄详情">
        <div class="hero-item-media">
          <img src="${esc(h.portrait)}" alt="${esc(h.name)} 立绘" width="400" height="400" loading="lazy">
          ${h.crystal ? '<span class="hero-badge">结晶之力</span>' : ""}
          <span class="hero-item-code">${esc(h.ename)}</span>
        </div>
        <div class="hero-item-body">
          <div class="hero-item-name">
            <strong>${esc(h.name)}</strong>
            <span>HP ${h.hp} · MP ${h.mp}</span>
          </div>
          <div class="stat-chips">
            <span class="stat-chip">攻 <b>${h.atk}</b></span>
            <span class="stat-chip">护甲 <b>${h.def}</b></span>
            <span class="stat-chip">魔防 <b>${h.adf}</b></span>
            <span class="stat-chip">行动 <b>${h.move}</b></span>
          </div>
          <div class="skill-slots" aria-hidden="true">${slots}</div>
          <p class="hero-item-skills">${esc(skillNames)}</p>
        </div>
      </button>`;
  }

  function renderHeroes() {
    const grid = $("#heroGrid");
    const empty = $("#heroEmpty");
    if (!grid) return;
    const list = DATA.heroes.filter((h) => heroMatchesFilter(h) && heroMatchesQuery(h));
    grid.innerHTML = list.map(heroCardHtml).join("");
    if (empty) empty.hidden = list.length > 0;
  }

  function statsHtml(h) {
    const pairs = [
      ["生命", h.hp],
      ["魔法", h.mp],
      ["攻击", h.atk],
      ["护甲", h.def],
      ["魔防", h.adf],
      ["魔回", h.remp],
      ["行动力", h.move],
    ];
    return pairs
      .map(([label, value]) => `<div class="detail-stat"><span>${label}</span><strong>${value}</strong></div>`)
      .join("");
  }

  function openHeroDialog(heroId) {
    const dialog = $("#heroDialog");
    const content = $("#dialogContent");
    const h = DATA.heroes.find((x) => x.id === heroId);
    if (!dialog || !content || !h) return;

    const skills = h.skills
      .map(
        (s) => `
        <div class="skill-item">
          <div class="skill-head">
            <span class="skill-slot" data-slot="${esc(s.slot)}">${esc(s.slot)}</span>
            <strong>${esc(s.name)}</strong>
            <span class="skill-meta">${s.mp === 0 ? "无魔法消耗" : "魔法消耗 " + s.mp} · ${esc(TARGET_LABEL[s.target] || "技能")}</span>
          </div>
          <p class="skill-desc">${esc(s.describe)}</p>
        </div>`
      )
      .join("");

    content.innerHTML = `
      <article class="hero-detail">
        <div class="detail-portrait">
          <img src="${esc(h.portrait)}" alt="${esc(h.name)} 立绘">
          ${h.crystal ? '<span class="hero-badge">结晶之力</span>' : ""}
        </div>
        <div class="detail-body">
          <h3 id="dialogTitle">${esc(h.name)}</h3>
          <span class="detail-code">${esc(h.ename)} · HERO NO.${String(h.id).padStart(2, "0")}</span>
          <div class="detail-tags">
            ${h.crystal ? '<span class="tag tag-pink">结晶之力专属</span>' : ""}
            <span class="tag tag-violet">${h.skills.length} 个技能</span>
            <span class="tag tag-violet">${statChipRole(h)}</span>
          </div>
          <div class="detail-stats">${statsHtml(h)}</div>
          ${
            h.crystal
              ? '<p class="detail-note">上场 5 回合或累计造成 20 点魔法伤害后激活「结晶之力」，从 3 个备选分支中选择 1 个强化自身技能。</p>'
              : ""
          }
          <p class="detail-section-title">技能组</p>
          <div class="skill-list">${skills}</div>
        </div>
      </article>`;

    if (typeof dialog.showModal === "function") {
      dialog.showModal();
    } else {
      dialog.setAttribute("open", "");
    }
  }

  function statChipRole(h) {
    if (h.atk >= 7) return "攻击突出";
    if (h.mp >= 15) return "魔法充足";
    if (h.hp >= 33) return "耐久出色";
    if (h.move >= 6) return "高机动";
    return "均衡发展";
  }

  /* ==================== 商店物品 ==================== */

  let activeTab = "consumable";

  function statLineHtml(item) {
    const entries = Object.entries(item.stats || {});
    if (!entries.length) return "";
    const parts = entries.map(([key, value]) => {
      const label = STAT_LABEL[key] || key;
      if (PERCENT_STATS[key]) return `${label} +${Math.round(value * 100)}%`;
      return `${label} +${value}`;
    });
    return `<p class="item-stat-line">${esc(parts.join(" · "))}</p>`;
  }

  function itemCardHtml(item) {
    const sub = item.kind === "equipment" ? `<span class="item-slot">${esc(item.slot)}</span>` : '<span class="item-slot">消耗品</span>';
    return `
      <article class="item-card">
        <img class="item-icon" src="${esc(item.icon)}" alt="" width="58" height="58" loading="lazy">
        <div class="item-main">
          <div class="item-head">
            <h3>${esc(item.name)}</h3>
            <span class="item-price" title="金币价格">${item.gold}</span>
          </div>
          <div class="item-sub">${sub}<span>${item.effect}</span></div>
          <p class="item-desc">${esc(item.describe)}</p>
          ${statLineHtml(item)}
        </div>
      </article>`;
  }

  function renderItems() {
    const grid = $("#itemGrid");
    if (!grid) return;
    const list = DATA.items.filter((i) => i.kind === activeTab).sort((a, b) => a.id - b.id);
    grid.innerHTML = list.map(itemCardHtml).join("");
  }

  /* ==================== Buff 速查 ==================== */

  function renderBuffs() {
    const grid = $("#buffGrid");
    if (!grid) return;
    grid.innerHTML = DATA.buffs
      .map(
        (b) =>
          `<div class="buff-item"><strong>${esc(b.name)}</strong><span>${esc(b.desc)}</span></div>`
      )
      .join("");
  }

  /* ==================== 页面交互 ==================== */

  function bindEvents() {
    // 英雄筛选
    $$(".filter-chips .chip").forEach((chip) => {
      chip.addEventListener("click", () => {
        $$(".filter-chips .chip").forEach((c) => c.classList.remove("is-active"));
        chip.classList.add("is-active");
        heroState.filter = chip.dataset.filter || "all";
        renderHeroes();
      });
    });

    const search = $("#heroSearch");
    if (search) {
      search.addEventListener("input", () => {
        heroState.query = search.value || "";
        renderHeroes();
      });
    }

    const heroGrid = $("#heroGrid");
    if (heroGrid) {
      heroGrid.addEventListener("click", (event) => {
        const card = event.target.closest("[data-hero]");
        if (card) openHeroDialog(Number(card.dataset.hero));
      });
    }

    const dialog = $("#heroDialog");
    const closeBtn = $("#dialogClose");
    if (closeBtn && dialog) {
      closeBtn.addEventListener("click", () => dialog.close());
    }
    if (dialog) {
      dialog.addEventListener("click", (event) => {
        if (event.target === dialog) dialog.close();
      });
    }

    // 物品分类标签
    $$(".item-tabs .tab-btn").forEach((btn) => {
      btn.addEventListener("click", () => {
        $$(".item-tabs .tab-btn").forEach((b) => {
          b.classList.remove("is-active");
          b.setAttribute("aria-selected", "false");
        });
        btn.classList.add("is-active");
        btn.setAttribute("aria-selected", "true");
        activeTab = btn.dataset.tab || "consumable";
        renderItems();
      });
    });

    // 移动端导航
    const navToggle = $("#navToggle");
    const nav = $("#siteNav");
    if (navToggle && nav) {
      navToggle.addEventListener("click", () => {
        const open = nav.classList.toggle("is-open");
        navToggle.setAttribute("aria-expanded", String(open));
      });
      nav.addEventListener("click", (event) => {
        if (event.target.closest("a")) {
          nav.classList.remove("is-open");
          navToggle.setAttribute("aria-expanded", "false");
        }
      });
    }

    // 顶栏滚动状态
    const header = $(".site-header");
    const onScroll = () => {
      if (header) header.classList.toggle("is-scrolled", window.scrollY > 8);
    };
    onScroll();
    window.addEventListener("scroll", onScroll, { passive: true });

    // 滚动淡入
    const reveals = $$(".reveal");
    if ("IntersectionObserver" in window && !window.matchMedia("(prefers-reduced-motion: reduce)").matches) {
      const observer = new IntersectionObserver(
        (entries) => {
          entries.forEach((entry) => {
            if (entry.isIntersecting) {
              entry.target.classList.add("is-visible");
              observer.unobserve(entry.target);
            }
          });
        },
        { rootMargin: "0px 0px -8% 0px", threshold: 0.08 }
      );
      reveals.forEach((el) => observer.observe(el));
    } else {
      reveals.forEach((el) => el.classList.add("is-visible"));
    }
  }

  function init() {
    document.documentElement.classList.add("js-ready");
    renderHeroes();
    renderItems();
    renderBuffs();
    bindEvents();
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", init);
  } else {
    init();
  }
})();
