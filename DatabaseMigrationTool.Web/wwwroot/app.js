const state = {
  view: "migration",
  step: 1,
  connected: false,
  connMode: "form",
  colStatusFilter: "all",
  srcColFilter: "",
  dstColFilter: "",
  sourceTables: [],
  destinationTables: [],
  selectedSource: new Set(),
  selectedDest: new Set(),
  pairs: [],
  activePairIndex: 0,
  savedProfiles: [],
  activeSavedFile: null,
  activeSavedParsed: null,
  activeSavedRaw: "",
  savedViewMode: "form",
  lastRunCompleted: false,
  lastFailedPairs: [],
  lastJobSnapshot: null,
  dashFilter: "all",
  activeLogFile: null,
  jobPollTimer: null,
  liveLogTimer: null
};

const $ = (id) => document.getElementById(id);

const SUN_ICON = `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="5"/><line x1="12" y1="1" x2="12" y2="3"/><line x1="12" y1="21" x2="12" y2="23"/><line x1="4.22" y1="4.22" x2="5.64" y2="5.64"/><line x1="18.36" y1="18.36" x2="19.78" y2="19.78"/><line x1="1" y1="12" x2="3" y2="12"/><line x1="21" y1="12" x2="23" y2="12"/><line x1="4.22" y1="19.78" x2="5.64" y2="18.36"/><line x1="18.36" y1="5.64" x2="19.78" y2="4.22"/></svg>`;
const MOON_ICON = `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 12.79A9 9 0 1 1 11.21 3 7 7 0 0 0 21 12.79z"/></svg>`;

// Theme (Light / Dark)
function applyTheme(theme) {
  const isDark = theme === "dark";
  document.documentElement.setAttribute("data-theme", isDark ? "dark" : "light");
  localStorage.setItem("dmt_theme", isDark ? "dark" : "light");
  const btn = $("themeToggleBtn");
  if (btn) {
    btn.innerHTML = isDark ? SUN_ICON : MOON_ICON;
    btn.title = isDark ? "Switch to Light Mode" : "Switch to Dark Mode";
  }
}

function toggleTheme() {
  const current = localStorage.getItem("dmt_theme") || "light";
  applyTheme(current === "dark" ? "light" : "dark");
}

function showToast(message, type = "info", durationMs = 3200) {
  const toast = document.createElement("div");
  toast.className = `toast ${type}`;
  toast.textContent = message;
  $("toastContainer").appendChild(toast);
  if (durationMs > 0) setTimeout(() => toast.remove(), durationMs);
  return toast;
}

function showModal({ title, html, buttons = [{ label: "Close", className: "btn btn-primary", onClick: closeModal }] }) {
  $("modalTitle").textContent = title;
  $("modalBody").innerHTML = html;
  const footer = $("modalFooter");
  footer.innerHTML = "";
  buttons.forEach((b) => {
    const btn = document.createElement("button");
    btn.className = b.className || "btn btn-secondary";
    btn.textContent = b.label;
    btn.addEventListener("click", () => b.onClick && b.onClick());
    footer.appendChild(btn);
  });
  $("modalBackdrop").classList.remove("hidden");
}

function closeModal() {
  $("modalBackdrop").classList.add("hidden");
  const modalDlg = document.querySelector("#modalBackdrop .modal-dialog");
  if (modalDlg) modalDlg.classList.remove("modal-xl");
}

function confirmModal(title, html, confirmLabel = "Confirm", confirmClass = "btn btn-primary") {
  return new Promise((resolve) => {
    showModal({
      title,
      html,
      buttons: [
        { label: "Cancel", className: "btn btn-secondary", onClick: () => { closeModal(); resolve(false); } },
        { label: confirmLabel, className: confirmClass, onClick: () => { closeModal(); resolve(true); } }
      ]
    });
  });
}

async function api(url, method = "GET", body = null) {
  const opts = { method, headers: { "Content-Type": "application/json" } };
  if (body !== null) opts.body = JSON.stringify(body);
  const res = await fetch(url, opts);
  const data = await res.json().catch(() => ({}));
  if (!res.ok) throw new Error(data.detail || data.error || data.message || data.title || `HTTP ${res.status}`);
  return data;
}

// Reusable Searchable Select
function enhanceSelect(selectEl, placeholder = "Search...") {
  if (!selectEl) return;
  let wrapper = selectEl.nextElementSibling;
  if (wrapper && wrapper.classList.contains("sselect")) wrapper.remove();

  selectEl.style.display = "none";
  wrapper = document.createElement("div");
  wrapper.className = "sselect";

  const trigger = document.createElement("button");
  trigger.type = "button";
  trigger.className = "sselect-trigger";
  trigger.disabled = selectEl.disabled;

  const labelSpan = document.createElement("span");
  labelSpan.className = "sselect-label";
  const pillsSpan = document.createElement("span");
  pillsSpan.className = "sselect-inline-pills";

  const updateTriggerLabel = () => {
    const opt = selectEl.options[selectEl.selectedIndex];
    labelSpan.textContent = opt ? opt.textContent : "-- Select --";
    pillsSpan.innerHTML = opt?.dataset?.pillsHtml || "";
    trigger.disabled = selectEl.disabled;
  };
  updateTriggerLabel();

  const caret = document.createElement("span");
  caret.textContent = "▾";
  caret.style.color = "#64748b";
  trigger.append(labelSpan, pillsSpan, caret);

  const menu = document.createElement("div");
  menu.className = "sselect-menu hidden";

  const searchInput = document.createElement("input");
  searchInput.type = "text";
  searchInput.className = "sselect-search";
  searchInput.placeholder = placeholder;

  const optionsBox = document.createElement("div");
  optionsBox.className = "sselect-options";
  menu.append(searchInput, optionsBox);
  wrapper.append(trigger, menu);
  selectEl.insertAdjacentElement("afterend", wrapper);

  const renderOptions = () => {
    const q = searchInput.value.trim().toLowerCase();
    optionsBox.innerHTML = "";
    let count = 0;
    Array.from(selectEl.options).forEach((opt) => {
      const meta = opt.dataset.meta || "";
      if (q && !opt.textContent.toLowerCase().includes(q) && !meta.toLowerCase().includes(q)) return;
      count++;
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "sselect-opt" + (opt.value === selectEl.value ? " active" : "");
      const nameEl = document.createElement("span");
      nameEl.textContent = opt.textContent;
      btn.appendChild(nameEl);
      if (meta) {
        const metaEl = document.createElement("span");
        metaEl.className = "sselect-opt-meta";
        metaEl.textContent = meta;
        btn.appendChild(metaEl);
      }
      btn.disabled = opt.disabled;
      btn.addEventListener("click", () => {
        selectEl.value = opt.value;
        updateTriggerLabel();
        menu.classList.add("hidden");
        selectEl.dispatchEvent(new Event("change", { bubbles: true }));
      });
      optionsBox.appendChild(btn);
    });
    if (count === 0) {
      const empty = document.createElement("div");
      empty.className = "sselect-empty";
      empty.textContent = "No matching options";
      optionsBox.appendChild(empty);
    }
  };

  trigger.addEventListener("click", (e) => {
    e.stopPropagation();
    document.querySelectorAll(".sselect-menu").forEach((m) => { if (m !== menu) m.classList.add("hidden"); });
    const opening = menu.classList.contains("hidden");
    menu.classList.toggle("hidden", !opening);
    if (opening) {
      searchInput.value = "";
      renderOptions();
      searchInput.focus();
    }
  });

  searchInput.addEventListener("input", renderOptions);
  searchInput.addEventListener("click", (e) => e.stopPropagation());
  selectEl._syncSearchable = updateTriggerLabel;
}

document.addEventListener("click", () => {
  document.querySelectorAll(".sselect-menu").forEach((m) => m.classList.add("hidden"));
});

// Top-Level View Switcher
function switchMainView(viewName) {
  state.view = viewName;
  ["migration", "configurations", "savedjson", "history", "logs"].forEach((v) => {
    $(`view-${v}`).classList.toggle("hidden", v !== viewName);
  });
  document.querySelectorAll(".nav-tab").forEach((b) => b.classList.toggle("active", b.dataset.view === viewName));

  if (viewName === "savedjson") loadSavedJsonProfiles();
  if (viewName === "history") loadAuditHistory();
  if (viewName === "logs") {
    loadLogFiles();
    loadLiveLogs();
  }
}

function goToStep(stepNum) {
  state.step = stepNum;
  $("step1View").classList.toggle("hidden", stepNum !== 1);
  $("step2View").classList.toggle("hidden", stepNum !== 2);
  $("step3View").classList.toggle("hidden", stepNum !== 3);
  $("step4View").classList.toggle("hidden", stepNum !== 4);

  document.querySelectorAll(".step-item").forEach((el) => {
    const s = Number(el.dataset.step);
    el.classList.toggle("active", s === stepNum);
    el.classList.toggle("done", s < stepNum);
  });

  if (stepNum === 3) refreshDbHealth();
  if (stepNum === 4 && state.lastJobSnapshot) renderStep4Dashboard();
}

// Config & Connections
function getProfile(prefix) {
  return {
    role: prefix === "src" ? "source" : "destination",
    server: $(`${prefix}Server`).value.trim(),
    integratedSecurity: $(`${prefix}Auth`).value === "windows",
    userId: $(`${prefix}User`).value.trim(),
    password: $(`${prefix}Pass`).value,
    trustServerCertificate: true
  };
}

function toggleAuthFields(prefix) {
  const isSql = $(`${prefix}Auth`).value === "sql";
  $(`${prefix}SqlFields`).classList.toggle("hidden", !isSql);
}

function applyConfigToForm(cfg) {
  $("srcServer").value = cfg.source.server || "";
  $("srcAuth").value = cfg.source.integratedSecurity ? "windows" : "sql";
  $("srcUser").value = cfg.source.userId || "";
  toggleAuthFields("src");

  $("dstServer").value = cfg.destination.server || "";
  $("dstAuth").value = cfg.destination.integratedSecurity ? "windows" : "sql";
  $("dstUser").value = cfg.destination.userId || "";
  toggleAuthFields("dst");

  if (cfg.rawJson) $("rawJsonEditor").value = cfg.rawJson;
  $("connSummarySubtitle").textContent = `Source: ${$("srcServer").value || "—"}  →  Destination: ${$("dstServer").value || "—"}`;
}

function setConnEditorMode(mode) {
  state.connMode = mode;
  $("modeFormBtn").classList.toggle("active", mode === "form");
  $("modeJsonBtn").classList.toggle("active", mode === "json");
  $("connFormView").classList.toggle("hidden", mode !== "form");
  $("connJsonView").classList.toggle("hidden", mode !== "json");

  if (mode === "json") {
    const build = (prefix) => {
      const p = getProfile(prefix);
      return p.integratedSecurity
        ? `Server=${p.server};Integrated Security=True;TrustServerCertificate=True;`
        : `Server=${p.server};Integrated Security=False;User ID=${p.userId};Password=${p.password || "********"};TrustServerCertificate=True;`;
    };
    $("rawJsonEditor").value = JSON.stringify({
      ConnectionStrings: { SourceConnection: build("src"), DestinationConnection: build("dst") }
    }, null, 2);
  }
}

async function initConfig() {
  applyTheme(localStorage.getItem("dmt_theme") || "light");
  try {
    const [cfg, eng] = await Promise.all([api("/api/config"), api("/api/engine-config")]);
    applyConfigToForm(cfg);
    applyEngineSettings(eng);
    enhanceSelect($("srcAuth"), "Search auth...");
    enhanceSelect($("dstAuth"), "Search auth...");
    enhanceSelect($("srcDbSelect"), "Search database...");
    enhanceSelect($("dstDbSelect"), "Search database...");

    if (localStorage.getItem("dmt_connected") === "true") {
      await connectServers(false, true);
    }
  } catch (err) {
    showToast("Failed to load config: " + err.message, "err");
  }
}

