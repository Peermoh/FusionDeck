// PC Optimizer Passwords – runs on web pages.
// Notices when you sign in (a filled password box being submitted) and hands the username and password to the
// extension's background part, which saves it in PC Optimizer's vault once the login looks successful.
// It sends nothing anywhere else, and only reads password boxes at the moment you submit them.
"use strict";
(() => {
  if (window.__pcoptCapture) return;
  window.__pcoptCapture = true;
  const api = globalThis.browser ?? globalThis.chrome;

  const visible = e => e && e.isConnected && !e.disabled && e.getClientRects().length > 0 &&
    getComputedStyle(e).visibility !== "hidden";
  const textLike = i => visible(i) && /^(text|email|tel|)$/i.test(i.getAttribute("type") || "");
  const userLike = i => /user|mail|login|account|phone|ident/i.test([i.name, i.id, i.autocomplete, i.placeholder].join(" "));

  let lastField = null, lastKey = "", lastAt = 0;

  // On a page with no password box (first step of "email, then password" sign-ins) remember the username typed.
  function rememberUser(scope) {
    const u = [...(scope || document).querySelectorAll("input")].filter(textLike).find(i => i.value && (userLike(i) || i.type === "email"));
    if (u && u.value.length <= 200) api.runtime.sendMessage({ type: "user", username: u.value.trim() }).catch(() => {});
  }

  function grab(scope) {
    const pws = [...(scope || document).querySelectorAll("input[type=password]")].filter(i => visible(i) && i.value);
    if (!pws.length) return null;
    // sign-up / change-password forms: the new password is the one marked "new-password", or the repeated one
    let pw = pws.find(i => /new-password/i.test(i.autocomplete || ""));
    if (!pw && pws.length >= 3) pw = pws[1];                       // old, new, repeat new
    if (!pw && pws.length === 2) pw = pws[0].value === pws[1].value ? pws[0] : pws[1];
    pw = pw || pws[0];
    const all = [...(pw.form || document).querySelectorAll("input")];
    let user = all.find(i => textLike(i) && i.value && /username|email/i.test(i.autocomplete || ""));
    if (!user) user = all.filter(i => textLike(i) && i.value && (i.compareDocumentPosition(pw) & Node.DOCUMENT_POSITION_FOLLOWING)).pop();
    if (!user) user = [...document.querySelectorAll("input")].find(i => textLike(i) && i.value && userLike(i));
    return { field: pw, username: user ? user.value.trim() : "", password: pw.value };
  }

  function capture(scope) {
    const c = grab(scope);
    if (!c) { rememberUser(scope); return; }
    if (c.password.length > 500 || c.username.length > 200) return;
    const key = c.username + "\n" + c.password;
    if (key === lastKey && Date.now() - lastAt < 3000) return; // the same login seen by several events
    lastKey = key; lastAt = Date.now(); lastField = c.field;
    const startUrl = location.href;
    api.runtime.sendMessage({ type: "captured", username: c.username, password: c.password }).catch(() => {});
    // pages that sign in without loading a new page: success = the password box went away or the address changed
    setTimeout(() => {
      if (!visible(lastField) || location.href !== startUrl) api.runtime.sendMessage({ type: "done" }).catch(() => {});
    }, 2500);
  }

  document.addEventListener("submit", e => { if (e.isTrusted) capture(e.target); }, true);
  document.addEventListener("click", e => {
    if (!e.isTrusted) return;
    const b = e.target.closest && e.target.closest("button, input[type=submit], input[type=button], input[type=image], [role=button]");
    if (b) capture(b.form || null);
  }, true);
  document.addEventListener("keydown", e => {
    if (e.isTrusted && e.key === "Enter" && e.target && e.target.tagName === "INPUT") capture(e.target.form || null);
  }, true);

  // A new page after a sign-in: if it has no password box, the login most likely worked.
  if (window.top === window) {
    setTimeout(() => {
      const stillLogin = [...document.querySelectorAll("input[type=password]")].some(visible);
      api.runtime.sendMessage({ type: "loaded", loginForm: stillLogin }).catch(() => {});
    }, 1200);
  }

  // ---------- the small bar ("Saved to PC Optimizer · Undo") ----------
  let bar = null, timer = 0;
  function closeBar() { if (bar) { bar.remove(); bar = null; } clearTimeout(timer); }

  function showBar(m) {
    if (window.top !== window) return;
    closeBar();
    bar = document.createElement("div");
    bar.style.cssText = "all:initial;position:fixed;top:12px;right:12px;z-index:2147483647";
    const root = bar.attachShadow({ mode: "closed" });
    root.innerHTML = `<style>
      .b{font:13px "Segoe UI",system-ui,sans-serif;color:#e8e8ec;background:#1b1d23;border:1px solid #3a3e48;border-radius:10px;
         padding:10px 12px;box-shadow:0 6px 24px rgba(0,0,0,.4);max-width:360px;display:flex;flex-direction:column;gap:8px}
      .t{line-height:1.35}.s{color:#9aa0ab;font-size:12px}.r{display:flex;gap:6px;justify-content:flex-end;flex-wrap:wrap}
      button{font:inherit;border:0;border-radius:6px;padding:5px 10px;cursor:pointer;background:#30343e;color:#e8e8ec}
      button.p{background:#4c8dff;color:#fff}</style>
      <div class="b"><div class="t"></div><div class="s"></div><div class="r"></div></div>`;
    root.querySelector(".t").textContent = "🔑 " + m.text;
    root.querySelector(".s").textContent = m.sub || "";
    const row = root.querySelector(".r");
    for (const a of m.actions || []) {
      const btn = document.createElement("button");
      btn.textContent = a.label;
      if (a.primary) btn.className = "p";
      btn.addEventListener("click", ev => {
        if (!ev.isTrusted) return; // only a real click by you, not the page
        if (a.action === "close") return closeBar();
        api.runtime.sendMessage({ type: "action", action: a.action, token: m.token }).catch(() => {});
        closeBar();
      });
      row.append(btn);
    }
    (document.body || document.documentElement).append(bar);
    timer = setTimeout(closeBar, m.timeout || 15000);
  }

  api.runtime.onMessage.addListener(m => { if (m && m.type === "bar") showBar(m); });
})();
