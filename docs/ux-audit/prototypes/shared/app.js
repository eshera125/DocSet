/* ==========================================================================
   DocSet H.2.1 — Unified Compact Interactive Prototype Engine
   Zero external dependencies; runs cleanly over file:/// without a server.
   ========================================================================== */
(function () {
  "use strict";

  const DATA = window.DOCSET_DATA;
  const clone = (x) => JSON.parse(JSON.stringify(x));

  // Store per-object live datasets so switching objects via Global Search / ObjectPicker preserves edits
  const OBJECT_STORE = {
    "obj-1": {
      acts: DATA.acts,
      materials: DATA.materials,
      designDocs: DATA.designDocs,
      schemes: DATA.schemes
    }
  };
  for (const [oid, ds] of Object.entries(DATA.extraObjectsData || {})) {
    OBJECT_STORE[oid] = {
      acts: clone(ds.acts || []),
      materials: clone(ds.materials || []),
      designDocs: clone(ds.designDocs || []),
      schemes: clone(ds.schemes || [])
    };
  }
  const SHARED_LIBRARY_MATERIALS = DATA.materials.filter((m) => m.origin === "Общая библиотека");

  const ACT_EDIT_COLS = [
    { key: "finalNumber", label: "№ акта", w: "74px", editable: false, mono: true },
    { key: "suffix", label: "Сист.", w: "54px", editable: true },
    { key: "actKind", label: "Вид", w: "54px", editable: false },
    { key: "workName", label: "Наименование работ", w: "280px", editable: true },
    { key: "location", label: "Участок / помещение", w: "165px", editable: true },
    { key: "startDate", label: "Начало", w: "96px", editable: true, mono: true },
    { key: "endDate", label: "Оконч.", w: "96px", editable: true, mono: true },
    { key: "status", label: "Статус", w: "106px", editable: false },
    { key: "design", label: "РД", w: "115px", editable: false }
  ];

  const state = {
    // 4 independent appearance settings
    theme: "light", // light | dark
    density: "compact", // ultra (22) | compact (25) | comfortable (30) | spacious (34)
    fontSize: "12", // 11 | 12 | 13 | 14
    inspectorWidth: 430, // 340..640

    activeObjectId: DATA.workspace.activeObjectId,
    section: "acts",
    sidebarCollapsed: false,
    inspectorVisible: true,
    inspectorFullscreen: false,
    bgTrayOpen: false,
    dirty: false,
    undoStack: [],
    redoStack: [],
    navHistory: [], // stack of previous contexts for Back navigation (Alt+Left)

    // Selections
    selectedActId: DATA.acts[0].id,
    selectedMaterialId: DATA.materials[0].id,
    highlightDocId: null, // highlights specific target doc jumped to from Global Search
    selectedAllDocKey: null, // "matId:docId" in "Все документы объекта" view
    selectedSchemeId: DATA.schemes[0].id,
    selectedDesignId: DATA.designDocs[0].id,
    selectedNormativeId: DATA.normatives[0].id,
    selectedPersonId: DATA.people[0].id,
    selectedOrgId: DATA.organizations[0].id,

    // Excel-like grid state (Acts)
    actsSearch: "",
    actsSuffix: "all",
    actsStatus: "all",
    actsSort: { key: null, dir: 1 },
    actsFindOpen: false,
    actsFindQuery: "",
    actsReplaceText: "",
    actsVisibleCols: {
      finalNumber: true, suffix: true, actKind: true, workName: true,
      location: true, startDate: true, endDate: true, status: true, design: true
    },
    gridAnchor: { r: 0, c: 3 }, // active cell (rowIdx in filtered view, colKey index in visible editable cols)
    gridFocus: { r: 0, c: 3 },  // range end cell
    gridRowSelected: [],        // row indices selected via row header click
    gridEditing: null,          // { actId, colKey, value }
    gridDragging: false,
    bulkValueInput: "",

    // Sequential Act Inspector state
    actOpenSections: {
      head: false, signatories: false, p1: true, p2: false, p3: false,
      p4: false, p5: true, p6: false, p7: false, apps: false, check: true
    },
    actMissingCursor: 0,
    actActivePicker: null,

    // Materials view state
    materialsMode: "object", // object | all-docs | library
    materialsSearch: "",
    materialsFilter: "all",
    allDocsFilter: "all", // all | expired | nofile | attention | library | party
    materialsDocsTableMode: false,
    matOpenSections: { props: true, docs: true, acts: true, history: false },

    // Generic section search
    sectionSearch: "",

    // Popups & Modals
    objectPickerOpen: false,
    appMenuOpen: false,
    appMenuSub: null, // open cascading submenu category in vertical menu
    columnsMenuOpen: false,

    activeModal: null, // gsearch | settings | ai | batch | about | shortcuts | null
    gsearch: { query: "", scope: "current", category: "all", activeIdx: 0 },
    settingsTab: "appearance", // appearance | workspace | ai | storage
    settingsFinanceOpen: false,
    ai: { selectedQueueId: DATA.recognitionQueue[0].id, selectedFieldIdx: 2, verified: false, engine: "OpenRouter · Gemini 2.5 Flash" },
    batch: {
      step: 1,
      selectedIds: DATA.acts.filter((a) => a.checked).map((a) => a.id),
      formats: { docx: true, xlsx: true, copies: true, rd: false, pdf: true },
      pdfCombined: true,
      pdfCustomOrder: false,
      mode: "drafts-allowed",
      destination: "C:\\DocSetExports\\Корпус2_ВК_2026-12-05",
      done: false,
      shaVerified: false
    }
  };

  // ==================== CURRENT OBJECT ACCESSORS ====================
  function curStore() {
    return OBJECT_STORE[state.activeObjectId] || OBJECT_STORE["obj-1"];
  }
  function curActs() { return curStore().acts; }
  function curMaterials() { return curStore().materials; }
  function curDesignDocs() { return curStore().designDocs; }
  function curSchemes() { return curStore().schemes; }

  function getObjectMeta(objId) {
    const id = objId || state.activeObjectId;
    for (const c of DATA.workspace.constructions) {
      const o = c.objects.find((x) => x.id === id);
      if (o) return { construction: c, object: o };
    }
    return { construction: DATA.workspace.constructions[0], object: DATA.workspace.constructions[0].objects[0] };
  }

  function esc(str) {
    return String(str == null ? "" : str)
      .replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
  }

  function parseRuDate(s) {
    if (!s || !/^\d{2}\.\d{2}\.\d{4}$/.test(s.trim())) return null;
    const [d, m, y] = s.trim().split(".").map(Number);
    const dt = new Date(y, m - 1, d);
    return dt.getFullYear() === y && dt.getMonth() === m - 1 && dt.getDate() === d ? dt : null;
  }

  function toast(msg) {
    const host = document.getElementById("toast-host");
    if (!host) return;
    const el = document.createElement("div");
    el.className = "toast";
    el.textContent = msg;
    host.appendChild(el);
    setTimeout(() => el.remove(), 2700);
  }

  function markDirty(label) {
    state.dirty = true;
    const st = curStore();
    state.undoStack.push({
      objectId: state.activeObjectId,
      label,
      acts: clone(st.acts),
      materials: clone(st.materials)
    });
    if (state.undoStack.length > 30) state.undoStack.shift();
    state.redoStack = [];
  }

  function doUndo() {
    if (!state.undoStack.length) { toast("Нечего отменять"); return; }
    const prev = state.undoStack.pop();
    const st = OBJECT_STORE[prev.objectId];
    state.redoStack.push({ objectId: prev.objectId, label: prev.label, acts: clone(st.acts), materials: clone(st.materials) });
    st.acts = prev.acts;
    st.materials = prev.materials;
    toast("Отменено: " + (prev.label || "изменение"));
    render();
  }

  function doRedo() {
    if (!state.redoStack.length) { toast("Нечего повторять"); return; }
    const next = state.redoStack.pop();
    const st = OBJECT_STORE[next.objectId];
    state.undoStack.push({ objectId: next.objectId, label: next.label, acts: clone(st.acts), materials: clone(st.materials) });
    st.acts = next.acts;
    st.materials = next.materials;
    toast("Повторено: " + (next.label || "изменение"));
    render();
  }

  // ==================== NAVIGATION CONTEXT HISTORY (BACK) ====================
  function pushNavContext() {
    const meta = getObjectMeta();
    const shortObj = meta.object.name.split("·")[0].trim();
    let detail = "";
    if (state.section === "acts") {
      const a = curActs().find((x) => x.id === state.selectedActId);
      detail = a ? `АОСР № ${a.finalNumber}` : "Акты";
    } else if (state.section === "materials") {
      detail = state.materialsMode === "all-docs" ? "Все документы" : "Материалы";
    } else {
      const names = { object: "Объект", schemes: "Схемы", design: "РД", normative: "НТД", people: "Люди", organizations: "Организации" };
      detail = names[state.section] || state.section;
    }
    state.navHistory.push({
      objectId: state.activeObjectId,
      section: state.section,
      selectedActId: state.selectedActId,
      selectedMaterialId: state.selectedMaterialId,
      materialsMode: state.materialsMode,
      materialsDocsTableMode: state.materialsDocsTableMode,
      inspectorVisible: state.inspectorVisible,
      label: `${shortObj} · ${detail}`
    });
    if (state.navHistory.length > 10) state.navHistory.shift();
  }

  function popNavContext() {
    if (!state.navHistory.length) return;
    const prev = state.navHistory.pop();
    state.activeObjectId = prev.objectId;
    state.section = prev.section;
    state.selectedActId = prev.selectedActId;
    state.selectedMaterialId = prev.selectedMaterialId;
    state.materialsMode = prev.materialsMode;
    state.materialsDocsTableMode = prev.materialsDocsTableMode;
    state.inspectorVisible = prev.inspectorVisible;
    state.highlightDocId = null;
    toast("Возврат: " + prev.label);
    render();
  }

  function statusPill(status) {
    const map = {
      "Готов": "pill-ready", "Подписан": "pill-signed", "Черновик": "pill-draft", "Отменён": "pill-cancel",
      "Проверен": "pill-ready", "Действует": "pill-ready", "Бессрочный": "pill-neutral",
      "Срок истёк": "pill-err", "Не прикреплён": "pill-warn", "На сверке": "pill-warn",
      "Требует внимания": "pill-warn", "В очереди": "pill-info", "Готово": "pill-ready",
      "Готово (импортировано)": "pill-ready", "Завершено": "pill-ready", "Ошибка": "pill-err",
      "Команда": "pill-info"
    };
    return `<span class="pill ${map[status] || "pill-neutral"}"><span class="pill-dot"></span>${esc(status)}</span>`;
  }

  // ==================== ACT VALIDATION, MISSING ITEMS & PREVIEW ====================
  function validateAct(act) {
    const issues = [];
    const mats = curMaterials();
    const schs = curSchemes();
    if (act.status === "Отменён") issues.push({ level: "err", section: "head", text: "Акт отменён — официальный выпуск заблокирован до возврата в «Черновик»." });
    if (!act.workName || !act.workName.trim()) issues.push({ level: "err", section: "p1", text: "п. 1: не заполнено наименование скрытых работ." });
    const dStart = parseRuDate(act.startDate), dEnd = parseRuDate(act.endDate), dAct = parseRuDate(act.actDate);
    if (!dStart) issues.push({ level: "err", section: "p5", text: "п. 5: не указана дата начала работ (ДД.ММ.ГГГГ)." });
    if (!dEnd) issues.push({ level: "err", section: "p5", text: "п. 5: не указана дата окончания работ (ДД.ММ.ГГГГ)." });
    if (!dAct) issues.push({ level: "err", section: "head", text: "Шапка: не указана дата составления акта." });
    if (dStart && dEnd && dEnd < dStart) issues.push({ level: "err", section: "p5", text: `п. 5: дата окончания (${act.endDate}) раньше даты начала (${act.startDate}).` });
    if (dEnd && dAct && dAct < dEnd) issues.push({ level: "err", section: "head", text: `Шапка: дата акта (${act.actDate}) раньше окончания работ (${act.endDate}).` });
    for (const r of DATA.signatoryRoles.filter((x) => x.required)) {
      if (!act.signatories[r.key]) issues.push({ level: "err", section: "signatories", text: `Представители: не назначен «${r.label}».` });
    }
    let matDocCount = 0;
    for (const ml of act.materialLinks) {
      const mat = mats.find((m) => m.id === ml.matId) || DATA.materials.find((m) => m.id === ml.matId);
      if (!mat) continue;
      matDocCount += Math.max(1, ml.docIds.length);
      for (const did of ml.docIds) {
        const doc = mat.documents.find((d) => d.id === did);
        if (!doc) continue;
        if (doc.validityState === "Срок истёк") issues.push({ level: "warn", section: "p3", text: `п. 3: истёк срок «${doc.kind} ${doc.number}» (${mat.displayName}).` });
        if (doc.fileState === "Не прикреплён") issues.push({ level: "warn", section: "p3", text: `п. 3: не прикреплён файл для «${doc.kind} ${doc.number}».` });
        if (doc.attention && doc.validityState !== "Срок истёк" && doc.fileState !== "Не прикреплён") issues.push({ level: "warn", section: "p3", text: `п. 3: «${doc.number}» требует сверки (${doc.attentionNote}).` });
      }
    }
    const allSup = [...act.schemeIds, ...act.protocolIds];
    for (const sid of allSup) {
      const sch = schs.find((s) => s.id === sid);
      if (sch && sch.fileState === "Не прикреплён") issues.push({ level: "warn", section: "p4", text: `п. 4: у «${sch.number}» не прикреплён PDF.` });
    }

    // Detect incomplete / unfilled sections for "Next unfilled item" quick jump!
    const missingSections = [];
    if (!dAct || issues.some((i) => i.section === "head")) missingSections.push({ id: "head", label: "Шапка (дата акта)", focus: "actDate" });
    if (DATA.signatoryRoles.some((r) => r.required && !act.signatories[r.key])) missingSections.push({ id: "signatories", label: "Представители", focus: null });
    if (!act.workName.trim() || !act.volume) missingSections.push({ id: "p1", label: "п. 1 (работы/объём)", focus: !act.workName.trim() ? "workName" : "volume" });
    if (!act.designLinks.length) missingSections.push({ id: "p2", label: "п. 2 (РД)", focus: null });
    if (!act.materialLinks.length) missingSections.push({ id: "p3", label: "п. 3 (Материалы)", focus: null });
    if (!allSup.length) missingSections.push({ id: "p4", label: "п. 4 (Схемы/протоколы)", focus: null });
    if (!dStart || !dEnd || (dStart && dEnd && dEnd < dStart)) missingSections.push({ id: "p5", label: "п. 5 (Даты работ)", focus: !dStart ? "startDate" : "endDate" });
    if (!act.normativeIds.length && !act.customNormatives.length && !act.designLinks.some((l) => l.inPoint6)) missingSections.push({ id: "p6", label: "п. 6 (НТД)", focus: null });
    if (!act.nextWorks || !act.nextWorks.trim()) missingSections.push({ id: "p7", label: "п. 7 (Последующие работы)", focus: "nextWorks" });

    return {
      issues,
      errors: issues.filter((i) => i.level === "err"),
      warnings: issues.filter((i) => i.level === "warn"),
      missingSections,
      matDocCount,
      supportingCount: allSup.length,
      needsMatRegistry: matDocCount > 5,
      needsSchemeRegistry: allSup.length > 5
    };
  }

  function buildActPreview(act, val) {
    const rds = curDesignDocs();
    const mats = curMaterials();
    const schs = curSchemes();
    const p1 = [act.workName, act.location, act.level2, act.level3, act.level, act.axes, act.volume ? `${act.volume} ${act.unit}` : ""].filter(Boolean).join(", ") || "—";
    const p2 = act.designLinks.filter((l) => l.inPoint2).map((l) => rds.find((d) => d.id === l.rdId)).filter(Boolean)
      .map((d) => `${d.code} «${d.section}», ${d.sheets} (${d.revision})`).join("; ") || "— не выбрано —";
    const p3 = val.needsMatRegistry
      ? `Реестр документов о качестве материалов (Приложение № 1, строк: ${val.matDocCount})`
      : act.materialLinks.map((ml) => {
          const m = mats.find((x) => x.id === ml.matId) || DATA.materials.find((x) => x.id === ml.matId);
          if (!m) return "";
          const docs = ml.docIds.map((id) => m.documents.find((d) => d.id === id)).filter(Boolean).map((d) => `${d.kind} № ${d.number}`);
          return docs.length ? `${ml.nameOverride || m.displayName} (${docs.join(", ")})` : (ml.nameOverride || m.displayName);
        }).filter(Boolean).join("; ") || "— не выбрано —";
    const p4 = val.needsSchemeRegistry
      ? `Реестр схем и протоколов (Приложение № ${val.needsMatRegistry ? 2 : 1}, строк: ${val.supportingCount})`
      : [...act.schemeIds, ...act.protocolIds].map((id) => schs.find((s) => s.id === id)).filter(Boolean)
          .map((s) => `${s.number} от ${s.date} (${s.sheets} л.)`).join("; ") || "— не выбрано —";
    const p6 = [
      ...act.normativeIds.map((id) => DATA.normatives.find((n) => n.id === id)).filter(Boolean).map((n) => n.code),
      ...act.customNormatives,
      ...act.designLinks.filter((l) => l.inPoint6).map((l) => rds.find((d) => d.id === l.rdId)).filter(Boolean).map((d) => `${d.code} (${d.sheets})`)
    ].join("; ") || "— не выбрано —";
    return { p1, p2, p3, p4, p6 };
  }

  // ==================== ICONS ====================
  const ICO = {
    menu: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none"><circle cx="3" cy="8" r="1.3" fill="currentColor"/><circle cx="8" cy="8" r="1.3" fill="currentColor"/><circle cx="13" cy="8" r="1.3" fill="currentColor"/></svg>`,
    search: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.6"><circle cx="7" cy="7" r="4.8"/><path d="M10.8 10.8L14 14"/></svg>`,
    save: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><path d="M3 2.5h8.2L13.5 4.8V13a.8.8 0 0 1-.8.8H3.3a.8.8 0 0 1-.8-.8V3.3a.8.8 0 0 1 .8-.8z"/><path d="M5 2.5v3.5h5.5V2.5M5 13.5v-4h6v4"/></svg>`,
    sun: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><circle cx="8" cy="8" r="3"/><path d="M8 1.5v2M8 12.5v2M1.5 8h2M12.5 8h2M3.4 3.4l1.4 1.4M11.2 11.2l1.4 1.4M12.6 3.4l-1.4 1.4M4.8 11.2l-1.4 1.4"/></svg>`,
    moon: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M13 9.7A5.5 5.5 0 0 1 6.3 3a5.5 5.5 0 1 0 6.7 6.7z"/></svg>`,
    chevDown: `<svg width="10" height="10" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.8"><path d="M4 6l4 4 4-4"/></svg>`,
    sidebar: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="2" y="2.5" width="12" height="11" rx="1.5"/><path d="M6 2.5v11"/></svg>`,
    inspector: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="2" y="2.5" width="12" height="11" rx="1.5"/><path d="M10 2.5v11"/></svg>`,
    expand: `<svg width="12" height="12" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M9.5 2.5H13.5V6.5M6.5 13.5H2.5V9.5M13.5 2.5L9.2 6.8M2.5 13.5L6.8 9.2"/></svg>`,
    collapse: `<svg width="12" height="12" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M13.5 6.5H9.5V2.5M2.5 9.5H6.5V13.5M9.5 6.5L13.5 2.5M6.5 9.5L2.5 13.5"/></svg>`,
    object: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><path d="M2.5 7.5L8 2.5l5.5 5v6H9.8V9.5H6.2v4H2.5z"/></svg>`,
    acts: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><path d="M4 2h5.5L13 5.5V14H4z"/><path d="M9.5 2v3.5H13M6 8h5M6 10.8h4"/></svg>`,
    materials: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><path d="M2.5 5L8 2l5.5 3v6L8 14l-5.5-3z"/><path d="M2.5 5L8 8l5.5-3M8 8v6"/></svg>`,
    schemes: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="2.2" y="2.5" width="11.6" height="11" rx="1"/><path d="M2.2 6.2h11.6M2.2 9.8h11.6M6.2 2.5v11M10 2.5v11"/></svg>`,
    design: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="2" y="3" width="12" height="10" rx="1"/><path d="M5 6h6M5 9h3.5M10.5 8.5v2.5"/></svg>`,
    normative: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><path d="M3.5 2.5h8a1 1 0 0 1 1 1v10h-8a1 1 0 0 1-1-1z"/><path d="M6 2.5v11"/></svg>`,
    people: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><circle cx="6.2" cy="5.2" r="2.3"/><path d="M2.2 13c.4-2.3 2-3.5 4-3.5s3.6 1.2 4 3.5"/><circle cx="11.5" cy="5.8" r="1.7"/><path d="M10.5 9.8c1.5.2 2.7 1.2 3.1 3.2"/></svg>`,
    orgs: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><path d="M2.5 13.5V3h6v10.5M8.5 6.5h5v7M4.5 5.5h2M4.5 8h2M4.5 10.5h2M10.5 9h1.2M10.5 11.2h1.2"/></svg>`,
    ai: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><rect x="3" y="3" width="10" height="10" rx="2"/><circle cx="6.2" cy="7.5" r=".9" fill="currentColor"/><circle cx="9.8" cy="7.5" r=".9" fill="currentColor"/><path d="M6 10.5h4M8 1v2M8 13v2M1 8h2M13 8h2"/></svg>`,
    gear: `<svg width="14" height="14" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4"><circle cx="8" cy="8" r="2.4"/><path d="M8 1.8v1.6M8 12.6v1.6M1.8 8h1.6M12.6 8h1.6M3.6 3.6l1.1 1.1M11.3 11.3l1.1 1.1M12.4 3.6l-1.1 1.1M4.7 11.3l-1.1 1.1"/></svg>`,
    undo: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M5.5 4L2.5 7l3 3"/><path d="M3 7h6.5a3.5 3.5 0 1 1 0 7H7"/></svg>`,
    redo: `<svg width="13" height="13" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5"><path d="M10.5 4l3 3-3 3"/><path d="M13 7H6.5a3.5 3.5 0 1 0 0 7H9"/></svg>`
  };

  // ==================== TOPBAR & SIDEBAR ====================
  function renderTopbar() {
    const { construction, object } = getObjectMeta();
    const lastCtx = state.navHistory[state.navHistory.length - 1];
    return `
      <header class="topbar">
        <div class="topbar-left">
          <button class="btn btn-ghost btn-icon" data-action="toggle-sidebar" title="Свернуть / развернуть навигацию">${ICO.sidebar}</button>
          <span class="brand-mark"><span class="brand-dot"></span>DocSet</span>
          <button class="object-picker-btn ${state.objectPickerOpen ? "open" : ""}" data-action="toggle-object-picker" title="Переключить или создать объект">
            <span class="truncate">${esc(construction.name)} / ${esc(object.name)}</span>
            ${ICO.chevDown}
          </button>
          ${lastCtx ? `
            <button class="back-context-btn" data-action="nav-back" title="Вернуться к предыдущему рабочему контексту (Alt+←)">
              <span>← Назад:</span><span class="truncate">${esc(lastCtx.label)}</span>
            </button>` : ""}
        </div>

        <div class="topbar-center">
          <button class="global-search-trigger" data-action="open-gsearch" title="Глобальный поиск по объекту, другим объектам, библиотеке и командам (Ctrl+Shift+F)">
            ${ICO.search}
            <span class="truncate">Поиск: акты, материалы, документы, команды…</span>
            <span class="kbd">Ctrl+Shift+F</span>
          </button>
        </div>

        <div class="topbar-right">
          <button class="btn btn-ghost btn-icon" data-action="open-settings-appearance" title="Настройки внешнего вида (тема, плотность, шрифт, инспектор)">${ICO.gear}</button>
          <button class="btn btn-ghost btn-icon" data-action="toggle-theme" title="Сменить тему (${state.theme === "light" ? "Тёмная" : "Светлая"})">
            ${state.theme === "light" ? ICO.moon : ICO.sun}
          </button>
          <button class="btn" data-action="save-object" title="Сохранить изменения (Ctrl+S)">
            ${ICO.save}
            <span>Сохранить</span>
            ${state.dirty ? `<span class="save-dot" title="Есть несохранённые изменения"></span>` : ""}
          </button>
          <button class="btn btn-icon ${state.appMenuOpen ? "btn-primary" : ""}" data-action="toggle-app-menu" title="Меню приложения" aria-label="Меню приложения">
            ${ICO.menu}
          </button>
        </div>
      </header>
    `;
  }

  function renderSidebar() {
    const acts = curActs(), mats = curMaterials(), schs = curSchemes(), rds = curDesignDocs();
    const objItems = [
      { id: "object", label: "Карточка объекта", icon: ICO.object, count: "" },
      { id: "acts", label: "Акты АОСР", icon: ICO.acts, count: acts.length },
      { id: "materials", label: "Материалы", icon: ICO.materials, count: mats.filter((m) => m.scope === "object").length },
      { id: "schemes", label: "Схемы и протоколы", icon: ICO.schemes, count: schs.length },
      { id: "design", label: "Рабочая документация", icon: ICO.design, count: rds.length }
    ];
    const refItems = [
      { id: "normative", label: "Нормативы", icon: ICO.normative, count: DATA.normatives.length },
      { id: "people", label: "Люди и подписанты", icon: ICO.people, count: DATA.people.length },
      { id: "organizations", label: "Организации", icon: ICO.orgs, count: DATA.organizations.length }
    ];
    const btn = (it) => `
      <button class="nav-item ${state.section === it.id ? "active" : ""}" data-nav="${it.id}" title="${esc(it.label)}">
        <span class="nav-icon">${it.icon}</span>
        <span class="nav-label">${esc(it.label)}</span>
        ${it.count !== "" ? `<span class="nav-count">${it.count}</span>` : ""}
      </button>`;
    const pendingAi = DATA.recognitionQueue.filter((q) => q.status === "На сверке" || q.status === "В очереди").length;
    return `
      <aside class="sidebar ${state.sidebarCollapsed ? "collapsed" : ""}">
        <div class="nav-group-label">Объект</div>
        ${objItems.map(btn).join("")}
        <div class="nav-divider"></div>
        <div class="nav-group-label">Справочники</div>
        ${refItems.map(btn).join("")}
        <div class="nav-spacer"></div>
        <div class="nav-divider"></div>
        <button class="nav-item" data-action="open-ai" title="AI-распознавание и очередь OCR">
          <span class="nav-icon">${ICO.ai}</span>
          <span class="nav-label">AI-распознавание</span>
          ${pendingAi ? `<span class="nav-count">${pendingAi}</span>` : ""}
        </button>
        <button class="nav-item" data-action="open-settings" title="Настройки DocSet">
          <span class="nav-icon">${ICO.gear}</span>
          <span class="nav-label">Настройки</span>
        </button>
      </aside>
    `;
  }

  // ==================== EXCEL-LIKE ACTS GRID + SEQUENTIAL INSPECTOR ====================
  function getFilteredActs() {
    let list = curActs().slice();
    if (state.actsSuffix !== "all") list = list.filter((a) => a.suffix === state.actsSuffix);
    if (state.actsStatus !== "all") list = list.filter((a) => a.status === state.actsStatus);
    if (state.actsSearch.trim()) {
      const q = state.actsSearch.trim().toLowerCase();
      list = list.filter((a) => `${a.finalNumber} ${a.workName} ${a.location} ${a.axes} ${a.note}`.toLowerCase().includes(q));
    }
    if (state.actsSort.key) {
      const { key, dir } = state.actsSort;
      list.sort((a, b) => String(a[key] || "").localeCompare(String(b[key] || ""), "ru", { numeric: true }) * dir);
    }
    return list;
  }

  function getVisibleActCols() {
    return ACT_EDIT_COLS.filter((c) => state.actsVisibleCols[c.key]);
  }

  function getGridRange() {
    const r1 = Math.min(state.gridAnchor.r, state.gridFocus.r);
    const r2 = Math.max(state.gridAnchor.r, state.gridFocus.r);
    const c1 = Math.min(state.gridAnchor.c, state.gridFocus.c);
    const c2 = Math.max(state.gridAnchor.c, state.gridFocus.c);
    return { r1, r2, c1, c2, rows: r2 - r1 + 1, cols: c2 - c1 + 1, cells: (r2 - r1 + 1) * (c2 - c1 + 1) };
  }

  function renderActsWorkspace() {
    const acts = curActs();
    const filtered = getFilteredActs();
    const visCols = getVisibleActCols();
    const checkedActs = acts.filter((a) => a.checked);
    const activeAct = acts.find((a) => a.id === state.selectedActId) || filtered[0] || acts[0];
    if (activeAct) state.selectedActId = activeAct.id;

    // Clamp grid range
    if (filtered.length) {
      state.gridAnchor.r = Math.max(0, Math.min(filtered.length - 1, state.gridAnchor.r));
      state.gridFocus.r = Math.max(0, Math.min(filtered.length - 1, state.gridFocus.r));
      state.gridAnchor.c = Math.max(0, Math.min(visCols.length - 1, state.gridAnchor.c));
      state.gridFocus.c = Math.max(0, Math.min(visCols.length - 1, state.gridFocus.c));
    }
    const rng = getGridRange();
    const hasMultiCellRange = rng.cells > 1 || state.gridRowSelected.length > 1;
    const errorActsCount = acts.filter((a) => validateAct(a).errors.length > 0).length;
    const rds = curDesignDocs();

    const activeFilters = [];
    if (state.actsSuffix !== "all") activeFilters.push({ key: "suffix", label: `Система: ${state.actsSuffix}` });
    if (state.actsStatus !== "all") activeFilters.push({ key: "status", label: `Статус: ${state.actsStatus}` });
    if (state.actsSearch.trim()) activeFilters.push({ key: "search", label: `Фильтр: «${state.actsSearch.trim()}»` });

    const gridRowsHtml = filtered.map((act, rIdx) => {
      const val = validateAct(act);
      const isActRow = act.id === state.selectedActId;
      const isRowSel = state.gridRowSelected.includes(rIdx);
      const rdSummary = act.designLinks.map((l) => rds.find((d) => d.id === l.rdId)?.code).filter(Boolean).join(", ");

      const cellsHtml = visCols.map((col, cIdx) => {
        const isActive = rIdx === state.gridAnchor.r && cIdx === state.gridAnchor.c;
        const inRange = (rIdx >= rng.r1 && rIdx <= rng.r2 && cIdx >= rng.c1 && cIdx <= rng.c2 && rng.cells > 1) || isRowSel;
        const isEditing = state.gridEditing && state.gridEditing.actId === act.id && state.gridEditing.colKey === col.key;

        let inner = "";
        if (isEditing) {
          inner = `<input class="inline-cell-editor" id="inline-cell-input" type="text" value="${esc(state.gridEditing.value)}" />`;
        } else if (col.key === "status") {
          inner = statusPill(act.status);
        } else if (col.key === "design") {
          inner = `<span class="muted">${esc(rdSummary || "—")}</span>`;
        } else if (col.key === "finalNumber") {
          inner = `<strong class="mono">${esc(act.finalNumber)}</strong>`;
        } else {
          const valText = act[col.key] || "";
          inner = esc(valText || (col.key === "startDate" || col.key === "endDate" ? "—" : ""));
        }

        const cls = [
          col.mono ? "mono" : "",
          isActive ? "cell-active" : "",
          inRange ? "cell-in-range" : "",
          isEditing ? "cell-editing" : ""
        ].filter(Boolean).join(" ");

        return `<td class="${cls}" style="width:${col.w};" data-cell="${rIdx}:${cIdx}:${act.id}:${col.key}" title="${col.editable ? "Двойной клик / F2 / ввод — правка ячейки" : ""}">${inner}</td>`;
      }).join("");

      return `
        <tr class="${isActRow ? "selected" : ""} ${isRowSel ? "row-selected-multi" : ""} ${val.errors.length ? "row-warn" : ""}">
          <td class="row-hdr-cell" style="width:36px;" data-row-hdr="${rIdx}:${act.id}" title="Клик / Shift+клик — выделить строки">
            <div class="row-idx-cell">
              ${val.errors.length ? `<span class="ind-err" title="${val.errors.length} ошибок готовности">!</span>` : (val.warnings.length ? `<span class="ind-warn" title="${val.warnings.length} предупреждений">•</span>` : "")}
              <span>${rIdx + 1}</span>
            </div>
          </td>
          <td style="width:28px;text-align:center;cursor:default;" data-stop="1">
            <input type="checkbox" ${act.checked ? "checked" : ""} data-check-act="${act.id}" title="Отметить для пакетных операций" />
          </td>
          ${cellsHtml}
        </tr>`;
    }).join("");

    return `
      <div class="workspace-split ${state.inspectorFullscreen ? "inspector-fullscreen" : ""}">
        <section class="registry-pane">
          <div class="section-head">
            <div class="section-title-group">
              <h1 class="section-title">Акты АОСР</h1>
              <span class="pill pill-neutral">Всего: ${acts.length}</span>
              ${errorActsCount ? `<span class="pill pill-err">С ошибками: ${errorActsCount}</span>` : `<span class="pill pill-ready">Без ошибок</span>`}
            </div>
            <div class="section-actions">
              <button class="btn btn-primary" data-action="open-batch">Пакетный выпуск${checkedActs.length ? ` (${checkedActs.length})` : "…"}</button>
              <button class="btn ${state.inspectorVisible ? "btn-ghost active" : ""}" data-action="toggle-inspector" title="Показать / скрыть инспектор (Alt+Enter)">
                ${ICO.inspector} <span>${state.inspectorVisible ? "Скрыть инспектор" : "Инспектор"}</span>
              </button>
            </div>
          </div>

          <div class="table-card">
            <div class="command-bar">
              <button class="btn" data-action="add-act" title="Добавить новый акт (Ctrl+Enter)">+ Акт</button>
              <button class="btn btn-ghost btn-icon" data-action="undo" title="Отменить (Ctrl+Z)" ${state.undoStack.length ? "" : "disabled"}>${ICO.undo}</button>
              <button class="btn btn-ghost btn-icon" data-action="redo" title="Повторить (Ctrl+Y)" ${state.redoStack.length ? "" : "disabled"}>${ICO.redo}</button>
              <span class="command-sep"></span>
              <span class="search-wrap">
                <span class="s-ico">${ICO.search}</span>
                <input class="input-box" id="acts-search-input" type="text" value="${esc(state.actsSearch)}" placeholder="Фильтр таблицы…" data-bind="actsSearch" />
              </span>
              <select class="select-box" data-bind="actsSuffix" title="Фильтр по системе">
                <option value="all" ${state.actsSuffix === "all" ? "selected" : ""}>Система: все</option>
                <option value="ВК" ${state.actsSuffix === "ВК" ? "selected" : ""}>ВК</option>
                <option value="ОВ" ${state.actsSuffix === "ОВ" ? "selected" : ""}>ОВ</option>
                <option value="КЖ" ${state.actsSuffix === "КЖ" ? "selected" : ""}>КЖ</option>
              </select>
              <select class="select-box" data-bind="actsStatus" title="Фильтр по статусу">
                <option value="all" ${state.actsStatus === "all" ? "selected" : ""}>Статус: все</option>
                <option value="Черновик" ${state.actsStatus === "Черновик" ? "selected" : ""}>Черновик</option>
                <option value="Готов" ${state.actsStatus === "Готов" ? "selected" : ""}>Готов</option>
                <option value="Подписан" ${state.actsStatus === "Подписан" ? "selected" : ""}>Подписан</option>
                <option value="Отменён" ${state.actsStatus === "Отменён" ? "selected" : ""}>Отменён</option>
              </select>
              <span class="cmd-spacer"></span>
              <button class="btn btn-ghost" data-action="demo-excel-paste" title="Симулировать TSV-вставку 2×2 из Excel (Ctrl+V)">Вставить TSV</button>
              <button class="btn btn-ghost ${state.actsFindOpen ? "active" : ""}" data-action="toggle-find-bar" title="Найти и заменить (Ctrl+H)">Замена</button>
              <button class="btn btn-ghost" data-action="toggle-columns-menu" title="Видимые колонки">Колонки ▾</button>
            </div>

            ${(checkedActs.length > 0 || hasMultiCellRange) ? `
              <div class="selection-bar">
                ${hasMultiCellRange ? `
                  <span>Диапазон: <strong>${rng.rows}×${rng.cols} (${rng.cells} яч.)</strong></span>
                  <button class="btn btn-sm" data-action="grid-fill-down" title="Заполнить сверху вниз (Ctrl+D)">Заполнить вниз (Ctrl+D)</button>
                  <button class="btn btn-sm" data-action="grid-clear-range" title="Очистить выделенные ячейки (Del)">Очистить (Del)</button>
                  <input class="input-box" style="width:130px;height:22px;" placeholder="Значение в диапазон…" value="${esc(state.bulkValueInput)}" data-bind="bulkValueInput" />
                  <button class="btn btn-sm" data-action="grid-apply-bulk-val">Заполнить</button>
                  ${checkedActs.length ? `<span class="command-sep"></span>` : ""}
                ` : ""}
                ${checkedActs.length ? `
                  <span>Отмечено ☑: <strong>${checkedActs.length}</strong></span>
                  <button class="btn btn-sm btn-primary" data-action="open-batch">Выпустить (${checkedActs.length})</button>
                  <button class="btn btn-sm" data-action="bulk-copy-acts">Копировать…</button>
                  <select class="select-box" style="height:22px;font-size:var(--fs-xs);" data-action="bulk-set-status">
                    <option value="">Статус…</option>
                    <option value="Черновик">→ Черновик</option>
                    <option value="Готов">→ Готов</option>
                    <option value="Подписан">→ Подписан</option>
                  </select>
                  <button class="btn btn-sm btn-ghost" data-action="clear-checked-acts">Снять ☑</button>
                ` : ""}
              </div>
            ` : ""}

            ${state.actsFindOpen ? `
              <div class="find-bar">
                <input class="input-box" type="text" placeholder="Найти в таблице…" value="${esc(state.actsFindQuery)}" data-bind="actsFindQuery" />
                <input class="input-box" type="text" placeholder="Заменить на…" value="${esc(state.actsReplaceText)}" data-bind="actsReplaceText" />
                <button class="btn btn-sm btn-primary" data-action="run-replace-all">Заменить все</button>
                <span class="muted" style="font-size:var(--fs-xs);">Немодальная полоса · таблица остаётся активной</span>
                <button class="btn btn-sm btn-ghost" style="margin-left:auto;" data-action="toggle-find-bar">✕</button>
              </div>
            ` : ""}

            ${activeFilters.length ? `
              <div class="filter-chips">
                <span class="muted">Фильтры:</span>
                ${activeFilters.map((f) => `<span class="chip">${esc(f.label)} <button data-clear-filter="${f.key}">×</button></span>`).join("")}
                <button class="btn btn-sm btn-ghost" data-action="clear-all-act-filters">Сбросить</button>
              </div>
            ` : ""}

            <div class="grid-scroll">
              <table class="datagrid" id="acts-datagrid">
                <thead>
                  <tr>
                    <th style="width:36px;text-align:right;">#</th>
                    <th style="width:28px;text-align:center;" data-stop="1">
                      <input type="checkbox" ${checkedActs.length === acts.length && acts.length > 0 ? "checked" : ""} data-action="toggle-all-acts" title="Отметить все для пакета" />
                    </th>
                    ${visCols.map((c) => `<th style="width:${c.w};" data-sort="${c.key}">${esc(c.label)}${state.actsSort.key === c.key ? (state.actsSort.dir > 0 ? " ↑" : " ↓") : ""}</th>`).join("")}
                  </tr>
                </thead>
                <tbody>
                  ${gridRowsHtml || `<tr><td colspan="${visCols.length + 2}" style="text-align:center;padding:24px;" class="muted">Записей нет или они скрыты фильтром.</td></tr>`}
                </tbody>
              </table>
            </div>

            <div class="grid-footer">
              <span>Показано: ${filtered.length} из ${acts.length} · Диапазон: ${rng.rows}×${rng.cols} (${rng.cells} яч.) · Отмечено ☑: ${checkedActs.length}</span>
              <span>Excel: F2 / ввод — правка ячейки · Shift+клик — диапазон · Ctrl+D — вниз · Del — очистить</span>
            </div>
          </div>
        </section>

        <div class="splitter ${state.inspectorVisible ? "" : "hidden-pane"}" id="main-splitter" title="Потяните для изменения ширины инспектора"></div>
        ${renderActInspector(activeAct)}
      </div>
    `;
  }

  function renderActInspector(act) {
    if (!act) return `<aside class="inspector ${state.inspectorVisible ? "" : "hidden-pane"}"></aside>`;
    const val = validateAct(act);
    const prev = buildActPreview(act, val);
    const rds = curDesignDocs(), mats = curMaterials(), schs = curSchemes();
    const sigCount = Object.values(act.signatories).filter(Boolean).length;
    const rdCount = act.designLinks.length;
    const matCount = act.materialLinks.length;
    const schCount = act.schemeIds.length + act.protocolIds.length;
    const p6Count = act.normativeIds.length + act.customNormatives.length + act.designLinks.filter((l) => l.inPoint6).length;

    const missingIds = new Set(val.missingSections.map((m) => m.id));
    const secStatus = (secId) => {
      if (val.errors.some((e) => e.section === secId)) return "has-err";
      if (val.warnings.some((w) => w.section === secId)) return "has-warn";
      if (missingIds.has(secId)) return "is-empty";
      return "";
    };

    const outlineItems = [
      { id: "head", label: "Шапка", cnt: "" },
      { id: "signatories", label: "Подпис.", cnt: sigCount },
      { id: "p1", label: "п.1", cnt: "" },
      { id: "p2", label: "п.2", cnt: rdCount },
      { id: "p3", label: "п.3", cnt: matCount },
      { id: "p4", label: "п.4", cnt: schCount },
      { id: "p5", label: "п.5", cnt: "" },
      { id: "p6", label: "п.6", cnt: p6Count },
      { id: "p7", label: "п.7", cnt: "" },
      { id: "apps", label: "Прил.", cnt: act.historyRevisions.length || "" },
      { id: "check", label: val.errors.length ? `Ошибки (${val.errors.length})` : "✓ Готов", cnt: "" }
    ];

    const isLocked = act.status === "Подписан" || act.status === "Отменён";
    const lockAttr = isLocked ? "disabled" : "";
    const widthStyle = !state.inspectorFullscreen ? `style="width:${state.inspectorWidth}px;"` : "";
    const anyOpen = Object.values(state.actOpenSections).some(Boolean);

    // Compact summary generator for collapsed state (Requirement #1: compact view of filled info + edit)
    const secWrap = (id, num, title, badgeHtml, summaryText, bodyHtml) => {
      const open = !!state.actOpenSections[id];
      const st = secStatus(id);
      const cls = st === "has-err" ? "sec-err" : (st === "has-warn" ? "sec-warn" : "");
      return `
        <section class="acc-section ${open ? "open" : ""} ${cls}" id="act-sec-${id}">
          <button class="acc-header" data-toggle-act-sec="${id}">
            <span class="acc-chevron">▶</span>
            <span class="acc-num">${num}</span>
            <span class="acc-title">${title}</span>
            <span class="acc-badges">${badgeHtml}</span>
          </button>
          <div class="acc-summary" data-toggle-act-sec="${id}" title="Нажмите для редактирования секции">
            <span class="acc-summary-text">${esc(summaryText)}</span>
            <span class="acc-summary-edit">${isLocked ? "Просмотр" : "Править"}</span>
          </div>
          <div class="acc-body">${bodyHtml}</div>
        </section>`;
    };

    let lifecycleBtn = "";
    if (act.status === "Готов") lifecycleBtn = `<button class="btn btn-sm" data-act-lifecycle="sign">Подписать</button>`;
    else if (act.status === "Подписан") lifecycleBtn = `<button class="btn btn-sm" data-act-lifecycle="correct">Корректировать</button>`;
    else if (act.status === "Отменён") lifecycleBtn = `<button class="btn btn-sm" data-act-lifecycle="reopen">В черновик</button>`;
    else lifecycleBtn = `<button class="btn btn-sm" data-act-lifecycle="cancel">Отменить</button>`;

    const sigSummary = DATA.signatoryRoles.map((r) => {
      const p = DATA.people.find((x) => x.id === act.signatories[r.key]);
      return p ? `${p.fullName.split(" ")[0]} (${r.key === "CustomerSupervisor" ? "ТНЗ" : r.key === "GeneralContractor" ? "Г" : r.key === "GeneralContractorSupervisor" ? "ТНГ" : r.key === "Designer" ? "Пр" : "Пд"})` : null;
    }).filter(Boolean).join(", ") || "Подписанты не назначены";

    return `
      <aside class="inspector ${state.inspectorVisible ? "" : "hidden-pane"}" ${widthStyle}>
        <div class="inspector-head">
          <div class="inspector-head-row">
            <div class="inspector-title">
              <span class="truncate">${esc(act.actKind)} № ${esc(act.finalNumber)}</span>
              ${statusPill(act.status)}
              <span class="pill pill-neutral">Ред. ${act.revision}</span>
            </div>
            <div style="display:flex;gap:3px;">
              <button class="btn btn-ghost btn-icon btn-sm" data-action="toggle-inspector-full" title="${state.inspectorFullscreen ? "Вернуть к таблице" : "На весь экран"}">
                ${state.inspectorFullscreen ? ICO.collapse : ICO.expand}
              </button>
              <button class="btn btn-ghost btn-icon btn-sm" data-action="toggle-inspector" title="Скрыть инспектор (Alt+Enter)">✕</button>
            </div>
          </div>
          <div class="inspector-subtitle" title="${esc(act.workName)}">${esc(act.workName)}</div>
          <div class="inspector-actions">
            <button class="btn btn-sm btn-primary" data-action="release-single">Окончательный выпуск</button>
            <button class="btn btn-sm" data-action="draft-single">Черновик</button>
            ${lifecycleBtn}
            ${val.missingSections.length ? `
              <button class="btn btn-sm" style="border-color:var(--warn-dot);color:var(--warn-text);background:var(--warn-bg);" data-action="jump-next-missing" title="Последовательно перейти к незаполненным или ошибочным пунктам">
                → Незаполненные (${val.missingSections.length})
              </button>` : `<span class="pill pill-ready">Все пункты заполнены</span>`}
            <button class="btn btn-sm btn-ghost" data-action="toggle-all-act-sec" title="Переключить: компактная сводка / раскрыть все">
              ${anyOpen ? "Свернуть в сводку" : "Раскрыть все"}
            </button>
          </div>
        </div>

        <div class="outline-strip" title="Порядок пунктов шаблона АОСР (пунктир — не заполнено, красный — ошибка)">
          ${outlineItems.map((it) => `
            <button class="outline-pill ${secStatus(it.id)} ${state.actOpenSections[it.id] ? "active" : ""}" data-jump-sec="${it.id}">
              <span>${it.label}</span>${it.cnt !== "" ? `<span class="cnt">${it.cnt}</span>` : ""}
            </button>`).join("")}
        </div>

        <div class="inspector-body" id="act-inspector-scroll">
          ${isLocked ? `
            <div class="banner banner-warn">
              <span>${act.status === "Подписан" ? "Подписанная редакция защищена от правки." : "Отменённый акт заблокирован."}</span>
              ${lifecycleBtn}
            </div>` : ""}

          ${secWrap("head", "Шапка", "Номер, дата акта и статус", `<span class="pill ${!parseRuDate(act.actDate) ? "pill-err" : "pill-neutral"}">${esc(act.actDate || "нет даты")}</span>`,
            `${act.actKind} № ${act.finalNumber} от ${act.actDate || "—"} · ${act.status}${act.note ? " · " + act.note : ""}`, `
            <div class="form-grid cols-3">
              <div class="field"><label>Вид</label><select data-act-field="actKind" ${lockAttr}><option selected>АОСР</option></select></div>
              <div class="field"><label>Порядковый №</label><input type="number" value="${esc(act.number)}" data-act-field="number" ${lockAttr} /></div>
              <div class="field"><label>Суффикс</label><input type="text" value="${esc(act.suffix)}" data-act-field="suffix" ${lockAttr} /></div>
              <div class="field ${!parseRuDate(act.actDate) ? "has-error" : ""}"><label>Дата акта *</label><input type="text" value="${esc(act.actDate)}" placeholder="11.10.2026" data-act-field="actDate" ${lockAttr} /></div>
              <div class="field span-2"><label>Примечание</label><input type="text" value="${esc(act.note)}" data-act-field="note" ${lockAttr} /></div>
            </div>
            <div class="muted" style="font-size:var(--fs-xs);">${esc(act.releaseInfo)}</div>
          `)}

          ${secWrap("signatories", "Подпис.", "Представители (подписанты)", `<span class="pill ${secStatus("signatories") === "has-err" ? "pill-err" : "pill-neutral"}">${sigCount}/${DATA.signatoryRoles.length}</span>`,
            sigSummary, `
            <div class="form-grid cols-1">
              ${DATA.signatoryRoles.map((role) => {
                const cur = act.signatories[role.key] || "";
                return `
                  <div class="field ${role.required && !cur ? "has-error" : ""}">
                    <label>${esc(role.label)} ${role.required ? "*" : ""}</label>
                    <div style="display:flex;gap:4px;">
                      <select data-act-signatory="${role.key}" ${lockAttr}>
                        <option value="">— не назначен —</option>
                        ${DATA.people.map((p) => `<option value="${p.id}" ${cur === p.id ? "selected" : ""}>${esc(p.fullName)} — ${esc(p.position)} (${esc(p.orgName)})</option>`).join("")}
                      </select>
                      <button class="btn btn-sm" data-action="quick-add-person" title="Добавить представителя" ${lockAttr}>+</button>
                    </div>
                  </div>`;
              }).join("")}
            </div>
          `)}

          ${secWrap("p1", "п. 1", "К освидетельствованию предъявлены работы", `<span class="pill pill-neutral">${esc(act.volume ? `${act.volume} ${act.unit}` : "без объёма")}</span>`,
            prev.p1, `
            <div class="form-grid">
              <div class="field span-2 ${!act.workName.trim() ? "has-error" : ""}"><label>Наименование работ *</label><textarea data-act-field="workName" ${lockAttr}>${esc(act.workName)}</textarea></div>
              <div class="field"><label>Помещение / участок</label><input type="text" value="${esc(act.location)}" data-act-field="location" ${lockAttr} /></div>
              <div class="field"><label>Уровень 2</label><input type="text" value="${esc(act.level2)}" data-act-field="level2" ${lockAttr} /></div>
              <div class="field"><label>Отметка / этаж</label><input type="text" value="${esc(act.level)}" data-act-field="level" ${lockAttr} /></div>
              <div class="field"><label>В осях</label><input type="text" value="${esc(act.axes)}" data-act-field="axes" ${lockAttr} /></div>
              <div class="field"><label>Объём</label><input type="text" value="${esc(act.volume)}" data-act-field="volume" ${lockAttr} /></div>
              <div class="field"><label>Ед. изм.</label><input type="text" value="${esc(act.unit)}" data-act-field="unit" ${lockAttr} /></div>
            </div>
            <div class="preview-box"><strong>В акте (п. 1):</strong> ${esc(prev.p1)}</div>
          `)}

          ${secWrap("p2", "п. 2", "Проектная и рабочая документация (РД)", `<span class="pill pill-neutral">${rdCount}</span>`,
            prev.p2, `
            <div class="link-list">
              ${act.designLinks.map((l) => {
                const d = rds.find((x) => x.id === l.rdId);
                if (!d) return "";
                return `
                  <div class="link-card">
                    <div class="link-card-top">
                      <div><div class="link-card-title">${esc(d.code)} · ${esc(d.revision)}</div><div class="link-card-meta">${esc(d.section)} (${esc(d.sheets)})</div></div>
                      <button class="btn btn-sm btn-ghost" data-remove-rd="${d.id}" ${lockAttr}>✕</button>
                    </div>
                    <div style="display:flex;gap:10px;font-size:var(--fs-xs);">
                      <label><input type="checkbox" ${l.inPoint2 ? "checked" : ""} data-rd-flag="${d.id}:p2" ${lockAttr}/> В п. 2</label>
                      <label><input type="checkbox" ${l.inPoint6 ? "checked" : ""} data-rd-flag="${d.id}:p6" ${lockAttr}/> В п. 6</label>
                    </div>
                  </div>`;
              }).join("") || `<div class="muted" style="font-size:var(--fs-xs);">РД не привязана.</div>`}
            </div>
            <button class="btn btn-sm" data-toggle-picker="rd" ${lockAttr}>+ Подобрать РД</button>
            ${state.actActivePicker === "rd" ? `
              <div class="picker-box"><div class="picker-list">
                ${rds.filter((d) => d.state === "действует" && !act.designLinks.some((l) => l.rdId === d.id)).map((d) => `
                  <div class="picker-row"><span><strong>${esc(d.code)}</strong> · ${esc(d.section)}</span><button class="btn btn-sm btn-primary" data-add-rd="${d.id}">+</button></div>`).join("") || `<div class="muted" style="font-size:var(--fs-xs);">Все действующие РД добавлены.</div>`}
              </div></div>` : ""}
          `)}

          ${secWrap("p3", "п. 3", "Материалы и документы о качестве", `${val.needsMatRegistry ? `<span class="pill pill-info">Реестр</span>` : ""}<span class="pill ${secStatus("p3") === "has-warn" ? "pill-draft" : "pill-neutral"}">${matCount} мат. · ${val.matDocCount} док.</span>`,
            prev.p3, `
            ${val.needsMatRegistry ? `<div class="banner banner-info">Документов > 5 — формируется XLSX-реестр материалов (Приложение № 1).</div>` : ""}
            <div class="link-list">
              ${act.materialLinks.map((ml) => {
                const m = mats.find((x) => x.id === ml.matId) || DATA.materials.find((x) => x.id === ml.matId);
                if (!m) return "";
                return `
                  <div class="link-card">
                    <div class="link-card-top">
                      <div><div class="link-card-title">${esc(ml.nameOverride || m.displayName)}</div><div class="link-card-meta">${esc(m.manufacturer)} · док.: ${ml.docIds.length}/${m.documents.length}</div></div>
                      <div class="link-card-actions">
                        <button class="btn btn-sm btn-ghost" data-jump-mat="${m.id}" title="К материалу">↗</button>
                        <button class="btn btn-sm btn-ghost" data-remove-act-mat="${m.id}" ${lockAttr}>✕</button>
                      </div>
                    </div>
                    ${m.documents.map((doc) => `
                      <label class="doc-check-row">
                        <input type="checkbox" ${ml.docIds.includes(doc.id) ? "checked" : ""} data-toggle-act-mdoc="${m.id}:${doc.id}" ${lockAttr} />
                        <span class="truncate">${esc(doc.kind)} № ${esc(doc.number)} (${esc(doc.docDate)})</span>
                        ${doc.validityState === "Срок истёк" ? `<span class="pill pill-err">Истёк</span>` : ""}
                        ${doc.fileState === "Не прикреплён" ? `<span class="pill pill-draft">Нет файла</span>` : ""}
                      </label>`).join("")}
                  </div>`;
              }).join("") || `<div class="muted" style="font-size:var(--fs-xs);">Материалы не добавлены.</div>`}
            </div>
            <button class="btn btn-sm" data-toggle-picker="mat" ${lockAttr}>+ Подобрать материалы</button>
            ${state.actActivePicker === "mat" ? `
              <div class="picker-box"><div class="picker-list">
                ${mats.filter((m) => m.scope === "object" && !act.materialLinks.some((l) => l.matId === m.id)).map((m) => `
                  <div class="picker-row"><span>${esc(m.displayName)}</span><button class="btn btn-sm btn-primary" data-add-act-mat="${m.id}">+</button></div>`).join("") || `<div class="muted" style="font-size:var(--fs-xs);">Все материалы объекта добавлены.</div>`}
              </div></div>` : ""}
          `)}

          ${secWrap("p4", "п. 4", "Исполнительные схемы (4.1) и испытания (4.2)", `${val.needsSchemeRegistry ? `<span class="pill pill-info">Реестр</span>` : ""}<span class="pill pill-neutral">${act.schemeIds.length} сх. · ${act.protocolIds.length} пр.</span>`,
            prev.p4, `
            ${val.needsSchemeRegistry ? `<div class="banner banner-info">Схем и протоколов > 5 (${val.supportingCount}) — общий XLSX-реестр.</div>` : ""}
            <div class="link-list">
              ${[...act.schemeIds, ...act.protocolIds].map((sid) => {
                const s = schs.find((x) => x.id === sid);
                if (!s) return "";
                return `<div class="picker-row"><span><strong>${esc(s.number)}</strong> · ${esc(s.title)}</span><button class="btn btn-sm btn-ghost" data-remove-act-sch="${s.id}" ${lockAttr}>✕</button></div>`;
              }).join("") || `<div class="muted" style="font-size:var(--fs-xs);">Не привязаны.</div>`}
            </div>
            <button class="btn btn-sm" data-toggle-picker="sch" ${lockAttr}>+ Подобрать схемы/протоколы</button>
            ${state.actActivePicker === "sch" ? `
              <div class="picker-box"><div class="picker-list">
                ${schs.filter((s) => !act.schemeIds.includes(s.id) && !act.protocolIds.includes(s.id)).map((s) => `
                  <div class="picker-row"><span><strong>${esc(s.number)}</strong> · ${esc(s.title)}</span><button class="btn btn-sm btn-primary" data-add-act-sch="${s.id}">+</button></div>`).join("") || `<div class="muted" style="font-size:var(--fs-xs);">Всё добавлено.</div>`}
              </div></div>` : ""}
          `)}

          ${secWrap("p5", "п. 5", "Даты начала и окончания работ", `<span class="pill ${secStatus("p5") === "has-err" ? "pill-err" : "pill-neutral"}">${esc(act.startDate || "?")} – ${esc(act.endDate || "?")}</span>`,
            `Начало: ${act.startDate || "не задано"} · Окончание: ${act.endDate || "не задано"}`, `
            <div class="form-grid">
              <div class="field ${!parseRuDate(act.startDate) ? "has-error" : ""}"><label>Дата начала *</label><input type="text" value="${esc(act.startDate)}" placeholder="05.10.2026" data-act-field="startDate" ${lockAttr} /></div>
              <div class="field ${(!parseRuDate(act.endDate) || (parseRuDate(act.startDate) && parseRuDate(act.endDate) && parseRuDate(act.endDate) < parseRuDate(act.startDate))) ? "has-error" : ""}"><label>Дата окончания *</label><input type="text" value="${esc(act.endDate)}" placeholder="10.10.2026" data-act-field="endDate" ${lockAttr} /></div>
            </div>
            ${val.errors.filter((e) => e.section === "p5").map((e) => `<div class="field-err-msg">⚠ ${esc(e.text)}</div>`).join("")}
          `)}

          ${secWrap("p6", "п. 6", "Нормативы (НТД) и разделы РД", `<span class="pill pill-neutral">${p6Count}</span>`,
            prev.p6, `
            <div class="link-list">
              ${act.normativeIds.map((nid) => {
                const n = DATA.normatives.find((x) => x.id === nid);
                return n ? `<div class="picker-row"><span><strong>${esc(n.code)}</strong> — ${esc(n.title)}</span><button class="btn btn-sm btn-ghost" data-remove-act-ntd="${n.id}" ${lockAttr}>✕</button></div>` : "";
              }).join("")}
            </div>
            <button class="btn btn-sm" data-toggle-picker="ntd" ${lockAttr}>+ Подобрать НТД</button>
            ${state.actActivePicker === "ntd" ? `
              <div class="picker-box"><div class="picker-list">
                ${DATA.normatives.filter((n) => !act.normativeIds.includes(n.id)).map((n) => `
                  <div class="picker-row"><span><strong>${esc(n.code)}</strong> · ${esc(n.title)}</span><button class="btn btn-sm btn-primary" data-add-act-ntd="${n.id}">+</button></div>`).join("")}
              </div></div>` : ""}
          `)}

          ${secWrap("p7", "п. 7", "Разрешается производство последующих работ", `<span class="pill ${act.nextWorks ? "pill-neutral" : "pill-draft"}">${act.nextWorks ? "Заполнено" : "Пусто"}</span>`,
            act.nextWorks || "Не заполнено", `
            <div class="field"><label>Наименование последующих работ</label><textarea data-act-field="nextWorks" ${lockAttr}>${esc(act.nextWorks)}</textarea></div>
          `)}

          ${secWrap("apps", "Прил.", "Доп. сведения, экземпляры и редакции", `<span class="pill pill-neutral">${act.copies} экз.</span>`,
            `${act.copies} экз.${act.additionalInfo ? " · " + act.additionalInfo : ""}${act.historyRevisions.length ? " · Редакций: " + act.historyRevisions.length : ""}`, `
            <div class="form-grid">
              <div class="field span-2"><label>Дополнительные сведения</label><textarea data-act-field="additionalInfo" ${lockAttr}>${esc(act.additionalInfo)}</textarea></div>
              <div class="field"><label>Экземпляров</label><input type="number" min="1" max="20" value="${esc(act.copies)}" data-act-field="copies" ${lockAttr} /></div>
              <div class="field"><label>Приложения вручную</label><input type="text" value="${esc(act.manualAppendices)}" data-act-field="manualAppendices" ${lockAttr} /></div>
            </div>
            ${act.historyRevisions.map((hr) => `<div class="picker-row"><span><strong>Ред. ${hr.rev}</strong> · ${esc(hr.date)}</span><button class="btn btn-sm" data-reproduce-rev="${hr.rev}">Воспроизвести</button></div>`).join("")}
          `)}

          ${secWrap("check", "✓", "Проверка готовности к выпуску", val.errors.length ? `<span class="pill pill-err">Ошибок: ${val.errors.length}</span>` : (val.warnings.length ? `<span class="pill pill-draft">Предупр.: ${val.warnings.length}</span>` : `<span class="pill pill-ready">Готов</span>`),
            val.errors.length ? `Блокирующих ошибок: ${val.errors.length}` : (val.warnings.length ? `Предупреждений: ${val.warnings.length}` : "Замечаний нет, готов к выпуску"), `
            ${val.issues.length ? `
              <div class="link-list">
                ${val.issues.map((iss) => `
                  <div class="banner ${iss.level === "err" ? "banner-err" : "banner-warn"}">
                    <span>${iss.level === "err" ? "⛔" : "⚠"} ${esc(iss.text)}</span>
                    <button class="btn btn-sm" data-jump-sec="${iss.section}">К пункту</button>
                  </div>`).join("")}
              </div>` : `<div class="banner banner-ok"><span>✓ Все проверки уровня 3 выполнены. Акт готов к официальному выпуску.</span></div>`}
          `)}
        </div>
      </aside>
    `;
  }

  // ==================== MATERIALS: OBJECT REGISTRY + ALL OBJECT DOCS + LIBRARY + INSPECTOR ====================
  function getAllObjectMaterialDocs() {
    const acts = curActs();
    const rows = [];
    for (const m of curMaterials().filter((x) => x.scope === "object")) {
      for (const d of m.documents) {
        const actsCount = acts.filter((a) => a.materialLinks.some((ml) => ml.matId === m.id && ml.docIds.includes(d.id))).length;
        rows.push({ key: `${m.id}:${d.id}`, mat: m, doc: d, actsCount });
      }
    }
    return rows;
  }

  function renderMaterialsWorkspace() {
    const mats = curMaterials();
    const objMats = mats.filter((m) => m.scope === "object");
    const allDocsRaw = getAllObjectMaterialDocs();
    const widthStyle = !state.inspectorFullscreen ? `style="width:${state.inspectorWidth}px;"` : "";

    // View A: Full-width documents table for ONE selected material
    const activeMat = mats.find((m) => m.id === state.selectedMaterialId) || SHARED_LIBRARY_MATERIALS.find((m) => m.id === state.selectedMaterialId) || objMats[0] || SHARED_LIBRARY_MATERIALS[0];
    if (activeMat) state.selectedMaterialId = activeMat.id;

    if (state.materialsDocsTableMode && activeMat) {
      return `
        <div class="workspace-split">
          <section class="registry-pane">
            <div class="section-head">
              <div class="section-title-group">
                <button class="btn" data-action="close-mat-docs-table">← К реестру материалов</button>
                <h1 class="section-title">Документы материала: ${esc(activeMat.displayName)}</h1>
                <span class="pill pill-neutral">${activeMat.documents.length}</span>
              </div>
              <div class="section-actions">
                <button class="btn btn-primary" data-action="demo-attach-doc">+ Прикрепить файлы…</button>
                <button class="btn" data-action="open-ai">Распознать (AI)…</button>
              </div>
            </div>
            <div class="table-card">
              <div class="command-bar">
                <button class="btn" data-action="demo-add-doc">+ Строка документа</button>
                <span class="command-sep"></span>
                <span class="muted">Полноширинный табличный режим массового редактирования (Ctrl+C / Ctrl+V)</span>
              </div>
              <div class="grid-scroll">
                <table class="datagrid">
                  <thead>
                    <tr>
                      <th style="width:32px;" class="num">#</th>
                      <th style="width:165px;">Тип документа</th>
                      <th style="width:155px;">Номер</th>
                      <th style="width:100px;">Дата док. / с</th>
                      <th style="width:100px;">Действует до</th>
                      <th style="width:118px;">Смысл даты</th>
                      <th style="width:52px;" class="num">Лист.</th>
                      <th style="width:200px;">Файл</th>
                      <th style="width:108px;">Состояние</th>
                      <th style="width:145px;">OCR / AI</th>
                      <th style="width:125px;">Источник</th>
                    </tr>
                  </thead>
                  <tbody>
                    ${activeMat.documents.map((d, i) => `
                      <tr class="${d.attention ? "row-warn" : ""}">
                        <td class="num muted">${i + 1}</td>
                        <td><input class="input-box" style="width:100%;height:20px;" value="${esc(d.kind)}" data-edit-mdoc="${activeMat.id}:${d.id}:kind" /></td>
                        <td><input class="input-box mono" style="width:100%;height:20px;" value="${esc(d.number)}" data-edit-mdoc="${activeMat.id}:${d.id}:number" /></td>
                        <td><input class="input-box mono" style="width:100%;height:20px;" value="${esc(d.docDate)}" data-edit-mdoc="${activeMat.id}:${d.id}:docDate" /></td>
                        <td><input class="input-box mono" style="width:100%;height:20px;" value="${esc(d.validUntil)}" placeholder="бессрочно" data-edit-mdoc="${activeMat.id}:${d.id}:validUntil" /></td>
                        <td class="muted">${esc(d.dateMeaning)}</td>
                        <td class="num mono">${d.sheets}</td>
                        <td class="truncate">${esc(d.file || "— нет файла —")}</td>
                        <td>${statusPill(d.validityState === "Срок истёк" ? "Срок истёк" : d.fileState)}</td>
                        <td class="muted">${esc(d.ocrStatus)}</td>
                        <td class="muted">${esc(d.source)}</td>
                      </tr>`).join("")}
                  </tbody>
                </table>
              </div>
              <div class="grid-footer"><span>Документов: ${activeMat.documents.length}</span><span>Массовое редактирование документов одного материала</span></div>
            </div>
          </section>
        </div>`;
    }

    // View B (NEW in H.2.1 Req #2): General Registry of ALL Material Documents of the Object!
    if (state.materialsMode === "all-docs") {
      let docs = allDocsRaw;
      if (state.allDocsFilter === "expired") docs = docs.filter((x) => x.doc.validityState === "Срок истёк");
      if (state.allDocsFilter === "nofile") docs = docs.filter((x) => x.doc.fileState === "Не прикреплён");
      if (state.allDocsFilter === "attention") docs = docs.filter((x) => x.doc.attention);
      if (state.allDocsFilter === "library") docs = docs.filter((x) => x.doc.source.includes("общей"));
      if (state.allDocsFilter === "party") docs = docs.filter((x) => x.doc.source.includes("партия"));
      if (state.materialsSearch.trim()) {
        const q = state.materialsSearch.trim().toLowerCase();
        docs = docs.filter((x) => `${x.mat.displayName} ${x.doc.kind} ${x.doc.number} ${x.doc.file} ${x.doc.issuer}`.toLowerCase().includes(q));
      }
      const selEntry = docs.find((x) => x.key === state.selectedAllDocKey) || docs[0];
      if (selEntry) state.selectedAllDocKey = selEntry.key;

      return `
        <div class="workspace-split ${state.inspectorFullscreen ? "inspector-fullscreen" : ""}">
          <section class="registry-pane">
            <div class="section-head">
              <div class="section-title-group">
                <h1 class="section-title">Материалы</h1>
                <div class="segmented">
                  <button data-mat-mode="object">На объекте (${objMats.length})</button>
                  <button class="active" data-mat-mode="all-docs">Все документы объекта (${allDocsRaw.length})</button>
                  <button data-mat-mode="library">Общая библиотека (${SHARED_LIBRARY_MATERIALS.length})</button>
                </div>
              </div>
              <div class="section-actions">
                <button class="btn btn-primary" data-action="open-ai">Распознать (AI / OCR)…</button>
                <button class="btn ${state.inspectorVisible ? "btn-ghost active" : ""}" data-action="toggle-inspector">${ICO.inspector} <span>${state.inspectorVisible ? "Скрыть" : "Инспектор"}</span></button>
              </div>
            </div>

            <div class="table-card">
              <div class="command-bar">
                <span class="search-wrap">
                  <span class="s-ico">${ICO.search}</span>
                  <input class="input-box" type="text" value="${esc(state.materialsSearch)}" placeholder="Поиск по документам, номерам…" data-bind="materialsSearch" />
                </span>
                <select class="select-box" data-bind="allDocsFilter">
                  <option value="all" ${state.allDocsFilter === "all" ? "selected" : ""}>Все документы (${allDocsRaw.length})</option>
                  <option value="expired" ${state.allDocsFilter === "expired" ? "selected" : ""}>Срок истёк</option>
                  <option value="nofile" ${state.allDocsFilter === "nofile" ? "selected" : ""}>Без прикреплённого файла</option>
                  <option value="attention" ${state.allDocsFilter === "attention" ? "selected" : ""}>Требуют сверки / внимания</option>
                  <option value="library" ${state.allDocsFilter === "library" ? "selected" : ""}>Из общей библиотеки</option>
                  <option value="party" ${state.allDocsFilter === "party" ? "selected" : ""}>Объект / партия</option>
                </select>
                <span class="cmd-spacer"></span>
                <button class="btn btn-ghost" data-action="demo-export-materials">Выгрузить документы…</button>
              </div>
              <div class="grid-scroll">
                <table class="datagrid">
                  <thead>
                    <tr>
                      <th style="width:32px;" class="num">#</th>
                      <th style="width:210px;">Материал объекта</th>
                      <th style="width:155px;">Тип документа</th>
                      <th style="width:155px;">Номер</th>
                      <th style="width:94px;">Дата док.</th>
                      <th style="width:94px;">Действ. до</th>
                      <th style="width:110px;">Срок / Файл</th>
                      <th style="width:140px;">OCR / Статус</th>
                      <th style="width:52px;" class="num">Актов</th>
                      <th style="width:125px;">Источник</th>
                    </tr>
                  </thead>
                  <tbody>
                    ${docs.map((x, idx) => `
                      <tr class="${selEntry && selEntry.key === x.key ? "selected" : ""} ${x.doc.attention || x.doc.validityState === "Срок истёк" ? "row-warn" : ""}" data-select-alldoc="${x.key}">
                        <td class="num muted">${idx + 1}</td>
                        <td title="${esc(x.mat.displayName)}" style="font-weight:500;">${esc(x.mat.displayName)}</td>
                        <td>${esc(x.doc.kind)}</td>
                        <td class="mono" style="font-weight:600;">${esc(x.doc.number)}</td>
                        <td class="mono">${esc(x.doc.docDate)}</td>
                        <td class="mono">${esc(x.doc.validUntil || "—")}</td>
                        <td>${statusPill(x.doc.validityState === "Срок истёк" ? "Срок истёк" : x.doc.fileState)}</td>
                        <td class="muted">${esc(x.doc.ocrStatus)}</td>
                        <td class="num mono">${x.actsCount}</td>
                        <td class="muted">${esc(x.doc.source)}</td>
                      </tr>`).join("") || `<tr><td colspan="10" style="text-align:center;padding:24px;" class="muted">Документов по выбранному фильтру нет.</td></tr>`}
                  </tbody>
                </table>
              </div>
              <div class="grid-footer">
                <span>Показано документов: ${docs.length} из ${allDocsRaw.length} (сводный реестр всех материалов объекта)</span>
                <span>Клик открывает карточку документа в инспекторе</span>
              </div>
            </div>
          </section>

          <div class="splitter ${state.inspectorVisible ? "" : "hidden-pane"}" id="main-splitter"></div>
          <aside class="inspector ${state.inspectorVisible ? "" : "hidden-pane"}" ${widthStyle}>
            ${selEntry ? `
              <div class="inspector-head">
                <div class="inspector-head-row">
                  <div class="inspector-title"><span class="truncate">${esc(selEntry.doc.kind)} № ${esc(selEntry.doc.number)}</span></div>
                  <button class="btn btn-ghost btn-icon btn-sm" data-action="toggle-inspector">✕</button>
                </div>
                <div class="inspector-subtitle">Материал: ${esc(selEntry.mat.displayName)}</div>
                <div class="inspector-actions">
                  <button class="btn btn-sm btn-primary" data-jump-mat="${selEntry.mat.id}">К материалу ↗</button>
                  <button class="btn btn-sm" data-action="demo-attach-doc">Прикрепить / заменить PDF</button>
                  <button class="btn btn-sm" data-action="open-ai">Проверить OCR</button>
                </div>
              </div>
              <div class="inspector-body">
                ${selEntry.doc.attentionNote ? `<div class="banner banner-warn"><span>⚠ ${esc(selEntry.doc.attentionNote)}</span></div>` : ""}
                <div class="settings-card">
                  <h3>Реквизиты и семантика 3 дат</h3>
                  <div class="form-grid">
                    <div class="field span-2"><label>Тип документа</label><input type="text" value="${esc(selEntry.doc.kind)}" /></div>
                    <div class="field"><label>Номер</label><input type="text" class="mono" value="${esc(selEntry.doc.number)}" /></div>
                    <div class="field"><label>Листов</label><input type="number" value="${selEntry.doc.sheets}" /></div>
                    <div class="field"><label>${esc(selEntry.doc.dateMeaning)}</label><input type="text" class="mono" value="${esc(selEntry.doc.docDate)}" /></div>
                    <div class="field"><label>Действует с</label><input type="text" class="mono" value="${esc(selEntry.doc.validFrom)}" placeholder="—" /></div>
                    <div class="field"><label>Действует до</label><input type="text" class="mono" value="${esc(selEntry.doc.validUntil)}" placeholder="бессрочно" /></div>
                    <div class="field"><label>Источник</label><input type="text" value="${esc(selEntry.doc.source)}" readonly /></div>
                    <div class="field span-2"><label>Кем выдан</label><input type="text" value="${esc(selEntry.doc.issuer)}" /></div>
                    <div class="field span-2"><label>Файл на диске (${esc(selEntry.doc.size)})</label><input type="text" value="${esc(selEntry.doc.file || "Не прикреплён")}" readonly /></div>
                  </div>
                </div>
              </div>` : `<div class="inspector-body muted">Выберите документ</div>`}
          </aside>
        </div>`;
    }

    // View C: Materials Registry (Object or Shared Library) + Right Inspector
    const isLib = state.materialsMode === "library";
    let list = isLib ? SHARED_LIBRARY_MATERIALS.slice() : objMats.slice();
    if (state.materialsFilter === "ready") list = list.filter((m) => m.ready && !m.attention);
    if (state.materialsFilter === "attention") list = list.filter((m) => m.attention || !m.ready);
    if (state.materialsFilter === "outdated") list = list.filter((m) => m.snapshotOutdated);
    if (state.materialsSearch.trim()) {
      const q = state.materialsSearch.trim().toLowerCase();
      list = list.filter((m) => `${m.displayName} ${m.brand} ${m.manufacturer} ${m.category}`.toLowerCase().includes(q));
    }

    const linkedActs = activeMat ? curActs().filter((a) => a.materialLinks.some((ml) => ml.matId === activeMat.id)) : [];
    const mSec = (id, title, badge, body) => `
      <section class="acc-section ${state.matOpenSections[id] ? "open" : ""}">
        <button class="acc-header" data-toggle-mat-sec="${id}">
          <span class="acc-chevron">▶</span><span class="acc-title">${title}</span><span class="acc-badges">${badge}</span>
        </button>
        <div class="acc-body">${body}</div>
      </section>`;

    return `
      <div class="workspace-split ${state.inspectorFullscreen ? "inspector-fullscreen" : ""}">
        <section class="registry-pane">
          <div class="section-head">
            <div class="section-title-group">
              <h1 class="section-title">Материалы</h1>
              <div class="segmented">
                <button class="${!isLib ? "active" : ""}" data-mat-mode="object">На объекте (${objMats.length})</button>
                <button data-mat-mode="all-docs">Все документы объекта (${allDocsRaw.length})</button>
                <button class="${isLib ? "active" : ""}" data-mat-mode="library">Общая библиотека (${SHARED_LIBRARY_MATERIALS.length})</button>
              </div>
            </div>
            <div class="section-actions">
              <button class="btn btn-primary" data-action="demo-attach-doc">+ Прикрепить PDF…</button>
              <button class="btn ${state.inspectorVisible ? "btn-ghost active" : ""}" data-action="toggle-inspector">${ICO.inspector} <span>${state.inspectorVisible ? "Скрыть" : "Инспектор"}</span></button>
            </div>
          </div>

          <div class="table-card">
            <div class="command-bar">
              <button class="btn" data-action="add-material">${isLib ? "+ Карточка" : "+ Материал"}</button>
              <span class="command-sep"></span>
              <span class="search-wrap">
                <span class="s-ico">${ICO.search}</span>
                <input class="input-box" type="text" value="${esc(state.materialsSearch)}" placeholder="Поиск материалов…" data-bind="materialsSearch" />
              </span>
              <select class="select-box" data-bind="materialsFilter">
                <option value="all" ${state.materialsFilter === "all" ? "selected" : ""}>Состояние: все</option>
                <option value="ready" ${state.materialsFilter === "ready" ? "selected" : ""}>Готовы к АОСР</option>
                <option value="attention" ${state.materialsFilter === "attention" ? "selected" : ""}>Требуют внимания</option>
                <option value="outdated" ${state.materialsFilter === "outdated" ? "selected" : ""}>Обновление снимка</option>
              </select>
              <span class="cmd-spacer"></span>
              <button class="btn btn-ghost" data-action="open-mat-docs-table">⤢ Документы материала таблицей</button>
              <button class="btn btn-ghost" data-action="demo-export-materials">Выгрузить…</button>
            </div>

            <div class="grid-scroll">
              <table class="datagrid">
                <thead>
                  <tr>
                    <th style="width:32px;" class="num">#</th>
                    <th style="width:265px;">Наименование</th>
                    <th style="width:125px;">Марка / тип</th>
                    <th style="width:155px;">Производитель</th>
                    <th style="width:112px;">Документы</th>
                    <th style="width:130px;">Статус</th>
                    <th style="width:135px;">Происхождение</th>
                  </tr>
                </thead>
                <tbody>
                  ${list.map((m, idx) => {
                    const docFiles = m.documents.filter((d) => d.fileState === "Проверен").length;
                    const stLbl = m.attention ? "Требует внимания" : (m.ready ? "Готов" : "Черновик");
                    return `
                      <tr class="${m.id === state.selectedMaterialId ? "selected" : ""} ${m.attention ? "row-warn" : ""}" data-select-mat="${m.id}">
                        <td class="num muted">${idx + 1}</td>
                        <td title="${esc(m.displayName)}" style="font-weight:500;">${esc(m.displayName)}</td>
                        <td class="muted">${esc(m.brand)}</td>
                        <td class="muted">${esc(m.manufacturer)}</td>
                        <td class="mono">${m.documents.length} док. (${docFiles} PDF)</td>
                        <td>${statusPill(stLbl)}</td>
                        <td>${m.snapshotOutdated ? `<span class="pill pill-info">↻ Обновить снимок</span>` : `<span class="muted">${esc(m.origin)}</span>`}</td>
                      </tr>`;
                  }).join("")}
                </tbody>
              </table>
            </div>
            <div class="grid-footer"><span>Материалов: ${list.length}</span><span>Сводный список всех сертификатов — вкладка «Все документы объекта»</span></div>
          </div>
        </section>

        <div class="splitter ${state.inspectorVisible ? "" : "hidden-pane"}" id="main-splitter"></div>

        <aside class="inspector ${state.inspectorVisible ? "" : "hidden-pane"}" ${widthStyle}>
          ${activeMat ? `
            <div class="inspector-head">
              <div class="inspector-head-row">
                <div class="inspector-title"><span class="truncate">${esc(activeMat.displayName)}</span></div>
                <div style="display:flex;gap:3px;">
                  <button class="btn btn-ghost btn-icon btn-sm" data-action="toggle-inspector-full">${state.inspectorFullscreen ? ICO.collapse : ICO.expand}</button>
                  <button class="btn btn-ghost btn-icon btn-sm" data-action="toggle-inspector">✕</button>
                </div>
              </div>
              <div class="inspector-subtitle">${esc(activeMat.manufacturer)} · ${esc(activeMat.origin)}</div>
              <div class="inspector-actions">
                <button class="btn btn-sm btn-primary" data-action="demo-attach-doc">+ Прикрепить…</button>
                <button class="btn btn-sm" data-action="open-mat-docs-table">⤢ В таблицу</button>
                <button class="btn btn-sm" data-action="open-ai">Распознать (AI)</button>
              </div>
            </div>
            <div class="inspector-body">
              ${activeMat.snapshotOutdated ? `<div class="banner banner-info"><span>↻ ${esc(activeMat.snapshotNote)}</span><button class="btn btn-sm btn-primary" data-action="update-snapshot">Обновить</button></div>` : ""}
              ${mSec("props", "Характеристики и происхождение", `<span class="pill pill-neutral">${esc(activeMat.category)}</span>`, `
                <div class="form-grid">
                  <div class="field span-2"><label>Название на объекте</label><input type="text" value="${esc(activeMat.displayName)}" data-mat-field="displayName" /></div>
                  <div class="field"><label>Марка / тип</label><input type="text" value="${esc(activeMat.brand)}" /></div>
                  <div class="field"><label>Ед. изм.</label><input type="text" value="${esc(activeMat.unit)}" /></div>
                  <div class="field span-2"><label>Происхождение</label><div class="preview-box">${esc(activeMat.origin)} · <strong>${esc(activeMat.canonicalName)}</strong></div></div>
                </div>
              `)}
              ${mSec("docs", "Документы материала", `<span class="pill pill-neutral">${activeMat.documents.length}</span>`, `
                <div class="link-list">
                  ${activeMat.documents.map((doc) => `
                    <div class="link-card ${state.highlightDocId === doc.id ? "doc-highlight" : ""}" id="mat-doc-card-${doc.id}">
                      <div class="link-card-top">
                        <div>
                          <div class="link-card-title">${esc(doc.kind)} № ${esc(doc.number)}</div>
                          <div class="link-card-meta">${esc(doc.dateMeaning)}: ${esc(doc.docDate)}${doc.validUntil ? ` · до ${esc(doc.validUntil)}` : ""} · ${doc.sheets} л.</div>
                          <div class="link-card-meta">${esc(doc.file || "Без файла")} (${esc(doc.size)}) · ${esc(doc.source)}</div>
                        </div>
                        ${statusPill(doc.validityState === "Срок истёк" ? "Срок истёк" : (doc.attention ? "Требует внимания" : doc.fileState))}
                      </div>
                      ${doc.attentionNote ? `<div class="field-err-msg">⚠ ${esc(doc.attentionNote)}</div>` : ""}
                    </div>`).join("")}
                </div>
                <button class="btn btn-sm" data-action="open-mat-docs-table">⤢ Развернуть документы в полноценную таблицу…</button>
              `)}
              ${mSec("acts", "Связанные акты АОСР", `<span class="pill pill-neutral">${linkedActs.length}</span>`, `
                <div class="link-list">
                  ${linkedActs.map((a) => `<div class="picker-row"><span><strong>АОСР № ${esc(a.finalNumber)}</strong> · ${esc(a.workName)}</span><button class="btn btn-sm" data-jump-act="${a.id}">Открыть ↗</button></div>`).join("") || `<div class="muted" style="font-size:var(--fs-xs);">Нет связанных актов.</div>`}
                </div>
              `)}
              ${mSec("history", "История распознавания", `<span class="pill pill-neutral">${activeMat.recognitionHistory.length}</span>`, `
                ${activeMat.recognitionHistory.map((h) => `<div class="link-card"><div class="link-card-top"><div class="link-card-title">${esc(h.docNumber)} · ${esc(h.engine)}</div>${statusPill(h.status === "Применено" ? "Готово" : "На сверке")}</div><div class="link-card-meta">${esc(h.date)} · ${esc(h.confidence)} · ${esc(h.fields)}</div></div>`).join("") || `<div class="muted" style="font-size:var(--fs-xs);">Нет записей.</div>`}
              `)}
            </div>` : ""}
        </aside>
      </div>`;
  }

  // ==================== OTHER 6 SECTIONS ====================
  function renderObjectCard() {
    const { construction, object } = getObjectMeta();
    return `
      <div class="workspace-split"><section class="registry-pane">
        <div class="section-head">
          <div class="section-title-group"><h1 class="section-title">Карточка объекта</h1><span class="pill pill-info">${esc(construction.name)}</span></div>
          <div class="section-actions"><button class="btn btn-primary" data-action="save-object">Сохранить карточку</button></div>
        </div>
        <div class="object-cards-grid">
          <div class="settings-card"><h3>Реквизиты объекта</h3>
            <div class="form-grid cols-1">
              <div class="field"><label>Рабочее название</label><input type="text" value="${esc(object.name)}" /></div>
              <div class="field"><label>Официальное наименование для ИД</label><textarea>${esc(object.officialName)}</textarea></div>
              <div class="field"><label>Адрес</label><input type="text" value="${esc(object.address)}" /></div>
            </div>
          </div>
          <div class="settings-card"><h3>Нумерация и генерация АОСР</h3>
            <div class="form-grid">
              <div class="field"><label>Суффикс по умолчанию</label><input type="text" value="${esc(object.defaultSuffix)}" /></div>
              <div class="field"><label>Экземпляров</label><input type="number" value="${object.defaultCopies}" /></div>
              <div class="field span-2"><label>Порог XLSX-реестра</label><input type="number" value="${object.registryThreshold}" /></div>
            </div>
          </div>
        </div>
      </section></div>`;
  }

  function renderSimpleGridSection(cfg) {
    const q = state.sectionSearch.trim().toLowerCase();
    const rows = q ? cfg.rows.filter((r) => cfg.searchText(r).toLowerCase().includes(q)) : cfg.rows;
    const selected = rows.find((r) => r.id === state[cfg.selKey]) || rows[0];
    if (selected) state[cfg.selKey] = selected.id;
    const widthStyle = !state.inspectorFullscreen ? `style="width:${state.inspectorWidth}px;"` : "";
    return `
      <div class="workspace-split ${state.inspectorFullscreen ? "inspector-fullscreen" : ""}">
        <section class="registry-pane">
          <div class="section-head">
            <div class="section-title-group"><h1 class="section-title">${esc(cfg.title)}</h1><span class="pill pill-neutral">${rows.length}</span></div>
            <div class="section-actions">
              <button class="btn btn-primary" data-action="demo-generic-add">+ ${esc(cfg.addLabel)}</button>
              <button class="btn ${state.inspectorVisible ? "btn-ghost active" : ""}" data-action="toggle-inspector">${ICO.inspector}</button>
            </div>
          </div>
          <div class="table-card">
            <div class="command-bar">
              <span class="search-wrap"><span class="s-ico">${ICO.search}</span><input class="input-box" type="text" value="${esc(state.sectionSearch)}" placeholder="Поиск по разделу…" data-bind="sectionSearch" /></span>
            </div>
            <div class="grid-scroll">
              <table class="datagrid">
                <thead><tr><th style="width:32px;" class="num">#</th>${cfg.cols.map((c) => `<th style="width:${c.w || "220px"};">${esc(c.label)}</th>`).join("")}</tr></thead>
                <tbody>${rows.map((r, i) => `<tr class="${selected && selected.id === r.id ? "selected" : ""}" data-select-generic="${cfg.selKey}:${r.id}"><td class="num muted">${i + 1}</td>${cfg.cols.map((c) => `<td style="width:${c.w || "220px"};">${c.render(r)}</td>`).join("")}</tr>`).join("")}</tbody>
              </table>
            </div>
            <div class="grid-footer"><span>Показано: ${rows.length} из ${cfg.rows.length}</span><span>Единая система Compact</span></div>
          </div>
        </section>
        <div class="splitter ${state.inspectorVisible ? "" : "hidden-pane"}" id="main-splitter"></div>
        <aside class="inspector ${state.inspectorVisible ? "" : "hidden-pane"}" ${widthStyle}>${selected ? cfg.renderInspector(selected) : `<div class="inspector-body muted">Нет записей</div>`}</aside>
      </div>`;
  }

  function renderCurrentSection() {
    if (state.section === "acts") return renderActsWorkspace();
    if (state.section === "materials") return renderMaterialsWorkspace();
    if (state.section === "object") return renderObjectCard();
    if (state.section === "schemes") return renderSimpleGridSection({
      title: "Схемы и протоколы", addLabel: "Схема", rows: curSchemes(), selKey: "selectedSchemeId",
      searchText: (r) => `${r.number} ${r.title} ${r.kind}`,
      cols: [
        { label: "Тип", w: "140px", render: (r) => esc(r.kind) },
        { label: "№", w: "86px", render: (r) => `<strong class="mono">${esc(r.number)}</strong>` },
        { label: "Наименование", w: "280px", render: (r) => esc(r.title) },
        { label: "Дата", w: "90px", render: (r) => `<span class="mono">${esc(r.date)}</span>` },
        { label: "Файл", w: "110px", render: (r) => statusPill(r.fileState) }
      ],
      renderInspector: (r) => `<div class="inspector-head"><div class="inspector-title">${esc(r.number)}</div><div class="inspector-subtitle">${esc(r.kind)}</div></div><div class="inspector-body"><div class="field"><label>Наименование</label><textarea>${esc(r.title)}</textarea></div><div class="field"><label>Файл</label><input type="text" value="${esc(r.file)}" readonly /></div></div>`
    });
    if (state.section === "design") return renderSimpleGridSection({
      title: "Рабочая документация", addLabel: "Запись РД", rows: curDesignDocs(), selKey: "selectedDesignId",
      searchText: (r) => `${r.code} ${r.section} ${r.revision}`,
      cols: [
        { label: "Шифр", w: "115px", render: (r) => `<strong class="mono">${esc(r.code)}</strong>` },
        { label: "Раздел", w: "280px", render: (r) => esc(r.section) },
        { label: "Листы", w: "75px", render: (r) => esc(r.sheets) },
        { label: "Ревизия", w: "75px", render: (r) => esc(r.revision) },
        { label: "Состояние", w: "110px", render: (r) => statusPill(r.state === "действует" ? "Действует" : "Отменён") }
      ],
      renderInspector: (r) => `<div class="inspector-head"><div class="inspector-title">${esc(r.code)} · ${esc(r.revision)}</div></div><div class="inspector-body"><div class="field"><label>Раздел</label><textarea>${esc(r.section)}</textarea></div><div class="field"><label>Файл</label><input type="text" value="${esc(r.file)}" readonly /></div></div>`
    });
    if (state.section === "normative") return renderSimpleGridSection({
      title: "Нормативная документация", addLabel: "НТД", rows: DATA.normatives, selKey: "selectedNormativeId",
      searchText: (r) => `${r.code} ${r.title}`,
      cols: [
        { label: "Обозначение", w: "170px", render: (r) => `<strong class="mono">${esc(r.code)}</strong>` },
        { label: "Наименование", w: "380px", render: (r) => esc(r.title) },
        { label: "Статус", w: "100px", render: () => statusPill("Действует") }
      ],
      renderInspector: (r) => `<div class="inspector-head"><div class="inspector-title">${esc(r.code)}</div></div><div class="inspector-body"><div class="field"><label>Наименование</label><textarea>${esc(r.title)}</textarea></div></div>`
    });
    if (state.section === "people") return renderSimpleGridSection({
      title: "Люди и подписанты", addLabel: "Человек", rows: DATA.people, selKey: "selectedPersonId",
      searchText: (r) => `${r.fullName} ${r.orgName} ${r.position}`,
      cols: [
        { label: "ФИО", w: "195px", render: (r) => `<strong>${esc(r.fullName)}</strong>` },
        { label: "Организация", w: "185px", render: (r) => esc(r.orgName) },
        { label: "Должность", w: "220px", render: (r) => esc(r.position) },
        { label: "Приказ", w: "165px", render: (r) => esc(r.authority) }
      ],
      renderInspector: (r) => `<div class="inspector-head"><div class="inspector-title">${esc(r.fullName)}</div><div class="inspector-subtitle">${esc(r.orgName)}</div></div><div class="inspector-body"><div class="field"><label>НРС</label><input type="text" value="${esc(r.nrs)}" /></div><div class="field"><label>Приказ</label><input type="text" value="${esc(r.authority)}" /></div></div>`
    });
    return renderSimpleGridSection({
      title: "Организации", addLabel: "Организация", rows: DATA.organizations, selKey: "selectedOrgId",
      searchText: (r) => `${r.name} ${r.requisites}`,
      cols: [
        { label: "Наименование", w: "220px", render: (r) => `<strong>${esc(r.name)}</strong>` },
        { label: "Реквизиты", w: "440px", render: (r) => esc(r.requisites) },
        { label: "Происхождение", w: "125px", render: (r) => esc(r.origin) }
      ],
      renderInspector: (r) => `<div class="inspector-head"><div class="inspector-title">${esc(r.name)}</div></div><div class="inspector-body"><div class="field"><label>Реквизиты (как в акте)</label><textarea style="min-height:90px;">${esc(r.requisites)}</textarea></div></div>`
    });
  }

  // ==================== STATUS BAR & BACKGROUND TRAY ====================
  function renderStatusAndTray() {
    const warnTasks = DATA.backgroundTasks.filter((t) => t.status === "Требует внимания").length;
    const densLabel = { ultra: "22px", compact: "25px", comfortable: "30px", spacious: "34px" }[state.density];
    return `
      ${state.bgTrayOpen ? `
        <section class="bg-tray">
          <div class="bg-tray-head">
            <span>Фоновые задачи, очередь OCR и журнал (${DATA.backgroundTasks.length})</span>
            <div style="display:flex;gap:5px;">
              <button class="btn btn-sm" data-action="open-ai">Очередь AI</button>
              <button class="btn btn-sm btn-ghost" data-action="toggle-bg-tray">Свернуть ▾</button>
            </div>
          </div>
          <div class="bg-tray-body">
            ${DATA.backgroundTasks.map((t) => `
              <div class="bg-task-row">
                <span class="pill pill-neutral">${esc(t.type)}</span>
                <span class="title">${esc(t.title)}</span>
                ${statusPill(t.status)}
                <span class="faint mono">${esc(t.time)}</span>
                <button class="btn btn-sm" data-bg-action="${t.action}">Открыть</button>
              </div>`).join("")}
          </div>
        </section>` : ""}
      <footer class="statusbar">
        <div class="status-group">
          <span>${state.dirty ? "● Есть несохранённые изменения" : "✓ Сохранено"}</span>
          <span>·</span>
          <span>Compact · Строка ${densLabel} · Шрифт ${state.fontSize}px · Инспектор ${state.inspectorWidth}px</span>
        </div>
        <div class="status-group">
          <button class="status-btn ${state.bgTrayOpen ? "active" : ""}" data-action="toggle-bg-tray">
            <span>Фоновые задачи (${DATA.backgroundTasks.length})</span>
            ${warnTasks ? `<span class="pill pill-draft">${warnTasks} сверка</span>` : ""}
          </button>
        </div>
      </footer>`;
  }

  // ==================== POPUPS: COMPACT VERTICAL MENU (⋯) + OBJECT PICKER ====================
  function renderPopups() {
    let html = "";
    if (state.objectPickerOpen) {
      html += `
        <div class="popup-backdrop" data-action="close-popups"></div>
        <div class="dropdown-menu" style="left:60px;top:calc(var(--topbar-h) + 2px);width:340px;">
          <div style="display:flex;gap:5px;margin-bottom:6px;">
            <button class="btn btn-sm btn-primary" style="flex:1;" data-action="demo-new-obj">+ Рабочий объект</button>
            <button class="btn btn-sm" data-action="demo-new-site">+ Строительство</button>
          </div>
          ${DATA.workspace.constructions.map((c) => `
            <div class="gsearch-group-title">${esc(c.name)}</div>
            ${c.objects.map((o) => `
              <button class="menu-item" data-switch-obj="${o.id}" style="${o.id === state.activeObjectId ? "background:var(--accent-soft);font-weight:600;" : ""}">
                <span class="truncate">${esc(o.name)}</span>
                <span class="menu-item-sub">${(OBJECT_STORE[o.id]?.acts.length ?? o.actsCount)} акт.</span>
              </button>`).join("")}
          `).join("")}
        </div>`;
    }

    // Requirement #4: Compact vertical desktop menu with cascading submenus (no two-column layout!)
    if (state.appMenuOpen) {
      const cats = [
        {
          id: "file", label: "Файл", items: [
            { label: "Создать рабочий объект…", kbd: "Ctrl+N", act: "demo-new-obj" },
            { label: "Открыть папку объекта…", kbd: "Ctrl+O", act: "demo-open-folder" },
            { label: "Сохранить изменения", kbd: "Ctrl+S", act: "save-object" },
            { sep: true },
            { label: "Черновики объекта…", act: "open-settings-workspace" },
            { label: "Резервная копия и восстановление…", act: "open-settings-workspace" }
          ]
        },
        {
          id: "edit", label: "Правка", items: [
            { label: "Отменить", kbd: "Ctrl+Z", act: "undo" },
            { label: "Повторить", kbd: "Ctrl+Y", act: "redo" },
            { sep: true },
            { label: "Заполнить вниз по диапазону", kbd: "Ctrl+D", act: "grid-fill-down" },
            { label: "Найти и заменить в таблице", kbd: "Ctrl+H", act: "toggle-find-bar" },
            { label: "Глобальный поиск и команды…", kbd: "Ctrl+Shift+F", act: "open-gsearch" }
          ]
        },
        {
          id: "view", label: "Вид", items: [
            { label: `Тема: ${state.theme === "light" ? "Светлая → Тёмная" : "Тёмная → Светлая"}`, act: "toggle-theme" },
            { label: "Плотность: Сверхплотная (22 px)", act: "set-density:ultra", check: state.density === "ultra" },
            { label: "Плотность: Компактная (25 px)", act: "set-density:compact", check: state.density === "compact" },
            { label: "Плотность: Комфортная (30 px)", act: "set-density:comfortable", check: state.density === "comfortable" },
            { label: "Плотность: Увеличенная (34 px)", act: "set-density:spacious", check: state.density === "spacious" },
            { sep: true },
            { label: "Настроить шрифт и ширину инспектора…", act: "open-settings-appearance" },
            { label: state.inspectorVisible ? "Скрыть инспектор" : "Показать инспектор", kbd: "Alt+Enter", act: "toggle-inspector" },
            { label: "Панель фоновых задач", act: "toggle-bg-tray" }
          ]
        },
        {
          id: "settings", label: "Настройки", items: [
            { label: "Внешний вид и плотность…", act: "open-settings-appearance" },
            { label: "Рабочая область и бэкап…", act: "open-settings-workspace" },
            { label: "Распознавание и AI…", act: "open-settings-ai" },
            { label: "Финансы, бюджет и тарифы AI…", act: "open-settings-finance" }
          ]
        },
        {
          id: "tools", label: "Инструменты", items: [
            { label: "AI-распознавание и очередь OCR…", act: "open-ai" },
            { label: "Пакетный выпуск АОСР…", act: "open-batch" },
            { label: "Все документы материалов объекта", act: "open-all-material-docs" },
            { sep: true },
            { label: "Хранилище, папки и корзина…", act: "open-settings-storage" }
          ]
        },
        {
          id: "help", label: "Справка", items: [
            { label: "Горячие клавиши…", act: "open-shortcuts" },
            { label: "О программе DocSet…", act: "open-about" }
          ]
        }
      ];

      html += `
        <div class="popup-backdrop" data-action="close-popups"></div>
        <div class="dropdown-menu" style="right:8px;top:calc(var(--topbar-h) + 2px);width:210px;">
          <div class="vmenu-list">
            ${cats.map((c) => `
              <div class="vmenu-cat-wrap ${state.appMenuSub === c.id ? "open" : ""}" data-vmenu-hover="${c.id}">
                <button class="vmenu-cat-btn" data-vmenu-toggle="${c.id}">
                  <span>${c.label}</span><span style="font-size:10px;opacity:0.7;">▸</span>
                </button>
                <div class="vmenu-submenu">
                  ${c.items.map((it) => it.sep
                    ? `<div class="menu-item-sep"></div>`
                    : `<button class="menu-item" data-menu-exec="${it.act}"><span>${it.check ? "✓ " : ""}${esc(it.label)}</span>${it.kbd ? `<span class="kbd">${it.kbd}</span>` : ""}</button>`).join("")}
                </div>
              </div>`).join("")}
          </div>
        </div>`;
    }

    if (state.columnsMenuOpen) {
      html += `
        <div class="popup-backdrop" data-action="close-popups"></div>
        <div class="dropdown-menu" style="right:140px;top:calc(var(--topbar-h) + 74px);width:215px;">
          <div class="gsearch-group-title">Видимые колонки</div>
          ${ACT_EDIT_COLS.map((c) => `
            <label class="doc-check-row" style="padding:3px 6px;cursor:pointer;">
              <input type="checkbox" ${state.actsVisibleCols[c.key] ? "checked" : ""} data-toggle-col="${c.key}" />
              <span>${c.label}</span>
            </label>`).join("")}
        </div>`;
    }
    return html;
  }

  // ==================== GLOBAL SEARCH (RECORDS + OTHER OBJECTS + APP COMMANDS) ====================
  function buildGlobalSearchResults() {
    const q = state.gsearch.query.trim().toLowerCase();
    const scope = state.gsearch.scope;
    const cat = state.gsearch.category;
    const objName = getObjectMeta().object.name;
    const items = [];

    // 1. App commands (always available!)
    for (const cmd of DATA.commands) {
      items.push({
        id: cmd.id, category: "Команды", title: cmd.title, context: cmd.context,
        badge: "Команда", kbd: cmd.kbd, objectName: "Приложение",
        jump: { command: cmd.action }
      });
    }

    // 2. Current object records
    if (scope !== "library") {
      for (const a of curActs()) {
        items.push({
          id: "gs-act-" + a.id, category: "Акты", title: `${a.actKind} № ${a.finalNumber} · ${a.workName}`,
          context: `${a.location} · ${a.axes} · ${a.startDate || "без дат"}`, badge: a.status, objectName: objName,
          jump: { objectId: state.activeObjectId, section: "acts", id: a.id }
        });
      }
      for (const s of curSchemes()) {
        items.push({
          id: "gs-sch-" + s.id, category: "Схемы", title: `${s.number} · ${s.title}`,
          context: `${s.kind} от ${s.date} · ${s.file}`, badge: s.fileState, objectName: objName,
          jump: { objectId: state.activeObjectId, section: "schemes", id: s.id }
        });
      }
      for (const d of curDesignDocs()) {
        items.push({
          id: "gs-rd-" + d.id, category: "РД", title: `${d.code} (${d.revision}) · ${d.section}`,
          context: `${d.sheets} · ${d.file}`, badge: d.state === "действует" ? "Действует" : "Отменён", objectName: objName,
          jump: { objectId: state.activeObjectId, section: "design", id: d.id }
        });
      }
    }

    // 3. Materials & specific documents
    const matPool = scope === "library" ? SHARED_LIBRARY_MATERIALS : curMaterials();
    for (const m of matPool) {
      if (scope === "current" && m.scope !== "object") continue;
      items.push({
        id: "gs-mat-" + m.id, category: "Материалы", title: m.displayName,
        context: `${m.brand} · ${m.manufacturer} · ${m.documents.length} док.`, badge: m.attention ? "Требует внимания" : "Готов",
        objectName: scope === "library" ? "Общая библиотека" : objName,
        jump: { objectId: state.activeObjectId, section: "materials", id: m.id, mode: scope === "library" ? "library" : "object" }
      });
      for (const doc of m.documents) {
        items.push({
          id: "gs-doc-" + doc.id, category: "Документы", title: `${doc.kind} № ${doc.number}`,
          context: `Материал: ${m.displayName} · ${doc.docDate} · ${doc.file || "без файла"}`,
          badge: doc.validityState === "Срок истёк" ? "Срок истёк" : doc.fileState,
          objectName: scope === "library" ? "Общая библиотека" : objName,
          jump: { objectId: state.activeObjectId, section: "materials", id: m.id, docId: doc.id, mode: scope === "library" ? "library" : "object" }
        });
      }
    }

    for (const n of DATA.normatives) {
      items.push({
        id: "gs-ntd-" + n.id, category: "НТД", title: `${n.code} · ${n.title}`,
        context: `Нормативный справочник`, badge: "Действует", objectName: "Общая библиотека",
        jump: { objectId: state.activeObjectId, section: "normative", id: n.id }
      });
    }
    for (const p of DATA.people) {
      items.push({
        id: "gs-p-" + p.id, category: "Люди", title: p.fullName,
        context: `${p.position} · ${p.orgName} · ${p.authority}`, badge: p.origin, objectName: objName,
        jump: { objectId: state.activeObjectId, section: "people", id: p.id }
      });
    }

    // 4. Other objects records when scope === "all" (real navigable switches!)
    if (scope === "all") {
      for (const ext of DATA.otherObjectsRecords) {
        if (ext.objectId === state.activeObjectId) continue;
        items.push({
          id: "gs-" + ext.id, category: ext.category, title: ext.title,
          context: ext.context, badge: ext.objectName.split("·")[0].trim(), objectName: ext.objectName,
          jump: { objectId: ext.objectId, section: ext.section, id: ext.recordId, docId: ext.docId || null, mode: "object" }
        });
      }
    }

    return items.filter((it) => {
      if (cat !== "all" && it.category !== cat) return false;
      if (!q) return true;
      return `${it.title} ${it.context} ${it.category} ${it.objectName}`.toLowerCase().includes(q);
    });
  }

  function highlightMatch(text, query) {
    const safe = esc(text);
    if (!query || !query.trim()) return safe;
    const escaped = query.trim().replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
    return safe.replace(new RegExp(`(${escaped})`, "gi"), "<mark>$1</mark>");
  }

  function jumpFromGlobalSearch(idx) {
    const results = buildGlobalSearchResults();
    const item = results[idx];
    if (!item) return;
    state.activeModal = null;

    if (item.jump.command) {
      executeAction(item.jump.command);
      return;
    }

    // Save previous working context for 1-click Back (Alt+Left)!
    pushNavContext();

    if (item.jump.objectId && item.jump.objectId !== state.activeObjectId) {
      state.activeObjectId = item.jump.objectId;
    }
    state.section = item.jump.section;
    state.inspectorVisible = true;
    state.materialsDocsTableMode = false;
    state.highlightDocId = item.jump.docId || null;

    if (item.jump.section === "acts") {
      state.selectedActId = item.jump.id;
      const fIdx = getFilteredActs().findIndex((a) => a.id === item.jump.id);
      if (fIdx >= 0) { state.gridAnchor.r = fIdx; state.gridFocus.r = fIdx; }
    } else if (item.jump.section === "materials") {
      state.materialsMode = item.jump.mode || "object";
      state.selectedMaterialId = item.jump.id;
      if (item.jump.docId) state.matOpenSections.docs = true;
    } else if (item.jump.section === "schemes") state.selectedSchemeId = item.jump.id;
    else if (item.jump.section === "design") state.selectedDesignId = item.jump.id;
    else if (item.jump.section === "normative") state.selectedNormativeId = item.jump.id;
    else if (item.jump.section === "people") state.selectedPersonId = item.jump.id;

    toast(`Переход: ${item.title} (Alt+← — вернуться)`);
    render();
    if (item.jump.docId) {
      setTimeout(() => document.getElementById("mat-doc-card-" + item.jump.docId)?.scrollIntoView({ behavior: "smooth", block: "center" }), 30);
    }
  }

  // ==================== MODALS ====================
  function renderModals() {
    if (!state.activeModal) return "";

    if (state.activeModal === "gsearch") {
      const results = buildGlobalSearchResults();
      if (state.gsearch.activeIdx >= results.length) state.gsearch.activeIdx = Math.max(0, results.length - 1);
      const cats = ["all", "Команды", "Акты", "Материалы", "Документы", "Схемы", "РД", "НТД", "Люди"];
      const grouped = new Map();
      results.forEach((r, flatIdx) => {
        if (!grouped.has(r.category)) grouped.set(r.category, []);
        grouped.get(r.category).push({ r, flatIdx });
      });
      return `
        <div class="modal-overlay" data-action="close-modal">
          <div class="modal-shell modal-search" data-stop="1">
            <div class="gsearch-input-bar">
              ${ICO.search}
              <input id="gsearch-input" type="text" value="${esc(state.gsearch.query)}" placeholder="Поиск записей, документов, других объектов или команд (например, «арматура», «бюджет», «7710»)…" data-bind="gsearchQuery" autocomplete="off" />
              <span class="kbd">↑↓</span><span class="kbd">Enter</span><span class="kbd">Tab</span>
            </div>
            <div class="gsearch-controls">
              <div class="segmented" title="Область поиска (Tab)">
                <button class="${state.gsearch.scope === "current" ? "active" : ""}" data-gs-scope="current">Текущий объект</button>
                <button class="${state.gsearch.scope === "all" ? "active" : ""}" data-gs-scope="all">Все объекты</button>
                <button class="${state.gsearch.scope === "library" ? "active" : ""}" data-gs-scope="library">Общая библиотека</button>
              </div>
              <div class="gsearch-cats">
                ${cats.map((c) => `<button class="outline-pill ${state.gsearch.category === c ? "active" : ""}" data-gs-cat="${c}">${c === "all" ? `Все (${results.length})` : c}</button>`).join("")}
              </div>
            </div>
            <div class="gsearch-results">
              ${results.length ? Array.from(grouped.entries()).map(([catName, arr]) => `
                <div>
                  <div class="gsearch-group-title">${esc(catName)} (${arr.length})</div>
                  ${arr.map(({ r, flatIdx }) => `
                    <div class="gsearch-row ${flatIdx === state.gsearch.activeIdx ? "active" : ""}" data-gs-jump="${flatIdx}">
                      <div class="gsearch-row-main">
                        <div class="gsearch-row-title">${highlightMatch(r.title, state.gsearch.query)}</div>
                        <div class="gsearch-row-ctx">${highlightMatch(r.context, state.gsearch.query)}</div>
                      </div>
                      <div style="display:flex;align-items:center;gap:5px;flex:0 0 auto;">
                        ${r.kbd ? `<span class="kbd">${r.kbd}</span>` : ""}
                        ${state.gsearch.scope === "all" && r.category !== "Команды" ? `<span class="pill pill-neutral">${esc(r.objectName.split("·")[0].trim())}</span>` : ""}
                        ${statusPill(r.badge)}
                      </div>
                    </div>`).join("")}
                </div>`).join("") : `<div class="muted" style="text-align:center;padding:26px;">Совпадений нет. Переключите область на «Все объекты» (Tab).</div>`}
            </div>
            <div class="modal-foot">
              <span class="muted" style="font-size:var(--fs-xs);">Найдено: ${results.length} · После перехода доступна кнопка «← Назад» (Alt+←)</span>
              <button class="btn btn-sm" data-action="close-modal">Закрыть</button>
            </div>
          </div>
        </div>`;
    }

    if (state.activeModal === "settings") {
      const ai = DATA.aiSettings;
      const tabs = [
        { id: "appearance", label: "Внешний вид" },
        { id: "workspace", label: "Рабочая область и бэкап" },
        { id: "ai", label: "Распознавание и AI" },
        { id: "storage", label: "Хранилище и корзина" }
      ];
      let body = "";
      if (state.settingsTab === "appearance") {
        // Requirement #6: 4 independent appearance axes!
        body = `
          <div class="settings-card">
            <h3>1. Тема оформления</h3>
            <div class="segmented">
              <button class="${state.theme === "light" ? "active" : ""}" data-set-theme="light">Светлая</button>
              <button class="${state.theme === "dark" ? "active" : ""}" data-set-theme="dark">Тёмная</button>
            </div>
          </div>
          <div class="settings-card">
            <h3>2. Плотность таблиц (высота строк — независимо от шрифта)</h3>
            <div class="segmented">
              <button class="${state.density === "ultra" ? "active" : ""}" data-set-density="ultra">Сверхплотная (22 px)</button>
              <button class="${state.density === "compact" ? "active" : ""}" data-set-density="compact">Компактная (25 px)</button>
              <button class="${state.density === "comfortable" ? "active" : ""}" data-set-density="comfortable">Комфортная (30 px)</button>
              <button class="${state.density === "spacious" ? "active" : ""}" data-set-density="spacious">Увеличенная (34 px)</button>
            </div>
          </div>
          <div class="settings-card">
            <h3>3. Размер текста (независимо от плотности строк)</h3>
            <div class="segmented">
              <button class="${state.fontSize === "11" ? "active" : ""}" data-set-font="11">11 px (мелкий)</button>
              <button class="${state.fontSize === "12" ? "active" : ""}" data-set-font="12">12 px (Compact)</button>
              <button class="${state.fontSize === "13" ? "active" : ""}" data-set-font="13">13 px (стандарт)</button>
              <button class="${state.fontSize === "14" ? "active" : ""}" data-set-font="14">14 px (крупный)</button>
            </div>
          </div>
          <div class="settings-card">
            <h3>4. Ширина правого инспектора (${state.inspectorWidth} px)</h3>
            <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;">
              <div class="segmented">
                <button class="${state.inspectorWidth === 380 ? "active" : ""}" data-set-insp-w="380">Узкий (380 px)</button>
                <button class="${state.inspectorWidth === 430 ? "active" : ""}" data-set-insp-w="430">Стандарт (430 px)</button>
                <button class="${state.inspectorWidth === 520 ? "active" : ""}" data-set-insp-w="520">Широкий (520 px)</button>
              </div>
              <input type="range" min="340" max="640" step="10" value="${state.inspectorWidth}" data-bind-range="inspectorWidth" style="flex:1;min-width:140px;" />
            </div>
            <div class="muted" style="font-size:var(--fs-xs);">Также изменяется перетаскиванием разделителя мышью и сохраняется в профиле.</div>
          </div>`;
      } else if (state.settingsTab === "workspace") {
        body = `
          <div class="settings-card">
            <h3>Рабочая папка и черновики</h3>
            <div class="field"><label>Текущая рабочая папка</label><input type="text" value="${esc(DATA.workspace.root)}" readonly /></div>
            <div style="display:flex;gap:6px;"><button class="btn" data-action="toast-demo" data-msg="Выбор рабочей папки">Выбрать папку…</button><button class="btn" data-action="toast-demo" data-msg="Невостребованных черновиков нет">Черновики объекта</button></div>
          </div>
          <div class="settings-card">
            <h3>Резервное копирование рабочей области</h3>
            <div style="display:flex;gap:6px;"><button class="btn btn-primary" data-action="toast-demo" data-msg="Запущена проверенная резервная копия (SHA-256)">Создать копию…</button><button class="btn" data-action="toast-demo" data-msg="Открыт мастер восстановления">Восстановить из копии…</button></div>
          </div>`;
      } else if (state.settingsTab === "ai") {
        body = `
          <div class="settings-card">
            <h3>Режим обработки документов и согласие</h3>
            <div class="field"><label>Режим распознавания</label>
              <select data-ai-setting="mode">
                <option value="local" ${ai.mode === "local" ? "selected" : ""}>Только локальное (Tesseract + Ollama)</option>
                <option value="controlled" ${ai.mode === "controlled" ? "selected" : ""}>Контролируемая облачная автоматизация</option>
                <option value="strict" ${ai.mode === "strict" ? "selected" : ""}>Строгий финансовый контроль</option>
              </select>
            </div>
            <label class="doc-check-row"><input type="checkbox" ${ai.consentGranted ? "checked" : ""} data-ai-setting="consentGranted" /><span>Разрешить облачную отправку выбранных страниц</span></label>
          </div>
          <div class="settings-card">
            <h3>Профили AI и локальный Ollama</h3>
            ${ai.profiles.map((p) => `<div class="picker-row"><span><strong>${esc(p.name)}</strong> · <span class="mono">${esc(p.model)}</span></span><span class="pill ${p.role === "Основной" ? "pill-ready" : "pill-neutral"}">${esc(p.role)}</span></div>`).join("")}
            <div class="field"><label>Модель Ollama</label><input type="text" value="${esc(ai.localOllamaModel)}" /></div>
          </div>
          <section class="acc-section ${state.settingsFinanceOpen ? "open" : ""}">
            <button class="acc-header" data-action="toggle-settings-finance">
              <span class="acc-chevron">▶</span><span class="acc-title">Дополнительные параметры: финансы, лимиты и тарифы</span>
              <span class="acc-badges"><span class="pill pill-neutral">$${ai.spentMonthUsd}</span></span>
            </button>
            <div class="acc-body">
              <div class="form-grid">
                <div class="field"><label>Месячный лимит (USD)</label><input type="text" value="${esc(ai.monthlyUserLimitUsd)}" /></div>
                <div class="field"><label>Лимит профиля (USD)</label><input type="text" value="${esc(ai.monthlyProfileLimitUsd)}" /></div>
                <div class="field"><label>Лимит операции (USD)</label><input type="text" value="${esc(ai.perOpLimitUsd)}" /></div>
                <div class="field"><label>Лимит партии (USD)</label><input type="text" value="${esc(ai.perBatchLimitUsd)}" /></div>
              </div>
              <div style="display:flex;gap:6px;"><button class="btn btn-sm" data-action="toast-demo" data-msg="Лимиты сохранены">Сохранить лимиты</button><button class="btn btn-sm btn-ghost" data-action="toast-demo" data-msg="Открыта форма договорного тарифа">Тариф по договору…</button></div>
            </div>
          </section>`;
      } else {
        body = `
          <div class="settings-card"><h3>Файловое хранилище</h3><div class="banner banner-ok"><span>✓ Проверено: 12 документов · 0 повреждённых · Читаемые папки синхронизированы</span></div></div>
          <div class="settings-card"><h3>Корзина</h3><div class="muted">Удалённых пакетов нет.</div></div>`;
      }
      return `
        <div class="modal-overlay" data-action="close-modal">
          <div class="modal-shell" data-stop="1">
            <div class="modal-head"><h2>Настройки DocSet</h2><button class="btn btn-ghost btn-icon" data-action="close-modal">✕</button></div>
            <div class="settings-layout">
              <div class="settings-nav">${tabs.map((t) => `<button class="nav-item ${state.settingsTab === t.id ? "active" : ""}" data-settings-tab="${t.id}"><span class="nav-label">${t.label}</span></button>`).join("")}</div>
              <div class="settings-content">${body}</div>
            </div>
            <div class="modal-foot"><span class="muted" style="font-size:var(--fs-xs);">Единая дизайн-система Compact с 4 независимыми параметрами вида</span><div class="modal-foot-actions"><button class="btn btn-primary" data-action="close-modal">Готово</button></div></div>
          </div>
        </div>`;
    }

    if (state.activeModal === "ai") {
      const qItem = DATA.recognitionQueue.find((x) => x.id === state.ai.selectedQueueId) || DATA.recognitionQueue[0];
      const activeField = qItem.reviewFields[state.ai.selectedFieldIdx] || qItem.reviewFields[0];
      const bb = activeField ? activeField.bbox : { x: 14, y: 12, w: 68, h: 9 };
      return `
        <div class="modal-overlay" data-action="close-modal">
          <div class="modal-shell modal-lg" data-stop="1">
            <div class="modal-head">
              <div><h2>AI-распознавание и проверка документов</h2><div class="muted" style="font-size:var(--fs-xs);">Единый контур: Локальный OCR · Ollama · Облачный AI</div></div>
              <div style="display:flex;gap:5px;">
                <select class="select-box" data-bind="aiEngine">
                  <option ${state.ai.engine === "Локальный OCR (Tesseract)" ? "selected" : ""}>Локальный OCR (Tesseract)</option>
                  <option ${state.ai.engine === "Локальный OCR + Ollama (qwen2.5vl)" ? "selected" : ""}>Локальный OCR + Ollama (qwen2.5vl)</option>
                  <option ${state.ai.engine === "OpenRouter · Gemini 2.5 Flash" ? "selected" : ""}>OpenRouter · Gemini 2.5 Flash</option>
                </select>
                <button class="btn btn-sm" data-action="open-settings-ai">Настройки AI…</button>
                <button class="btn btn-ghost btn-icon" data-action="close-modal">✕</button>
              </div>
            </div>
            <div class="modal-body">
              <div class="ai-split">
                <div class="ai-pane">
                  <div class="ai-pane-head"><span>Очередь (${DATA.recognitionQueue.length})</span><button class="btn btn-sm" data-action="demo-ai-add">+ Файлы…</button></div>
                  <div class="ai-pane-body">
                    ${DATA.recognitionQueue.map((item) => `
                      <div class="link-card" style="cursor:pointer;${item.id === qItem.id ? "border-color:var(--accent);background:var(--accent-soft);" : ""}" data-select-rq="${item.id}">
                        <div class="link-card-top"><div class="link-card-title truncate">${esc(item.file)}</div>${statusPill(item.status)}</div>
                        <div class="link-card-meta truncate">${esc(item.materialName)}</div>
                        <div class="link-card-meta">${esc(item.engine)} · ${item.pages} стр.</div>
                      </div>`).join("")}
                    <button class="btn btn-sm btn-primary" data-action="demo-ai-run">Запустить очередь</button>
                  </div>
                </div>
                <div class="ai-pane">
                  <div class="ai-pane-head"><span>Проверка · ${esc(qItem.file)}</span><span class="muted">${qItem.confidence ? qItem.confidence + "%" : "—"}</span></div>
                  <div class="ai-pane-body">
                    <table class="datagrid" style="width:100%;border:1px solid var(--border-subtle);">
                      <thead><tr><th style="width:130px;">Реквизит</th><th>Значение</th><th style="width:128px;">Статус</th><th style="width:52px;" class="num">Ув.</th></tr></thead>
                      <tbody>
                        ${qItem.reviewFields.map((f, idx) => `
                          <tr class="${idx === state.ai.selectedFieldIdx ? "selected" : ""} ${f.status === "Требует сверки" ? "row-warn" : ""}" data-select-ai-field="${idx}">
                            <td style="font-weight:600;">${esc(f.key)}</td>
                            <td><input class="input-box" style="width:100%;height:20px;" value="${esc(f.value)}" data-edit-ai-field="${idx}" /></td>
                            <td>${statusPill(f.status === "Подтверждено" ? "Готово" : (f.status === "Требует сверки" ? "Требует внимания" : "Черновик"))}</td>
                            <td class="num mono">${esc(f.confidence)}</td>
                          </tr>`).join("")}
                      </tbody>
                    </table>
                    ${activeField ? `<div class="preview-box"><strong>Источник:</strong> ${esc(activeField.source)}</div>` : ""}
                    <label class="doc-check-row"><input type="checkbox" ${state.ai.verified ? "checked" : ""} data-bind="aiVerified" /><span><strong>Сверено с оригиналом</strong></span></label>
                  </div>
                </div>
                <div class="ai-pane">
                  <div class="ai-pane-head"><span>Предпросмотр листа</span><span class="muted">л. ${qItem.selectedPages.join(", ")}/${qItem.pages}</span></div>
                  <div class="ai-pane-body">
                    <div class="doc-preview-page">
                      <div style="text-align:center;font-weight:700;font-size:11px;margin-bottom:8px;">ПАСПОРТ ИЗДЕЛИЯ</div>
                      <div style="margin-bottom:6px;"><strong>№ ПС-7710-26</strong></div>
                      <div style="margin-bottom:6px;">Изготовитель: ООО «Арматура-Про»</div>
                      <div style="color:#555;margin-bottom:12px;">Кран шаровой фланцевый КШ.Ц.Ф Ду 50 Ру 16.<br/>Испытан по ГОСТ 9544 класс А.</div>
                      <div style="margin-top:42px;border:1px solid #999;padding:6px;width:58%;margin-left:auto;text-align:center;">
                        <div style="font-weight:700;">ШТАМП ОТК</div><div>Принято: <strong>18.09.2026</strong></div><div>Контролёр: подпись</div>
                      </div>
                      <div class="bbox-highlight" style="left:${bb.x}%;top:${bb.y}%;width:${bb.w}%;height:${bb.h}%;"></div>
                    </div>
                  </div>
                </div>
              </div>
            </div>
            <div class="modal-foot"><span class="muted">${esc(qItem.materialName)}</span><div class="modal-foot-actions"><button class="btn" data-action="close-modal">Закрыть</button><button class="btn btn-primary" data-action="ai-import" ${state.ai.verified ? "" : "disabled"}>Импортировать</button></div></div>
          </div>
        </div>`;
    }

    if (state.activeModal === "batch") {
      const b = state.batch;
      const acts = curActs();
      const selActs = acts.filter((a) => b.selectedIds.includes(a.id));
      const info = selActs.map((a) => ({ act: a, val: validateAct(a) }));
      const readyCnt = info.filter((x) => x.val.errors.length === 0).length;
      const badCnt = info.length - readyCnt;
      const modeDesc = {
        "ready-only": `Официальный выпуск только готовых актов (${readyCnt}); неготовые (${badCnt}) пропускаются.`,
        "drafts-allowed": `Смешанный режим: готовые (${readyCnt}) официально, неготовые (${badCnt}) — черновиками.`,
        "require-all": `Строгий пакет: отменяется целиком при наличии неготовых актов.`,
        "draft-only": `Только черновики (${selActs.length}) без официального выпуска.`
      }[b.mode];

      let body = "";
      if (b.step === 1) {
        body = `
          <div class="batch-grid-2">
            <div class="settings-card">
              <div style="display:flex;justify-content:space-between;align-items:center;">
                <h3>1. Акты (${b.selectedIds.length}/${acts.length})</h3>
                <div style="display:flex;gap:3px;"><button class="btn btn-sm" data-batch-sel="all">Все</button><button class="btn btn-sm" data-batch-sel="ready">Готовые</button><button class="btn btn-sm btn-ghost" data-batch-sel="none">Снять</button></div>
              </div>
              <div class="link-list" style="max-height:290px;overflow-y:auto;">
                ${acts.map((a) => `<label class="picker-row" style="cursor:pointer;"><span style="display:flex;align-items:center;gap:5px;min-width:0;"><input type="checkbox" ${b.selectedIds.includes(a.id) ? "checked" : ""} data-batch-act="${a.id}" /><strong class="mono" style="white-space:nowrap;">${esc(a.finalNumber)}</strong><span class="truncate">${esc(a.workName)}</span></span>${statusPill(a.status)}</label>`).join("")}
              </div>
            </div>
            <div class="settings-card">
              <h3>2. Форматы, PDF и режим (до проверки)</h3>
              <div style="display:flex;flex-wrap:wrap;gap:8px;">
                <label><input type="checkbox" ${b.formats.docx ? "checked" : ""} data-batch-fmt="docx" /> DOCX</label>
                <label><input type="checkbox" ${b.formats.xlsx ? "checked" : ""} data-batch-fmt="xlsx" /> XLSX</label>
                <label><input type="checkbox" ${b.formats.copies ? "checked" : ""} data-batch-fmt="copies" /> Приложения</label>
                <label><input type="checkbox" ${b.formats.rd ? "checked" : ""} data-batch-fmt="rd" /> РД</label>
                <label><input type="checkbox" ${b.formats.pdf ? "checked" : ""} data-batch-fmt="pdf" /> PDF</label>
              </div>
              ${b.formats.pdf ? `<div class="picker-box"><label class="doc-check-row"><input type="checkbox" ${b.pdfCombined ? "checked" : ""} data-batch-opt="pdfCombined" /> Общий PDF комплекта с закладками</label><label class="doc-check-row"><input type="checkbox" ${b.pdfCustomOrder ? "checked" : ""} data-batch-opt="pdfCustomOrder" /> Настроить порядок разделов PDF</label></div>` : ""}
              <div class="field"><label>Режим выпуска</label>
                <select data-batch-opt="mode">
                  <option value="ready-only" ${b.mode === "ready-only" ? "selected" : ""}>Только готовые акты</option>
                  <option value="drafts-allowed" ${b.mode === "drafts-allowed" ? "selected" : ""}>Разрешить черновики</option>
                  <option value="require-all" ${b.mode === "require-all" ? "selected" : ""}>Отменить при замечаниях</option>
                  <option value="draft-only" ${b.mode === "draft-only" ? "selected" : ""}>Только черновики</option>
                </select>
              </div>
              <div class="preview-box">${esc(modeDesc)}</div>
              <div class="field"><label>Папка назначения</label><input type="text" value="${esc(b.destination)}" data-batch-opt="destination" /></div>
            </div>
          </div>`;
      } else if (b.step === 2) {
        body = `
          <div class="banner ${badCnt ? "banner-warn" : "banner-ok"}" style="margin-bottom:8px;"><span>Готово ${readyCnt} из ${selActs.length} · ${esc(modeDesc)}</span></div>
          <div class="link-list">${info.map(({ act, val }) => `<div class="link-card"><div class="link-card-top"><div><div class="link-card-title">АОСР № ${esc(act.finalNumber)} · ${esc(act.workName)}</div></div><div style="display:flex;gap:5px;">${statusPill(val.errors.length ? "Ошибка" : "Готов")}${val.errors.length ? `<button class="btn btn-sm" data-batch-fix="${act.id}">Исправить ↗</button>` : ""}</div></div>${val.issues.map((i) => `<div class="${i.level === "err" ? "field-err-msg" : "muted"}" style="font-size:var(--fs-xs);">${i.level === "err" ? "⛔" : "⚠"} ${esc(i.text)}</div>`).join("")}</div>`).join("")}</div>`;
      } else if (b.step === 3) {
        body = `<div class="banner banner-ok" style="margin-bottom:8px;"><span>✓ Пакет сформирован: ${esc(b.destination)}</span>${b.shaVerified ? `<span class="pill pill-ready">SHA-256 ОК</span>` : ""}</div><div style="display:flex;gap:6px;"><button class="btn btn-primary" data-action="toast-demo" data-msg="Открыта папка выпуска">Открыть в Проводнике</button><button class="btn" data-action="batch-verify-sha">Проверить SHA-256</button></div>`;
      } else {
        body = `<div class="link-list">${DATA.batchHistory.map((h) => `<div class="link-card"><div class="link-card-top"><div class="link-card-title">${esc(h.date)} · Актов: ${h.actsCount}</div>${statusPill("Проверен")}</div><div class="link-card-meta">${esc(h.formats)} · <span class="mono">${esc(h.folder)}</span></div></div>`).join("")}</div>`;
      }
      return `
        <div class="modal-overlay" data-action="close-modal">
          <div class="modal-shell" data-stop="1">
            <div class="modal-head"><h2>Пакетный выпуск АОСР</h2><button class="btn btn-ghost btn-icon" data-action="close-modal">✕</button></div>
            <div class="stepper">
              <button class="step-tab ${b.step === 1 ? "active" : (b.step > 1 && b.step < 4 ? "done" : "")}" data-batch-step="1">1. Состав и параметры</button>
              <button class="step-tab ${b.step === 2 ? "active" : (b.step === 3 ? "done" : "")}" data-batch-step="2" ${!b.selectedIds.length ? "disabled" : ""}>2. Готовность (${readyCnt}/${selActs.length})</button>
              <button class="step-tab ${b.step === 3 ? "active" : ""}" data-batch-step="3" ${!b.done ? "disabled" : ""}>3. Результаты</button>
              <button class="step-tab ${b.step === 4 ? "active" : ""}" style="margin-left:auto;" data-batch-step="4">Журнал (${DATA.batchHistory.length})</button>
            </div>
            <div class="modal-body">${body}</div>
            <div class="modal-foot"><span class="muted">Выбрано: ${selActs.length}</span><div class="modal-foot-actions"><button class="btn" data-action="close-modal">Закрыть</button>${b.step === 1 ? `<button class="btn btn-primary" data-batch-step="2" ${!b.selectedIds.length ? "disabled" : ""}>Проверить →</button>` : ""}${b.step === 2 ? `<button class="btn" data-batch-step="1">← Назад</button><button class="btn btn-primary" data-action="batch-run">Сформировать</button>` : ""}</div></div>
          </div>
        </div>`;
    }

    if (state.activeModal === "about" || state.activeModal === "shortcuts") {
      const isAbout = state.activeModal === "about";
      return `
        <div class="modal-overlay" data-action="close-modal">
          <div class="modal-shell modal-sm" data-stop="1">
            <div class="modal-head"><h2>${isAbout ? "О программе DocSet" : "Горячие клавиши"}</h2><button class="btn btn-ghost btn-icon" data-action="close-modal">✕</button></div>
            <div class="modal-body">
              ${isAbout ? `<div class="settings-card"><strong>DocSet Desktop · Единый прототип Compact (H.2.1)</strong><div class="muted">База: Foundation G (.NET 10 WPF) · Синтетические данные</div></div>` : `
                <div class="link-list">
                  <div class="picker-row"><span>Глобальный поиск и команды</span><span class="kbd">Ctrl+Shift+F</span></div>
                  <div class="picker-row"><span>Вернуться к предыдущему контексту</span><span class="kbd">Alt+←</span></div>
                  <div class="picker-row"><span>Правка активной ячейки (Excel)</span><span class="kbd">F2 / ввод</span></div>
                  <div class="picker-row"><span>Выделить диапазон ячеек</span><span class="kbd">Shift+клик</span></div>
                  <div class="picker-row"><span>Заполнить вниз / Очистить ячейки</span><span class="kbd">Ctrl+D / Del</span></div>
                  <div class="picker-row"><span>Отменить / Повторить</span><span class="kbd">Ctrl+Z / Ctrl+Y</span></div>
                  <div class="picker-row"><span>Показать / скрыть инспектор</span><span class="kbd">Alt+Enter</span></div>
                </div>`}
            </div>
            <div class="modal-foot"><div class="modal-foot-actions"><button class="btn btn-primary" data-action="close-modal">Закрыть</button></div></div>
          </div>
        </div>`;
    }
    return "";
  }

  // ==================== EXCEL CELL EDIT & BULK OPERATIONS ====================
  function commitInlineEdit(moveDir) {
    if (!state.gridEditing) return;
    const { actId, colKey, value } = state.gridEditing;
    const act = curActs().find((a) => a.id === actId);
    if (act && act.status !== "Подписан" && act.status !== "Отменён" && act[colKey] !== value) {
      markDirty(`Правка ячейки (${colKey})`);
      act[colKey] = value;
      if (colKey === "suffix") act.finalNumber = value ? `${act.number}-${value}` : String(act.number);
    }
    state.gridEditing = null;
    const filtered = getFilteredActs();
    const visCols = getVisibleActCols();
    if (moveDir === "down" && state.gridAnchor.r < filtered.length - 1) {
      state.gridAnchor.r++; state.gridFocus.r = state.gridAnchor.r;
      state.selectedActId = filtered[state.gridAnchor.r].id;
    } else if (moveDir === "right" && state.gridAnchor.c < visCols.length - 1) {
      state.gridAnchor.c++; state.gridFocus.c = state.gridAnchor.c;
    }
    render();
  }

  function startInlineEdit(rIdx, cIdx, initialChar) {
    const filtered = getFilteredActs();
    const visCols = getVisibleActCols();
    const act = filtered[rIdx], col = visCols[cIdx];
    if (!act || !col) return;
    if (!col.editable) { toast(`Колонка «${col.label}» вычисляемая или редактируется через инспектор`); return; }
    if (act.status === "Подписан" || act.status === "Отменён") {
      toast(`Акт № ${act.finalNumber} (${act.status}) защищён от правки — начните корректировку в инспекторе`);
      return;
    }
    state.gridEditing = { actId: act.id, colKey: col.key, value: initialChar != null ? initialChar : (act[col.key] || "") };
    render();
    setTimeout(() => {
      const inp = document.getElementById("inline-cell-input");
      if (inp) {
        inp.focus();
        if (initialChar == null) inp.select();
        else inp.setSelectionRange(inp.value.length, inp.value.length);
      }
    }, 10);
  }

  function applyRangeOperation(mode, customVal) {
    const filtered = getFilteredActs();
    const visCols = getVisibleActCols();
    const rng = getGridRange();
    markDirty(mode === "fill-down" ? "Заполнить вниз (Ctrl+D)" : (mode === "clear" ? "Очистить диапазон" : "Массовое заполнение"));
    let changed = 0, skipped = 0;
    for (let c = rng.c1; c <= rng.c2; c++) {
      const col = visCols[c];
      if (!col || !col.editable) continue;
      const topVal = filtered[rng.r1]?.[col.key] || "";
      for (let r = rng.r1; r <= rng.r2; r++) {
        if (mode === "fill-down" && r === rng.r1) continue;
        const act = filtered[r];
        if (!act) continue;
        if (act.status === "Подписан" || act.status === "Отменён") { skipped++; continue; }
        const nv = mode === "fill-down" ? topVal : (mode === "clear" ? "" : customVal);
        act[col.key] = nv;
        if (col.key === "suffix") act.finalNumber = nv ? `${act.number}-${nv}` : String(act.number);
        changed++;
      }
    }
    toast(`Обновлено ячеек: ${changed}${skipped ? ` · защищённых пропущено: ${skipped}` : ""}`);
    render();
  }

  // ==================== MAIN RENDER ====================
  function render() {
    const htmlEl = document.documentElement;
    htmlEl.dataset.theme = state.theme;
    htmlEl.dataset.density = state.density;
    htmlEl.dataset.font = state.fontSize;
    htmlEl.style.setProperty("--inspector-w", state.inspectorWidth + "px");

    const root = document.getElementById("app");
    if (!root) return;

    const activeEl = document.activeElement;
    const focusId = activeEl && activeEl.id ? activeEl.id : null;
    const focusAttr = activeEl && activeEl.dataset ? (activeEl.dataset.actField || activeEl.dataset.bind || null) : null;
    const selStart = activeEl && typeof activeEl.selectionStart === "number" ? activeEl.selectionStart : null;
    const inspScroll = document.getElementById("act-inspector-scroll")?.scrollTop || 0;

    root.innerHTML = `
      <div class="app-shell">
        ${renderTopbar()}
        <div class="shell-body">
          ${renderSidebar()}
          <main class="main-area">
            ${renderCurrentSection()}
            ${renderStatusAndTray()}
          </main>
        </div>
      </div>
      ${renderPopups()}
      ${renderModals()}
      <div class="toast-container" id="toast-host"></div>
    `;

    attachSplitter();
    const newInsp = document.getElementById("act-inspector-scroll");
    if (newInsp && inspScroll) newInsp.scrollTop = inspScroll;

    if (focusId && focusId !== "inline-cell-input") {
      const target = document.getElementById(focusId);
      if (target) {
        target.focus();
        if (selStart != null && target.setSelectionRange) try { target.setSelectionRange(selStart, selStart); } catch {}
      }
    } else if (focusAttr) {
      const target = root.querySelector(`[data-act-field="${focusAttr}"], [data-bind="${focusAttr}"]`);
      if (target) {
        target.focus();
        if (selStart != null && target.setSelectionRange) try { target.setSelectionRange(selStart, selStart); } catch {}
      }
    }
  }

  function attachSplitter() {
    const sp = document.getElementById("main-splitter");
    if (!sp) return;
    sp.onmousedown = (e) => {
      e.preventDefault();
      sp.classList.add("dragging");
      const onMove = (ev) => {
        state.inspectorWidth = Math.round(Math.max(340, Math.min(window.innerWidth * 0.72, window.innerWidth - ev.clientX - 12)));
        const insp = document.querySelector(".inspector");
        if (insp) insp.style.width = state.inspectorWidth + "px";
      };
      const onUp = () => {
        sp.classList.remove("dragging");
        window.removeEventListener("mousemove", onMove);
        window.removeEventListener("mouseup", onUp);
        render();
      };
      window.addEventListener("mousemove", onMove);
      window.addEventListener("mouseup", onUp);
    };
  }

  // ==================== ACTIONS & EVENTS ====================
  function executeAction(act, el) {
    if (act && act.startsWith("set-density:")) {
      state.density = act.split(":")[1];
      render(); return;
    }
    switch (act) {
      case "toggle-sidebar": state.sidebarCollapsed = !state.sidebarCollapsed; render(); break;
      case "toggle-inspector": state.inspectorVisible = !state.inspectorVisible; if (!state.inspectorVisible) state.inspectorFullscreen = false; render(); break;
      case "toggle-inspector-full": state.inspectorFullscreen = !state.inspectorFullscreen; render(); break;
      case "toggle-theme": state.theme = state.theme === "light" ? "dark" : "light"; render(); break;
      case "toggle-bg-tray": state.bgTrayOpen = !state.bgTrayOpen; render(); break;
      case "nav-back": popNavContext(); break;
      case "toggle-object-picker": state.objectPickerOpen = !state.objectPickerOpen; state.appMenuOpen = false; state.columnsMenuOpen = false; render(); break;
      case "toggle-app-menu": state.appMenuOpen = !state.appMenuOpen; state.appMenuSub = null; state.objectPickerOpen = false; state.columnsMenuOpen = false; render(); break;
      case "toggle-columns-menu": state.columnsMenuOpen = !state.columnsMenuOpen; state.objectPickerOpen = false; state.appMenuOpen = false; render(); break;
      case "close-popups": state.objectPickerOpen = false; state.appMenuOpen = false; state.columnsMenuOpen = false; render(); break;
      case "close-modal": state.activeModal = null; render(); break;
      case "save-object": state.dirty = false; state.undoStack = []; state.redoStack = []; toast("Изменения сохранены (квитанция подтверждена)"); render(); break;
      case "undo": doUndo(); break;
      case "redo": doRedo(); break;
      case "open-gsearch": state.activeModal = "gsearch"; state.appMenuOpen = false; state.gsearch.activeIdx = 0; render(); setTimeout(() => document.getElementById("gsearch-input")?.focus(), 20); break;
      case "open-settings": state.activeModal = "settings"; state.appMenuOpen = false; render(); break;
      case "open-settings-appearance": state.activeModal = "settings"; state.settingsTab = "appearance"; state.appMenuOpen = false; render(); break;
      case "open-settings-ai": state.activeModal = "settings"; state.settingsTab = "ai"; state.settingsFinanceOpen = false; state.appMenuOpen = false; render(); break;
      case "open-settings-finance": state.activeModal = "settings"; state.settingsTab = "ai"; state.settingsFinanceOpen = true; state.appMenuOpen = false; render(); break;
      case "open-settings-workspace": state.activeModal = "settings"; state.settingsTab = "workspace"; state.appMenuOpen = false; render(); break;
      case "open-settings-storage": state.activeModal = "settings"; state.settingsTab = "storage"; state.appMenuOpen = false; render(); break;
      case "toggle-settings-finance": state.settingsFinanceOpen = !state.settingsFinanceOpen; render(); break;
      case "open-ai": state.activeModal = "ai"; state.appMenuOpen = false; render(); break;
      case "open-all-material-docs": state.section = "materials"; state.materialsMode = "all-docs"; state.materialsDocsTableMode = false; state.appMenuOpen = false; render(); break;
      case "open-batch": {
        state.activeModal = "batch"; state.appMenuOpen = false; state.batch.step = 1; state.batch.done = false; state.batch.shaVerified = false;
        const ids = curActs().filter((a) => a.checked).map((a) => a.id);
        state.batch.selectedIds = ids.length ? ids : [state.selectedActId];
        render(); break;
      }
      case "open-about": state.activeModal = "about"; state.appMenuOpen = false; render(); break;
      case "open-shortcuts": state.activeModal = "shortcuts"; state.appMenuOpen = false; render(); break;
      case "toggle-find-bar": state.section = "acts"; state.actsFindOpen = !state.actsFindOpen; state.appMenuOpen = false; render(); break;
      case "run-replace-all": {
        const q = state.actsFindQuery.trim();
        if (!q) { toast("Введите текст"); return; }
        markDirty("Замена текста");
        let cnt = 0;
        curActs().forEach((a) => { if (a.status !== "Подписан" && a.status !== "Отменён" && a.workName.includes(q)) { a.workName = a.workName.split(q).join(state.actsReplaceText); cnt++; } });
        toast(`Заменено ячеек: ${cnt}`); render(); break;
      }
      case "grid-fill-down": applyRangeOperation("fill-down"); break;
      case "grid-clear-range": applyRangeOperation("clear"); break;
      case "grid-apply-bulk-val": applyRangeOperation("value", state.bulkValueInput); break;
      case "demo-excel-paste": {
        const filtered = getFilteredActs();
        const r = state.gridAnchor.r;
        markDirty("Вставка TSV из Excel (2×2)");
        const sample = [["Техподполье, ось 1–6", "06.10.2026"], ["Секция 1, отм. +3.100", "07.10.2026"]];
        for (let i = 0; i < 2; i++) {
          const a = filtered[r + i];
          if (a && a.status !== "Подписан" && a.status !== "Отменён") { a.location = sample[i][0]; a.startDate = sample[i][1]; }
        }
        toast("Вставлен блок 2×2 из буфера TSV (Ctrl+Z отменяет целиком)");
        render(); break;
      }
      case "add-act": {
        markDirty("Добавление акта");
        const acts = curActs();
        const nextNum = Math.max(0, ...acts.map((a) => Number(a.number) || 0)) + 1;
        const sf = getObjectMeta().object.defaultSuffix || "ВК";
        const na = {
          id: "act-" + Date.now(), checked: false, finalNumber: `${nextNum}-${sf}`, suffix: sf, number: nextNum, actKind: "АОСР",
          workName: "", location: "Секция 1", level2: "", level3: "", level: "", axes: "", volume: "", unit: "м",
          startDate: "", endDate: "", actDate: "", status: "Черновик", revision: 1, releaseInfo: "Новый черновик",
          nextWorks: "", copies: 3, additionalInfo: "", manualAppendices: "", note: "",
          signatories: { CustomerSupervisor: "p-1", GeneralContractor: "p-2", GeneralContractorSupervisor: "", Designer: "", Contractor: "", Other1: "" },
          designLinks: [], materialLinks: [], schemeIds: [], protocolIds: [], normativeIds: ["ntd-1"], customNormatives: [], historyRevisions: []
        };
        acts.unshift(na); state.selectedActId = na.id; state.inspectorVisible = true; state.gridAnchor = { r: 0, c: 3 }; state.gridFocus = { r: 0, c: 3 };
        toast(`Добавлен черновик АОСР № ${na.finalNumber} — нажмите «→ Незаполненные»`);
        render(); break;
      }
      case "jump-next-missing": {
        const act = curActs().find((a) => a.id === state.selectedActId);
        if (!act) return;
        const val = validateAct(act);
        if (!val.missingSections.length) { toast("Все обязательные пункты заполнены"); return; }
        const target = val.missingSections[state.actMissingCursor % val.missingSections.length];
        state.actMissingCursor++;
        state.actOpenSections[target.id] = true;
        render();
        setTimeout(() => {
          const sec = document.getElementById("act-sec-" + target.id);
          sec?.scrollIntoView({ behavior: "smooth", block: "start" });
          if (target.focus) sec?.querySelector(`[data-act-field="${target.focus}"]`)?.focus();
        }, 25);
        toast(`Переход к незаполненному: ${target.label}`);
        break;
      }
      case "toggle-all-act-sec": {
        const anyOpen = Object.values(state.actOpenSections).some(Boolean);
        Object.keys(state.actOpenSections).forEach((k) => { state.actOpenSections[k] = !anyOpen; });
        render(); break;
      }
      case "toggle-all-acts": { const acts = curActs(); const all = acts.every((a) => a.checked); acts.forEach((a) => { a.checked = !all; }); render(); break; }
      case "clear-checked-acts": curActs().forEach((a) => { a.checked = false; }); render(); break;
      case "clear-all-act-filters": state.actsSearch = ""; state.actsSuffix = "all"; state.actsStatus = "all"; render(); break;
      case "bulk-copy-acts": {
        const src = curActs().filter((a) => a.checked);
        markDirty("Копирование актов");
        src.forEach((a) => {
          const cp = clone(a); cp.id = "act-cp-" + Math.random().toString(36).slice(2, 7);
          cp.finalNumber = "— (копия)"; cp.number = ""; cp.status = "Черновик"; cp.revision = 1; cp.checked = false; cp.historyRevisions = [];
          curActs().push(cp);
        });
        toast(`Создано независимых копий: ${src.length}`); render(); break;
      }
      case "release-single": {
        const a = curActs().find((x) => x.id === state.selectedActId);
        const v = validateAct(a);
        if (v.errors.length) { state.actOpenSections.check = true; toast(`Выпуск остановлен: ошибок — ${v.errors.length}`); render(); }
        else { markDirty("Окончательный выпуск"); a.status = "Готов"; a.releaseInfo = "Выпущен только что · комплект закреплён"; toast(`АОСР № ${a.finalNumber} выпущен`); render(); }
        break;
      }
      case "draft-single": toast("Черновик DOCX сформирован в generated/drafts/"); break;
      case "quick-add-person": toast("Открыта форма быстрого добавления представителя"); break;
      case "open-mat-docs-table": state.materialsDocsTableMode = true; render(); break;
      case "close-mat-docs-table": state.materialsDocsTableMode = false; render(); break;
      case "update-snapshot": { const m = curMaterials().find((x) => x.id === state.selectedMaterialId); if (m) { markDirty("Обновление снимка"); m.snapshotOutdated = false; m.snapshotNote = ""; toast("Снимок обновлён"); render(); } break; }
      case "add-material": { markDirty("Новый материал"); const nm = { id: "mat-" + Date.now(), scope: "object", displayName: "Новый материал", canonicalName: "Новый материал", brand: "—", manufacturer: "Учебный завод", category: "Прочее", unit: "шт", origin: "Только этот объект", snapshotOutdated: false, snapshotNote: "", ready: false, attention: false, note: "", documents: [], recognitionHistory: [] }; curMaterials().unshift(nm); state.selectedMaterialId = nm.id; render(); break; }
      case "demo-attach-doc": toast("Прикрепление PDF/JPG → автоматическая постановка в очередь OCR/AI"); break;
      case "demo-add-doc": toast("Добавлена строка документа"); break;
      case "demo-export-materials": toast("Выгрузка материалов с документами (SHA-256)"); break;
      case "demo-ai-add": toast("Файлы добавлены в очередь OCR/AI"); break;
      case "demo-ai-run": { const q = DATA.recognitionQueue.find((x) => x.status === "В очереди"); if (q) { q.status = "На сверке"; q.confidence = 91; toast(`Распознан ${q.file}`); render(); } else toast("Очередь обработана"); break; }
      case "ai-import": { const q = DATA.recognitionQueue.find((x) => x.id === state.ai.selectedQueueId); if (q) { q.status = "Готово (импортировано)"; state.ai.verified = false; toast(`Реквизиты ${q.file} импортированы`); render(); } break; }
      case "batch-run": state.batch.done = true; state.batch.step = 3; toast("Пакет сформирован"); render(); break;
      case "batch-verify-sha": state.batch.shaVerified = true; toast("SHA-256 совпали (100%)"); render(); break;
      case "demo-new-obj": state.objectPickerOpen = false; state.appMenuOpen = false; toast("Диалог создания рабочего объекта"); render(); break;
      case "demo-new-site": state.objectPickerOpen = false; toast("Диалог создания строительства"); render(); break;
      case "demo-open-folder": state.appMenuOpen = false; toast("Открытие папки объекта DocSet"); render(); break;
      case "demo-generic-add": toast("Добавлена новая запись"); break;
      case "toast-demo": toast(el?.dataset.msg || "Выполнено"); break;
    }
  }

  // Hover-to-open cascading vertical submenu in compact desktop menu (⋯)
  document.addEventListener("mouseover", (e) => {
    if (!state.appMenuOpen) return;
    const wrap = e.target.closest("[data-vmenu-hover]");
    if (wrap && state.appMenuSub !== wrap.dataset.vmenuHover) {
      state.appMenuSub = wrap.dataset.vmenuHover;
      document.querySelectorAll(".vmenu-cat-wrap").forEach((el) => {
        el.classList.toggle("open", el.dataset.vmenuHover === state.appMenuSub);
      });
    }
  });

  // Excel cell mouse drag selection
  document.addEventListener("mousedown", (e) => {
    const cell = e.target.closest("[data-cell]");
    if (!cell || e.target.id === "inline-cell-input") return;
    if (state.gridEditing) commitInlineEdit();
    const [rStr, cStr, actId] = cell.dataset.cell.split(":");
    const r = Number(rStr), c = Number(cStr);
    state.gridRowSelected = [];
    if (e.shiftKey) {
      state.gridFocus = { r, c };
    } else {
      state.gridAnchor = { r, c };
      state.gridFocus = { r, c };
      state.gridDragging = true;
    }
    state.selectedActId = actId;
    render();
  });

  document.addEventListener("mouseover", (e) => {
    if (!state.gridDragging) return;
    const cell = e.target.closest("[data-cell]");
    if (!cell) return;
    const [rStr, cStr] = cell.dataset.cell.split(":");
    const r = Number(rStr), c = Number(cStr);
    if (state.gridFocus.r !== r || state.gridFocus.c !== c) {
      state.gridFocus = { r, c };
      render();
    }
  });
  document.addEventListener("mouseup", () => { state.gridDragging = false; });

  document.addEventListener("dblclick", (e) => {
    const cell = e.target.closest("[data-cell]");
    if (!cell) return;
    const [rStr, cStr] = cell.dataset.cell.split(":");
    startInlineEdit(Number(rStr), Number(cStr), null);
  });

  document.addEventListener("click", (e) => {
    const t = e.target;
    if (t.id === "inline-cell-input") return;
    if (state.gridEditing && !t.closest("[data-cell]")) commitInlineEdit();

    const rowHdr = t.closest("[data-row-hdr]");
    if (rowHdr) {
      const [rStr, actId] = rowHdr.dataset.rowHdr.split(":");
      const r = Number(rStr);
      const visCols = getVisibleActCols();
      if (e.shiftKey && state.gridRowSelected.length) {
        const start = state.gridRowSelected[0];
        state.gridRowSelected = [];
        for (let i = Math.min(start, r); i <= Math.max(start, r); i++) state.gridRowSelected.push(i);
        state.gridAnchor = { r: Math.min(start, r), c: 0 };
        state.gridFocus = { r: Math.max(start, r), c: visCols.length - 1 };
      } else {
        state.gridRowSelected = [r];
        state.gridAnchor = { r, c: 0 };
        state.gridFocus = { r, c: visCols.length - 1 };
      }
      state.selectedActId = actId;
      render(); return;
    }

    const nav = t.closest("[data-nav]");
    if (nav) {
      state.section = nav.dataset.nav; state.sectionSearch = ""; state.materialsDocsTableMode = false;
      state.inspectorFullscreen = false; state.highlightDocId = null; render(); return;
    }
    const actEl = t.closest("[data-action]");
    if (actEl && actEl.tagName !== "SELECT") { e.stopPropagation(); executeAction(actEl.dataset.action, actEl); return; }

    const vToggle = t.closest("[data-vmenu-toggle]");
    if (vToggle) { state.appMenuSub = state.appMenuSub === vToggle.dataset.vmenuToggle ? null : vToggle.dataset.vmenuToggle; render(); return; }
    const menuExec = t.closest("[data-menu-exec]");
    if (menuExec) { state.appMenuOpen = false; executeAction(menuExec.dataset.menuExec, menuExec); return; }

    const swObj = t.closest("[data-switch-obj]");
    if (swObj) {
      if (swObj.dataset.switchObj !== state.activeObjectId) pushNavContext();
      state.activeObjectId = swObj.dataset.switchObj;
      state.selectedActId = curActs()[0]?.id || null;
      state.selectedMaterialId = curMaterials()[0]?.id || null;
      state.objectPickerOpen = false;
      toast("Открыт объект: " + getObjectMeta().object.name);
      render(); return;
    }

    const sortTh = t.closest("[data-sort]");
    if (sortTh) { const k = sortTh.dataset.sort; state.actsSort = state.actsSort.key === k ? { key: k, dir: -state.actsSort.dir } : { key: k, dir: 1 }; render(); return; }
    const clearF = t.closest("[data-clear-filter]");
    if (clearF) { if (clearF.dataset.clearFilter === "suffix") state.actsSuffix = "all"; if (clearF.dataset.clearFilter === "status") state.actsStatus = "all"; if (clearF.dataset.clearFilter === "search") state.actsSearch = ""; render(); return; }
    const toggleSec = t.closest("[data-toggle-act-sec]");
    if (toggleSec) { state.actOpenSections[toggleSec.dataset.toggleActSec] = !state.actOpenSections[toggleSec.dataset.toggleActSec]; render(); return; }
    const jumpSec = t.closest("[data-jump-sec]");
    if (jumpSec) { const id = jumpSec.dataset.jumpSec; state.actOpenSections[id] = true; render(); setTimeout(() => document.getElementById("act-sec-" + id)?.scrollIntoView({ behavior: "smooth", block: "start" }), 20); return; }
    const togglePick = t.closest("[data-toggle-picker]");
    if (togglePick) { state.actActivePicker = state.actActivePicker === togglePick.dataset.togglePicker ? null : togglePick.dataset.togglePicker; render(); return; }

    const a = curActs().find((x) => x.id === state.selectedActId);
    if (t.closest("[data-add-rd]")) { markDirty("Добавлена РД"); a.designLinks.push({ rdId: t.closest("[data-add-rd]").dataset.addRd, inPoint2: true, inPoint6: true }); render(); return; }
    if (t.closest("[data-remove-rd]")) { markDirty("Удалена РД"); a.designLinks = a.designLinks.filter((l) => l.rdId !== t.closest("[data-remove-rd]").dataset.removeRd); render(); return; }
    if (t.closest("[data-add-act-mat]")) { const m = curMaterials().find((x) => x.id === t.closest("[data-add-act-mat]").dataset.addActMat); markDirty("Добавлен материал"); a.materialLinks.push({ matId: m.id, nameOverride: "", docIds: m.documents.map((d) => d.id) }); render(); return; }
    if (t.closest("[data-remove-act-mat]")) { markDirty("Удалён материал"); a.materialLinks = a.materialLinks.filter((l) => l.matId !== t.closest("[data-remove-act-mat]").dataset.removeActMat); render(); return; }
    if (t.closest("[data-add-act-sch]")) { const s = curSchemes().find((x) => x.id === t.closest("[data-add-act-sch]").dataset.addActSch); markDirty("Добавлена схема"); if (s.kind.includes("Протокол")) a.protocolIds.push(s.id); else a.schemeIds.push(s.id); render(); return; }
    if (t.closest("[data-remove-act-sch]")) { const id = t.closest("[data-remove-act-sch]").dataset.removeActSch; markDirty("Удалена схема"); a.schemeIds = a.schemeIds.filter((x) => x !== id); a.protocolIds = a.protocolIds.filter((x) => x !== id); render(); return; }
    if (t.closest("[data-add-act-ntd]")) { markDirty("Добавлен НТД"); a.normativeIds.push(t.closest("[data-add-act-ntd]").dataset.addActNtd); render(); return; }
    if (t.closest("[data-remove-act-ntd]")) { markDirty("Удалён НТД"); a.normativeIds = a.normativeIds.filter((x) => x !== t.closest("[data-remove-act-ntd]").dataset.removeActNtd); render(); return; }

    const lc = t.closest("[data-act-lifecycle]");
    if (lc && a) {
      markDirty("Смена статуса");
      const op = lc.dataset.actLifecycle;
      if (op === "sign") { a.status = "Подписан"; a.releaseInfo = "Подписан сегодня · защищён"; }
      if (op === "correct") { a.status = "Черновик"; a.revision += 1; a.releaseInfo = `Корректировка (ред. ${a.revision})`; }
      if (op === "cancel") { a.status = "Отменён"; a.releaseInfo = "Отменён"; }
      if (op === "reopen") { a.status = "Черновик"; a.releaseInfo = "Возвращён в черновик"; }
      render(); return;
    }
    if (t.closest("[data-reproduce-rev]")) { toast(`Воспроизведена редакция № ${t.closest("[data-reproduce-rev]").dataset.reproduceRev}`); return; }
    if (t.closest("[data-jump-mat]")) { pushNavContext(); state.section = "materials"; state.materialsMode = "object"; state.selectedMaterialId = t.closest("[data-jump-mat]").dataset.jumpMat; state.inspectorVisible = true; render(); return; }
    if (t.closest("[data-jump-act]")) { pushNavContext(); state.section = "acts"; state.selectedActId = t.closest("[data-jump-act]").dataset.jumpAct; state.inspectorVisible = true; render(); return; }

    const matMode = t.closest("[data-mat-mode]");
    if (matMode) { state.materialsMode = matMode.dataset.matMode; state.highlightDocId = null; render(); return; }
    const selMat = t.closest("[data-select-mat]");
    if (selMat) { state.selectedMaterialId = selMat.dataset.selectMat; state.highlightDocId = null; render(); return; }
    const selAllDoc = t.closest("[data-select-alldoc]");
    if (selAllDoc) { state.selectedAllDocKey = selAllDoc.dataset.selectAlldoc; render(); return; }
    const togMatSec = t.closest("[data-toggle-mat-sec]");
    if (togMatSec) { state.matOpenSections[togMatSec.dataset.toggleMatSec] = !state.matOpenSections[togMatSec.dataset.toggleMatSec]; render(); return; }
    const selGen = t.closest("[data-select-generic]");
    if (selGen) { const [k, id] = selGen.dataset.selectGeneric.split(":"); state[k] = id; render(); return; }

    const bgAct = t.closest("[data-bg-action]");
    if (bgAct) {
      if (bgAct.dataset.bgAction === "open-ai") { state.activeModal = "ai"; render(); }
      if (bgAct.dataset.bgAction === "open-files") { state.section = "materials"; state.materialsMode = "all-docs"; render(); }
      if (bgAct.dataset.bgAction === "open-batch-history") { state.activeModal = "batch"; state.batch.step = 4; render(); }
      return;
    }

    if (t.closest("[data-gs-scope]")) { state.gsearch.scope = t.closest("[data-gs-scope]").dataset.gsScope; state.gsearch.activeIdx = 0; render(); return; }
    if (t.closest("[data-gs-cat]")) { state.gsearch.category = t.closest("[data-gs-cat]").dataset.gsCat; state.gsearch.activeIdx = 0; render(); return; }
    if (t.closest("[data-gs-jump]")) { jumpFromGlobalSearch(Number(t.closest("[data-gs-jump]").dataset.gsJump)); return; }

    if (t.closest("[data-settings-tab]")) { state.settingsTab = t.closest("[data-settings-tab]").dataset.settingsTab; render(); return; }
    if (t.closest("[data-set-theme]")) { state.theme = t.closest("[data-set-theme]").dataset.setTheme; render(); return; }
    if (t.closest("[data-set-density]")) { state.density = t.closest("[data-set-density]").dataset.setDensity; render(); return; }
    if (t.closest("[data-set-font]")) { state.fontSize = t.closest("[data-set-font]").dataset.setFont; render(); return; }
    if (t.closest("[data-set-insp-w]")) { state.inspectorWidth = Number(t.closest("[data-set-insp-w]").dataset.setInspW); render(); return; }

    if (t.closest("[data-select-rq]")) { state.ai.selectedQueueId = t.closest("[data-select-rq]").dataset.selectRq; state.ai.selectedFieldIdx = 0; render(); return; }
    if (t.closest("[data-select-ai-field]") && t.tagName !== "INPUT") { state.ai.selectedFieldIdx = Number(t.closest("[data-select-ai-field]").dataset.selectAiField); render(); return; }
    if (t.closest("[data-batch-step]") && !t.closest("[data-batch-step]").disabled) { state.batch.step = Number(t.closest("[data-batch-step]").dataset.batchStep); render(); return; }
    if (t.closest("[data-batch-sel]")) {
      const m = t.closest("[data-batch-sel]").dataset.batchSel;
      if (m === "all") state.batch.selectedIds = curActs().map((x) => x.id);
      if (m === "ready") state.batch.selectedIds = curActs().filter((x) => validateAct(x).errors.length === 0).map((x) => x.id);
      if (m === "none") state.batch.selectedIds = [];
      render(); return;
    }
    if (t.closest("[data-batch-fix]")) { state.activeModal = null; state.section = "acts"; state.selectedActId = t.closest("[data-batch-fix]").dataset.batchFix; state.inspectorVisible = true; state.actOpenSections.check = true; render(); return; }
  });

  document.addEventListener("change", (e) => {
    const t = e.target;
    if (t.dataset.checkAct) { const a = curActs().find((x) => x.id === t.dataset.checkAct); if (a) { a.checked = t.checked; render(); } return; }
    if (t.dataset.toggleCol) { const k = t.dataset.toggleCol; if (!t.checked && Object.values(state.actsVisibleCols).filter(Boolean).length <= 1) { t.checked = true; return; } state.actsVisibleCols[k] = t.checked; render(); return; }
    if (t.dataset.action === "bulk-set-status" && t.value) { markDirty("Массовый статус"); curActs().filter((a) => a.checked).forEach((a) => { a.status = t.value; }); toast(`Статус «${t.value}» применён`); render(); return; }
    if (t.dataset.actSignatory) { const a = curActs().find((x) => x.id === state.selectedActId); markDirty("Подписант"); a.signatories[t.dataset.actSignatory] = t.value; render(); return; }
    if (t.dataset.rdFlag) { const [rdId, flag] = t.dataset.rdFlag.split(":"); const a = curActs().find((x) => x.id === state.selectedActId); const l = a.designLinks.find((x) => x.rdId === rdId); if (l) { markDirty("Флаг РД"); l[flag === "p2" ? "inPoint2" : "inPoint6"] = t.checked; render(); } return; }
    if (t.dataset.toggleActMdoc) { const [mId, dId] = t.dataset.toggleActMdoc.split(":"); const a = curActs().find((x) => x.id === state.selectedActId); const ml = a.materialLinks.find((l) => l.matId === mId); if (ml) { markDirty("Документы в акте"); ml.docIds = t.checked ? [...new Set([...ml.docIds, dId])] : ml.docIds.filter((x) => x !== dId); render(); } return; }
    if (t.dataset.aiSetting) { DATA.aiSettings[t.dataset.aiSetting] = t.type === "checkbox" ? t.checked : t.value; render(); return; }
    if (t.dataset.batchAct) { const id = t.dataset.batchAct; state.batch.selectedIds = t.checked ? [...new Set([...state.batch.selectedIds, id])] : state.batch.selectedIds.filter((x) => x !== id); render(); return; }
    if (t.dataset.batchFmt) { state.batch.formats[t.dataset.batchFmt] = t.checked; render(); return; }
    if (t.dataset.batchOpt) { state.batch[t.dataset.batchOpt] = t.type === "checkbox" ? t.checked : t.value; render(); return; }
    if (t.dataset.bind === "aiVerified") { state.ai.verified = t.checked; render(); return; }
    if (t.dataset.bind === "aiEngine") { state.ai.engine = t.value; render(); return; }
    if (t.dataset.bind && t.tagName === "SELECT") { state[t.dataset.bind] = t.value; render(); return; }
  });

  document.addEventListener("input", (e) => {
    const t = e.target;
    if (t.id === "inline-cell-input" && state.gridEditing) { state.gridEditing.value = t.value; return; }
    if (t.dataset.bindRange === "inspectorWidth") { state.inspectorWidth = Number(t.value); render(); return; }
    if (t.dataset.bind === "gsearchQuery") { state.gsearch.query = t.value; state.gsearch.activeIdx = 0; render(); return; }
    if (t.dataset.bind && t.tagName === "INPUT") { state[t.dataset.bind] = t.value; render(); return; }
    if (t.dataset.actField) {
      const a = curActs().find((x) => x.id === state.selectedActId);
      if (!a) return;
      a[t.dataset.actField] = t.value;
      if (t.dataset.actField === "number" || t.dataset.actField === "suffix") a.finalNumber = a.suffix ? `${a.number}-${a.suffix}` : String(a.number);
      state.dirty = true; render(); return;
    }
    if (t.dataset.matField) { const m = curMaterials().find((x) => x.id === state.selectedMaterialId); if (m) { m[t.dataset.matField] = t.value; state.dirty = true; render(); } return; }
    if (t.dataset.editMdoc) { const [mId, dId, f] = t.dataset.editMdoc.split(":"); const d = curMaterials().find((x) => x.id === mId)?.documents.find((x) => x.id === dId); if (d) { d[f] = t.value; state.dirty = true; } return; }
    if (t.dataset.editAiField) { const f = DATA.recognitionQueue.find((x) => x.id === state.ai.selectedQueueId)?.reviewFields[Number(t.dataset.editAiField)]; if (f) { f.value = t.value; f.status = "Подтверждено"; } return; }
  });

  // Keyboard: Global Search, Back (Alt+Left), Excel Grid Navigation & Inline Edit
  document.addEventListener("keydown", (e) => {
    if (state.gridEditing) {
      if (e.key === "Enter") { e.preventDefault(); commitInlineEdit("down"); return; }
      if (e.key === "Tab") { e.preventDefault(); commitInlineEdit("right"); return; }
      if (e.key === "Escape") { e.preventDefault(); state.gridEditing = null; render(); return; }
      return;
    }
    if (state.activeModal === "gsearch") {
      const results = buildGlobalSearchResults();
      if (e.key === "ArrowDown") { e.preventDefault(); state.gsearch.activeIdx = Math.min(results.length - 1, state.gsearch.activeIdx + 1); render(); return; }
      if (e.key === "ArrowUp") { e.preventDefault(); state.gsearch.activeIdx = Math.max(0, state.gsearch.activeIdx - 1); render(); return; }
      if (e.key === "Enter" && results.length) { e.preventDefault(); jumpFromGlobalSearch(state.gsearch.activeIdx); return; }
      if (e.key === "Tab") {
        e.preventDefault();
        const order = ["current", "all", "library"];
        state.gsearch.scope = order[(order.indexOf(state.gsearch.scope) + 1) % order.length];
        state.gsearch.activeIdx = 0; render(); return;
      }
    }
    if (e.key === "Escape") {
      if (state.activeModal) { state.activeModal = null; render(); return; }
      if (state.objectPickerOpen || state.appMenuOpen || state.columnsMenuOpen) { state.objectPickerOpen = false; state.appMenuOpen = false; state.columnsMenuOpen = false; render(); return; }
    }
    if (e.altKey && e.key === "ArrowLeft") { e.preventDefault(); popNavContext(); return; }
    if (e.ctrlKey && e.shiftKey && e.code === "KeyF") { e.preventDefault(); executeAction("open-gsearch"); return; }
    if (e.ctrlKey && !e.shiftKey && e.code === "KeyS") { e.preventDefault(); executeAction("save-object"); return; }
    if (e.ctrlKey && !e.shiftKey && e.code === "KeyH") { e.preventDefault(); executeAction("toggle-find-bar"); return; }
    if (e.altKey && e.key === "Enter") { e.preventDefault(); executeAction("toggle-inspector"); return; }

    const isInput = ["INPUT", "TEXTAREA", "SELECT"].includes(document.activeElement?.tagName);
    if (isInput || state.activeModal) return;

    if (e.ctrlKey && e.code === "KeyZ") { e.preventDefault(); doUndo(); return; }
    if (e.ctrlKey && e.code === "KeyY") { e.preventDefault(); doRedo(); return; }

    // Excel keyboard controls in ActsGrid
    if (state.section === "acts") {
      const filtered = getFilteredActs();
      const visCols = getVisibleActCols();
      if (!filtered.length) return;
      if (e.ctrlKey && e.code === "KeyD") { e.preventDefault(); applyRangeOperation("fill-down"); return; }
      if (e.ctrlKey && e.code === "KeyC") {
        e.preventDefault();
        const rng = getGridRange();
        const lines = [];
        for (let r = rng.r1; r <= rng.r2; r++) {
          const vals = [];
          for (let c = rng.c1; c <= rng.c2; c++) vals.push(filtered[r]?.[visCols[c].key] || "");
          lines.push(vals.join("\t"));
        }
        try { navigator.clipboard?.writeText(lines.join("\n")); } catch {}
        toast(`Скопировано в TSV: ${rng.rows}×${rng.cols}`); return;
      }
      if (e.key === "Delete") { e.preventDefault(); applyRangeOperation("clear"); return; }
      if (e.key === "F2") { e.preventDefault(); startInlineEdit(state.gridAnchor.r, state.gridAnchor.c, null); return; }
      if (["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"].includes(e.key)) {
        e.preventDefault();
        const target = e.shiftKey ? state.gridFocus : state.gridAnchor;
        if (e.key === "ArrowUp") target.r = Math.max(0, target.r - 1);
        if (e.key === "ArrowDown") target.r = Math.min(filtered.length - 1, target.r + 1);
        if (e.key === "ArrowLeft") target.c = Math.max(0, target.c - 1);
        if (e.key === "ArrowRight") target.c = Math.min(visCols.length - 1, target.c + 1);
        if (!e.shiftKey) state.gridFocus = { ...state.gridAnchor };
        state.selectedActId = filtered[state.gridAnchor.r].id;
        render(); return;
      }
      // Excel direct typing into active cell!
      if (!e.ctrlKey && !e.altKey && !e.metaKey && e.key.length === 1) {
        e.preventDefault();
        startInlineEdit(state.gridAnchor.r, state.gridAnchor.c, e.key);
      }
    }
  });

  function checkResponsive() {
    if (window.innerWidth < 900 && !state.sidebarCollapsed) { state.sidebarCollapsed = true; render(); }
  }
  window.addEventListener("resize", checkResponsive);

  function applyInitialHash() {
    const qs = new URLSearchParams(location.search);
    if (qs.get("theme") === "dark") state.theme = "dark";
    if (["ultra", "compact", "comfortable", "spacious"].includes(qs.get("density"))) state.density = qs.get("density");
    if (["11", "12", "13", "14"].includes(qs.get("font"))) state.fontSize = qs.get("font");

    const h = (location.hash || "").replace(/^#/, "");
    if (["object", "acts", "materials", "schemes", "design", "normative", "people", "organizations"].includes(h)) state.section = h;
    else if (h === "all-docs") { state.section = "materials"; state.materialsMode = "all-docs"; }
    else if (h === "materials-table") { state.section = "materials"; state.materialsDocsTableMode = true; }
    else if (["gsearch", "settings", "ai", "batch"].includes(h)) {
      state.activeModal = h;
      if (h === "gsearch" && qs.get("scope")) state.gsearch.scope = qs.get("scope");
    } else if (h === "menu") { state.appMenuOpen = true; state.appMenuSub = "view"; }
  }

  applyInitialHash();
  checkResponsive();
  render();
})();