function applyEngineSettings(eng) {
  $("cfgChunkSize").value = eng.chunkSize;
  $("cfgMaxWorkers").value = eng.maxParallelWorkers;
  $("cfgTimeout").value = eng.commandTimeoutSeconds;
  $("cfgHealthInterval").value = eng.healthPollIntervalMs;
  $("cfgAdaptive").checked = eng.adaptiveParallelism;
  $("cfgCommitPerChunk").checked = eng.commitPerChunk;
  $("hlChunkSize").textContent = Number(eng.chunkSize).toLocaleString();
}

async function saveEngineSettings() {
  try {
    const updated = await api("/api/engine-config", "POST", {
      chunkSize: Number($("cfgChunkSize").value) || 25000,
      maxParallelWorkers: Number($("cfgMaxWorkers").value) || 4,
      commandTimeoutSeconds: Number($("cfgTimeout").value) || 0,
      healthPollIntervalMs: Number($("cfgHealthInterval").value) || 3000,
      adaptiveParallelism: $("cfgAdaptive").checked,
      commitPerChunk: $("cfgCommitPerChunk").checked
    });
    applyEngineSettings(updated);
    showToast("Engine settings saved.", "ok");
  } catch (err) {
    showModal({ title: "Save Error", html: `<p style="color:#dc2626;">${err.message}</p>` });
  }
}

async function testConnection(prefix) {
  const target = $(`${prefix}TestResult`);
  target.textContent = "Testing...";
  target.className = "hint";
  try {
    const res = await api("/api/config/test", "POST", getProfile(prefix));
    target.textContent = res.message;
    target.className = "hint ok";
    showToast(res.message, "ok");
  } catch (err) {
    target.textContent = err.message;
    target.className = "hint err";
    showToast(err.message, "err");
  }
}

async function connectServers(applyFromConfigView = false, silent = false) {
  $("connectBtn").disabled = true;
  $("quickConnectBtn").disabled = true;
  $("quickConnectBtn").textContent = "Connecting...";
  $("connStatusPill").className = "conn-pill connecting";
  $("connStatusText").textContent = "Connecting...";
  const progressToast = showToast("Connecting to Source & Destination servers...", "info", 0);
  try {
    if (applyFromConfigView) {
      progressToast.textContent = "Saving server configuration...";
      const persistToDisk = $("persistConfig").checked;
      if (state.connMode === "json") {
        const updated = await api("/api/config/update-raw", "POST", { rawJson: $("rawJsonEditor").value, persistToDisk });
        applyConfigToForm(updated);
      } else {
        const updated = await api("/api/config/update", "POST", {
          source: getProfile("src"),
          destination: getProfile("dst"),
          persistToDisk
        });
        applyConfigToForm({ source: getProfile("src"), destination: getProfile("dst"), rawJson: updated.rawJson });
      }
    }

    progressToast.textContent = "Discovering databases...";
    const res = await api("/api/connect", "POST");
    const savedSrcDb = localStorage.getItem("dmt_src_db");
    const savedDstDb = localStorage.getItem("dmt_dst_db");
    const srcIdx = savedSrcDb && res.sourceDatabases.includes(savedSrcDb) ? res.sourceDatabases.indexOf(savedSrcDb) : 0;
    const dstIdx = savedDstDb && res.destinationDatabases.includes(savedDstDb)
      ? res.destinationDatabases.indexOf(savedDstDb)
      : (res.destinationDatabases.length > 1 ? 1 : 0);

    populateDbSelect("srcDbSelect", res.sourceDatabases, srcIdx);
    populateDbSelect("dstDbSelect", res.destinationDatabases, dstIdx);

    ["srcDbSelect", "dstDbSelect", "srcTableFilter", "dstTableFilter", "srcSelectAll", "dstSelectAll", "autoMatchBtn", "unpairedBtn"]
      .forEach((id) => ($(id).disabled = false));
    $("srcDbSelect")._syncSearchable?.();
    $("dstDbSelect")._syncSearchable?.();

    progressToast.textContent = `Loading tables from ${$("srcDbSelect").value} & ${$("dstDbSelect").value}...`;
    state.connected = true;
    await Promise.all([loadTables("source"), loadTables("destination")]);
    renderPairs();
    updateStep1ButtonStates();
    localStorage.setItem("dmt_connected", "true");
    localStorage.setItem("dmt_src_db", $("srcDbSelect").value);
    localStorage.setItem("dmt_dst_db", $("dstDbSelect").value);
    $("connStatusPill").className = "conn-pill connected";
    $("connStatusText").textContent = `Connected (${res.sourceDatabases.length} DBs)`;
    progressToast.remove();
    if (!silent) showToast(`Connected (${res.sourceDatabases.length} source DBs, ${state.sourceTables.length} tables loaded)`, "ok");
    if (applyFromConfigView) switchMainView("migration");
  } catch (err) {
    progressToast.remove();
    state.connected = false;
    localStorage.removeItem("dmt_connected");
    $("connStatusPill").className = "conn-pill disconnected";
    $("connStatusText").textContent = "Connection Failed";
    if (!silent) showModal({ title: "Connection Failed", html: `<p style="color:#dc2626;margin:0;">${err.message}</p>` });
    else showToast("Auto-reconnect failed: " + err.message, "err");
  } finally {
    $("connectBtn").disabled = false;
    $("quickConnectBtn").disabled = false;
    $("quickConnectBtn").textContent = "Connect";
  }
}

// Step 1: Tables
function populateDbSelect(id, dbs, defaultIdx) {
  const sel = $(id);
  sel.innerHTML = "";
  dbs.forEach((db) => {
    const opt = document.createElement("option");
    opt.value = db;
    opt.textContent = db;
    sel.appendChild(opt);
  });
  if (dbs.length > 0) sel.selectedIndex = Math.min(defaultIdx, dbs.length - 1);
  enhanceSelect(sel, "Search database...");
}

async function loadTables(side) {
  const isSrc = side === "source";
  const db = $(isSrc ? "srcDbSelect" : "dstDbSelect").value;
  if (!db) return;
  const tables = await api(`/api/tables/${side}?database=${encodeURIComponent(db)}`);
  if (isSrc) { state.sourceTables = tables; state.selectedSource.clear(); }
  else { state.destinationTables = tables; state.selectedDest.clear(); }
  renderTableList(side);
}

function getFilteredTables(side) {
  const isSrc = side === "source";
  const tables = isSrc ? state.sourceTables : state.destinationTables;
  const filter = $(isSrc ? "srcTableFilter" : "dstTableFilter").value.trim().toLowerCase();
  return tables.filter((t) => t.fullName.toLowerCase().includes(filter));
}

function getPendingSelections(side) {
  const selected = side === "source" ? state.selectedSource : state.selectedDest;
  return [...selected].filter((t) => !isTableQueued(side, t));
}

function updateSelectAllCheckbox(side) {
  const isSrc = side === "source";
  const selected = isSrc ? state.selectedSource : state.selectedDest;
  const filtered = getFilteredTables(side).filter((t) => !isTableQueued(side, t.fullName));
  const cb = $(isSrc ? "srcSelectAll" : "dstSelectAll");
  if (filtered.length === 0) { cb.checked = false; cb.indeterminate = false; return; }
  const checkedCount = filtered.filter((t) => selected.has(t.fullName)).length;
  cb.checked = checkedCount === filtered.length;
  cb.indeterminate = checkedCount > 0 && checkedCount < filtered.length;
}

function isTableQueued(side, fullName) {
  const key = fullName.toLowerCase();
  return side === "source"
    ? state.pairs.some((p) => p.sourceTable.toLowerCase() === key)
    : state.pairs.some((p) => p.destinationTable.toLowerCase() === key);
}

function renderTableList(side) {
  const isSrc = side === "source";
  const selected = isSrc ? state.selectedSource : state.selectedDest;
  const container = $(isSrc ? "srcTablesList" : "dstTablesList");
  const filtered = getFilteredTables(side);

  // Ensure queued tables remain checked & locked
  for (const t of filtered) {
    if (isTableQueued(side, t.fullName)) selected.add(t.fullName);
  }

  const pendingCount = getPendingSelections(side).length;
  $(isSrc ? "srcTableCount" : "dstTableCount").textContent = pendingCount > 0
    ? `${pendingCount} new / ${filtered.length}`
    : filtered.length;
  updateSelectAllCheckbox(side);

  if (filtered.length === 0) { container.innerHTML = `<div class="empty-msg">No tables found</div>`; return; }

  container.innerHTML = filtered.map((t) => {
    const queued = isTableQueued(side, t.fullName);
    const checked = queued || selected.has(t.fullName) ? "checked" : "";
    const disabledAttr = queued ? `disabled title="Already in Migration Queue — remove from queue or Clear Queue to reset"` : "";
    const queuedBadge = queued ? `<span class="badge badge-queued">Queued</span>` : "";
    const temporal = t.isTemporal ? `<span class="badge badge-temporal">Temporal</span>` : "";
    return `
      <div class="table-item">
        <label><input type="checkbox" data-side="${side}" data-table="${t.fullName}" ${checked} ${disabledAttr} /><span>${t.fullName}</span></label>
        <span>${queuedBadge} ${temporal} <span class="badge">${t.rowCount.toLocaleString()}</span></span>
      </div>`;
  }).join("");

  container.querySelectorAll("input[type='checkbox']").forEach((cb) => {
    cb.addEventListener("change", (e) => {
      const tbl = e.target.dataset.table;
      if (isTableQueued(side, tbl)) { e.target.checked = true; return; }
      if (e.target.checked) selected.add(tbl); else selected.delete(tbl);
      const pCount = getPendingSelections(side).length;
      $(isSrc ? "srcTableCount" : "dstTableCount").textContent = pCount > 0 ? `${pCount} new / ${filtered.length}` : filtered.length;
      updateSelectAllCheckbox(side);
      updateStep1ButtonStates();
    });
  });
  updateStep1ButtonStates();
}

function updateStep1ButtonStates() {
  const pendingSrc = getPendingSelections("source");
  const pendingDst = getPendingSelections("destination");
  const srcCount = pendingSrc.length;
  const dstCount = pendingDst.length;
  const pairBtn = $("pairSelectedBtn");
  const summary = $("selectionSummary");

  if (pairBtn) {
    pairBtn.textContent = `+ Pair 1:1 (${srcCount} ↔ ${dstCount})`;
    pairBtn.disabled = !state.connected || srcCount !== 1 || dstCount !== 1;
  }

  if (summary) {
    if (!state.connected) {
      summary.textContent = "Connect to select and pair tables";
      summary.className = "hint";
    } else if (srcCount === 0 && dstCount === 0) {
      summary.textContent = state.pairs.length > 0
        ? `${state.pairs.length} pair(s) in queue. Check 1 Source & 1 Destination table to pair 1:1, or use Auto-Match.`
        : "Check 1 Source & 1 Destination table to pair 1:1, or click Auto-Match by Name for multiple tables.";
      summary.className = "hint";
    } else if (srcCount === 1 && dstCount === 1) {
      summary.textContent = `Ready to pair: ${pendingSrc[0]} → ${pendingDst[0]}`;
      summary.className = "hint ok";
    } else {
      summary.textContent = `Manual pairing only allows 1 Source ↔ 1 Destination (selected: ${srcCount} Src, ${dstCount} Dst). Use Auto-Match by Name for multiple tables.`;
      summary.className = "hint err";
    }
  }

  const hasPairs = state.pairs.length > 0;
  if ($("sortFkBtn")) $("sortFkBtn").disabled = state.pairs.length < 2;
  if ($("clearPairsBtn")) $("clearPairsBtn").disabled = !hasPairs;
  if ($("autoMatchBtn")) $("autoMatchBtn").disabled = !state.connected || state.sourceTables.length === 0 || state.destinationTables.length === 0;
}

