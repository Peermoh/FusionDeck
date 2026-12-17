// PC Optimizer Passwords – background part.
// Gets the sign-ins content.js notices, decides when a login worked, and saves new or changed passwords in
// PC Optimizer's vault (automatically with an Undo, or after asking – see the extension's popup).
"use strict";
const api = globalThis.browser ?? globalThis.chrome;
const HOST = "com.pcoptimizer.vault";
const FRESH_MS = 3 * 60 * 1000;

function siteOf(url) {
  try {
    const u = new URL(url);
    if (u.protocol !== "https:" && u.protocol !== "http:") return null;
    const h = u.hostname.replace(/^www\./, "");
    if (/^[\d.]+$/.test(h) || h.includes(":") || !h.includes(".")) return h; // IP address or "localhost"
    const parts = h.split(".");
    if (parts.length <= 2) return parts.join(".");
    const twoPart = parts[parts.length - 1].length === 2 && ["co", "com", "org", "net", "gov", "ac", "edu"].includes(parts[parts.length - 2]);
    return parts.slice(twoPart ? -3 : -2).join(".");
  } catch { return null; }
}

async function native(msg) {
  const { key } = await api.storage.local.get("key");
  if (!key) return { ok: false, error: "unpaired" };
  try { return (await api.runtime.sendNativeMessage(HOST, Object.assign({ key }, msg))) || { ok: false, error: "noreply" }; }
  catch { return { ok: false, error: "nohost" }; }
}

const get = async k => (await api.storage.session.get(k))[k];
const set = (k, v) => api.storage.session.set({ [k]: v });
const del = k => api.storage.session.remove(k);

async function settings() {
  const s = await api.storage.local.get(["captureMode", "never"]);
  return { mode: s.captureMode || "auto", never: s.never || [] };
}

async function sendBar(tabId, bar) {
  for (let i = 0; i < 4; i++) {
    try { await api.tabs.sendMessage(tabId, Object.assign({ type: "bar" }, bar)); return; }
    catch { await new Promise(r => setTimeout(r, 1500)); } // the new page may still be loading
  }
}

async function prompt(tabId, kind, p, extra = {}) {
  const token = crypto.randomUUID();
  await set("b" + tabId, Object.assign({ token, p, at: Date.now() }, extra));
  const who = (p.username || "(no username)") + " · " + p.site;
  const bars = {
    ask:     { text: "Save this login in PC Optimizer?", actions: [{ label: "Save", action: "save", primary: true }, { label: "Not now", action: "close" }, { label: "Never for this site", action: "never" }] },
    askUpd:  { text: "Update the saved password in PC Optimizer?", actions: [{ label: "Update", action: "save", primary: true }, { label: "Not now", action: "close" }, { label: "Never for this site", action: "never" }] },
    locked:  { text: "Save this login? PC Optimizer's passwords are locked.", actions: [{ label: "Unlock & save", action: "unlock", primary: true }, { label: "Not now", action: "close" }, { label: "Never for this site", action: "never" }] },
    added:   { text: "Login saved in PC Optimizer", actions: [{ label: "Undo", action: "undo" }, { label: "OK", action: "close", primary: true }], timeout: 10000 },
    updated: { text: "Password updated in PC Optimizer (the old one is kept under Previous passwords)", actions: [{ label: "Undo", action: "undo" }, { label: "OK", action: "close", primary: true }], timeout: 12000 },
    error:   { text: "Couldn't save the login: " + (extra.message || ""), actions: [{ label: "OK", action: "close" }] },
  };
  await sendBar(tabId, Object.assign({ token, sub: who, timeout: 30000 }, bars[kind]));
}

async function save(tabId, p) {
  const r = await native({ cmd: "add", url: p.url, username: p.username, password: p.password });
  if (r.ok && (r.action === "added" || r.action === "updated")) return prompt(tabId, r.action, p, { undo: r.id });
  if (r.ok) return; // already saved like this
  if (r.error === "locked") return prompt(tabId, "locked", p);
  if (r.error === "unpaired" || r.error === "nohost" || r.error === "app") return;
  return prompt(tabId, "error", p, { message: r.message || r.error });
}

// The login looks successful: work out what to do with it.
async function finish(tabId) {
  const p = await get("p" + tabId);
  await del("p" + tabId);
  if (!p || Date.now() - p.at > FRESH_MS) return;
  const { mode, never } = await settings();
  if (mode === "off" || never.includes(p.site)) return;
  const r = await native({ cmd: "check", url: p.url, username: p.username, password: p.password });
  if (!r.ok) {
    if (r.error === "locked") return prompt(tabId, "locked", p);
    return; // not connected to PC Optimizer, or it isn't running
  }
  if (r.state === "same") return;
  if (mode === "ask") return prompt(tabId, r.state === "changed" ? "askUpd" : "ask", p);
  return save(tabId, p);
}

api.runtime.onMessage.addListener((m, sender) => {
  const tabId = sender.tab && sender.tab.id;
  if (tabId == null || tabId < 0 || !m || sender.id !== api.runtime.id) return;
  const url = sender.url || (sender.tab && sender.tab.url) || "";
  const site = siteOf(url);
  (async () => {
    switch (m.type) {
      case "user":
        if (site && m.username) await set("u" + tabId, { site, username: m.username, at: Date.now() });
        break;
      case "captured": {
        if (!site || typeof m.password !== "string" || !m.password) return;
        let username = typeof m.username === "string" ? m.username : "";
        if (!username) {
          const hint = await get("u" + tabId);
          if (hint && hint.site === site && Date.now() - hint.at < 10 * 60 * 1000) username = hint.username;
        }
        await set("p" + tabId, { url, site, username, password: m.password, at: Date.now() });
        break;
      }
      case "done":
        await finish(tabId);
        break;
      case "loaded": {
        const p = await get("p" + tabId);
        if (!p) return;
        if (Date.now() - p.at > FRESH_MS) return del("p" + tabId);
        // back on a sign-in form of the same site = the password was probably wrong: wait for the next try
        if (m.loginForm && site === p.site) return;
        await finish(tabId);
        break;
      }
      case "action": {
        const b = await get("b" + tabId);
        if (!b || b.token !== m.token) return; // only answers to the bar we showed in this tab
        await del("b" + tabId);
        if (m.action === "save") await save(tabId, b.p);
        else if (m.action === "never") {
          const { never } = await settings();
          if (!never.includes(b.p.site)) await api.storage.local.set({ never: never.concat(b.p.site) });
        } else if (m.action === "unlock") {
          const r = await native({ cmd: "unlock" });
          if (r.ok) await save(tabId, b.p);
        } else if (m.action === "undo" && b.undo) {
          await native({ cmd: "undo", id: b.undo, url: b.p.url });
        }
        break;
      }
    }
  })();
});

api.tabs.onRemoved.addListener(tabId => { del("p" + tabId); del("u" + tabId); del("b" + tabId); });
