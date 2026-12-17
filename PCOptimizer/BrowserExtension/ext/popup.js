// PC Optimizer Passwords – popup.
// Talks to the PC Optimizer app through native messaging ("com.pcoptimizer.vault").
// Passwords never stay in the extension: it asks the app for one login at a time, for the site that's open.
"use strict";
const api = globalThis.browser ?? globalThis.chrome;
const HOST = "com.pcoptimizer.vault";
const $ = id => document.getElementById(id);
let tab = null, key = null;

function show(id) {
  for (const s of ["busy", "setup", "pair", "locked", "main"]) $(s).hidden = s !== id;
}

async function send(msg) {
  try {
    const r = await api.runtime.sendNativeMessage(HOST, Object.assign({ key }, msg));
    return r ?? { ok: false, error: "noreply" };
  } catch (e) {
    return { ok: false, error: "nohost", detail: String(e && e.message || e) };
  }
}

function b64(bytes) { return btoa(String.fromCharCode(...bytes)); }

async function pairCode(k) {
  const h = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(k)));
  const n = ((h[0] << 16) | (h[1] << 8) | h[2]) % 1000000;
  const s = String(n).padStart(6, "0");
  return s.slice(0, 3) + " " + s.slice(3);
}

function browserName() {
  const ua = navigator.userAgent;
  if (/Firefox\//.test(ua)) return "Firefox";
  if (/Edg\//.test(ua)) return "Edge";
  if (navigator.brave) return "Brave";
  return "Chrome";
}

// Shared handling of the answers every command can get.
function handleCommon(r) {
  if (r.ok) return false;
  if (r.error === "nohost" || r.error === "app") {
    show("setup");
    $("setupErr").textContent = r.error === "app"
      ? "PC Optimizer isn't running – start it, then try again."
      : (r.detail || "");
    return true;
  }
  if (r.error === "unpaired") { key = null; api.storage.local.remove("key"); startPair(); return true; }
  if (r.error === "locked") { show("locked"); return true; }
  return false;
}

async function startPair() {
  show("pair");
  const fresh = new Uint8Array(32);
  crypto.getRandomValues(fresh);
  const k = b64(fresh);
  $("pairCode").textContent = await pairCode(k);
  $("pairBtn").onclick = async () => {
    $("pairBtn").disabled = true;
    $("pairMsg").textContent = "Look at PC Optimizer and approve if the codes match…";
    const r = await api.runtime.sendNativeMessage(HOST, { cmd: "pair", key: k, browser: browserName() })
      .catch(e => ({ ok: false, error: "nohost", detail: String(e && e.message || e) }));
    $("pairBtn").disabled = false;
    if (r && r.ok) { key = k; await api.storage.local.set({ key: k }); load(); return; }
    if (r && (r.error === "nohost" || r.error === "app")) { handleCommon(r); return; }
    $("pairMsg").textContent = r && r.error === "denied" ? "Not approved." : "Couldn't connect: " + (r && (r.message || r.error));
  };
}

function siteOf(url) {
  try { const u = new URL(url); return (u.protocol === "https:" || u.protocol === "http:") ? u : null; } catch { return null; }
}

async function load() {
  show("busy");
  const u = tab && siteOf(tab.url);
  $("site").textContent = u ? u.hostname : "";
  const st = await send({ cmd: "status" });
  if (handleCommon(st)) return;
  if (!st.paired) { key = null; await api.storage.local.remove("key"); return startPair(); }
  if (!st.unlocked) return show("locked");
  show("main");
  $("insecure").hidden = !(u && u.protocol === "http:");
  if (!u) {
    $("list").textContent = ""; $("addBox").hidden = true;
    $("none").hidden = false; $("none").textContent = "Open a website to see its logins.";
    return;
  }
  const r = await send({ cmd: "list", url: tab.url });
  if (handleCommon(r)) return;
  const list = $("list");
  list.textContent = "";
  $("none").hidden = (r.items || []).length > 0;
  for (const it of r.items || []) {
    const div = document.createElement("div");
    div.className = "item";
    const name = document.createElement("div"); name.className = "name"; name.textContent = it.name;
    const user = document.createElement("div"); user.className = "user"; user.textContent = it.username || "(no username)";
    const btns = document.createElement("div"); btns.className = "btns";
    const fill = document.createElement("button"); fill.className = "primary"; fill.textContent = "Fill";
    fill.onclick = () => doFill(it.id);
    const cu = document.createElement("button"); cu.textContent = "Copy user";
    cu.onclick = () => doCopy(it.id, "user");
    const cp = document.createElement("button"); cp.textContent = "Copy password";
    cp.onclick = () => doCopy(it.id, "password");
    btns.append(fill, cu, cp);
    div.append(name, user, btns);
    list.append(div);
  }
}

// Runs inside the page. Checks it's still the same site, then fills the visible username and password boxes.
function fillInPage(expectedHost, user, pass) {
  if (location.hostname !== expectedHost) return { error: "The page changed – open the extension again." };
  const visible = e => e && !e.disabled && !e.readOnly && e.getClientRects().length > 0 &&
    getComputedStyle(e).visibility !== "hidden";
  const pw = [...document.querySelectorAll("input[type=password]")].filter(visible);
  const textLike = i => visible(i) && /^(text|email|tel|)$/i.test(i.getAttribute("type") || "");
  let userBox = null;
  if (pw.length) {
    const scope = pw[0].form || document;
    const before = [...scope.querySelectorAll("input")].filter(textLike)
      .filter(i => i.compareDocumentPosition(pw[0]) & Node.DOCUMENT_POSITION_FOLLOWING);
    userBox = before.pop() || null;
  }
  if (!userBox) {
    userBox = [...document.querySelectorAll("input")].filter(textLike)
      .find(i => /user|mail|login|account|phone/i.test([i.name, i.id, i.autocomplete, i.placeholder].join(" "))) || null;
  }
  const set = (el, v) => {
    if (!el || !v) return false;
    el.focus();
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set.call(el, v);
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    return true;
  };
  const didUser = set(userBox, user);
  const didPass = set(pw[0], pass);
  return { user: didUser, pass: didPass };
}

async function doFill(id) {
  const r = await send({ cmd: "get", id, url: tab.url });
  if (handleCommon(r)) return;
  if (!r.ok) { $("msg").textContent = r.message || r.error; return; }
  try {
    const host = new URL(tab.url).hostname;
    const [res] = await api.scripting.executeScript({
      target: { tabId: tab.id }, func: fillInPage, args: [host, r.username, r.password]
    });
    const out = res && res.result || {};
    if (out.error) $("msg").textContent = out.error;
    else if (!out.pass && !out.user) $("msg").textContent = "No login boxes found on this page. Use Copy instead.";
    else { $("msg").textContent = out.pass ? "Filled." : "Filled the username – the password box is on the next step."; setTimeout(() => window.close(), 700); }
  } catch (e) {
    $("msg").textContent = "This page can't be filled (" + (e.message || e) + "). Use Copy instead.";
  }
}

async function doCopy(id, what) {
  // The app puts it on the clipboard so it can keep it out of clipboard history and clear it after 30 s.
  const r = await send({ cmd: "copy", id, what, url: tab.url });
  if (handleCommon(r)) return;
  $("msg").textContent = r.ok ? (what === "password" ? "Password copied – cleared in 30 seconds." : "Username copied.") : (r.message || r.error);
}

$("unlockBtn").onclick = async () => {
  $("lockedMsg").textContent = "Enter your vault password in PC Optimizer…";
  const r = await send({ cmd: "unlock" });
  if (handleCommon(r)) return;
  if (r.ok) load(); else $("lockedMsg").textContent = r.message || "Not unlocked.";
};

$("genBtn").onclick = async () => {
  const r = await send({ cmd: "generate", length: 20 });
  if (r.ok) { $("addPw").value = r.password; $("addPw").type = "text"; }
};
$("showBtn").onclick = () => { $("addPw").type = $("addPw").type === "password" ? "text" : "password"; };
$("saveBtn").onclick = async () => {
  const username = $("addUser").value.trim(), password = $("addPw").value;
  if (!password) { $("msg").textContent = "Enter or generate a password."; return; }
  const r = await send({ cmd: "add", url: tab.url, username, password });
  if (handleCommon(r)) return;
  $("msg").textContent = r.ok ? "Saved to the vault." : (r.message || r.error);
  if (r.ok) { $("addUser").value = ""; $("addPw").value = ""; $("addBox").open = false; load(); }
};

async function showSettings() {
  const s = await api.storage.local.get(["captureMode", "never"]);
  $("mode").value = s.captureMode || "auto";
  const never = s.never || [];
  $("neverInfo").textContent = never.length ? "Never saved for: " + never.join(", ") : "";
  $("neverClear").hidden = never.length === 0;
}
$("mode").onchange = () => api.storage.local.set({ captureMode: $("mode").value });
$("neverClear").onclick = async () => { await api.storage.local.set({ never: [] }); showSettings(); };
showSettings();

(async () => {
  [tab] = await api.tabs.query({ active: true, currentWindow: true });
  key = (await api.storage.local.get("key")).key || null;
  if (!key) {
    const st = await send({ cmd: "status" });
    if (handleCommon(st)) return;
    return startPair();
  }
  load();
})();