function toggleSelectAll(side, checked) {
  const isSrc = side === "source";
  const selected = isSrc ? state.selectedSource : state.selectedDest;
  getFilteredTables(side).forEach((t) => {
    if (isTableQueued(side, t.fullName)) {
      selected.add(t.fullName);
    } else if (checked) {
      selected.add(t.fullName);
    } else {
      selected.delete(t.fullName);
    }
  });
  renderTableList(side);
}

function autoMatchPairs() {
  const pendingSrc = getPendingSelections("source");
  const candidates = pendingSrc.length > 0
    ? pendingSrc
    : state.sourceTables.map((t) => t.fullName).filter((s) => !isTableQueued("source", s));

  const dstMap = new Map(
    state.destinationTables
      .filter((t) => !isTableQueued("destination", t.fullName))
      .map((t) => [t.fullName.toLowerCase(), t.fullName])
  );

  let added = 0;
  for (const s of candidates) {
    const match = dstMap.get(s.toLowerCase());
    if (match && !isTableQueued("source", s) && !isTableQueued("destination", match)) {
      state.selectedSource.add(s);
      state.selectedDest.add(match);
      state.pairs.push({ sourceTable: s, destinationTable: match, mappings: [], sourceColumns: [], destinationColumns: [], validation: [] });
      dstMap.delete(s.toLowerCase());
      added++;
    }
  }
  renderTableList("source");
  renderTableList("destination");
  renderPairs();
  showToast(`Auto-matched ${added} new table pair(s).`, added > 0 ? "ok" : "warn");
}

function pairSelected() {
  const src = getPendingSelections("source");
  const dst = getPendingSelections("destination");
  if (src.length !== 1 || dst.length !== 1) {
    showModal({
      title: "1:1 Pairing Only",
      html: `<p>Manual pairing requires <strong>exactly 1 Source</strong> and <strong>1 Destination</strong> table (currently selected: ${src.length} Source, ${dst.length} Destination).</p><p class="hint">For multiple tables, use <strong>Auto-Match by Name</strong>.</p>`
    });
    return;
  }

  const s = src[0];
  const d = dst[0];
  if (isTableQueued("source", s) || isTableQueued("destination", d)) {
    showToast("Selected table is already in the Migration Queue.", "warn");
    return;
  }

  state.pairs.push({ sourceTable: s, destinationTable: d, mappings: [], sourceColumns: [], destinationColumns: [], validation: [] });
  renderTableList("source");
  renderTableList("destination");
  renderPairs();
  showToast(`Paired ${s} → ${d}`, "ok");
}

async function sortPairsByFk() {
  if (state.pairs.length < 2) return;
  try {
    const res = await api("/api/tables/sort-fk", "POST", {
      destinationDb: $("dstDbSelect").value,
      pairs: state.pairs.map((p) => ({ sourceTable: p.sourceTable, destinationTable: p.destinationTable }))
    });
    const orderMap = new Map(res.pairs.map((p, i) => [`${p.sourceTable}::${p.destinationTable}`, i]));
    state.pairs.sort((a, b) => (orderMap.get(`${a.sourceTable}::${a.destinationTable}`) ?? 0) - (orderMap.get(`${b.sourceTable}::${b.destinationTable}`) ?? 0));
    renderPairs();
    showToast("Sorted pairs by FK dependency order.", "ok");
  } catch (err) {
    showModal({ title: "FK Sort Failed", html: `<p style="color:#dc2626;">${err.message}</p>` });
  }
}

function getUnpairedTables() {
  const pairedSrc = new Set(state.pairs.map((p) => p.sourceTable.toLowerCase()));
  const pairedDst = new Set(state.pairs.map((p) => p.destinationTable.toLowerCase()));
  return {
    extraSrc: state.sourceTables.filter((t) => !pairedSrc.has(t.fullName.toLowerCase())),
    extraDst: state.destinationTables.filter((t) => !pairedDst.has(t.fullName.toLowerCase()))
  };
}

function showUnpairedModal() {
  const { extraSrc, extraDst } = getUnpairedTables();
  const renderRows = (list) => list.length === 0
    ? `<tr><td colspan="2" class="empty-msg">None — all tables are paired!</td></tr>`
    : list.map((t) => `<tr><td>${t.fullName} ${t.isTemporal ? '<span class="badge badge-temporal">Temporal</span>' : ""}</td><td style="text-align:right;"><span class="badge">${t.rowCount.toLocaleString()}</span></td></tr>`).join("");

  const html = `
    <div style="margin-bottom:10px;display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">
      <span class="hint">Tables in Source or Destination not currently in the Migration Queue.</span>
      <input type="text" id="unpairedFilterInput" placeholder="Filter unpaired tables..." style="width:240px;" />
    </div>
    <div class="split-2">
      <div>
        <h4 style="margin:0 0 6px;font-size:13px;">Extra Source Tables (${extraSrc.length})</h4>
        <div class="list-scroll no-pad" style="height:55vh;"><table class="data-table" id="unpairedSrcTable" style="table-layout:fixed;"><thead><tr><th>Table</th><th style="width:90px;text-align:right;">Rows</th></tr></thead><tbody>${renderRows(extraSrc)}</tbody></table></div>
      </div>
      <div>
        <h4 style="margin:0 0 6px;font-size:13px;">Extra Destination Tables (${extraDst.length})</h4>
        <div class="list-scroll no-pad" style="height:55vh;"><table class="data-table" id="unpairedDstTable" style="table-layout:fixed;"><thead><tr><th>Table</th><th style="width:90px;text-align:right;">Rows</th></tr></thead><tbody>${renderRows(extraDst)}</tbody></table></div>
      </div>
    </div>`;

  showModal({ title: `Unpaired Tables (${extraSrc.length} Source, ${extraDst.length} Destination)`, html });
  document.querySelector("#modalBackdrop .modal-dialog")?.classList.add("modal-xl");

  $("unpairedFilterInput")?.addEventListener("input", (e) => {
    const q = e.target.value.trim().toLowerCase();
    $("unpairedSrcTable").querySelector("tbody").innerHTML = renderRows(extraSrc.filter((t) => t.fullName.toLowerCase().includes(q)));
    $("unpairedDstTable").querySelector("tbody").innerHTML = renderRows(extraDst.filter((t) => t.fullName.toLowerCase().includes(q)));
  });
}

function renderPairs() {
  $("pairCount").textContent = state.pairs.length;
  const { extraSrc, extraDst } = getUnpairedTables();
  $("unpairedCount").textContent = `${extraSrc.length} src / ${extraDst.length} dst`;

  const hasPairs = state.pairs.length > 0;
  state.lastRunCompleted = false;
  state.lastFailedPairs = [];
  $("retryFailedBtn")?.classList.add("hidden");
  $("goStep2Btn").disabled = !hasPairs;
  $("navStep2").disabled = !hasPairs;
  if (!hasPairs) $("navStep3").disabled = true;
  updateStep1ButtonStates();

  const box = $("pairsList");
  if (!hasPairs) {
    box.innerHTML = `<div class="empty-msg">No tables paired yet. Check tables above and click <strong>+ Pair Checked</strong> or <strong>Auto-Match Tables</strong>.</div>`;
    return;
  }

  const q = ($("queueFilterInput")?.value || "").trim().toLowerCase();
  const visiblePairs = state.pairs
    .map((p, idx) => ({ p, idx }))
    .filter(({ p }) => !q || p.sourceTable.toLowerCase().includes(q) || p.destinationTable.toLowerCase().includes(q));

  if (visiblePairs.length === 0) {
    box.innerHTML = `<div class="empty-msg">No queued tables match "${q}".</div>`;
    return;
  }

  box.innerHTML = visiblePairs.map(({ p, idx }) => `
    <div class="pair-chip" draggable="true" data-idx="${idx}">
      <div class="pair-left">
        <span class="drag-handle" title="Drag to reorder">&#8942;&#8942;</span>
        <input type="text" inputmode="numeric" class="order-input" value="${idx + 1}" data-order-idx="${idx}" title="Type position number and press Enter" />
        <div class="pair-table-flow">
          <span class="pair-tbl-tag" title="${p.sourceTable}">${p.sourceTable}</span>
          <span class="pair-arrow">&rarr;</span>
          <span class="pair-tbl-tag" title="${p.destinationTable}">${p.destinationTable}</span>
        </div>
      </div>
      <div class="pair-chip-actions">
        <button class="icon-btn" data-move="-1" data-idx="${idx}">&uarr;</button>
        <button class="icon-btn" data-move="1" data-idx="${idx}">&darr;</button>
        <button class="icon-btn del" data-del="${idx}">&times;</button>
      </div>
    </div>`).join("");

  const movePairTo = (fromIdx, toIdx) => {
    const clamped = Math.max(0, Math.min(state.pairs.length - 1, toIdx));
    if (fromIdx === clamped || fromIdx < 0 || fromIdx >= state.pairs.length) return;
    const [item] = state.pairs.splice(fromIdx, 1);
    state.pairs.splice(clamped, 0, item);
    renderPairs();
  };

  // Editable order number
  box.querySelectorAll(".order-input").forEach((inp) => {
    const commitOrder = () => {
      const fromIdx = Number(inp.dataset.orderIdx);
      const targetPos = parseInt(inp.value, 10);
      if (!isNaN(targetPos)) movePairTo(fromIdx, targetPos - 1);
      else inp.value = fromIdx + 1;
    };
    inp.addEventListener("change", commitOrder);
    inp.addEventListener("keydown", (e) => {
      if (e.key === "Enter") { e.preventDefault(); commitOrder(); }
    });
  });

  // Drag and drop reordering
  let dragFromIdx = null;
  box.querySelectorAll(".pair-chip").forEach((chip) => {
    chip.addEventListener("dragstart", (e) => {
      dragFromIdx = Number(chip.dataset.idx);
      chip.classList.add("dragging");
      e.dataTransfer.effectAllowed = "move";
    });
    chip.addEventListener("dragend", () => {
      chip.classList.remove("dragging");
      box.querySelectorAll(".pair-chip").forEach((c) => c.classList.remove("drag-over"));
    });
    chip.addEventListener("dragover", (e) => {
      e.preventDefault();
      e.dataTransfer.dropEffect = "move";
      chip.classList.add("drag-over");
    });
    chip.addEventListener("dragleave", () => chip.classList.remove("drag-over"));
    chip.addEventListener("drop", (e) => {
      e.preventDefault();
      chip.classList.remove("drag-over");
      const toIdx = Number(chip.dataset.idx);
      if (dragFromIdx !== null && dragFromIdx !== toIdx) {
        movePairTo(dragFromIdx, toIdx);
      }
      dragFromIdx = null;
    });
  });

  box.querySelectorAll("[data-del]").forEach((btn) => btn.addEventListener("click", (e) => {
    const idx = Number(e.target.dataset.del);
    const removed = state.pairs.splice(idx, 1)[0];
    if (removed) {
      if (!isTableQueued("source", removed.sourceTable)) state.selectedSource.delete(removed.sourceTable);
      if (!isTableQueued("destination", removed.destinationTable)) state.selectedDest.delete(removed.destinationTable);
      renderTableList("source");
      renderTableList("destination");
    }
    renderPairs();
  }));
  box.querySelectorAll("[data-move]").forEach((btn) => btn.addEventListener("click", (e) => {
    const idx = Number(e.target.dataset.idx), target = idx + Number(e.target.dataset.move);
    movePairTo(idx, target);
  }));
}

// Step 2: Beautified Column Mapper
let mappingAbortController = null;

async function enterStep2() {
  if (state.pairs.length === 0) return;
  goToStep(2);
  await loadColumnMappings();
}

