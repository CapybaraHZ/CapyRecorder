/*!
 * CapyRecorder 用户侧页面逻辑（index.html）
 * 只做本地事：读 data/*.json、拼订购信息、复制到剪贴板。
 * 不联网提交任何表单（页面没有后端）。localStorage 仅记录最近一次设备码。
 */
(function () {
  'use strict';

  var CR = window.CapyActivation || {};
  var LS_DEVICE = 'crfp.v1.device';
  var state = {
    site: null,
    plans: [],
    planId: 2,
    order: null,
    deviceFromUrl: false
  };

  /* ------------------------------------------------------------ 小工具 */

  function $(id) { return document.getElementById(id); }

  function toast(text, kind) {
    var host = $('toast-host');
    if (!host) return;
    var el = document.createElement('div');
    el.className = 'toast' + (kind ? ' ' + kind : '');
    el.textContent = text;
    host.appendChild(el);
    setTimeout(function () {
      if (el.parentNode) el.parentNode.removeChild(el);
    }, 3200);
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

  function pad2(n) { return ('0' + n).slice(-2); }

  // 订单号与显示名称里的日期一律用 UTC：管理端台账也按 UTC 生成显示名称，
  // 两边必须得到同一个字符串，否则客服对不上账（契约里时间统一 UTC）。
  function utcDateStamp(d) {
    return d.getUTCFullYear() + pad2(d.getUTCMonth() + 1) + pad2(d.getUTCDate());
  }

  function utcIsoDate(d) {
    return d.getUTCFullYear() + '-' + pad2(d.getUTCMonth() + 1) + '-' + pad2(d.getUTCDate());
  }

  function utcIso(d) {
    return d.toISOString().replace(/\.\d{3}Z$/, 'Z');
  }

  function randChars(n) {
    var alphabet = CR.ALPHABET || '0123456789ABCDEFGHJKMNPQRSTVWXYZ';
    var out = '';
    var buf = new Uint8Array(n);
    if (window.crypto && window.crypto.getRandomValues) {
      window.crypto.getRandomValues(buf);
    } else {
      for (var i = 0; i < n; i++) buf[i] = Math.floor(Math.random() * 256);
    }
    for (var j = 0; j < n; j++) out += alphabet.charAt(buf[j] % alphabet.length);
    return out;
  }

  function setErr(id, msg) {
    var el = $(id);
    if (el) el.textContent = msg || '';
  }

  function fenToYuan(fen) {
    return (fen / 100).toFixed(2);
  }

  function yuanToFen(text) {
    var s = String(text || '').trim().replace(/[¥￥\s]/g, '');
    if (!/^\d+(\.\d{1,2})?$/.test(s)) return null;
    var parts = s.split('.');
    var yuan = parseInt(parts[0], 10);
    var cents = parts[1] ? parseInt((parts[1] + '00').slice(0, 2), 10) : 0;
    return yuan * 100 + cents;
  }

  /* --------------------------------------------------------------- 数据 */

  function fetchJson(url) {
    if (typeof fetch !== 'function') return Promise.resolve(null);
    return fetch(url, { cache: 'no-cache' })
      .then(function (r) { return r.ok ? r.json() : null; })
      .catch(function () { return null; });
  }

  function loadData() {
    return Promise.all([fetchJson('data/site.json'), fetchJson('data/plans.json')])
      .then(function (res) {
        state.site = res[0];
        if (res[1] && Array.isArray(res[1].plans)) state.plans = res[1].plans;
        applySite();
        applyPlans();
      });
  }

  function applySite() {
    var site = state.site;
    if (!site) return;

    // 兼容两套字段：顶层 supportWechat/supportEmail（site.json 约定）与旧 contact 对象
    var wechat = site.supportWechat || (site.contact && site.contact.wechat);
    var email = site.supportEmail || (site.contact && site.contact.email);
    var hours = site.supportHours || (site.contact && site.contact.hours);
    if (wechat) $('contact-wechat').textContent = wechat;
    else $('contact-wechat').textContent = '未配置（见 data/site.json）';
    if (email) $('contact-email').textContent = email;
    else $('contact-email').textContent = '未配置（见 data/site.json）';

    if (hours) {
      $('contact-hours').innerHTML = '<strong>服务时间：</strong><span class="mute"></span>';
      $('contact-hours').querySelector('span').textContent = hours;
    }

    var ann = site.announcement;
    if (ann && ann.text) {
      $('announce-text').textContent = ann.text;
      var box = $('announce-box');
      box.className = 'callout ' + (ann.level === 'danger' ? 'callout-danger' : 'callout-warn');
    }
    if (site.product && site.product.name) {
      document.title = site.product.name + ' ' + (site.product.nameZh || '') + ' · 购买与激活';
    }
  }

  function applyPlans() {
    if (!state.plans.length) return;
    state.plans.forEach(function (p) {
      var card = $('plan-' + p.planId);
      if (card) {
        var nameEl = card.querySelector('.plan-name');
        var priceEl = card.querySelector('.plan-price');
        if (nameEl) nameEl.textContent = p.name;
        if (priceEl) {
          priceEl.innerHTML = '<span class="price-num"></span><span class="unit"></span>';
          priceEl.querySelector('.price-num').textContent = String(Math.round(p.priceFen / 100));
          priceEl.querySelector('.unit').textContent = '元 / ' + durationLabel(p);
        }
      }
      var opt = $('order-plan').querySelector('option[value="' + p.planId + '"]');
      if (opt) {
        opt.textContent = p.name + '（' + fenToYuan(p.priceFen) + ' 元 / ' + durationLabel(p) + '）';
      }
    });
  }

  /** 套餐时长文案：65535 天 = 永久 */
  function durationLabel(plan) {
    if (Number(plan.durationDays) === 65535) return '永久';
    if (Number(plan.durationDays) === 30) return '一个月';
    return plan.durationDays + ' 天';
  }

  /** 永久判定只认 durationDays=65535（plans.json 不再有 isPerpetual 字段） */
  function isPerpetual(plan) {
    return !!plan && Number(plan.durationDays) === 65535;
  }

  function planById(id) {
    for (var i = 0; i < state.plans.length; i++) {
      if (Number(state.plans[i].planId) === Number(id)) return state.plans[i];
    }
    // plans.json 未加载成功时的内置兜底（字段与 web/data/plans.json 同构）
    var fallback = {
      1: { planId: 1, code: 'monthly', name: '月度版', priceFen: 1000, currency: 'CNY', durationDays: 30, active: true },
      2: { planId: 2, code: 'lifetime', name: '永久版', priceFen: 2500, currency: 'CNY', durationDays: 65535, active: true }
    };
    return fallback[id] || fallback[2];
  }

  /* --------------------------------------------------------- 套餐选择 */

  function selectPlan(planId, opts) {
    opts = opts || {};
    state.planId = planId;
    $('order-plan').value = String(planId);
    ['1', '2'].forEach(function (id) {
      var card = $('plan-' + id);
      if (!card) return;
      var on = String(id) === String(planId);
      card.classList.toggle('is-selected', on);
      card.setAttribute('aria-pressed', on ? 'true' : 'false');
    });
    var p = planById(planId);
    if (!opts.keepAmount) {
      $('amount-input').value = fenToYuan(p.priceFen);
    }
  }

  /* --------------------------------------------------------- URL 参数 */

  function readUrlParams() {
    var out = { path: '', device: null, payload: null };
    var raw = String(location.hash || '').replace(/^#/, '');
    var hashPath = raw;
    var hashQuery = '';
    var qi = raw.indexOf('?');
    if (qi >= 0) {
      hashPath = raw.slice(0, qi);
      hashQuery = raw.slice(qi + 1);
    }
    out.path = hashPath.replace(/^\//, '');

    var search = String(location.search || '').replace(/^\?/, '');
    var params = {};
    [hashQuery, search].forEach(function (q) {
      if (!q) return;
      q.split('&').forEach(function (pair) {
        if (!pair) return;
        var idx = pair.indexOf('=');
        var k = idx >= 0 ? pair.slice(0, idx) : pair;
        var v = idx >= 0 ? pair.slice(idx + 1) : '';
        params[decodeURIComponent(k)] = decodeURIComponent(v.replace(/\+/g, ' '));
      });
    });

    if (params.device) out.device = params.device;
    if (params.p) out.payload = decodePayload(params.p);
    return out;
  }

  function base64UrlDecode(str) {
    var s = String(str || '').replace(/-/g, '+').replace(/_/g, '/');
    while (s.length % 4 !== 0) s += '=';
    try {
      var bin = atob(s);
      var bytes = new Uint8Array(bin.length);
      for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
      return JSON.parse(new TextDecoder('utf-8').decode(bytes));
    } catch (e) {
      return null;
    }
  }

  function decodePayload(p) {
    var obj = base64UrlDecode(p);
    if (!obj || obj.v !== 1 || typeof obj.t !== 'string') return null;
    return obj;
  }

  function applyUrlState(instant) {
    var u = readUrlParams();
    var device = u.device;
    var planId = null;

    if (u.payload && u.payload.t === 'activate') {
      if (u.payload.device) device = u.payload.device;
      if (u.payload.plan) planId = Number(u.payload.plan);
    }

    if (device) {
      var hex = CR.normalizeDeviceCode ? CR.normalizeDeviceCode(device) : null;
      var shown = hex && CR.formatDeviceCode ? CR.formatDeviceCode(hex) : String(device);
      $('device-input').value = shown;
      state.deviceFromUrl = true;
      setErr('device-err', '');
      $('device-hint').textContent = '已从链接自动填入设备码，请核对是否与客户端「激活」页显示的一致。';
      if (planId) selectPlan(planId);
      try { localStorage.setItem(LS_DEVICE, shown); } catch (e) { /* 隐私模式下不可写 */ }
    } else {
      var saved = null;
      try { saved = localStorage.getItem(LS_DEVICE); } catch (e) { saved = null; }
      if (saved) {
        $('device-input').value = saved;
        $('device-hint').textContent = '已填入上次在本浏览器填过的设备码；如果换机请改成新的。';
      }
    }

    if (planId && !device) selectPlan(planId);

    if (u.path) {
      var target = $(u.path);
      // 首次加载直接用瞬时跳转：深链打开时不该先滚一段动画
      if (target) target.scrollIntoView({ behavior: instant ? 'auto' : 'smooth', block: 'start' });
    }
  }

  /* --------------------------------------------------------- 订购信息 */

  function buildOrderText(order) {
    var p = planById(order.planId);
    var lines = [];
    lines.push('[CapyRecorder 订购信息]');
    lines.push('显示名称: ' + order.displayName);
    lines.push('完整设备码: ' + order.deviceCode);
    lines.push('套餐: ' + p.name + (isPerpetual(p) ? '' : '（' + p.durationDays + ' 天）'));
    lines.push('实付金额: ' + fenToYuan(order.priceFen) + ' 元');
    lines.push('微信支付单号: ' + order.payRef);
    lines.push('订单号: ' + order.orderId);
    lines.push('下单时间: ' + order.createdAt);
    if (order.note) lines.push('备注: ' + order.note);
    if (order.amountMismatch) {
      lines.push('提示: 实付金额与套餐标价（' + fenToYuan(p.priceFen) + ' 元）不一致，请一并说明。');
    }
    lines.push('---');
    lines.push('复制后发给客服微信，管理员核对到账后回传激活码。');
    return lines.join('\n');
  }

  function validateForm() {
    var ok = true;
    var deviceHex = CR.normalizeDeviceCode ? CR.normalizeDeviceCode($('device-input').value) : null;
    if (!deviceHex) {
      setErr('device-err', '设备码必须是 16 位十六进制（可带连字符或空格），例如 B4BE-45EB-CDFD-86DB。');
      ok = false;
    } else {
      setErr('device-err', '');
    }

    var fen = yuanToFen($('amount-input').value);
    if (fen === null) {
      setErr('amount-err', '请填数字金额，最多两位小数，例如 10 或 25.00。');
      ok = false;
    } else if (fen <= 0) {
      setErr('amount-err', '金额必须大于 0。');
      ok = false;
    } else if (fen > 100000) {
      setErr('amount-err', '金额看起来不对（超过 1000 元），请核对。');
      ok = false;
    } else {
      setErr('amount-err', '');
    }

    var payRef = String($('payref-input').value || '').replace(/\s/g, '');
    if (!payRef) {
      setErr('payref-err', '微信支付单号必填：没有单号无法核对到账。');
      ok = false;
    } else if (!/^[0-9A-Za-z]{6,64}$/.test(payRef)) {
      setErr('payref-err', '单号只应包含数字或字母，长度 6–64 位，请从微信账单里复制。');
      ok = false;
    } else {
      setErr('payref-err', '');
    }

    if (!ok) return null;
    return { deviceHex: deviceHex, fen: fen, payRef: payRef };
  }

  function onSubmit(e) {
    e.preventDefault();
    setErr('form-err', '');
    var v = validateForm();
    if (!v) {
      setErr('form-err', '有必填项未通过校验，请按提示修正后再生成。');
      toast('请先补全必填项', 'err');
      return;
    }

    var plan = planById(state.planId);
    var now = new Date();
    var order = {
      orderId: 'CR-' + utcDateStamp(now) + '-' + randChars(4),
      planId: plan.planId,
      priceFen: v.fen,
      payRef: v.payRef,
      deviceCode: CR.formatDeviceCode ? CR.formatDeviceCode(v.deviceHex) : v.deviceHex,
      displayName: utcIsoDate(now) + '-' + v.deviceHex.slice(-4),
      createdAt: utcIso(now),
      note: String($('note-input').value || '').trim(),
      amountMismatch: v.fen !== plan.priceFen
    };

    state.order = order;
    var text = buildOrderText(order);
    $('order-output').textContent = text;
    $('copy-order-btn').disabled = false;
    $('order-state-badge').textContent = '已生成';
    $('order-state-badge').className = 'badge badge-gold';

    try { localStorage.setItem(LS_DEVICE, order.deviceCode); } catch (err) { /* noop */ }

    // 生成即复制（浏览器可能因权限拒绝，因此仍保留独立复制按钮）
    copyText(text).then(function (okCopy) {
      toast(okCopy ? '订购信息已复制，去微信发给客服' : '已生成，请点「复制订购信息」', okCopy ? 'ok' : '');
    });
  }

  function onCopyOrder() {
    if (!state.order) return;
    copyText($('order-output').textContent).then(function (okCopy) {
      toast(okCopy ? '已复制，去微信发给客服' : '复制失败，请手动选中文本复制', okCopy ? 'ok' : 'err');
    });
  }

  function bindCopyButtons() {
    var btns = document.querySelectorAll('[data-copy-target]');
    for (var i = 0; i < btns.length; i++) {
      btns[i].addEventListener('click', function () {
        var target = $(this.getAttribute('data-copy-target'));
        var text = target ? target.textContent.trim() : '';
        if (!text || text === '加载中…') {
          toast('还没有可复制的内容', 'err');
          return;
        }
        copyText(text).then(function (okCopy) {
          toast(okCopy ? '已复制：' + text : '复制失败，请手动选中复制', okCopy ? 'ok' : 'err');
        });
      });
    }
  }

  /* ------------------------------------------------------------- 初始化 */

  function init() {
    bindCopyButtons();

    ['plan-1', 'plan-2'].forEach(function (id) {
      var card = $(id);
      if (!card) return;
      card.addEventListener('click', function () {
        selectPlan(Number(card.getAttribute('data-plan-id')));
      });
      card.addEventListener('keydown', function (ev) {
        if (ev.key === 'Enter' || ev.key === ' ') {
          ev.preventDefault();
          selectPlan(Number(card.getAttribute('data-plan-id')));
        }
      });
    });

    $('order-plan').addEventListener('change', function () {
      selectPlan(Number(this.value));
    });

    $('order-form').addEventListener('submit', onSubmit);
    $('copy-order-btn').addEventListener('click', onCopyOrder);
    $('reset-order-btn').addEventListener('click', function () {
      state.order = null;
      $('order-output').textContent = '尚未生成。填写左侧表单后点击「生成订单号并复制订购信息」。';
      $('copy-order-btn').disabled = true;
      $('order-state-badge').textContent = '未生成';
      $('order-state-badge').className = 'badge';
      $('payref-input').value = '';
      $('note-input').value = '';
      selectPlan(state.planId);
      setErr('form-err', '');
    });

    selectPlan(2, { keepAmount: true });
    $('amount-input').value = fenToYuan(planById(2).priceFen);

    loadData().then(function () {
      applyUrlState(true);
      if (!state.plans.length) {
        // data/*.json 读不到（例如 file:// 直接双击打开）时仍可用，用内置套餐兜底
        selectPlan(state.planId, { keepAmount: true });
      }
    }).catch(function () {
      applyUrlState(true);
    });

    window.addEventListener('hashchange', function () {
      applyUrlState();
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
