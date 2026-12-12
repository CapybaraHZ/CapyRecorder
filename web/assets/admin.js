/*!
 * CapyRecorder 管理端（纯静态）
 * ---------------------------------------------------------------
 * 职责：激活码生成、订单台账、工单解析、授权视频查看、安全设置、数据导入导出。
 * 边界（必须如实呈现，代码里也不得假装）：
 *  - 没有服务端：不接收工单、不自动开通、不跨设备同步、没有实时推送。
 *  - 所有数据只在当前浏览器 localStorage；换浏览器 / 清缓存即丢。
 *  - 密码校验在前端完成，只是「别让人随手点开」，不是真鉴权。
 *  - 授权视频：只有用户主动发来的授权包被手动导入后才会被播放，没有任何「录像列表」。
 */
(function () {
  'use strict';

  var CR = window.CapyActivation || {};

  /* ============================================================ 常量 */

  var K = {
    activations: 'crfp.v1.activations',
    tickets: 'crfp.v1.tickets',
    plans: 'crfp.v1.plans',
    pat: 'crfp.v1.gh.pat',
    ui: 'crfp.v1.ui',
    session: 'crfp.v1.admin.session',
    password: 'crfp.v1.admin.password',
    authPacks: 'crfp.v1.authpackages'
  };

  var SESSION_MS = 8 * 60 * 60 * 1000; // 8 小时

  /** 套餐只体现价格与时长：名称取 plans.json，永久判定只看 durationDays=65535 */
  function planTitle(planId) {
    var p = planInfo(planId);
    var days = Number(p.durationDays);
    return p.name + '（' + (days === 65535 ? '永久' : days + ' 天') + ' / ' + fenToYuan(p.priceFen) + ' 元）';
  }

  var DEFAULT_SITE = {
    admin: {
      passwordVersion: 1,
      passwordAlgo: 'sha256-salt-prefix',
      passwordSalt: 'c1a9f0d34b7e5628',
      passwordHash: '3160A4B5D2C8B5A89476AF7EF30FD40EDE3D47A64DB1DC735A16DDA8BAA53CBD'
    },
    contact: { wechat: 'capybara-service', email: 'capybara.service@example.com' }
  };

  var state = {
    site: null,
    password: null,      // {version, algo, salt, hash}
    authed: false,
    plans: [],
    activations: [],
    tickets: [],
    authPacks: [],
    lastCode: null,
    baseTouched: false,  // 管理员是否手动改过基准日（改过就不再自动推荐）
    authVideo: null      // {objectUrl, meta, fileName, size}
  };

  /* ============================================================ 基础工具 */

  function $(id) { return document.getElementById(id); }

  function el(tag, attrs, children) {
    var node = document.createElement(tag);
    if (attrs) {
      Object.keys(attrs).forEach(function (k) {
        if (k === 'class') node.className = attrs[k];
        else if (k === 'text') node.textContent = attrs[k];
        else if (k === 'html') node.innerHTML = attrs[k];
        else if (k.indexOf('data-') === 0 || k === 'role' || k === 'title') node.setAttribute(k, attrs[k]);
        else node[k] = attrs[k];
      });
    }
    (children || []).forEach(function (c) {
      if (c === null || c === undefined) return;
      node.appendChild(typeof c === 'string' ? document.createTextNode(c) : c);
    });
    return node;
  }

  function esc(s) {
    return String(s === null || s === undefined ? '' : s)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  }

  function toast(text, kind) {
    var host = $('toast-host');
    if (!host) return;
    var node = el('div', { class: 'toast' + (kind ? ' ' + kind : ''), text: text });
    host.appendChild(node);
    setTimeout(function () { if (node.parentNode) node.parentNode.removeChild(node); }, 3200);
  }

  function copyText(text) {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      // writeText 成功时 resolve(undefined)：必须显式回 true，
      // 否则调用方 .then(ok) 会把「复制成功」误判成「复制失败」。
      return navigator.clipboard.writeText(text)
        .then(function () { return true; })
        .catch(function () { return legacyCopy(text); });
    }
    return Promise.resolve(legacyCopy(text));
  }

  function legacyCopy(text) {
    var ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.top = '0';
    ta.style.left = '-9999px';
    document.body.appendChild(ta);
    ta.focus();
    ta.select();
    try { ta.setSelectionRange(0, text.length); } catch (e) { /* noop */ }
    var ok = false;
    try { ok = document.execCommand('copy'); } catch (e) { ok = false; }
    document.body.removeChild(ta);
    return ok;
  }

  function downloadBlob(content, filename, mime) {
    var blob = new Blob([content], { type: mime || 'application/octet-stream' });
    var url = URL.createObjectURL(blob);
    var a = document.createElement('a');
    a.href = url;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    setTimeout(function () { URL.revokeObjectURL(url); }, 4000);
  }

  function todayIso() {
    return (CR.todayIsoUtc ? CR.todayIsoUtc() : new Date().toISOString().slice(0, 10));
  }

  function nowIso() {
    return new Date().toISOString().replace(/\.\d{3}Z$/, 'Z');
  }

  function guidN() {
    var bytes = new Uint8Array(16);
    if (window.crypto && window.crypto.getRandomValues) window.crypto.getRandomValues(bytes);
    else for (var i = 0; i < 16; i++) bytes[i] = Math.floor(Math.random() * 256);
    var hex = '';
    for (var j = 0; j < 16; j++) hex += ('0' + bytes[j].toString(16)).slice(-2);
    return hex;
  }

  function fenToYuan(fen) {
    if (fen === null || fen === undefined || fen === '') return '—';
    return (Number(fen) / 100).toFixed(2);
  }

  function yuanToFen(text) {
    var s = String(text || '').trim().replace(/[¥￥\s]/g, '');
    if (!s) return null;
    if (!/^\d+(\.\d{1,2})?$/.test(s)) return NaN;
    var parts = s.split('.');
    var cents = parts[1] ? parseInt((parts[1] + '00').slice(0, 2), 10) : 0;
    return parseInt(parts[0], 10) * 100 + cents;
  }

  function maskDevice(full) {
    var hex = CR.normalizeDeviceCode ? CR.normalizeDeviceCode(full) : null;
    if (!hex) return '—';
    return hex.slice(0, 4) + '-****-****-' + hex.slice(12, 16);
  }

  function last4(full) {
    var hex = CR.normalizeDeviceCode ? CR.normalizeDeviceCode(full) : null;
    return hex ? hex.slice(12, 16) : '——';
  }

  function randHex(n) {
    var bytes = new Uint8Array(n / 2);
    if (window.crypto && window.crypto.getRandomValues) window.crypto.getRandomValues(bytes);
    else for (var i = 0; i < bytes.length; i++) bytes[i] = Math.floor(Math.random() * 256);
    var s = '';
    for (var j = 0; j < bytes.length; j++) s += ('0' + bytes[j].toString(16)).slice(-2);
    return s;
  }

  /* ============================================================ 存储层 */

  function readArray(key) {
    try {
      var raw = localStorage.getItem(key);
      if (!raw) return [];
      var v = JSON.parse(raw);
      return Array.isArray(v) ? v : [];
    } catch (e) {
      return [];
    }
  }

  function readJson(key, fallback) {
    try {
      var raw = localStorage.getItem(key);
      return raw ? JSON.parse(raw) : fallback;
    } catch (e) {
      return fallback;
    }
  }

  function writeJson(key, value) {
    try {
      localStorage.setItem(key, JSON.stringify(value));
      return true;
    } catch (e) {
      toast('写入失败：浏览器存储可能已满或被禁用', 'err');
      return false;
    }
  }

  function loadAll() {
    state.activations = readArray(K.activations);
    state.tickets = readArray(K.tickets);
    state.authPacks = readArray(K.authPacks);
    var plans = readArray(K.plans);
    state.plans = plans.length ? plans : state.plans;
  }

  /* ============================================================ 站点配置 */

  function loadSite() {
    var url = 'data/site.json';
    if (typeof fetch !== 'function') return Promise.resolve(null);
    return fetch(url, { cache: 'no-cache' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .catch(function () { return null; });
  }

  function loadPlans() {
    if (typeof fetch !== 'function') return Promise.resolve(null);
    return fetch('data/plans.json', { cache: 'no-cache' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .catch(function () { return null; });
  }

  function resolvePassword(site) {
    var local = readJson(K.password, null);
    if (local && local.hash && local.salt) {
      return {
        version: local.version || 1,
        algo: local.algo || 'sha256-salt-prefix',
        salt: local.salt,
        hash: local.hash,
        source: 'local'
      };
    }
    var a = (site && site.admin) || DEFAULT_SITE.admin;
    if (!a.passwordHash || !a.passwordSalt) {
      return {
        version: DEFAULT_SITE.admin.passwordVersion,
        algo: DEFAULT_SITE.admin.passwordAlgo,
        salt: DEFAULT_SITE.admin.passwordSalt,
        hash: DEFAULT_SITE.admin.passwordHash,
        source: 'builtin'
      };
    }
    return {
      version: a.passwordVersion || 1,
      algo: a.passwordAlgo || 'sha256-salt-prefix',
      salt: a.passwordSalt,
      hash: String(a.passwordHash).toUpperCase(),
      source: (site && site.admin) ? 'site.json' : 'builtin'
    };
  }

  function verifyPassword(input) {
    if (!CR.sha256Hex) return Promise.resolve(false);
    var pw = state.password;
    if (!pw) return Promise.resolve(false);
    if (pw.algo !== 'sha256-salt-prefix') {
      // 只实现了一种算法：不认识的算法必须明确失败，而不是放行
      return Promise.resolve(false);
    }
    return CR.sha256Hex(pw.salt + input).then(function (digest) {
      return digest === String(pw.hash).toUpperCase();
    }).catch(function () { return false; });
  }

  /* ============================================================ 横幅 */

  function showBanner(kind, title, details, sticky) {
    var host = $('banner-host');
    if (!host) return null;
    var box = el('div', { class: 'banner banner-' + kind, role: 'alert' });
    box.appendChild(el('strong', { text: title }));
    if (details && details.length) {
      var ul = el('ul', null, details.map(function (d) { return el('li', { text: d }); }));
      box.appendChild(ul);
    }
    host.appendChild(box);
    if (!sticky) {
      setTimeout(function () { if (box.parentNode) box.parentNode.removeChild(box); }, 9000);
    }
    return box;
  }

  /* ============================================================ 会话 */

  function getSession() {
    var s = readJson(K.session, null);
    if (!s || !s.until) return null;
    if (new Date(s.until).getTime() <= Date.now()) return null;
    return s;
  }

  function startSession() {
    var sess = {
      startedAt: nowIso(),
      until: new Date(Date.now() + SESSION_MS).toISOString().replace(/\.\d{3}Z$/, 'Z'),
      note: '纯前端会话；不是服务端 token'
    };
    writeJson(K.session, sess);
    return sess;
  }

  function endSession() {
    try { localStorage.removeItem(K.session); } catch (e) { /* noop */ }
  }

  function updateSessionBadge() {
    var s = getSession();
    var badge = $('session-badge');
    var info = $('session-info');
    if (!s) {
      if (badge) { badge.textContent = '会话已过期'; badge.className = 'badge badge-danger'; }
      if (info) info.textContent = '当前没有有效会话。';
      return false;
    }
    var left = new Date(s.until).getTime() - Date.now();
    var h = Math.floor(left / 3600000);
    var m = Math.floor((left % 3600000) / 60000);
    if (badge) {
      badge.textContent = '会话剩余 ' + h + ' 小时 ' + m + ' 分';
      badge.className = 'badge ' + (left > 3600000 ? 'badge-ok' : 'badge-warn');
    }
    if (info) {
      info.textContent = '开始于 ' + s.startedAt + '，到期 ' + s.until +
        '（本地时间 ' + new Date(s.until).toLocaleString() + '）。到期后需重新输入密码。';
    }
    return true;
  }

  /* ============================================================ 登录闸门 */

  function showApp() {
    state.authed = true;
    $('gate').classList.add('hidden');
    $('app').classList.remove('hidden');
    updateSessionBadge();
    renderAll();
  }

  function showGate(msg) {
    state.authed = false;
    $('gate').classList.remove('hidden');
    $('app').classList.add('hidden');
    if (msg) $('login-err').textContent = msg;
    setTimeout(function () {
      var p = $('login-password');
      if (p) p.focus();
    }, 30);
  }

  function onLogin(e) {
    e.preventDefault();
    var pw = $('login-password').value;
    if (!pw) {
      $('login-err').textContent = '请输入密码。';
      return;
    }
    var btn = $('login-btn');
    btn.disabled = true;
    verifyPassword(pw).then(function (ok) {
      btn.disabled = false;
      if (!ok) {
        $('login-err').textContent = '密码错误。默认密码 Capybara（区分大小写）。';
        $('login-password').value = '';
        return;
      }
      $('login-err').textContent = '';
      $('login-password').value = '';
      startSession();
      showApp();
      toast('已进入管理端（纯前端会话，8 小时）', 'ok');
    }).catch(function () {
      btn.disabled = false;
      $('login-err').textContent = '校验过程出错：浏览器可能不支持 WebCrypto，请换用 https 或本地服务器打开。';
    });
  }

  /* ============================================================ 标签页 */

  function switchTab(name) {
    ['generate', 'ledger', 'tickets', 'security', 'data'].forEach(function (t) {
      var panel = $('panel-' + t);
      var btn = $('tab-btn-' + t);
      if (panel) panel.classList.toggle('hidden', t !== name);
      if (btn) btn.setAttribute('aria-selected', t === name ? 'true' : 'false');
    });
    var ui = readJson(K.ui, {}) || {};
    ui.tab = name;
    writeJson(K.ui, ui);
  }

  /* ============================================================ 渲染总入口 */

  function renderAll() {
    renderLedger();
    renderTickets();
    refreshGenHints();
    renderStats();
    renderPat();
    updateSessionBadge();
  }

  /* ============================================================ 1. 激活码生成 */

  function planInfo(planId) {
    for (var i = 0; i < state.plans.length; i++) {
      if (Number(state.plans[i].planId) === Number(planId)) return normalizePlan(state.plans[i]);
    }
    if (Number(planId) === 1) return normalizePlan({ planId: 1, code: 'monthly', name: '月度版', priceFen: 1000, currency: 'CNY', durationDays: 30 });
    return normalizePlan({ planId: 2, code: 'lifetime', name: '永久版', priceFen: 2500, currency: 'CNY', durationDays: 65535 });
  }

  /** plans.json 不存 isPerpetual：永久 = durationDays 65535（与契约 expiryDays 0xFFFF 一致） */
  function normalizePlan(p) {
    var out = {};
    Object.keys(p).forEach(function (k) { out[k] = p[k]; });
    out.isPerpetual = Number(p.durationDays) === 65535;
    return out;
  }

  function currentGenDevice() {
    return CR.normalizeDeviceCode ? CR.normalizeDeviceCode($('gen-device').value) : null;
  }

  /** 同设备 + 同套餐已签发的记录，按签发时间倒序 */
  function historyFor(deviceHex, planId) {
    return state.activations.filter(function (a) {
      var hex = CR.normalizeDeviceCode ? CR.normalizeDeviceCode(a.deviceCode) : null;
      return hex === deviceHex && Number(a.planId) === Number(planId);
    }).sort(function (a, b) {
      return String(b.issuedAt).localeCompare(String(a.issuedAt));
    });
  }

  /** 下一个 seq：与 activation.js 的 nextSeqFor 同一规则（生成与入账必须同值） */
  function nextSeqFor(deviceHex, planId) {
    return CR.nextSeqFor ? CR.nextSeqFor(state.activations, deviceHex, planId) : 0;
  }

  /**
   * 月卡的默认基准日（续费从原到期日顺延）：
   *   base = max(该设备+套餐已有记录里最大的到期日, 今天)
   * 这样「到期日 = base + 30 天」自动实现顺延；管理员仍可手动改基准日。
   */
  function recommendedBase(deviceHex, plan) {
    var today = todayIso();
    if (plan.isPerpetual || !deviceHex) return { base: today, renewal: false, previousExpiry: null };
    var latest = null;
    historyFor(deviceHex, plan.planId).forEach(function (a) {
      if (a.isPerpetual || !a.expiry || a.expiry === '9999-12-31') return;
      if (!latest || a.expiry > latest) latest = a.expiry;
    });
    if (latest && latest >= today) return { base: latest, renewal: true, previousExpiry: latest };
    return { base: today, renewal: false, previousExpiry: latest };
  }

  function refreshGenHints() {
    var deviceHex = currentGenDevice();
    var planId = Number($('gen-plan').value);
    var plan = planInfo(planId);

    $('gen-plan-hint').textContent = plan.isPerpetual
      ? '永久套餐：载荷 expiryDays 写 0xFFFF（显示「永久」），不做日期加法。'
      : '月卡：到期日 = 基准日 + ' + plan.durationDays + ' 天（UTC，只到天）；已有记录时自动从原到期日顺延。';

    // 显示名称（纯展示，不再用输入框）
    var dateVal = $('gen-date').value || todayIso();
    if (deviceHex) {
      $('gen-display').textContent = dateVal + '-' + deviceHex.slice(12, 16);
      $('gen-device-err').textContent = '';
    } else {
      $('gen-display').textContent = '——';
      if ($('gen-device').value.trim()) {
        $('gen-device-err').textContent = '设备码必须是 16 位十六进制（0–9 / A–F），可带连字符或空格。';
      }
    }

    // 基准日：未手动改过时按「续费顺延」推荐值填充
    var rec = recommendedBase(deviceHex, plan);
    if (!state.baseTouched && !plan.isPerpetual) {
      if ($('gen-date').value !== rec.base) $('gen-date').value = rec.base;
      dateVal = rec.base;
      if (deviceHex) $('gen-display').textContent = dateVal + '-' + deviceHex.slice(12, 16);
    }

    // 到期日
    if (plan.isPerpetual) {
      $('gen-expiry').value = '永久（65535）';
      $('gen-expiry-hint').textContent = '永久套餐写哨兵值 65535，客户端显示「永久」，无到期判定。';
    } else {
      var days = CR.isoToDays ? CR.isoToDays(dateVal) : null;
      if (days === null) {
        $('gen-expiry').value = '';
        $('gen-expiry-hint').textContent = '基准日无效。';
      } else {
        var expiry = CR.daysToIso(days + Number(plan.durationDays));
        $('gen-expiry').value = expiry;
        if (rec.renewal && rec.base === dateVal) {
          $('gen-expiry-hint').textContent = '下一次到期日：上次到期 ' + rec.previousExpiry + ' + ' +
            plan.durationDays + ' 天 = ' + expiry + '（顺延，不丢掉剩余天数）。';
        } else if (rec.previousExpiry && rec.previousExpiry < todayIso() && rec.base === dateVal) {
          $('gen-expiry-hint').textContent = '该设备此套餐上次已于 ' + rec.previousExpiry +
            ' 到期（不再顺延）：今天 + ' + plan.durationDays + ' 天 = ' + expiry + '。';
        } else {
          $('gen-expiry-hint').textContent = '下一次到期日：基准日 ' + dateVal + ' + ' + plan.durationDays +
            ' 天 = ' + expiry + '（到期日当天仍可用）。';
        }
      }
    }

    // seq
    if (deviceHex) {
      var next = nextSeqFor(deviceHex, planId);
      var hist = historyFor(deviceHex, planId);
      $('gen-seq').value = String(next);
      $('gen-seq-hint').textContent = !hist.length
        ? '该设备 + 该套餐此前没有记录：下一次签发用 seq=0。'
        : '该设备 + 该套餐已有 ' + hist.length + ' 条记录（最大 seq=' + (next - 1) + '）：下一次签发用 seq=' + next +
          '；签发后旧码立即失效。' +
          (next >= 255 ? ' 已到 255，再重发会回绕并失去回滚防护，建议改用延长到期日的方式。' : '');
    } else {
      $('gen-seq').value = '0';
      $('gen-seq-hint').textContent = '先填设备码，会自动算出本次 seq。';
    }

    // 金额默认值 = 套餐标价（用户实付单独记在 actualPaidFen）
    if (!$('gen-amount').value) {
      $('gen-amount').value = fenToYuan(plan.priceFen);
    }
  }

  function onPlanChange() {
    var planId = Number($('gen-plan').value);
    $('gen-amount').value = fenToYuan(planInfo(planId).priceFen);
    state.baseTouched = false; // 换套餐重新按续费规则推荐基准日
    refreshGenHints();
  }

  function onGenerate(e) {
    e.preventDefault();
    $('gen-err').textContent = '';
    var deviceHex = currentGenDevice();
    if (!deviceHex) {
      $('gen-device-err').textContent = '设备码必须是 16 位十六进制（0–9 / A–F）。';
      $('gen-err').textContent = '设备码不合法，未生成。';
      return;
    }
    var planId = Number($('gen-plan').value);
    var plan = planInfo(planId);

    // seq 只取一次：生成用的值 = 入账用的值（不允许"先生成再自增"）
    var seq = parseInt($('gen-seq').value, 10);
    if (!Number.isInteger(seq) || seq < 0 || seq > 255) {
      $('gen-err').textContent = 'seq 必须是 0–255 之间的整数。';
      return;
    }
    var expectedSeq = nextSeqFor(deviceHex, planId);
    if (seq !== expectedSeq) {
      var okGo = window.confirm(
        '注意：本次 seq=' + seq + '，但按台账该设备 + 该套餐应为 seq=' + expectedSeq + '。\n\n' +
        '填更小的 seq 会失去回滚防护（旧码可能重新生效），填更大的 seq 会跳过期次。\n\n' +
        '确定要按 seq=' + seq + ' 签发吗？'
      );
      if (!okGo) return;
    }

    var baseDate = $('gen-date').value || todayIso();
    var payload = {
      deviceCode: CR.formatDeviceCode(deviceHex),
      planId: planId,
      seq: seq,
      backend: 'auto'
    };
    var expiryIso = null;
    if (plan.isPerpetual) {
      payload.isPerpetual = true;
    } else {
      var days = CR.isoToDays ? CR.isoToDays(baseDate) : null;
      if (days === null) { $('gen-err').textContent = '基准日无效。'; return; }
      expiryIso = CR.daysToIso(days + Number(plan.durationDays));
      payload.expiry = expiryIso;
    }

    var paidFen = yuanToFen($('gen-amount').value);
    if (paidFen === null) {
      paidFen = plan.priceFen; // 留空按套餐标价
    } else if (Number.isNaN(paidFen) || paidFen < 0) {
      $('gen-err').textContent = '实付金额格式不对（例如 25 或 25.00），可留空。';
      return;
    }

    var btn = $('gen-btn');
    btn.disabled = true;
    btn.textContent = '生成中…';

    CR.createActivation(payload).then(function (res) {
      btn.disabled = false;
      btn.textContent = '生成激活码并写入台账';

      // 签发前自检：码里实际写入的 seq / 设备标签 / 到期日必须与本次请求完全一致，
      // 否则台账就复现不出用户手里的码 —— 这种情况直接拒写台账。
      if (Number(res.seq) !== seq) {
        $('gen-err').textContent = '内部错误：码内 seq=' + res.seq + ' 与请求 seq=' + seq + ' 不一致，已拒绝写入台账。';
        return;
      }
      if (res.deviceCode !== CR.formatDeviceCode(deviceHex)) {
        $('gen-err').textContent = '内部错误：码内设备码与输入不一致，已拒绝写入台账。';
        return;
      }
      if (!plan.isPerpetual && res.expiry !== expiryIso) {
        $('gen-err').textContent = '内部错误：码内到期日 ' + res.expiry + ' 与页面显示 ' + expiryIso + ' 不一致，已拒绝写入台账。';
        return;
      }

      var record = {
        activationId: guidN(),
        deviceCode: res.deviceCode,
        planId: res.planId,
        seq: res.seq,
        activationCode: res.code,
        expiry: res.isPerpetual ? '9999-12-31' : res.expiry,
        isPerpetual: res.isPerpetual,
        issuedAt: nowIso(),
        issuedBy: 'admin',
        orderId: null,
        status: 'active',
        note: '',
        // 台账展示用的扩展字段（data-model 的"只加字段"策略允许）
        displayName: baseDate + '-' + deviceHex.slice(12, 16),
        planName: plan.name,
        priceFen: Number(plan.priceFen),   // 套餐标价：1000 / 2500
        actualPaidFen: paidFen,            // 用户实付，单独存
        payRef: String($('gen-payref').value || '').replace(/\s/g, ''),
        baseDate: baseDate
      };

      state.activations.unshift(record);
      writeJson(K.activations, state.activations);
      state.lastCode = { record: record, res: res };
      state.baseTouched = false;

      $('gen-code').textContent = res.code;
      $('gen-state').textContent = '已生成';
      $('gen-state').className = 'badge badge-gold';
      $('gen-copy-btn').disabled = false;
      $('gen-copy-full-btn').disabled = false;
      $('gen-detail').textContent = buildIssueText(record, res);
      refreshGenHints();
      renderLedger();
      renderStats();
      toast('已生成并写入台账（seq=' + res.seq + '）', 'ok');
    }).catch(function (err) {
      btn.disabled = false;
      btn.textContent = '生成激活码并写入台账';
      $('gen-err').textContent = '生成失败：' + (err && err.message ? err.message : '未知错误');
    });
  }

  function buildIssueText(record, res) {
    var plan = planInfo(record.planId);
    var lines = [];
    lines.push('[CapyRecorder 激活码回传]');
    lines.push('显示名称: ' + record.displayName);
    lines.push('套餐: ' + record.planName + '（' + fenToYuan(record.priceFen) + ' 元 / ' +
      (record.isPerpetual ? '永久' : plan.durationDays + ' 天') + '）');
    lines.push('有效期: ' + (record.isPerpetual ? '永久' : '至 ' + record.expiry));
    lines.push('本次签发 seq: ' + record.seq + '（下次同套餐重发会自动 seq=' + Math.min(255, Number(record.seq) + 1) + '）');
    lines.push('激活码: ' + record.activationCode);
    lines.push('签发时间: ' + record.issuedAt);
    if (record.payRef) lines.push('支付单号: ' + record.payRef);
    lines.push('---');
    lines.push('使用方法：打开客户端 →「激活」页 → 粘贴上面整段 25 位激活码 → 点激活。');
    lines.push('注意：此码只对设备码 ' + maskDevice(record.deviceCode) + ' 的设备有效，且只能在签发的到期日内使用。');
    if (res && res.payloadHex) {
      lines.push('');
      lines.push('（内部核对用，不要发给用户）');
      lines.push('payload=' + res.payloadHex + '（尾字节 ' + res.payloadHex.slice(-2) + ' = seq ' + record.seq + '）');
      lines.push('mac=' + res.macHex + ' backend=' + res.backend);
    }
    return lines.join('\n');
  }

  /* ============================================================ 2. 台账 */

  function recordStatus(rec) {
    if (rec.status === 'revoked') return 'revoked';
    if (rec.isPerpetual) return 'active';
    if (rec.expiry && rec.expiry < todayIso()) return 'expired';
    return rec.status || 'active';
  }

  function statusLabel(s) {
    return { active: '有效', expired: '已到期', revoked: '已撤销' }[s] || s;
  }

  function statusClass(s) {
    return { active: 'badge-ok', expired: 'badge-warn', revoked: 'badge-danger' }[s] || 'badge';
  }

  function filteredActivations() {
    var fp = $('ledger-filter-plan').value;
    var fs = $('ledger-filter-status').value;
    var ft = String($('ledger-filter-text').value || '').trim().toLowerCase();
    return state.activations.filter(function (a) {
      if (fp && Number(a.planId) !== Number(fp)) return false;
      if (fs && recordStatus(a) !== fs) return false;
      if (ft) {
        var hay = [a.displayName, a.activationCode, a.payRef, a.deviceCode].join(' ').toLowerCase();
        if (hay.indexOf(ft) < 0) return false;
      }
      return true;
    });
  }

  function renderLedger() {
    var body = $('ledger-body');
    if (!body) return;
    var rows = filteredActivations().slice().sort(function (a, b) {
      return String(b.issuedAt).localeCompare(String(a.issuedAt));
    });
    $('ledger-count').textContent = rows.length + ' / ' + state.activations.length + ' 条';

    body.innerHTML = '';
    if (!rows.length) {
      body.appendChild(el('tr', { class: 'empty-row' }, [
        el('td', { colSpan: 11, text: state.activations.length ? '当前筛选条件下没有记录。' : '还没有记录。到「激活码生成」签发一条就会出现在这里。' })
      ]));
      return;
    }

    rows.forEach(function (a) {
      var st = recordStatus(a);
      var plan = planInfo(a.planId);
      var tr = el('tr');
      tr.appendChild(el('td', { class: 'mono', text: a.displayName || '—' }));
      tr.appendChild(el('td', { class: 'mono', text: maskDevice(a.deviceCode), title: '完整设备码不在列表中展示（AC-25）' }));
      tr.appendChild(el('td', { text: plan.name + ' · ' + (a.isPerpetual ? '永久' : Number(plan.durationDays) + ' 天') }));
      tr.appendChild(el('td', { text: '¥' + fenToYuan(a.priceFen) }));
      tr.appendChild(el('td', {
        text: (a.actualPaidFen === null || a.actualPaidFen === undefined) ? '—' : '¥' + fenToYuan(a.actualPaidFen),
        title: a.actualPaidFen !== undefined && a.actualPaidFen !== Number(a.priceFen) ? '实付与标价不一致，请核对账单' : ''
      }));
      tr.appendChild(el('td', { class: 'mono', text: a.payRef || '—' }));
      tr.appendChild(el('td', { class: 'mono', text: a.issuedAt || '—' }));
      tr.appendChild(el('td', { text: String(a.seq) }));
      tr.appendChild(el('td', { class: 'mono', text: a.activationCode }));
      var stCell = el('td');
      stCell.appendChild(el('span', { class: 'badge ' + statusClass(st), text: statusLabel(st) }));
      if (!a.isPerpetual && a.expiry) stCell.appendChild(el('div', { class: 'mute', style: 'font-size:11.5px', text: a.expiry }));
      tr.appendChild(stCell);

      var ops = el('td');
      var bCopy = el('button', { class: 'btn btn-sm', type: 'button', text: '复制码' });
      bCopy.addEventListener('click', function () {
        copyText(a.activationCode).then(function (ok) { toast(ok ? '已复制激活码' : '复制失败', ok ? 'ok' : 'err'); });
      });
      var bMsg = el('button', { class: 'btn btn-sm btn-ghost', type: 'button', text: '复制回传文本' });
      bMsg.style.marginLeft = '6px';
      bMsg.addEventListener('click', function () {
        var text = buildIssueText(a, null);
        copyText(text).then(function (ok) { toast(ok ? '已复制回传文本' : '复制失败', ok ? 'ok' : 'err'); });
      });
      var bRevoke = el('button', { class: 'btn btn-sm btn-danger', type: 'button', text: st === 'revoked' ? '已撤销' : '撤销' });
      bRevoke.style.marginLeft = '6px';
      bRevoke.disabled = st === 'revoked';
      bRevoke.addEventListener('click', function () {
        if (!window.confirm('标记为已撤销？\n\n注意：客户端是离线校验，不会感知这个标记；已激活的机器仍然可用。')) return;
        a.status = 'revoked';
        writeJson(K.activations, state.activations);
        renderLedger();
        toast('已标记为撤销（仅台账记录）', 'ok');
      });
      ops.appendChild(bCopy);
      ops.appendChild(bMsg);
      ops.appendChild(bRevoke);
      tr.appendChild(ops);
      body.appendChild(tr);
    });
  }

  function exportCsv() {
    var rows = filteredActivations().slice().sort(function (a, b) {
      return String(a.issuedAt).localeCompare(String(b.issuedAt));
    });
    var header = ['显示名称', '设备码(后四位)', '套餐', '标价(元)', '实付(元)', '支付单号', '签发时间', 'seq', '激活码', '到期日', '状态'];
    var lines = [header.join(',')];
    rows.forEach(function (a) {
      var plan = planInfo(a.planId);
      lines.push([
        a.displayName || '',
        last4(a.deviceCode),
        plan.name + ' · ' + (a.isPerpetual ? '永久' : Number(plan.durationDays) + ' 天'),
        fenToYuan(a.priceFen),
        (a.actualPaidFen === null || a.actualPaidFen === undefined) ? '' : fenToYuan(a.actualPaidFen),
        a.payRef || '',
        a.issuedAt || '',
        String(a.seq),
        a.activationCode,
        a.isPerpetual ? '永久' : (a.expiry || ''),
        statusLabel(recordStatus(a))
      ].map(function (v) {
        var s = String(v === null || v === undefined ? '' : v);
        return /[",\n]/.test(s) ? '"' + s.replace(/"/g, '""') + '"' : s;
      }).join(','));
    });
    var csv = '\ufeff' + lines.join('\r\n');
    downloadBlob(csv, 'capyrecorder-ledger-' + todayIso() + '.csv', 'text/csv;charset=utf-8');
    toast('已导出 CSV（UTF-8 BOM）', 'ok');
  }

  /* ============================================================ 3. 工单 */

  var TICKET_HEADER = '[CapyRecorder 工单]';

  function parseTickets(text) {
    var raw = String(text || '').replace(/\r\n/g, '\n').trim();
    if (!raw) return { ok: false, error: '没有内容。' };
    var blocks = [];
    var current = null;
    raw.split('\n').forEach(function (line) {
      if (line.trim().indexOf(TICKET_HEADER) === 0) {
        if (current) blocks.push(current);
        current = [line];
      } else if (current) {
        current.push(line);
      }
    });
    if (current) blocks.push(current);
    if (!blocks.length) {
      return { ok: false, error: '没有找到以 ' + TICKET_HEADER + ' 开头的工单。请确认粘贴的是客户端「复制工单」得到的完整文本。' };
    }

    var parsed = [];
    blocks.forEach(function (lines) {
      var item = { fields: {}, body: [] };
      lines.slice(1).forEach(function (line) {
        var m = /^([^:：]{1,12})[:：]\s*(.*)$/.exec(line);
        if (m) {
          item.fields[m[1].trim()] = m[2].trim();
        } else if (line.trim() === '---') {
          item.body = [];
        } else if (line.trim()) {
          item.body.push(line.trim());
        }
      });
      parsed.push(item);
    });

    return { ok: true, items: parsed };
  }

  function statusText(s) {
    return { open: '待处理', inProgress: '处理中', answered: '已回复' }[s] || s;
  }

  function onTicketParse() {
    $('ticket-err').textContent = '';
    var r = parseTickets($('ticket-paste').value);
    if (!r.ok) {
      $('ticket-err').textContent = r.error;
      return;
    }
    var added = 0;
    r.items.forEach(function (item) {
      var f = item.fields;
      var desc = f['问题描述'] || item.body.join('\n') || '（用户未填写问题描述）';
      var displayName = f['显示名称'] || f['显示名'] || '';
      var plan = f['套餐'] || '';
      var version = f['版本'] || f['客户端版本'] || '';
      var last4Val = f['设备码后四位'] || (/([0-9A-Fa-f]{4})$/.exec(displayName) || [])[1] || '';
      var orderId = f['订单号'] || '';

      var ticket = {
        ticketId: guidN(),
        subject: desc.split('\n')[0].slice(0, 40),
        category: (f['分类'] || 'other'),
        status: 'open',
        orderId: orderId || null,
        deviceCodeLast4: String(last4Val).toUpperCase(),
        displayName: displayName,
        planName: plan,
        clientVersion: version,
        createdAt: nowIso(),
        updatedAt: nowIso(),
        ghIssueNumber: null,
        messages: [
          { messageId: guidN(), role: 'user', text: desc, createdAt: nowIso() },
          { messageId: guidN(), role: 'user', text: '原始字段：套餐=' + (plan || '未填') + '；版本=' + (version || '未填'), createdAt: nowIso() }
        ],
        reply: ''
      };
      state.tickets.unshift(ticket);
      added++;
    });
    writeJson(K.tickets, state.tickets);
    renderTickets();
    renderStats();
    $('ticket-paste').value = '';
    toast('已解析 ' + added + ' 条工单', 'ok');
  }

  function renderTickets() {
    var host = $('ticket-list');
    if (!host) return;
    $('ticket-count').textContent = state.tickets.length + ' 条';
    host.innerHTML = '';
    if (!state.tickets.length) {
      host.appendChild(el('div', { class: 'empty-state' }, [
        el('div', { class: 'big', text: '—' }),
        document.createTextNode('还没有工单。粘贴上面的文本并点「解析并加入列表」。'),
        el('br'),
        document.createTextNode('本页不会自动收到任何工单，也不与用户端同步。')
      ]));
      return;
    }

    state.tickets.forEach(function (t) {
      var card = el('div', { class: 'ticket', 'data-status': t.status || 'open' });

      var head = el('div', { class: 'ticket-head' });
      head.appendChild(el('span', { class: 'name', text: t.displayName || '(无显示名称)' }));
      head.appendChild(el('span', { class: 'badge ' + (t.status === 'answered' ? 'badge-ok' : (t.status === 'inProgress' ? 'badge-warn' : 'badge-danger')), text: statusText(t.status) }));
      if (t.planName) head.appendChild(el('span', { class: 'badge badge-gold', text: t.planName }));
      head.appendChild(el('span', { class: 'mute', style: 'font-size:12px', text: '设备码后四位 ' + (t.deviceCodeLast4 || '——') }));
      card.appendChild(head);

      var meta = el('div', { class: 'ticket-meta' });
      meta.appendChild(el('span', { text: '客户端版本 ' + (t.clientVersion || '未提供') }));
      meta.appendChild(el('span', { text: '订单号 ' + (t.orderId || '未提供') }));
      meta.appendChild(el('span', { text: '导入时间 ' + t.createdAt }));
      card.appendChild(meta);

      (t.messages || []).filter(function (m) { return m.role === 'user'; }).slice(0, 1).forEach(function (m) {
        card.appendChild(el('div', { class: 'ticket-msg', text: m.text }));
      });

      var replyWrap = el('div', { class: 'field', style: 'margin:10px 0 8px' });
      replyWrap.appendChild(el('label', { text: '回复内容（可先写好再复制）' }));
      var ta = el('textarea', { placeholder: '例如：已重新发码，请用新码覆盖旧码；如仍失败请把客户端日志发我。' });
      ta.value = t.reply || '';
      ta.rows = 3;
      ta.addEventListener('input', function () {
        t.reply = ta.value;
        t.updatedAt = nowIso();
        writeJson(K.tickets, state.tickets);
      });
      replyWrap.appendChild(ta);
      card.appendChild(replyWrap);

      var actions = el('div', { class: 'ticket-actions' });
      [['open', '待处理'], ['inProgress', '处理中'], ['answered', '已回复']].forEach(function (pair) {
        var b = el('button', { class: 'btn btn-sm' + (t.status === pair[0] ? ' btn-primary' : ''), type: 'button', text: pair[1] });
        b.addEventListener('click', function () {
          t.status = pair[0];
          t.updatedAt = nowIso();
          writeJson(K.tickets, state.tickets);
          renderTickets();
        });
        actions.appendChild(b);
      });

      var bReply = el('button', { class: 'btn btn-sm btn-ghost', type: 'button', text: '复制回复文本' });
      bReply.addEventListener('click', function () {
        var reply = ta.value.trim();
        if (!reply) {
          toast('先写回复内容', 'err');
          ta.focus();
          return;
        }
        var text = [
          '[CapyRecorder 回复]',
          '显示名称: ' + (t.displayName || '未提供'),
          '套餐: ' + (t.planName || '未提供'),
          '状态: ' + statusText(t.status),
          '回复内容:',
          reply,
          '---',
          '如果问题已解决，回一句「收到，已解决」即可；还有问题请把这段回复带上一起发回来。'
        ].join('\n');
        copyText(text).then(function (ok) { toast(ok ? '已复制回复文本，去微信发给用户' : '复制失败', ok ? 'ok' : 'err'); });
        var msg = { messageId: guidN(), role: 'admin', text: reply, createdAt: nowIso() };
        t.messages = (t.messages || []).concat([msg]);
        if (t.status === 'open') t.status = 'inProgress';
        t.updatedAt = nowIso();
        writeJson(K.tickets, state.tickets);
        renderTickets();
      });
      actions.appendChild(bReply);

      var bDel = el('button', { class: 'btn btn-sm btn-danger', type: 'button', text: '删除' });
      bDel.addEventListener('click', function () {
        if (!window.confirm('删除这条工单记录？只删本浏览器的记录。')) return;
        state.tickets = state.tickets.filter(function (x) { return x.ticketId !== t.ticketId; });
        writeJson(K.tickets, state.tickets);
        renderTickets();
        renderStats();
      });
      actions.appendChild(bDel);
      card.appendChild(actions);

      if (t.status === 'answered') {
        card.appendChild(el('p', { class: 'mute', style: 'font-size:12px;margin:8px 0 0', text: '已标记为已回复。注意：这是你本地的标记，用户端不会自动收到任何东西。' }));
      }

      host.appendChild(card);
    });
  }

  /* ============================================================ 3b. 授权视频 */

  var AUTH_REQUIRED = ['deviceCodeLast4', 'fileName', 'size', 'authorizedAt', 'sessionId'];

  function openDrawer() {
    $('auth-drawer').classList.remove('hidden');
    $('auth-err').textContent = '';
    $('auth-dropzone').focus();
  }

  function closeDrawer() {
    $('auth-drawer').classList.add('hidden');
  }

  function resetAuthVideo() {
    if (state.authVideo && state.authVideo.objectUrl) URL.revokeObjectURL(state.authVideo.objectUrl);
    state.authVideo = null;
    var v = $('auth-video');
    v.removeAttribute('src');
    v.load();
    $('auth-result').classList.add('hidden');
    $('auth-empty').classList.remove('hidden');
    $('auth-files').value = '';
    $('auth-err').textContent = '';
    $('auth-download').removeAttribute('href');
  }

  function playAuthPackage(files) {
    $('auth-err').textContent = '';
    var list = Array.prototype.slice.call(files || []);
    if (!list.length) return;

    var jsonFile = null;
    var videos = [];
    var unknown = [];
    list.forEach(function (f) {
      if (/\.json$/i.test(f.name) || f.type === 'application/json') jsonFile = f;
      else if (/^video\//.test(f.type) || /\.(avi|mp4|mkv|mov|wmv|webm|m4v)$/i.test(f.name)) videos.push(f);
      else unknown.push(f.name);
    });

    if (!jsonFile) {
      $('auth-err').textContent = '没有找到 auth.json。请把用户发来的 auth.json 和视频文件一起选中。';
      return;
    }

    var reader = new FileReader();
    reader.onload = function () {
      var meta;
      try {
        meta = JSON.parse(String(reader.result));
      } catch (e) {
        $('auth-err').textContent = 'auth.json 不是合法 JSON：' + e.message;
        return;
      }
      var missing = AUTH_REQUIRED.filter(function (k) {
        return meta[k] === undefined || meta[k] === null || meta[k] === '';
      });
      if (missing.length) {
        $('auth-err').textContent = 'auth.json 缺少字段：' + missing.join(', ') + '。这不是客户端生成的授权包，拒绝导入。';
        return;
      }
      if (!/^[0-9A-Fa-f]{4}$/.test(String(meta.deviceCodeLast4))) {
        $('auth-err').textContent = 'auth.json 的 deviceCodeLast4 不是 4 位十六进制，拒绝导入。';
        return;
      }
      if (!/^[0-9a-f]{32}$/.test(String(meta.sessionId))) {
        $('auth-err').textContent = 'auth.json 的 sessionId 不是 32 位小写十六进制（Guid "n" 格式），拒绝导入。';
        return;
      }
      if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$/.test(String(meta.authorizedAt))) {
        $('auth-err').textContent = 'auth.json 的 authorizedAt 必须是带 Z 的 UTC 时间（yyyy-MM-ddTHH:mm:ssZ）。';
        return;
      }

      var video = videos.filter(function (f) { return f.name === meta.fileName; })[0] || (videos.length === 1 ? videos[0] : null);
      if (!video) {
        $('auth-err').textContent = videos.length
          ? 'auth.json 记录的文件名是「' + meta.fileName + '」，但选中的视频都不是这个文件名。请选择与记录一致的那一个。'
          : '没有选中视频文件。请把 auth.json 和用户发来的视频一起选中。';
        return;
      }

      var warn = '';
      // 客户端容器是 AVI（MJPG 视频 + PCM 音频），Chromium/Edge 的 <video> 不解码该组合。
      // 诚实提示降级路径：下载后用系统播放器打开，授权元数据仍在本页可查（AC-23）。
      if (/\.avi$/i.test(video.name)) {
        warn = '此录像为 AVI（MJPG + PCM），浏览器通常无法直接解码；请点下方「下载此视频」用系统播放器打开。上方授权元数据仍可查看。';
      }
      if (Number(meta.size) !== video.size) {
        warn += (warn ? ' ' : '') + '注意：auth.json 记录的大小是 ' + meta.size + ' 字节，实际文件是 ' + video.size +
          ' 字节，两者不一致（可能被转存/压缩过，也可能不是同一个文件）。';
      }

      resetAuthVideo();
      var objectUrl = URL.createObjectURL(video);
      state.authVideo = { objectUrl: objectUrl, meta: meta, fileName: video.name, size: video.size };

      var v = $('auth-video');
      v.src = objectUrl;
      $('auth-empty').classList.add('hidden');
      $('auth-result').classList.remove('hidden');

      $('auth-meta-filename').textContent = meta.fileName;
      $('auth-meta-size').textContent = Number(meta.size).toLocaleString() + ' 字节（实际 ' + video.size.toLocaleString() + '）';
      $('auth-meta-last4').textContent = String(meta.deviceCodeLast4).toUpperCase();
      $('auth-meta-session').textContent = meta.sessionId;
      $('auth-meta-time').textContent = meta.authorizedAt;
      $('auth-meta-display').textContent = (meta.authorizedAt.slice(0, 10) + '-' + String(meta.deviceCodeLast4).toUpperCase());

      var dl = $('auth-download');
      dl.href = objectUrl;
      dl.setAttribute('download', video.name);

      if (warn) $('auth-err').textContent = warn;
      if (unknown.length) {
        $('auth-err').textContent += (warn ? ' ' : '') + '忽略了无法识别的文件：' + unknown.join(', ');
      }

      // 只记录元数据（视频本身不进 localStorage）
      var exists = state.authPacks.some(function (p) { return p.sessionId === meta.sessionId; });
      if (!exists) {
        state.authPacks.push({
          sessionId: meta.sessionId,
          deviceCodeLast4: String(meta.deviceCodeLast4).toUpperCase(),
          fileName: meta.fileName,
          size: Number(meta.size),
          authorizedAt: meta.authorizedAt,
          importedAt: nowIso(),
          actualSize: video.size
        });
        writeJson(K.authPacks, state.authPacks);
        renderStats();
      }
      toast('授权包校验通过，已载入视频', 'ok');
    };
    reader.onerror = function () {
      $('auth-err').textContent = '读取 auth.json 失败。';
    };
    reader.readAsText(jsonFile, 'utf-8');
  }

  /* ============================================================ 4. 安全设置 */

  function renderPat() {
    var hint = $('pat-hint');
    if (!hint) return;
    var pat = '';
    try { pat = localStorage.getItem(K.pat) || ''; } catch (e) { pat = ''; }
    hint.textContent = pat
      ? '当前：已保存（' + pat.slice(0, 6) + '…' + pat.slice(-4) + '，仅本浏览器）'
      : '当前：未保存';
    $('pat-input').value = '';
  }

  function onPwdSubmit(e) {
    e.preventDefault();
    $('pwd-err').textContent = '';
    var p1 = $('pwd-new').value;
    var p2 = $('pwd-new2').value;
    if (!p1 || p1.length < 8) {
      $('pwd-err').textContent = '新密码至少 8 位。';
      return;
    }
    if (p1 !== p2) {
      $('pwd-err').textContent = '两次输入不一致。';
      return;
    }
    if (p1 === 'Capybara') {
      $('pwd-err').textContent = '请换一个密码，别继续用默认的 Capybara。';
      return;
    }
    var salt = randHex(16);
    continuePwd(salt, p1);
  }

  function continuePwd(salt, p1) {
    CR.sha256Hex(salt + p1).then(function (digest) {
      var version = (state.password && state.password.version ? state.password.version : 1) + 1;
      var snippet = {
        admin: {
          passwordVersion: version,
          passwordAlgo: 'sha256-salt-prefix',
          passwordSalt: salt,
          passwordHash: digest,
          passwordHint: '由管理端「安全设置」生成，算法 sha256-salt-prefix = SHA-256(salt + 密码) 的大写 hex'
        }
      };
      var json = JSON.stringify(snippet, null, 2);
      $('pwd-output').textContent = json;
      $('pwd-output').classList.remove('hidden');
      $('pwd-copy-btn').classList.remove('hidden');

      if ($('pwd-apply').checked) {
        writeJson(K.password, {
          version: version, algo: 'sha256-salt-prefix', salt: salt, hash: digest,
          appliedAt: nowIso()
        });
        state.password = { version: version, algo: 'sha256-salt-prefix', salt: salt, hash: digest, source: 'local' };
        toast('已在本浏览器生效（其它浏览器仍需部署 site.json）', 'ok');
      } else {
        toast('已生成片段，请合并到 web/data/site.json 后重新部署', 'ok');
      }
      $('pwd-new').value = '';
      $('pwd-new2').value = '';
      $('pwd-apply').checked = false;
    }).catch(function () {
      $('pwd-err').textContent = '生成失败：浏览器缺少 WebCrypto，请通过 https 或本地服务器打开本页。';
    });
  }

  /* ============================================================ 5. 数据导入导出 */

  function collectBackup() {
    return {
      schemaVersion: 1,
      exportedAt: nowIso(),
      source: 'admin',
      plans: state.plans,
      orders: [],
      activations: state.activations,
      tickets: state.tickets,
      authPackages: state.authPacks,
      ui: readJson(K.ui, {}),
      settings: {
        passwordOverride: readJson(K.password, null),
        note: 'PAT 不导出（安全考虑）；本备份不含任何视频文件'
      }
    };
  }

  function renderStats() {
    var node = $('data-stats');
    if (!node) return;
    var bytes = 0;
    try {
      Object.keys(K).forEach(function (k) {
        var raw = localStorage.getItem(K[k]);
        if (raw) bytes += raw.length;
      });
    } catch (e) { bytes = 0; }
    var lines = [
      '台账（activations）: ' + state.activations.length + ' 条' + (state.activations.length > 2000 ? '  ⚠ 超过 2000 条，建议导出并清理' : ''),
      '工单（tickets）: ' + state.tickets.length + ' 条',
      '已导入授权包元数据: ' + state.authPacks.length + ' 条（视频本身不入库）',
      '套餐来源: ' + (readArray(K.plans).length ? 'localStorage 覆盖' : 'web/data/plans.json'),
      'localStorage 占用: ' + (bytes / 1024).toFixed(1) + ' KB（浏览器上限约 5 MB）'
    ];
    node.textContent = lines.join('\n');
  }

  function onExport() {
    var data = collectBackup();
    downloadBlob(JSON.stringify(data, null, 2), 'capyrecorder-admin-backup.json', 'application/json');
    toast('已导出 capyrecorder-admin-backup.json', 'ok');
  }

  function mergeById(existing, incoming, idField) {
    var map = {};
    existing.forEach(function (x) { map[x[idField]] = x; });
    var added = 0, kept = 0;
    incoming.forEach(function (x) {
      if (!x || !x[idField]) return;
      if (map[x[idField]]) { kept++; return; }
      map[x[idField]] = x;
      added++;
    });
    var out = existing.slice();
    Object.keys(map).forEach(function (key) {
      if (!existing.some(function (x) { return x[idField] === key; })) out.push(map[key]);
    });
    return { list: out, added: added, skipped: kept };
  }

  function onImportFile(file) {
    if (!file) return;
    var result = $('data-import-result');
    var reader = new FileReader();
    reader.onload = function () {
      var data;
      try {
        data = JSON.parse(String(reader.result));
      } catch (e) {
        result.textContent = '导入失败：不是合法 JSON（' + e.message + '）';
        return;
      }
      if (!data || typeof data !== 'object') {
        result.textContent = '导入失败：文件结构不是备份包。';
        return;
      }
      var lines = [];
      if (Array.isArray(data.activations)) {
        var r1 = mergeById(state.activations, data.activations, 'activationId');
        state.activations = r1.list;
        writeJson(K.activations, state.activations);
        lines.push('台账：新增 ' + r1.added + ' 条，已存在跳过 ' + r1.skipped + ' 条');
      }
      if (Array.isArray(data.tickets)) {
        var r2 = mergeById(state.tickets, data.tickets, 'ticketId');
        state.tickets = r2.list;
        writeJson(K.tickets, state.tickets);
        lines.push('工单：新增 ' + r2.added + ' 条，已存在跳过 ' + r2.skipped + ' 条');
      }
      if (Array.isArray(data.authPackages)) {
        var r3 = mergeById(state.authPacks, data.authPackages, 'sessionId');
        state.authPacks = r3.list;
        writeJson(K.authPacks, state.authPacks);
        lines.push('授权包元数据：新增 ' + r3.added + ' 条，已存在跳过 ' + r3.skipped + ' 条');
      }
      if (!lines.length) {
        lines.push('文件里没有可合并的数据（activations / tickets / authPackages 均为空）。');
      }
      lines.push('导入不会删除已有记录；也不会覆盖同主键的旧记录。');
      result.textContent = lines.join('\n') + '\n\n导入时间: ' + nowIso();
      renderLedger();
      renderTickets();
      renderStats();
      toast('导入完成', 'ok');
    };
    reader.onerror = function () { result.textContent = '读取文件失败。'; };
    reader.readAsText(file, 'utf-8');
  }

  /* ============================================================ 自检 */

  function runSelfTest() {
    var badge = $('algo-badge');
    badge.textContent = '算法自检 运行中…';
    badge.className = 'badge';

    CR.selfTest().then(function (r) {
      var backendText = r.backend === 'node' ? 'node:crypto' : (r.backend === 'subtle' ? 'WebCrypto' : '纯 JS 回退');
      badge.textContent = r.ok ? ('算法自检通过 · ' + backendText) : '算法自检失败';
      badge.className = 'badge ' + (r.ok ? 'badge-ok' : 'badge-danger');

      if (!r.ok) {
        // 契约要求：失败必须在顶部红色横幅显示具体差异，禁止静默通过
        var details = ['后端：' + backendText];
        details.push('密钥 SHA-256：' + (r.key.ok ? '一致' : ('期望 ' + r.key.expected + '，实际 ' + r.key.actual)));
        (r.vectors || []).forEach(function (v) {
          details.push((v.ok ? '✓ ' : '✗ ') + v.name + '：期望 ' + v.expected + '，实际 ' + v.actual + (v.ok ? '' : ('（' + v.diff + '）')));
        });
        (r.negatives || []).forEach(function (n) {
          details.push((n.ok ? '✓ ' : '✗ ') + n.name + '：实际 ' + n.actual);
        });
        (r.failures || []).forEach(function (f) { details.push('失败项：' + f); });
        showBanner('danger', '激活算法自检失败 —— 不要用这一页生成激活码', details, true);
        return;
      }

      if (r.backend === 'js') {
        showBanner('warn', '未检测到 WebCrypto，已回退到纯 JS 实现', [
          '当前以 file 协议打开（或浏览器不支持 crypto.subtle）。结果仍然经过 3 组向量校验，但建议按部署说明通过 Pages 或本地 http 服务打开。'
        ], false);
      } else {
        showBanner('ok', '算法自检通过：3 组向量逐字符一致 + N1–N6 负向用例通过', [
          '后端 ' + backendText + '；密钥 SHA-256 自检一致（' + String(CR.KEY_SHA256_HEX).slice(0, 16) + '…）。'
        ], false);
      }
    }).catch(function (err) {
      badge.textContent = '算法自检异常';
      badge.className = 'badge badge-danger';
      showBanner('danger', '激活算法自检异常 —— 不要用这一页生成激活码', [
        String(err && err.message ? err.message : err)
      ], true);
    });
  }

  /* ============================================================ 初始化 */

  function bindEvents() {
    $('login-form').addEventListener('submit', onLogin);
    $('logout-btn').addEventListener('click', function () {
      endSession();
      showGate('已退出。');
    });

    document.querySelectorAll('.tabbar button').forEach(function (btn) {
      btn.addEventListener('click', function () {
        switchTab(btn.getAttribute('data-tab'));
      });
    });

    // 生成
    $('gen-device').addEventListener('input', function () {
      state.baseTouched = false; // 换设备后重新按续费规则推荐基准日
      refreshGenHints();
    });
    $('gen-device').addEventListener('blur', function () {
      var hex = currentGenDevice();
      if (hex && CR.formatDeviceCode) this.value = CR.formatDeviceCode(hex);
    });
    $('gen-plan').addEventListener('change', onPlanChange);
    $('gen-date').addEventListener('change', function () {
      state.baseTouched = true; // 管理员手动改过基准日，不再自动推荐
      refreshGenHints();
    });
    $('gen-form').addEventListener('submit', onGenerate);
    $('gen-copy-btn').addEventListener('click', function () {
      if (!state.lastCode) return;
      copyText(state.lastCode.record.activationCode).then(function (ok) {
        toast(ok ? '已复制激活码' : '复制失败', ok ? 'ok' : 'err');
      });
    });
    $('gen-copy-full-btn').addEventListener('click', function () {
      if (!state.lastCode) return;
      copyText($('gen-detail').textContent).then(function (ok) {
        toast(ok ? '已复制完整说明' : '复制失败', ok ? 'ok' : 'err');
      });
    });

    // 台账
    $('ledger-filter-plan').addEventListener('change', renderLedger);
    $('ledger-filter-status').addEventListener('change', renderLedger);
    $('ledger-filter-text').addEventListener('input', renderLedger);
    $('ledger-export-btn').addEventListener('click', exportCsv);

    // 工单
    $('ticket-parse-btn').addEventListener('click', onTicketParse);
    $('ticket-clear-input').addEventListener('click', function () { $('ticket-paste').value = ''; });

    // 授权视频
    $('open-auth-video').addEventListener('click', openDrawer);
    $('close-auth-drawer').addEventListener('click', closeDrawer);
    $('auth-drawer').addEventListener('click', function (e) {
      if (e.target === $('auth-drawer')) closeDrawer();
    });
    document.addEventListener('keydown', function (e) {
      if (e.key === 'Escape' && !$('auth-drawer').classList.contains('hidden')) closeDrawer();
    });
    $('auth-dropzone').addEventListener('click', function () { $('auth-files').click(); });
    $('auth-dropzone').addEventListener('keydown', function (e) {
      if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); $('auth-files').click(); }
    });
    $('auth-files').addEventListener('change', function () { playAuthPackage(this.files); });
    $('auth-video').addEventListener('error', function () {
      $('auth-err').textContent = '浏览器无法解码该视频（AVI / MJPG + PCM 不在浏览器支持列表内）。请用「下载此视频」交给系统播放器打开；授权元数据不受影响。';
    });
    $('auth-reset-btn').addEventListener('click', resetAuthVideo);

    // 安全
    $('pwd-form').addEventListener('submit', onPwdSubmit);
    $('pwd-copy-btn').addEventListener('click', function () {
      copyText($('pwd-output').textContent).then(function (ok) {
        toast(ok ? '已复制 password.json 片段' : '复制失败', ok ? 'ok' : 'err');
      });
    });
    $('pat-save-btn').addEventListener('click', function () {
      var v = String($('pat-input').value || '').trim();
      if (!v) { toast('先填入 PAT', 'err'); return; }
      try { localStorage.setItem(K.pat, v); } catch (e) { toast('保存失败：存储不可用', 'err'); return; }
      renderPat();
      toast('已保存到本浏览器（不会同步、不会自动使用）', 'ok');
    });
    $('pat-clear-btn').addEventListener('click', function () {
      try { localStorage.removeItem(K.pat); } catch (e) { /* noop */ }
      renderPat();
      toast('已清除本浏览器里的 PAT', 'ok');
    });
    $('session-clear-btn').addEventListener('click', function () {
      endSession();
      showGate('会话已结束，请重新输入密码。');
    });

    // 数据
    $('data-export-btn').addEventListener('click', onExport);
    $('data-import-file').addEventListener('change', function () {
      onImportFile(this.files && this.files[0]);
      this.value = '';
    });
  }

  function init() {
    bindEvents();
    $('gen-date').value = todayIso();

    if (!CR.createActivation || !CR.selfTest) {
      showBanner('danger', 'assets/activation.js 没有加载成功 —— 本页不能生成激活码', [
        '请检查文件是否存在、路径是否为相对路径 assets/activation.js，并刷新页面。'
      ], true);
      return;
    }

    Promise.all([loadSite(), loadPlans()]).then(function (res) {
      var site = res[0];
      var plansJson = res[1];
      state.site = site || null;
      state.password = resolvePassword(site);
      if (plansJson && Array.isArray(plansJson.plans)) state.plans = plansJson.plans;

      if (!site) {
        showBanner('warn', '没有读到 data/site.json，正在使用内置默认配置', [
          '如果你是用 file 协议双击打开本页，浏览器会禁止读取本地 json。请通过 GitHub Pages 或本地 http 服务器访问。'
        ], true);
      } else if (state.password.source === 'builtin') {
        showBanner('warn', 'site.json 里没有密码字段，使用内置默认密码', ['请在 web/data/site.json 的 admin 节点配置 passwordSalt / passwordHash。'], false);
      } else if (state.password.source === 'local') {
        showBanner('warn', '当前使用本浏览器内改过的密码', ['它不是仓库里的 site.json；换浏览器后需要输入 site.json 里的密码。'], false);
      }

      runSelfTest();
      loadAll();
      var plansOverride = readArray(K.plans);
      if (plansOverride.length) state.plans = plansOverride;
      renderAll();

      var ui = readJson(K.ui, {}) || {};
      switchTab(ui.tab && $('panel-' + ui.tab) ? ui.tab : 'generate');

      if (getSession()) showApp();
      else showGate();

      setInterval(function () {
        if (state.authed && !updateSessionBadge()) {
          showGate('会话已过期（8 小时），请重新输入密码。');
        }
      }, 60000);
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