async function loadColumnMappings() {
  if (state.pairs.length === 0) return;
  if (mappingAbortController) mappingAbortController.abort();
  mappingAbortController = new AbortController();
  const signal = mappingAbortController.signal;

  const total = state.pairs.length;
  const chunkSize = 10;
  const srcDb = $("srcDbSelect").value;
  const dstDb = $("dstDbSelect").value;
  const mode = getSelectedMode();

  $("reloadMappingsBtn").disabled = true;
  $("goStep3Btn").disabled = true;
  $("saveMappingsBtn").disabled = true;

  const banner = $("mappingProgressBanner");
  const renderProgress = (done, currentLabel) => {
    const pct = total > 0 ? Math.round((done / total) * 100) : 0;
    banner.classList.remove("hidden");
    banner.innerHTML = `
      <div class="progress-card" style="margin-bottom:0;">
        <div class="progress-top">
          <strong>Loading Column Schemas...</strong>
          <span><strong>${done}</strong> / ${total} (${pct}%)</span>
        </div>
        <div class="progress-track"><div class="progress-fill" style="width:${pct}%"></div></div>
        <div class="progress-sub">
          <span>Current: ${currentLabel || "Starting..."}</span>
          <button type="button" class="btn btn-secondary btn-sm" id="cancelLoadMappingsBtn">Cancel</button>
        </div>
      </div>`;
    $("cancelLoadMappingsBtn")?.addEventListener("click", () => mappingAbortController?.abort());
  };

  renderProgress(0, state.pairs[0].sourceTable);
  $("mappingGridContainer").innerHTML = `<div class="empty-msg">Waiting for first batch of schemas...</div>`;

  try {
    let restoredCount = 0;
    let firstGridRendered = false;

    for (let i = 0; i < total; i += chunkSize) {
      if (signal.aborted) throw new DOMException("Aborted", "AbortError");
      const batch = state.pairs.slice(i, i + chunkSize);
      renderProgress(i, `${batch[0].sourceTable} (+${batch.length - 1} more)`);

      const res = await fetch("/api/mappings/load", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        signal,
        body: JSON.stringify({
          sourceDb: srcDb,
          destinationDb: dstDb,
          mode,
          applySaved: false,
          pairs: batch.map((p) => ({ sourceTable: p.sourceTable, destinationTable: p.destinationTable }))
        })
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) throw new Error(data.detail || data.error || data.title || `HTTP ${res.status}`);

      restoredCount += data.restoredCount || 0;
      state.pairs.splice(i, data.pairs.length, ...data.pairs);
      renderMapperSidebar();

      if (!firstGridRendered && state.pairs[0]?.sourceColumns?.length) {
        state.activePairIndex = 0;
        renderMapperSidebar();
        renderActiveMappingGrid();
        firstGridRendered = true;
      }
      renderProgress(Math.min(i + batch.length, total), batch[batch.length - 1].sourceTable);
    }

    banner.classList.add("hidden");
    banner.innerHTML = "";
    updateValidationButtonStates();
    showToast(
      restoredCount > 0
        ? `Loaded ${state.pairs.length} table(s). Found saved JSON profiles for ${restoredCount} table(s).`
        : `Loaded ${state.pairs.length} table(s).`,
      "ok"
    );
  } catch (err) {
    banner.classList.add("hidden");
    banner.innerHTML = "";
    if (err.name === "AbortError") showToast("Schema loading cancelled.", "warn");
    else showModal({ title: "Mapping Error", html: `<p style="color:#dc2626;">${err.message}</p>` });
  } finally {
    $("reloadMappingsBtn").disabled = false;
    updateValidationButtonStates();
    mappingAbortController = null;
  }
}

function updateValidationButtonStates() {
  updateApplyAllSavedButton();
  const hasPairs = state.pairs.length > 0;
  const allLoaded = hasPairs && state.pairs.every((p) => p.sourceColumns && p.sourceColumns.length > 0);
  const errorTables = state.pairs.filter((p) => (p.validation || []).some((i) => i.severity === "error"));
  const hasErrors = errorTables.length > 0;

  if ($("saveMappingsBtn")) $("saveMappingsBtn").disabled = !allLoaded;
  if ($("goStep3Btn")) {
    $("goStep3Btn").disabled = !allLoaded || hasErrors;
    $("goStep3Btn").title = hasErrors
      ? `Resolve mapping errors in ${errorTables.length} table(s) first`
      : "";
  }
  if ($("navStep3")) $("navStep3").disabled = !allLoaded || hasErrors;

  const isRunning = Boolean(state.jobPollTimer);
  if ($("transferBtn")) {
    $("transferBtn").disabled = !allLoaded || hasErrors || isRunning || state.lastRunCompleted;
    $("transferBtn").title = state.lastRunCompleted
      ? "Migration completed. Change mode, mappings, or queue to run again."
      : "";
  }
  if ($("previewBtn")) $("previewBtn").disabled = !allLoaded;

  const step3Banner = $("step3ValidationBanner");
  if (step3Banner) {
    if (hasErrors) {
      step3Banner.classList.remove("hidden", "clean", "has-warnings");
      step3Banner.classList.add("has-errors");
      step3Banner.innerHTML = `<strong>Cannot start migration:</strong> ${errorTables.length} table(s) have mapping errors for <strong>${getSelectedMode()}</strong> mode (${errorTables.slice(0, 3).map((t) => t.sourceTable).join(", ")}${errorTables.length > 3 ? "..." : ""}). Fix in Step 2 first.`;
    } else {
      step3Banner.classList.add("hidden");
    }
  }
}

function renderMapperSidebar() {
  const list = $("mapperTableList");
  const filter = ($("mapperTableFilter")?.value || "").trim().toLowerCase();
  const indexed = state.pairs.map((p, idx) => ({ p, idx }))
    .filter(({ p }) => !filter || p.sourceTable.toLowerCase().includes(filter) || p.destinationTable.toLowerCase().includes(filter));

  $("mapperTableCount").textContent = state.pairs.length;

  list.innerHTML = indexed.map(({ p, idx }) => {
    const active = idx === state.activePairIndex ? "active" : "";
    const loaded = p.sourceColumns && p.sourceColumns.length > 0;
    const incCount = (p.mappings || []).filter((m) => m.include && m.destinationColumn).length;
    const totalCount = (p.mappings || []).length;
    const issues = p.validation || [];
    const dotClass = !loaded ? "dot-warn" : issues.some((i) => i.severity === "error") ? "dot-err" : issues.length > 0 ? "dot-warn" : "dot-ok";

    return `
      <button class="mapper-nav-item ${active}" data-idx="${idx}" type="button">
        <div><span class="dot-status ${dotClass}"></span><strong>${p.sourceTable}</strong></div>
        <div class="mapper-nav-meta"><span>&rarr; ${p.destinationTable}</span><span>${loaded ? `${incCount}/${totalCount}` : "pending"}</span></div>
      </button>`;
  }).join("");

  list.querySelectorAll(".mapper-nav-item").forEach((btn) => btn.addEventListener("click", (e) => {
    state.activePairIndex = Number(e.currentTarget.dataset.idx);
    renderMapperSidebar();
    renderActiveMappingGrid();
  }));
}

function renderColumnPills(col) {
  if (!col) return `<span class="meta-text">Unmapped</span>`;
  const parts = [`<span class="pill pill-type">${col.dataType}</span>`];
  if (col.isPrimaryKey) parts.push(`<span class="pill pill-pk">PK</span>`);
  if (col.isIdentity) parts.push(`<span class="pill pill-id">ID</span>`);
  const nullText = col.isNullable ? "NULL" : "NOT NULL";
  const reqCls = !col.isNullable && !col.hasDefault && !col.isIdentity ? " req" : "";
  const extra = [nullText];
  if (col.hasDefault) extra.push("DEF");
  if (col.isReadOnlyTarget) extra.push("AUTO");
  parts.push(`<span class="meta-text${reqCls}">${extra.join(" · ")}</span>`);
  return parts.join("");
}

function renderValidationBox(issues) {
  const valBox = $("mappingValidation");
  const errors = issues.filter((i) => i.severity === "error");
  valBox.classList.remove("hidden", "has-errors", "has-warnings", "clean");
  if (errors.length > 0) valBox.classList.add("has-errors");
  else if (issues.length > 0) valBox.classList.add("has-warnings");
  else valBox.classList.add("clean");

  valBox.innerHTML = issues.length === 0
    ? "Validation passed: all mapped columns are compatible."
    : issues.map((i) => `<div><strong>${i.severity.toUpperCase()}:</strong> ${i.message}</div>`).join("");
}

function getRowStatus(m, srcMeta, dstMeta, dupSrcSet, dupDstSet) {
  if (!m.include || !m.destinationColumn) return { cls: "none", label: "Unmapped", arrow: "—" };
  if (!dstMeta) return { cls: "err", label: "Missing", arrow: "✕" };
  if (dstMeta.isReadOnlyTarget) return { cls: "err", label: "Read-Only", arrow: "✕" };
  if (dupDstSet && dupDstSet.has((m.destinationColumn || "").toLowerCase())) {
    return { cls: "err", label: "Dup Dest", arrow: "✕" };
  }
  if (dupSrcSet && dupSrcSet.has((m.sourceColumn || "").toLowerCase())) {
    return { cls: "warn", label: "Dup Source", arrow: "→" };
  }
  if (srcMeta && srcMeta.baseType.toLowerCase() !== dstMeta.baseType.toLowerCase()) {
    return { cls: "warn", label: "Type Diff", arrow: "→" };
  }
  if (srcMeta && srcMeta.name.toLowerCase() === dstMeta.name.toLowerCase()) {
    return { cls: "ok", label: "Exact Match", arrow: "→" };
  }
  return { cls: "ok", label: "Mapped", arrow: "→" };
}

function updateApplyAllSavedButton() {
  // Per-table suggestion banner handles saved JSON; toolbar bulk-apply button removed.
}

async function applySavedProfileToPair(pair) {
  if (!pair?.savedProfile?.mappings) return;
  pair.mappings = pair.savedProfile.mappings.map((m) => ({ ...m }));
  pair.restored = true;
  pair.savedDismissed = false;
}

function renderSavedSuggestionBanner(pair) {
  const el = $("savedSuggestionBanner");
  if (!el) return;
  const sp = pair?.savedProfile;
  if (!sp || !sp.exists || pair.restored || pair.savedDismissed) {
    el.classList.add("hidden");
    el.innerHTML = "";
    return;
  }

  el.classList.remove("hidden");
  el.innerHTML = `
    <div>
      <strong>Saved JSON found:</strong> <code>${sp.fileName}</code>
      <span class="hint">(${sp.includedCount}/${sp.totalCount} cols, saved ${sp.modifiedAt})</span>
    </div>
    <div class="actions">
      <button type="button" class="btn btn-primary btn-sm" id="applySavedOneBtn">Apply Saved JSON</button>
      <button type="button" class="btn btn-secondary btn-sm" id="previewSavedOneBtn">Preview JSON</button>
      <button type="button" class="btn btn-link btn-sm" id="dismissSavedOneBtn">Dismiss</button>
    </div>`;

  $("applySavedOneBtn").addEventListener("click", async () => {
    await applySavedProfileToPair(pair);
    await revalidateActivePair();
    renderMapperSidebar();
    renderActiveMappingGrid();
    showToast(`Applied saved mapping from ${sp.fileName}`, "ok");
  });

  $("previewSavedOneBtn").addEventListener("click", async () => {
    try {
      const res = await api(`/api/mappings/saved/content?fileName=${encodeURIComponent(sp.fileName)}`);
      showModal({
        title: sp.fileName,
        html: `<pre class="code-viewer" style="min-height:260px;max-height:55vh;">${res.rawJson}</pre>`
      });
    } catch (err) {
      showToast(err.message, "err");
    }
  });

  $("dismissSavedOneBtn").addEventListener("click", () => {
    pair.savedDismissed = true;
    updateApplyAllSavedButton();
    renderSavedSuggestionBanner(pair);
  });
}

function renderMappingRowsOnly() {
  const pair = state.pairs[state.activePairIndex];
  const tbody = $("mappingTableBody");
  if (!pair || !pair.sourceColumns || !tbody) return;

  const srcQ = (state.srcColFilter || "").trim().toLowerCase();
  const dstQ = (state.dstColFilter || "").trim().toLowerCase();
  const statusFilter = state.colStatusFilter || "all";

  const srcCounts = new Map();
  const dstCounts = new Map();
  pair.mappings.forEach((m) => {
    if (!m.include || !m.destinationColumn) return;
    const sk = (m.sourceColumn || "").toLowerCase();
    const dk = (m.destinationColumn || "").toLowerCase();
    srcCounts.set(sk, (srcCounts.get(sk) || 0) + 1);
    dstCounts.set(dk, (dstCounts.get(dk) || 0) + 1);
  });
  const dupSrcSet = new Set([...srcCounts.entries()].filter(([, c]) => c > 1).map(([k]) => k));
  const dupDstSet = new Set([...dstCounts.entries()].filter(([, c]) => c > 1).map(([k]) => k));

  const rows = pair.mappings.map((m, i) => {
    const srcMeta = pair.sourceColumns.find((c) => c.name.toLowerCase() === (m.sourceColumn || "").toLowerCase());
    const dstMeta = pair.destinationColumns.find((c) => c.name.toLowerCase() === (m.destinationColumn || "").toLowerCase());
    const st = getRowStatus(m, srcMeta, dstMeta, dupSrcSet, dupDstSet);
    return { m, i, srcMeta, dstMeta, st };
  }).filter(({ m, st }) => {
    if (srcQ && !(m.sourceColumn || "").toLowerCase().includes(srcQ)) return false;
    if (dstQ && !(m.destinationColumn || "").toLowerCase().includes(dstQ)) return false;
    if (statusFilter === "mapped") return m.include && m.destinationColumn;
    if (statusFilter === "unmapped") return !m.include || !m.destinationColumn;
    if (statusFilter === "issues") return st.cls === "warn" || st.cls === "err";
    return true;
  });

  const formatMeta = (c) =>
    `${c.dataType}${c.isPrimaryKey ? " • PK" : ""}${c.isIdentity ? " • ID" : ""} • ${c.isNullable ? "NULL" : "NOT NULL"}${c.hasDefault ? " • DEF" : ""}`;
  const buildOptHtml = (c, extra = "") => {
    const pillsAttr = renderColumnPills(c).replace(/"/g, "&quot;");
    return `<option value="${c.name}" data-meta="${formatMeta(c)}" data-pills-html="${pillsAttr}" ${extra}>${c.name}</option>`;
  };
  const srcOpts = pair.sourceColumns.map((c) => buildOptHtml(c)).join("");
  const dstOpts = `<option value="" data-pills-html="<span class=&quot;meta-text&quot;>Unmapped</span>">-- Unmapped --</option>` +
    pair.destinationColumns.map((c) => buildOptHtml(c, c.isReadOnlyTarget ? "disabled" : "")).join("");

  tbody.innerHTML = rows.length === 0
    ? `<tr><td colspan="5" class="empty-msg">No columns match the current filter.</td></tr>`
    : rows.map(({ m, i, st }) => `
        <tr>
          <td><input type="checkbox" class="map-inc" data-i="${i}" ${m.include ? "checked" : ""} /></td>
          <td><select class="map-src" data-i="${i}">${srcOpts}</select></td>
          <td class="map-arrow ${st.cls}">${st.arrow}</td>
          <td><select class="map-dst" data-i="${i}">${dstOpts}</select></td>
          <td><span class="status-chip ${st.cls}">${st.label}</span></td>
        </tr>`).join("");

  rows.forEach(({ m, i }) => {
    const srcSel = tbody.querySelector(`.map-src[data-i="${i}"]`);
    const dstSel = tbody.querySelector(`.map-dst[data-i="${i}"]`);
    srcSel.value = m.sourceColumn;
    dstSel.value = m.destinationColumn || "";
    enhanceSelect(srcSel, "Search source column...");
    enhanceSelect(dstSel, "Search destination column...");
  });

  tbody.querySelectorAll(".map-inc").forEach((cb) => cb.addEventListener("change", async (e) => {
    pair.mappings[Number(e.target.dataset.i)].include = e.target.checked;
    await revalidateActivePair();
    renderActiveMappingGrid();
  }));
  tbody.querySelectorAll(".map-src").forEach((sel) => sel.addEventListener("change", async (e) => {
    const idx = Number(e.target.dataset.i);
    pair.mappings[idx].sourceColumn = e.target.value;
    await revalidateActivePair();
    renderActiveMappingGrid();
  }));
  tbody.querySelectorAll(".map-dst").forEach((sel) => sel.addEventListener("change", async (e) => {
    const idx = Number(e.target.dataset.i);
    pair.mappings[idx].destinationColumn = e.target.value;
    if (e.target.value) pair.mappings[idx].include = true;
    await revalidateActivePair();
    renderActiveMappingGrid();
  }));
}

function renderActiveMappingGrid() {
  const pair = state.pairs[state.activePairIndex];
  if (!pair || !pair.sourceColumns) return;

  $("activePairTitle").textContent = `${pair.sourceTable} → ${pair.destinationTable}`;
  const mappedCount = pair.mappings.filter((m) => m.include && m.destinationColumn).length;
  $("activePairStats").textContent = `${mappedCount}/${pair.mappings.length} mapped`;
  renderSavedSuggestionBanner(pair);
  renderValidationBox(pair.validation || []);

  const container = $("mappingGridContainer");
  container.innerHTML = `
    <table class="data-table">
      <thead>
        <tr>
          <th style="width:54px;">Inc</th>
          <th>
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
              <span>Source Column (DB1)</span>
              <input type="text" id="srcColFilterInput" class="search-sm" placeholder="Search Source col..." value="${(state.srcColFilter || "").replace(/"/g, "&quot;")}" style="width:170px;font-weight:400;" />
            </div>
          </th>
          <th style="width:36px;text-align:center;"></th>
          <th>
            <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;">
              <span>Destination Column (DB2)</span>
              <input type="text" id="dstColFilterInput" class="search-sm" placeholder="Search Dest col..." value="${(state.dstColFilter || "").replace(/"/g, "&quot;")}" style="width:170px;font-weight:400;" />
            </div>
          </th>
          <th style="width:105px;">Status</th>
        </tr>
      </thead>
      <tbody id="mappingTableBody"></tbody>
    </table>`;

  $("srcColFilterInput").addEventListener("input", (e) => {
    state.srcColFilter = e.target.value;
    renderMappingRowsOnly();
  });
  $("dstColFilterInput").addEventListener("input", (e) => {
    state.dstColFilter = e.target.value;
    renderMappingRowsOnly();
  });

  renderMappingRowsOnly();
}

async function revalidateActivePair() {
  state.lastRunCompleted = false;
  const pair = state.pairs[state.activePairIndex];
  if (!pair) return;
  try {
    const res = await api("/api/mappings/validate", "POST", {
      mode: getSelectedMode(),
      sourceColumns: pair.sourceColumns,
      destinationColumns: pair.destinationColumns,
      mappings: pair.mappings
    });
    pair.validation = res.validation;
    renderValidationBox(pair.validation);
    renderMapperSidebar();
    updateValidationButtonStates();
  } catch { /* ignore */ }
}

async function saveAllMappings() {
  const existingPairs = state.pairs.filter((p) => p.savedProfile?.exists);
  if (existingPairs.length === 0) {
    // No existing JSONs — save directly with default unique names
    try {
      const res = await api("/api/mappings/save", "POST", {
        saveMode: "new",
        pairs: state.pairs.map((p) => ({ sourceTable: p.sourceTable, destinationTable: p.destinationTable, mappings: p.mappings }))
      });
      res.files?.forEach((fn, idx) => {
        if (state.pairs[idx]) {
          state.pairs[idx].savedProfile = { exists: true, fileName: fn, modifiedAt: "Just now", includedCount: state.pairs[idx].mappings.filter((m) => m.include && m.destinationColumn).length, totalCount: state.pairs[idx].mappings.length, mappings: state.pairs[idx].mappings.map((m) => ({ ...m })) };
        }
      });
      showToast(`Saved ${res.count} mapping profile(s) to JSON.`, "ok");
    } catch (err) {
      showModal({ title: "Save Error", html: `<p style="color:#dc2626;">${err.message}</p>` });
    }
    return;
  }

  // Existing JSON(s) found — let user choose Update Existing or Save as New (with unique name)
  const activePair = state.pairs[state.activePairIndex] || existingPairs[0];
  const defaultNewName = `${activePair.sourceTable.replace(".", "_")}__to__${activePair.destinationTable.replace(".", "_")}_${new Date().toISOString().slice(0, 19).replace(/[-:T]/g, "")}`;

  showModal({
    title: "Save Mapping Profile",
    html: `
      <p style="margin-top:0;">Existing saved JSON profile(s) found for <strong>${existingPairs.length}</strong> table(s) (e.g. <code>${existingPairs[0].savedProfile.fileName}</code>).</p>
      <div style="display:flex;flex-direction:column;gap:10px;margin:12px 0;">
        <label class="mode-card selected" id="saveOptOverwrite">
          <input type="radio" name="saveJsonMode" value="overwrite" checked />
          <strong>Update Existing Profile(s)</strong>
          <span>Updates the existing JSON file(s) with your latest column mapping changes.</span>
        </label>
        <label class="mode-card" id="saveOptNew">
          <input type="radio" name="saveJsonMode" value="new" />
          <strong>Save as New Profile (Unique Name)</strong>
          <span>Creates a separate JSON file so the existing profile stays intact.</span>
        </label>
      </div>
      <div id="newProfileNameWrap" class="form-row hidden">
        <label>Unique Profile Name (for active table: ${activePair.sourceTable})</label>
        <input type="text" id="newProfileNameInput" value="${defaultNewName}" />
        <span class="hint">Must be unique — duplicate names are rejected.</span>
      </div>`,
    buttons: [
      { label: "Cancel", className: "btn btn-secondary", onClick: closeModal },
      {
        label: "Save",
        className: "btn btn-primary",
        onClick: async () => {
          const mode = document.querySelector('input[name="saveJsonMode"]:checked')?.value || "overwrite";
          const customName = $("newProfileNameInput")?.value.trim() || "";
          if (mode === "new" && !customName) {
            showToast("Enter a unique profile name.", "err");
            return;
          }
          try {
            const payloadPairs = mode === "new"
              ? [{ sourceTable: activePair.sourceTable, destinationTable: activePair.destinationTable, mappings: activePair.mappings, customName }]
              : state.pairs.map((p) => ({
                  sourceTable: p.sourceTable,
                  destinationTable: p.destinationTable,
                  mappings: p.mappings,
                  customName: p.savedProfile?.fileName || null
                }));

            const res = await api("/api/mappings/save", "POST", { saveMode: mode, pairs: payloadPairs });
            closeModal();
            showToast(
              mode === "new" ? `Saved new unique profile: ${res.files?.[0]}` : `Updated ${res.count} existing profile(s).`,
              "ok"
            );
          } catch (err) {
            showToast(err.message, "err");
          }
        }
      }
    ]
  });

  document.querySelectorAll('input[name="saveJsonMode"]').forEach((r) => {
    r.addEventListener("change", () => {
      const isNew = r.value === "new";
      $("saveOptOverwrite").classList.toggle("selected", !isNew);
      $("saveOptNew").classList.toggle("selected", isNew);
      $("newProfileNameWrap").classList.toggle("hidden", !isNew);
    });
  });
}

// Step 3: Health, Chunked Parallel Migration & Status Polling
function getSelectedMode() {
  return document.querySelector('input[name="migMode"]:checked')?.value || "Append";
}

async function refreshDbHealth() {
  try {
    const h = await api("/api/health/db");
    $("hlLoad").textContent = h.loadLevel;
    $("hlLoad").className = h.loadLevel === "High" ? "err-badge" : h.loadLevel === "Low" ? "ok-badge" : "";
    $("hlActiveReq").textContent = h.reachable ? h.activeRequests : "—";
    $("hlRunnable").textContent = h.reachable ? h.runnableTasks : "—";
    $("hlBlocked").textContent = h.reachable ? h.blockedSessions : "—";
    $("hlWorkers").textContent = `0 / ${h.recommendedWorkers}`;
  } catch { /* ignore */ }
}

function previewMappings() {
  const html = state.pairs.map((p) => {
    const inc = p.mappings.filter((m) => m.include && m.destinationColumn);
    return `<div class="preview-card">
      <div><strong>${p.sourceTable} &rarr; ${p.destinationTable}</strong> <span class="badge">${inc.length} columns</span></div>
      <div class="preview-cols">${inc.map((m) => `<span class="preview-col-pill">${m.sourceColumn} &rarr; ${m.destinationColumn}</span>`).join("")}</div>
    </div>`;
  }).join("");
  showModal({ title: "Column Mapping Preview", html: html || "<p>No mappings loaded.</p>" });
}

async function startMigrationJob(pairsToMigrate, isRetry = false) {
  const srcDb = $("srcDbSelect").value;
  const dstDb = $("dstDbSelect").value;
  const mode = getSelectedMode();

  const ok = await confirmModal(
    isRetry ? "Retry Failed Tables" : "Confirm Chunked Parallel Migration",
    `<p>${isRetry ? "Retry" : "Transfer"} <strong>${pairsToMigrate.length}</strong> table pair(s)?</p>
     <ul style="margin:8px 0;padding-left:20px;">
       <li><strong>Source DB:</strong> ${srcDb}</li>
       <li><strong>Destination DB:</strong> ${dstDb}</li>
       <li><strong>Mode:</strong> ${mode}</li>
       <li><strong>Chunk Size:</strong> ${$("hlChunkSize").textContent} rows/chunk</li>
       <li><strong>FK Dependency Waves:</strong> ${$("sortFkTransfer").checked ? "Enabled" : "Disabled"}</li>
     </ul>`,
    isRetry ? "Retry Failed" : "Start Migration",
    mode === "TruncateAndReload" ? "btn btn-danger" : "btn btn-primary"
  );
  if (!ok) return;

  try {
    state.lastRunCompleted = false;
    $("retryFailedBtn").classList.add("hidden");
    await api("/api/transfer/start", "POST", {
      sourceDb: srcDb,
      destinationDb: dstDb,
      mode: mode,
      sortByForeignKeys: $("sortFkTransfer").checked,
      pairs: pairsToMigrate.map((p) => ({ sourceTable: p.sourceTable, destinationTable: p.destinationTable, mappings: p.mappings }))
    });

    $("transferBtn").disabled = true;
    $("cancelTransferBtn").classList.remove("hidden");
    $("resultsPanel").classList.remove("hidden");
    startJobPolling();
  } catch (err) {
    showModal({ title: "Start Failed", html: `<p style="color:#dc2626;">${err.message}</p>` });
  }
}

async function transferData() {
  await startMigrationJob(state.pairs, false);
}

async function retryFailedTables() {
  if (!state.lastFailedPairs || state.lastFailedPairs.length === 0) return;
  await startMigrationJob(state.lastFailedPairs, true);
}

function startJobPolling() {
  if (state.jobPollTimer) clearInterval(state.jobPollTimer);
  const poll = async () => {
    try {
      const s = await api("/api/transfer/status");
      if (s.lastHealth) {
        $("hlLoad").textContent = s.lastHealth.loadLevel;
        $("hlActiveReq").textContent = s.lastHealth.activeRequests;
        $("hlRunnable").textContent = s.lastHealth.runnableTasks;
        $("hlBlocked").textContent = s.lastHealth.blockedSessions;
      }
      $("hlWorkers").textContent = `${s.activeWorkers} / ${s.targetWorkers}`;

      const pct = s.totalTables > 0 ? Math.round((s.completedTables / s.totalTables) * 100) : 0;
      $("resultsBox").innerHTML = `
        <div class="progress-card">
          <div class="progress-top">
            <strong>${s.phase}</strong>
            <span><strong>${s.completedTables}</strong> / ${s.totalTables} tables (${pct}%)</span>
          </div>
          <div class="progress-track"><div class="progress-fill" style="width:${pct}%"></div></div>
          <div class="progress-sub">
            <span>Active (${s.activeWorkers}): ${s.activeTableNames.join(", ") || "—"}</span>
            <span>Log: ${s.logFileName || "—"}</span>
          </div>
        </div>
        <div class="summary-cards">
          <div class="summary-stat"><div class="label">Succeeded</div><div class="val ok-badge">${s.successCount}</div></div>
          <div class="summary-stat"><div class="label">Failed</div><div class="val err-badge">${s.failedCount}</div></div>
          <div class="summary-stat"><div class="label">Read</div><div class="val">${s.totalRead.toLocaleString()}</div></div>
          <div class="summary-stat"><div class="label">Inserted</div><div class="val">${s.totalInserted.toLocaleString()}</div></div>
          <div class="summary-stat"><div class="label">Updated</div><div class="val">${s.totalUpdated.toLocaleString()}</div></div>
          <div class="summary-stat"><div class="label">Skipped</div><div class="val">${s.totalSkipped.toLocaleString()}</div></div>
        </div>
        <table class="data-table">
          <thead>
            <tr><th>Source &rarr; Destination</th><th>Status</th><th>Chunks</th><th>Read</th><th>Inserted</th><th>Updated</th><th>Skipped</th><th>Time</th><th>Error</th></tr>
          </thead>
          <tbody>
            ${s.results.map((r) => `
              <tr>
                <td>${r.sourceTable} &rarr; ${r.destinationTable}</td>
                <td>${r.success ? '<span class="ok-badge">OK</span>' : '<span class="err-badge">FAILED</span>'}</td>
                <td>${r.chunksProcessed}</td>
                <td>${r.read.toLocaleString()}</td>
                <td>${r.inserted.toLocaleString()}</td>
                <td>${r.updated.toLocaleString()}</td>
                <td>${r.skipped.toLocaleString()}</td>
                <td>${r.durationMs} ms</td>
                <td>${r.error || ""}</td>
              </tr>`).join("")}
          </tbody>
        </table>`;

      if (!s.isRunning) {
        clearInterval(state.jobPollTimer);
        state.jobPollTimer = null;
        $("cancelTransferBtn").classList.add("hidden");

        const failedKeys = new Set(
          (s.results || []).filter((r) => !r.success).map((r) => `${r.sourceTable.toLowerCase()}::${r.destinationTable.toLowerCase()}`)
        );
        state.lastFailedPairs = state.pairs.filter((p) =>
          failedKeys.has(`${p.sourceTable.toLowerCase()}::${p.destinationTable.toLowerCase()}`)
        );

        state.lastRunCompleted = !s.isCancelled && s.failedCount === 0;
        const retryBtn = $("retryFailedBtn");
        if (state.lastFailedPairs.length > 0) {
          retryBtn.classList.remove("hidden");
          retryBtn.textContent = `Retry Failed Tables (${state.lastFailedPairs.length})`;
        } else {
          retryBtn.classList.add("hidden");
        }

        state.lastJobSnapshot = {
          ...s,
          sourceDb: $("srcDbSelect").value,
          destinationDb: $("dstDbSelect").value,
          mode: getSelectedMode()
        };
        if ($("navStep4")) $("navStep4").disabled = false;

        updateValidationButtonStates();
        showToast(`Migration ${s.phase}: ${s.successCount} OK, ${s.failedCount} failed`, s.failedCount > 0 ? "warn" : "ok");
        renderStep4Dashboard();
        goToStep(4);
      }
    } catch { /* ignore transient poll error */ }
  };
  poll();
  state.jobPollTimer = setInterval(poll, 1500);
}

// Saved JSON Profiles View
async function loadSavedJsonProfiles() {
  try {
    state.savedProfiles = await api("/api/mappings/saved");
    renderSavedJsonList();
  } catch (err) {
    showToast("Failed to load saved JSON profiles: " + err.message, "err");
  }
}

function renderSavedJsonList() {
  const q = ($("savedJsonFilter").value || "").trim().toLowerCase();
  const filtered = state.savedProfiles.filter((p) =>
    !q || p.fileName.toLowerCase().includes(q) || p.sourceTable.toLowerCase().includes(q) || p.destinationTable.toLowerCase().includes(q)
  );
  $("savedJsonCount").textContent = state.savedProfiles.length;

  const box = $("savedJsonList");
  if (filtered.length === 0) {
    box.innerHTML = `<div class="empty-msg">No saved mapping JSON files found.</div>`;
    return;
  }

  box.innerHTML = filtered.map((p) => `
    <button class="mapper-nav-item ${state.activeSavedFile === p.fileName ? "active" : ""}" data-file="${p.fileName}" type="button">
      <div><strong>${p.sourceTable || p.fileName}</strong></div>
      <div class="mapper-nav-meta"><span>&rarr; ${p.destinationTable}</span><span>${p.includedColumns}/${p.totalColumns} cols</span></div>
    </button>`).join("");

  box.querySelectorAll(".mapper-nav-item").forEach((btn) => btn.addEventListener("click", () => viewSavedJsonFile(btn.dataset.file)));
}

function renderSavedProfileView() {
  const isForm = state.savedViewMode === "form";
  $("savedFormViewer").classList.toggle("hidden", !isForm);
  $("savedJsonViewer").classList.toggle("hidden", isForm);
  document.querySelectorAll("#savedViewModeToggle .seg-btn").forEach((b) =>
    b.classList.toggle("active", b.dataset.mode === state.savedViewMode)
  );

  if (!state.activeSavedParsed) {
    $("savedFormViewer").innerHTML = `<div class="empty-msg">Select a profile on the left to inspect its column mappings.</div>`;
    $("savedJsonViewer").textContent = "Select a profile on the left to inspect its JSON mapping.";
    return;
  }

  $("savedJsonViewer").textContent = state.activeSavedRaw;

  const p = state.activeSavedParsed;
  const mappings = p.mappings || [];
  const incCount = mappings.filter((m) => m.include && m.destinationColumn).length;

  $("savedFormViewer").innerHTML = `
    <div style="padding:12px 14px;border-bottom:1px solid var(--border);background:var(--surface-alt);display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;">
      <div class="pair-table-flow">
        <span class="pair-tbl-tag">${p.sourceTable}</span>
        <span class="pair-arrow">&rarr;</span>
        <span class="pair-tbl-tag">${p.destinationTable || ""}</span>
      </div>
      <span class="count-tag">${incCount} / ${mappings.length} included</span>
    </div>
    <table class="data-table">
      <thead>
        <tr>
          <th style="width:70px;">Include</th>
          <th>Source Column (DB1)</th>
          <th style="width:36px;text-align:center;"></th>
          <th>Destination Column (DB2)</th>
        </tr>
      </thead>
      <tbody>
        ${mappings.map((m) => `
          <tr>
            <td><span class="status-chip ${m.include ? "ok" : "none"}">${m.include ? "Yes" : "No"}</span></td>
            <td><strong>${m.sourceColumn}</strong></td>
            <td class="map-arrow ${m.include && m.destinationColumn ? "ok" : "none"}">${m.include && m.destinationColumn ? "&rarr;" : "&mdash;"}</td>
            <td>${m.destinationColumn ? `<strong>${m.destinationColumn}</strong>` : '<span class="hint">-- Unmapped --</span>'}</td>
          </tr>`).join("")}
      </tbody>
    </table>`;
}

async function viewSavedJsonFile(fileName) {
  try {
    const res = await api(`/api/mappings/saved/content?fileName=${encodeURIComponent(fileName)}`);
    state.activeSavedFile = fileName;
    state.activeSavedParsed = res.parsed;
    state.activeSavedRaw = res.rawJson;
    $("savedJsonTitle").textContent = fileName;
    $("deleteSavedJsonBtn").disabled = false;
    renderSavedProfileView();
    renderSavedJsonList();
  } catch (err) {
    showToast(err.message, "err");
  }
}

async function deleteSavedJsonProfile() {
  if (!state.activeSavedFile) return;
  const ok = await confirmModal("Delete Saved Profile", `<p>Delete <strong>${state.activeSavedFile}</strong>?</p>`, "Delete", "btn btn-danger");
  if (!ok) return;
  await api(`/api/mappings/saved?fileName=${encodeURIComponent(state.activeSavedFile)}`, "DELETE");
  state.activeSavedFile = null;
  state.activeSavedParsed = null;
  state.activeSavedRaw = "";
  $("savedJsonTitle").textContent = "Select a saved JSON profile";
  renderSavedProfileView();
  $("deleteSavedJsonBtn").disabled = true;
  await loadSavedJsonProfiles();
  showToast("Deleted saved JSON profile.", "ok");
}

// Step 4: Overview Dashboard
function renderStep4Dashboard() {
  const s = state.lastJobSnapshot;
  if (!s) return;

  const totalDurationMs = (s.results || []).reduce((acc, r) => acc + (r.durationMs || 0), 0);
  const totalChunks = (s.results || []).reduce((acc, r) => acc + (r.chunksProcessed || 0), 0);
  const successRate = s.totalTables > 0 ? Math.round((s.successCount / s.totalTables) * 100) : 0;

  const badge = $("dashStatusBadge");
  badge.textContent = s.isCancelled ? "Cancelled" : (s.failedCount > 0 ? "Completed with Errors" : "Completed");
  badge.className = `status-chip ${s.isCancelled || s.failedCount > 0 ? "warn" : "ok"}`;

  $("dashTitle").textContent = `Job #${s.jobId} Overview`;
  $("dashSubtitle").textContent = `${s.sourceDb} → ${s.destinationDb} | Mode: ${s.mode} | Log: ${s.logFileName || "—"}`;

  const dashRetryBtn = $("dashRetryFailedBtn");
  if (state.lastFailedPairs.length > 0) {
    dashRetryBtn.classList.remove("hidden");
    dashRetryBtn.textContent = `Retry Failed Tables (${state.lastFailedPairs.length})`;
  } else {
    dashRetryBtn.classList.add("hidden");
  }

  $("dashKpiGrid").innerHTML = `
    <div class="dash-kpi"><span class="kpi-label">Success Rate</span><strong class="kpi-val ok-badge">${successRate}%</strong><span class="kpi-sub">${s.successCount} of ${s.totalTables} tables</span></div>
    <div class="dash-kpi"><span class="kpi-label">Failed Tables</span><strong class="kpi-val ${s.failedCount > 0 ? "err-badge" : ""}">${s.failedCount}</strong><span class="kpi-sub">${s.isCancelled ? "Job cancelled" : "Errors encountered"}</span></div>
    <div class="dash-kpi"><span class="kpi-label">Total Time (Sum)</span><strong class="kpi-val">${formatDuration(totalDurationMs)}</strong><span class="kpi-sub">${totalChunks} chunks processed</span></div>
    <div class="dash-kpi"><span class="kpi-label">Rows Read</span><strong class="kpi-val">${s.totalRead.toLocaleString()}</strong><span class="kpi-sub">Streamed from DB1</span></div>
    <div class="dash-kpi"><span class="kpi-label">Rows Inserted</span><strong class="kpi-val" style="color:var(--primary);">${s.totalInserted.toLocaleString()}</strong><span class="kpi-sub">Written to DB2</span></div>
    <div class="dash-kpi"><span class="kpi-label">Updated / Skipped</span><strong class="kpi-val">${(s.totalUpdated + s.totalSkipped).toLocaleString()}</strong><span class="kpi-sub">${s.totalUpdated.toLocaleString()} upd · ${s.totalSkipped.toLocaleString()} skp</span></div>`;

  const okPct = s.totalTables > 0 ? (s.successCount / s.totalTables) * 100 : 0;
  const errPct = s.totalTables > 0 ? (s.failedCount / s.totalTables) * 100 : 0;
  $("dashTableBreakdown").innerHTML = `
    <div class="dash-bar-row">
      <div style="display:flex;justify-content:space-between;font-size:12.5px;">
        <span>Succeeded: <strong class="ok-badge">${s.successCount}</strong></span>
        <span>Failed: <strong class="err-badge">${s.failedCount}</strong></span>
      </div>
      <div class="dash-bar-track">
        <div class="dash-bar-seg-ok" style="width:${okPct}%"></div>
        <div class="dash-bar-seg-err" style="width:${errPct}%"></div>
      </div>
    </div>`;

  const rowSum = Math.max(1, s.totalInserted + s.totalUpdated + s.totalSkipped);
  const insPct = (s.totalInserted / rowSum) * 100;
  const updPct = (s.totalUpdated / rowSum) * 100;
  const skpPct = (s.totalSkipped / rowSum) * 100;
  $("dashRowBreakdown").innerHTML = `
    <div class="dash-bar-row">
      <div style="display:flex;justify-content:space-between;font-size:12.5px;gap:8px;flex-wrap:wrap;">
        <span>Inserted: <strong>${s.totalInserted.toLocaleString()}</strong></span>
        <span>Updated: <strong>${s.totalUpdated.toLocaleString()}</strong></span>
        <span>Skipped: <strong>${s.totalSkipped.toLocaleString()}</strong></span>
      </div>
      <div class="dash-bar-track">
        <div class="dash-bar-seg-ins" style="width:${insPct}%"></div>
        <div class="dash-bar-seg-upd" style="width:${updPct}%"></div>
        <div class="dash-bar-seg-skp" style="width:${skpPct}%"></div>
      </div>
    </div>`;

  renderStep4Table();
}

function renderStep4Table() {
  const s = state.lastJobSnapshot;
  if (!s) return;
  const q = ($("dashSearchInput")?.value || "").trim().toLowerCase();
  const f = state.dashFilter || "all";

  const rows = (s.results || []).filter((r) => {
    if (f === "ok" && !r.success) return false;
    if (f === "failed" && r.success) return false;
    if (q && !r.sourceTable.toLowerCase().includes(q) && !r.destinationTable.toLowerCase().includes(q)) return false;
    return true;
  });

  $("dashTableContainer").innerHTML = `
    <table class="data-table">
      <thead>
        <tr><th>Source &rarr; Destination</th><th>Status</th><th>Chunks</th><th>Read</th><th>Inserted</th><th>Updated</th><th>Skipped</th><th>Duration</th><th>Error</th></tr>
      </thead>
      <tbody>
        ${rows.length === 0 ? `<tr><td colspan="9" class="empty-msg">No matching tables.</td></tr>` :
          rows.map((r) => `
            <tr>
              <td>${r.sourceTable} &rarr; ${r.destinationTable}</td>
              <td>${r.success ? '<span class="ok-badge">OK</span>' : '<span class="err-badge">FAILED</span>'}</td>
              <td>${r.chunksProcessed}</td>
              <td>${r.read.toLocaleString()}</td>
              <td>${r.inserted.toLocaleString()}</td>
              <td>${r.updated.toLocaleString()}</td>
              <td>${r.skipped.toLocaleString()}</td>
              <td>${formatDuration(r.durationMs)}</td>
              <td>${r.error || ""}</td>
            </tr>`).join("")}
      </tbody>
    </table>`;
}

// Audit History View
function formatDuration(ms) {
  if (!ms || ms < 1000) return `${ms || 0} ms`;
  const sec = Math.floor(ms / 1000);
  const m = Math.floor(sec / 60);
  const s = sec % 60;
  return m > 0 ? `${m}m ${s}s` : `${(ms / 1000).toFixed(1)}s`;
}

async function loadAuditHistory() {
  try {
    const list = await api("/api/audit-history");
    $("historyCount").textContent = list.length;
    const box = $("historyList");
    if (list.length === 0) {
      box.innerHTML = `<div class="empty-msg">No migration runs recorded yet.</div>`;
      return;
    }
    box.innerHTML = list.map((r) => {
      const dotCls = r.status === "Completed" && r.failedCount === 0 ? "dot-ok" : r.status === "Running" || r.failedCount > 0 ? "dot-warn" : "dot-err";
      return `
        <button class="mapper-nav-item" data-job="${r.jobId}" type="button">
          <div style="display:flex;justify-content:space-between;align-items:center;">
            <span><span class="dot-status ${dotCls}"></span><strong>#${r.jobId}</strong> (${r.mode})</span>
            <span class="badge">${formatDuration(r.durationMs)}</span>
          </div>
          <div class="mapper-nav-meta">
            <span>${r.sourceDb} &rarr; ${r.destinationDb}</span>
            <span>${r.startedAt}</span>
          </div>
        </button>`;
    }).join("");
    box.querySelectorAll("[data-job]").forEach((b) => b.addEventListener("click", () => viewAuditDetail(b.dataset.job)));
  } catch (err) {
    showToast("Failed to load audit history: " + err.message, "err");
  }
}

async function viewAuditDetail(jobId) {
  try {
    const r = await api(`/api/audit-history/${encodeURIComponent(jobId)}`);
    $("historyDetailTitle").textContent = `Run #${r.jobId} — ${r.status} (${formatDuration(r.durationMs)})`;
    const logBtn = $("historyViewLogBtn");
    logBtn.classList.toggle("hidden", !r.logFileName);
    logBtn.onclick = () => {
      switchMainView("logs");
      if (r.logFileName) viewLogFile(r.logFileName);
    };

    $("historyDetailBox").innerHTML = `
      <div style="margin-bottom:10px;font-size:12.5px;color:var(--muted);">
        <strong>Source:</strong> ${r.sourceServer} / ${r.sourceDb} &rarr;
        <strong>Destination:</strong> ${r.destinationServer} / ${r.destinationDb} |
        <strong>Started:</strong> ${r.startedAt} | <strong>Completed:</strong> ${r.completedAt || "—"}
      </div>
      <div class="summary-cards">
        <div class="summary-stat"><div class="label">Duration</div><div class="val">${formatDuration(r.durationMs)}</div></div>
        <div class="summary-stat"><div class="label">Succeeded</div><div class="val ok-badge">${r.successCount}</div></div>
        <div class="summary-stat"><div class="label">Failed</div><div class="val err-badge">${r.failedCount}</div></div>
        <div class="summary-stat"><div class="label">Read</div><div class="val">${r.totalRead.toLocaleString()}</div></div>
        <div class="summary-stat"><div class="label">Inserted</div><div class="val">${r.totalInserted.toLocaleString()}</div></div>
        <div class="summary-stat"><div class="label">Updated</div><div class="val">${r.totalUpdated.toLocaleString()}</div></div>
      </div>
      <table class="data-table">
        <thead>
          <tr><th>Source &rarr; Destination</th><th>Status</th><th>Chunks</th><th>Read</th><th>Inserted</th><th>Updated</th><th>Skipped</th><th>Time</th><th>Error</th></tr>
        </thead>
        <tbody>
          ${(r.tableResults || []).map((t) => `
            <tr>
              <td>${t.sourceTable} &rarr; ${t.destinationTable}</td>
              <td>${t.success ? '<span class="ok-badge">OK</span>' : '<span class="err-badge">FAILED</span>'}</td>
              <td>${t.chunksProcessed}</td>
              <td>${t.read.toLocaleString()}</td>
              <td>${t.inserted.toLocaleString()}</td>
              <td>${t.updated.toLocaleString()}</td>
              <td>${t.skipped.toLocaleString()}</td>
              <td>${formatDuration(t.durationMs)}</td>
              <td>${t.error || ""}</td>
            </tr>`).join("")}
        </tbody>
      </table>`;
  } catch (err) {
    showToast(err.message, "err");
  }
}

// Logs View
async function loadLogFiles() {
  try {
    const files = await api("/api/logs/files");
    const box = $("logFilesList");
    if (files.length === 0) { box.innerHTML = `<div class="empty-msg">No log files yet.</div>`; return; }
    box.innerHTML = files.map((f) => `
      <button class="mapper-nav-item ${state.activeLogFile === f.name ? "active" : ""}" data-log="${f.name}" type="button">
        <div><strong>${f.name}</strong></div>
        <div class="mapper-nav-meta"><span>${f.modifiedAt}</span><span>${(f.sizeBytes / 1024).toFixed(1)} KB</span></div>
      </button>`).join("");
    box.querySelectorAll(".mapper-nav-item").forEach((b) => b.addEventListener("click", () => viewLogFile(b.dataset.log)));
  } catch { /* ignore */ }
}

async function loadLiveLogs() {
  state.activeLogFile = null;
  $("activeLogTitle").textContent = "Live Process Logs";
  $("downloadLogBtn").disabled = true;
  try {
    const entries = await api("/api/logs/live?count=300");
    $("logContentViewer").textContent = entries.length === 0
      ? "No log entries yet."
      : entries.map((e) => `[${e.timestamp}] [${e.level}] ${e.message}`).join("\n");
    loadLogFiles();
  } catch { /* ignore */ }
}

async function viewLogFile(name) {
  try {
    const res = await api(`/api/logs/file?name=${encodeURIComponent(name)}`);
    state.activeLogFile = name;
    $("activeLogTitle").textContent = name;
    $("logContentViewer").textContent = res.content || "(empty)";
    $("downloadLogBtn").disabled = false;
    loadLogFiles();
  } catch (err) {
    showToast(err.message, "err");
  }
}

function downloadActiveLog() {
  if (!state.activeLogFile) return;
  const blob = new Blob([$("logContentViewer").textContent], { type: "text/plain" });
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = state.activeLogFile;
  a.click();
}

// Event Bindings
document.querySelectorAll(".nav-tab").forEach((btn) => btn.addEventListener("click", () => switchMainView(btn.dataset.view)));
document.querySelectorAll(".step-item").forEach((btn) => btn.addEventListener("click", () => {
  const s = Number(btn.dataset.step);
  if (s === 2 && (!state.pairs[0] || !state.pairs[0].sourceColumns?.length)) enterStep2();
  else goToStep(s);
}));

function showHelpGuideModal() {
  showModal({
    title: "Database Migration Tool — Quick Guide",
    html: `
      <div style="display:flex;flex-direction:column;gap:12px;font-size:13px;">
        <div class="preview-card">
          <strong>1. Configure &amp; Connect (Configurations Tab)</strong>
          <p style="margin:6px 0 0;color:var(--muted);">Enter Source (DB1) &amp; Destination (DB2) servers via <strong>Form</strong> or <strong>Raw JSON</strong>, test connections, and tune <strong>Chunk Size</strong>, <strong>Max Parallel Workers</strong>, and <strong>Adaptive Parallelism</strong>.</p>
        </div>
        <div class="preview-card">
          <strong>2. Select &amp; Pair Tables (Step 1)</strong>
          <p style="margin:6px 0 0;color:var(--muted);">Pick Source and Destination databases, then use <strong>Auto-Match by Name</strong> or check equal counts of unpaired tables and click <strong>+ Pair Checked</strong>. Reorder the queue via drag-and-drop, position numbers, or <strong>Sort by FK Order</strong>. Inspect extras in <strong>Unpaired</strong>.</p>
        </div>
        <div class="preview-card">
          <strong>3. Map &amp; Validate Columns (Step 2)</strong>
          <p style="margin:6px 0 0;color:var(--muted);">Filter columns by Source/Destination header search or status (<strong>All / Mapped / Unmapped / Issues</strong>). Apply suggested saved JSON profiles or save new/updated unique profiles.</p>
        </div>
        <div class="preview-card">
          <strong>4. Run, Monitor &amp; Audit (Step 3 + Audit History / Logs)</strong>
          <p style="margin:6px 0 0;color:var(--muted);">Choose <strong>Append</strong>, <strong>Skip Duplicates</strong>, <strong>Upsert</strong>, or <strong>Truncate &amp; Reload</strong>. Monitor Destination DB health, cancel anytime, retry only failed tables, and review durations &amp; logs in <strong>Audit History</strong> and <strong>Logs</strong>.</p>
        </div>
      </div>`
  });
  document.querySelector("#modalBackdrop .modal-dialog")?.classList.add("modal-lg");
}

$("helpGuideBtn").addEventListener("click", showHelpGuideModal);
$("themeToggleBtn").addEventListener("click", toggleTheme);
$("quickConnectBtn").addEventListener("click", () => connectServers(false));
$("connectBtn").addEventListener("click", () => connectServers(true));
$("saveEngineConfigBtn").addEventListener("click", saveEngineSettings);

$("modeFormBtn").addEventListener("click", () => setConnEditorMode("form"));
$("modeJsonBtn").addEventListener("click", () => setConnEditorMode("json"));
$("formatJsonBtn").addEventListener("click", () => {
  try { $("rawJsonEditor").value = JSON.stringify(JSON.parse($("rawJsonEditor").value), null, 2); }
  catch (err) { showToast("Invalid JSON: " + err.message, "err"); }
});
$("srcAuth").addEventListener("change", () => toggleAuthFields("src"));
$("dstAuth").addEventListener("change", () => toggleAuthFields("dst"));
$("testSrcBtn").addEventListener("click", () => testConnection("src"));
$("testDstBtn").addEventListener("click", () => testConnection("dst"));

$("srcDbSelect").addEventListener("change", async () => {
  localStorage.setItem("dmt_src_db", $("srcDbSelect").value);
  state.pairs = []; state.selectedSource.clear(); state.selectedDest.clear();
  await loadTables("source");
  renderTableList("destination");
  renderPairs();
});
$("dstDbSelect").addEventListener("change", async () => {
  localStorage.setItem("dmt_dst_db", $("dstDbSelect").value);
  state.pairs = []; state.selectedSource.clear(); state.selectedDest.clear();
  await loadTables("destination");
  renderTableList("source");
  renderPairs();
});
$("srcTableFilter").addEventListener("input", () => renderTableList("source"));
$("dstTableFilter").addEventListener("input", () => renderTableList("destination"));
$("srcSelectAll").addEventListener("change", (e) => toggleSelectAll("source", e.target.checked));
$("dstSelectAll").addEventListener("change", (e) => toggleSelectAll("destination", e.target.checked));

$("autoMatchBtn").addEventListener("click", autoMatchPairs);
$("unpairedBtn").addEventListener("click", showUnpairedModal);
$("pairSelectedBtn").addEventListener("click", pairSelected);
$("sortFkBtn").addEventListener("click", sortPairsByFk);
$("queueFilterInput").addEventListener("input", renderPairs);
$("clearPairsBtn").addEventListener("click", () => {
  state.pairs = [];
  state.selectedSource.clear();
  state.selectedDest.clear();
  renderTableList("source");
  renderTableList("destination");
  renderPairs();
});
$("refreshHistoryBtn").addEventListener("click", loadAuditHistory);
$("goStep2Btn").addEventListener("click", enterStep2);

$("backStep1Btn").addEventListener("click", () => goToStep(1));
$("mapperTableFilter").addEventListener("input", renderMapperSidebar);
document.querySelectorAll("#colStatusFilter .seg-btn").forEach((btn) => btn.addEventListener("click", () => {
  state.colStatusFilter = btn.dataset.filter;
  document.querySelectorAll("#colStatusFilter .seg-btn").forEach((b) => b.classList.toggle("active", b === btn));
  renderActiveMappingGrid();
}));
$("reloadMappingsBtn").addEventListener("click", loadColumnMappings);
$("saveMappingsBtn").addEventListener("click", saveAllMappings);
$("goStep3Btn").addEventListener("click", () => goToStep(3));

$("includeAllBtn").addEventListener("click", async () => {
  const pair = state.pairs[state.activePairIndex];
  if (!pair) return;
  pair.mappings.forEach((m) => (m.include = true));
  await revalidateActivePair();
  renderActiveMappingGrid();
});
$("excludeAllBtn").addEventListener("click", async () => {
  const pair = state.pairs[state.activePairIndex];
  if (!pair) return;
  pair.mappings.forEach((m) => (m.include = false));
  await revalidateActivePair();
  renderActiveMappingGrid();
});

$("backStep2Btn").addEventListener("click", () => goToStep(2));
$("refreshHealthBtn").addEventListener("click", refreshDbHealth);
$("previewBtn").addEventListener("click", previewMappings);
$("retryFailedBtn").addEventListener("click", retryFailedTables);
$("transferBtn").addEventListener("click", transferData);
$("cancelTransferBtn").addEventListener("click", () => api("/api/transfer/cancel", "POST"));
$("viewRunLogBtn").addEventListener("click", () => switchMainView("logs"));

$("dashRetryFailedBtn").addEventListener("click", () => { goToStep(3); retryFailedTables(); });
$("dashViewLogBtn").addEventListener("click", () => {
  switchMainView("logs");
  if (state.lastJobSnapshot?.logFileName) viewLogFile(state.lastJobSnapshot.logFileName);
});
$("dashViewHistoryBtn").addEventListener("click", () => switchMainView("history"));
$("dashNewMigrationBtn").addEventListener("click", () => {
  state.lastRunCompleted = false;
  updateValidationButtonStates();
  goToStep(1);
});
$("dashSearchInput").addEventListener("input", renderStep4Table);
document.querySelectorAll("#dashTableFilter .seg-btn").forEach((btn) => btn.addEventListener("click", () => {
  state.dashFilter = btn.dataset.filter;
  document.querySelectorAll("#dashTableFilter .seg-btn").forEach((b) => b.classList.toggle("active", b === btn));
  renderStep4Table();
}));

$("refreshSavedJsonBtn").addEventListener("click", loadSavedJsonProfiles);
$("savedJsonFilter").addEventListener("input", renderSavedJsonList);
document.querySelectorAll("#savedViewModeToggle .seg-btn").forEach((btn) => btn.addEventListener("click", () => {
  state.savedViewMode = btn.dataset.mode;
  renderSavedProfileView();
}));
$("deleteSavedJsonBtn").addEventListener("click", deleteSavedJsonProfile);

$("refreshLogsBtn").addEventListener("click", () => (state.activeLogFile ? viewLogFile(state.activeLogFile) : loadLiveLogs()));
$("viewLiveLogsBtn").addEventListener("click", loadLiveLogs);
$("downloadLogBtn").addEventListener("click", downloadActiveLog);

document.querySelectorAll('input[name="migMode"]').forEach((radio) => {
  radio.addEventListener("change", async () => {
    state.lastRunCompleted = false;
    document.querySelectorAll(".mode-card").forEach((c) => c.classList.remove("selected"));
    radio.closest(".mode-card").classList.add("selected");
    // Re-validate all loaded pairs for the newly selected mode (e.g. PK check for Upsert/SkipDuplicates)
    const mode = getSelectedMode();
    for (const pair of state.pairs) {
      if (!pair.sourceColumns?.length) continue;
      try {
        const res = await api("/api/mappings/validate", "POST", {
          mode,
          sourceColumns: pair.sourceColumns,
          destinationColumns: pair.destinationColumns,
          mappings: pair.mappings
        });
        pair.validation = res.validation;
      } catch { /* ignore */ }
    }
    renderMapperSidebar();
    renderActiveMappingGrid();
    updateValidationButtonStates();
  });
});

$("modalCloseBtn").addEventListener("click", closeModal);
$("modalBackdrop").addEventListener("click", (e) => { if (e.target === $("modalBackdrop")) closeModal(); });

initConfig();
