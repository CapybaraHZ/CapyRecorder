/*!
 * CapyRecorder 激活算法 — 双环境实现（浏览器 / Node）
 * 唯一事实来源：contracts/activation.md v1
 *
 * 后端选择顺序（可显式指定 opts.backend）：
 *   1) "node"    Node 内建 node:crypto（同步 HMAC，最快）
 *   2) "subtle"  浏览器 WebCrypto（仅 https / localhost 可用）
 *   3) "js"      纯 JS 实现（无任何依赖，file:// 也能跑；性能较低但结果一致）
 *
 * 导出：createActivation / verifyActivation / selfTest / 若干工具函数
 * 生成与校验函数都是 async（WebCrypto 是异步 API），Node 侧同样返回 Promise。
 */
(function (root, factory) {
  'use strict';
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.CapyActivation = factory();
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  /* ---------------------------------------------------------------- 常量 */

  // 字母表：Crockford Base32，无 I / L / O / U，顺序必须与契约一致
  var ALPHABET = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';
  var KEY_TEXT = 'CapyRecorder-Activation-Key-v1-DoNotShip'; // 40 字节
  var KEY_SHA256_HEX = 'B679E79D8097E8280A32DA4C233DD407B1A7F96C5AA2B88E6E409B9B90CEE9DD';
  var PAYLOAD_VERSION = 1;
  var PERPETUAL_DAYS = 0xFFFF;
  var MAX_EXPIRY_DAYS = 0xFFFE; // 2000-01-01 + 65534 = 2179-05-10
  var HEX16 = /^[0-9A-F]{16}$/;

  /* ------------------------------------------------------- 环境与后端选择 */

  function isNode() {
    return typeof process !== 'undefined' && process.versions && !!process.versions.node;
  }

  function getNodeCrypto() {
    if (!isNode()) return null;
    try {
      // 在 CJS 里 require 可用；在浏览器里 typeof require === 'undefined'
      if (typeof require === 'function') return require('node:crypto');
    } catch (e) {
      /* ignore */
    }
    return null;
  }

  function hasSubtle() {
    return typeof crypto !== 'undefined' && crypto && crypto.subtle &&
      typeof crypto.subtle.sign === 'function';
  }

  function pickBackend(preferred) {
    if (preferred === 'js') return 'js';
    if (preferred === 'node') {
      if (getNodeCrypto()) return 'node';
      throw new Error('backend "node" 不可用（当前不是 Node 环境）');
    }
    if (preferred === 'subtle') {
      if (hasSubtle()) return 'subtle';
      throw new Error('backend "subtle" 不可用（需 https 或 localhost 提供的 WebCrypto）');
    }
    if (getNodeCrypto()) return 'node';
    if (hasSubtle()) return 'subtle';
    return 'js';
  }

  /* ------------------------------------------------------------ 纯 JS SHA256 */

  var K256 = [
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2
  ];

  function rotr(x, n) {
    return ((x >>> n) | (x << (32 - n))) >>> 0;
  }

  function sha256Bytes(bytes) {
    var len = bytes.length;
    var bitLen = len * 8;
    var padLen = (((len + 9) + 63) >> 6) << 6;
    var buf = new Uint8Array(padLen);
    buf.set(bytes);
    buf[len] = 0x80;
    var dv = new DataView(buf.buffer);
    dv.setUint32(padLen - 8, Math.floor(bitLen / 0x100000000));
    dv.setUint32(padLen - 4, bitLen >>> 0);

    var H = [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
             0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19];
    var w = new Uint32Array(64);

    for (var off = 0; off < padLen; off += 64) {
      for (var i = 0; i < 16; i++) w[i] = dv.getUint32(off + i * 4);
      for (var j = 16; j < 64; j++) {
        var x = w[j - 15], y = w[j - 2];
        var s0 = (rotr(x, 7) ^ rotr(x, 18) ^ (x >>> 3)) >>> 0;
        var s1 = (rotr(y, 17) ^ rotr(y, 19) ^ (y >>> 10)) >>> 0;
        w[j] = (w[j - 16] + s0 + w[j - 7] + s1) >>> 0;
      }
      var a = H[0], b = H[1], c = H[2], d = H[3], e = H[4], f = H[5], g = H[6], h = H[7];
      for (var k = 0; k < 64; k++) {
        var S1 = (rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25)) >>> 0;
        var ch = ((e & f) ^ (~e & g)) >>> 0;
        var t1 = (h + S1 + ch + K256[k] + w[k]) >>> 0;
        var S0 = (rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22)) >>> 0;
        var maj = ((a & b) ^ (a & c) ^ (b & c)) >>> 0;
        var t2 = (S0 + maj) >>> 0;
        h = g; g = f; f = e; e = (d + t1) >>> 0;
        d = c; c = b; b = a; a = (t1 + t2) >>> 0;
      }
      H[0] = (H[0] + a) >>> 0; H[1] = (H[1] + b) >>> 0;
      H[2] = (H[2] + c) >>> 0; H[3] = (H[3] + d) >>> 0;
      H[4] = (H[4] + e) >>> 0; H[5] = (H[5] + f) >>> 0;
      H[6] = (H[6] + g) >>> 0; H[7] = (H[7] + h) >>> 0;
    }

    var out = new Uint8Array(32);
    var odv = new DataView(out.buffer);
    for (var n = 0; n < 8; n++) odv.setUint32(n * 4, H[n]);
    return out;
  }

  function concatBytes(a, b) {
    var out = new Uint8Array(a.length + b.length);
    out.set(a, 0);
    out.set(b, a.length);
    return out;
  }

  function jsHmacSha256(keyBytes, dataBytes) {
    var block = new Uint8Array(64);
    var k = keyBytes.length > 64 ? sha256Bytes(keyBytes) : keyBytes;
    block.set(k);
    var ipad = new Uint8Array(64);
    var opad = new Uint8Array(64);
    for (var i = 0; i < 64; i++) {
      ipad[i] = block[i] ^ 0x36;
      opad[i] = block[i] ^ 0x5c;
    }
    var inner = sha256Bytes(concatBytes(ipad, dataBytes));
    return sha256Bytes(concatBytes(opad, inner));
  }

  /* ------------------------------------------------------ 摘要 / HMAC 适配层 */

  var subtleKeyCache = null;

  function utf8(str) {
    if (typeof TextEncoder !== 'undefined') return new TextEncoder().encode(str);
    var buf = Buffer.from(str, 'utf8');
    return new Uint8Array(buf.buffer, buf.byteOffset, buf.byteLength);
  }

  function utf8Decode(bytes) {
    if (typeof TextDecoder !== 'undefined') return new TextDecoder('utf-8').decode(bytes);
    return Buffer.from(bytes).toString('utf8');
  }

  function toHex(bytes) {
    var s = '';
    for (var i = 0; i < bytes.length; i++) s += ('0' + bytes[i].toString(16)).slice(-2);
    return s.toUpperCase();
  }

  function sha256Hex(text, backend) {
    var bk = pickBackend(backend);
    var data = utf8(text);
    if (bk === 'node') {
      var nc = getNodeCrypto();
      return Promise.resolve(nc.createHash('sha256').update(Buffer.from(data)).digest('hex').toUpperCase());
    }
    if (bk === 'subtle') {
      return crypto.subtle.digest('SHA-256', data).then(function (d) { return toHex(new Uint8Array(d)); });
    }
    return Promise.resolve(toHex(sha256Bytes(data)));
  }

  function hmacSha256(keyBytes, dataBytes, backend) {
    var bk = pickBackend(backend);
    if (bk === 'node') {
      var nc = getNodeCrypto();
      var mac = nc.createHmac('sha256', Buffer.from(keyBytes)).update(Buffer.from(dataBytes)).digest();
      return Promise.resolve(new Uint8Array(mac.buffer, mac.byteOffset, mac.byteLength));
    }
    if (bk === 'subtle') {
      if (!subtleKeyCache) {
        subtleKeyCache = crypto.subtle.importKey(
          'raw', keyBytes, { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']
        );
      }
      return subtleKeyCache.then(function (h) {
        return crypto.subtle.sign('HMAC', h, dataBytes).then(function (sig) {
          return new Uint8Array(sig);
        });
      });
    }
    return Promise.resolve(jsHmacSha256(keyBytes, dataBytes));
  }

  /* ---------------------------------------------------------------- 日期 */

  function utcDayNumber(y, m, d) {
    return Math.floor(Date.UTC(y, m - 1, d) / 86400000);
  }

  var EPOCH_DAY = utcDayNumber(2000, 1, 1); // 10957

  /** "yyyy-MM-dd" → 自 2000-01-01 起的天数（UTC，纯整数运算，不用本地时区） */
  function isoToDays(iso) {
    var m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(iso || '').trim());
    if (!m) return null;
    var y = parseInt(m[1], 10), mo = parseInt(m[2], 10), d = parseInt(m[3], 10);
    if (mo < 1 || mo > 12 || d < 1 || d > 31) return null;
    var check = new Date(Date.UTC(y, mo - 1, d));
    if (check.getUTCFullYear() !== y || check.getUTCMonth() !== mo - 1 || check.getUTCDate() !== d) {
      return null;
    }
    return utcDayNumber(y, mo, d) - EPOCH_DAY;
  }

  /** 自 2000-01-01 起的天数 → "yyyy-MM-dd" */
  function daysToIso(days) {
    var t = (EPOCH_DAY + days) * 86400000;
    var dt = new Date(t);
    function p2(n) { return ('0' + n).slice(-2); }
    return dt.getUTCFullYear() + '-' + p2(dt.getUTCMonth() + 1) + '-' + p2(dt.getUTCDate());
  }

  /** 今天（UTC）的 "yyyy-MM-dd" */
  function todayIsoUtc() {
    return daysToIso(Math.floor(Date.now() / 86400000) - EPOCH_DAY);
  }

  /** 在 "yyyy-MM-dd" 基础上加 n 天 */
  function addDays(iso, n) {
    var d = isoToDays(iso);
    if (d === null) return null;
    return daysToIso(d + n);
  }

  /* ------------------------------------------------------------ 设备码工具 */

  /** 归一化：大写 → 去除非字母数字 → 必须 16 位且全 0-9A-F；失败返回 null */
  function normalizeDeviceCode(input) {
    var s = String(input == null ? '' : input).toUpperCase().replace(/[^0-9A-Z]/g, '');
    if (!HEX16.test(s)) return null;
    return s;
  }

  /** 内部 16 字符 → 展示格式 XXXX-XXXX-XXXX-XXXX */
  function formatDeviceCode(hex16) {
    var s = normalizeDeviceCode(hex16);
    if (!s) return null;
    return s.slice(0, 4) + '-' + s.slice(4, 8) + '-' + s.slice(8, 12) + '-' + s.slice(12, 16);
  }

  /** 设备码 → 4 字节标签（uint32） */
  function parseDeviceTag(input) {
    var s = normalizeDeviceCode(input);
    if (!s) return null;
    return parseInt(s.slice(0, 8), 16) >>> 0;
  }

  /**
   * 下一个期次 seq：同设备 + 同套餐的已有记录里 max(seq)+1（无记录 → 0，封顶 255）。
   * 生成激活码与写台账必须用同一个返回���，否则台账无法复现用户手里的码。
   * @param {Array} records 形如 [{ deviceCode, planId, seq }]
   */
  function nextSeqFor(records, deviceCode, planId) {
    var hex = normalizeDeviceCode(deviceCode);
    if (!hex) return 0;
    var max = -1;
    (records || []).forEach(function (r) {
      if (!r) return;
      var rh = normalizeDeviceCode(r.deviceCode || r.device);
      if (rh !== hex) return;
      if (Number(r.planId) !== Number(planId)) return;
      var s = Number(r.seq);
      if (isFinite(s)) max = Math.max(max, s);
    });
    var next = max + 1;
    if (next < 0) next = 0;
    if (next > 255) next = 255;
    return next;
  }

  /** 套餐是否永久：只认 durationDays === 65535（plans.json 不再有 isPerpetual 字段） */
  function isPerpetualPlan(plan) {
    return !!plan && Number(plan.durationDays) === PERPETUAL_DAYS;
  }

  /* --------------------------------------------------- 激活码归一化与编解码 */

  /** 契约 §3.1：大写 → O→0 / I→1 / L→1 → 删除字母表外字符 */
  function normalizeActivationCode(input) {
    var s = String(input == null ? '' : input).toUpperCase();
    s = s.replace(/O/g, '0').replace(/I/g, '1').replace(/L/g, '1');
    var out = '';
    for (var i = 0; i < s.length; i++) {
      if (ALPHABET.indexOf(s.charAt(i)) >= 0) out += s.charAt(i);
    }
    return out;
  }

  /** 25 字符 → 5 组 × 5 位 */
  function groupCode(code25) {
    var parts = [];
    for (var i = 0; i < code25.length; i += 5) parts.push(code25.slice(i, i + 5));
    return parts.join('-');
  }

  /** 15 字节 → 24 字符（MSB-first，120 % 5 == 0 无填充） */
  function encodeBody(codeword) {
    var acc = 0, bits = 0, wi = 0, out = '';
    for (var i = 0; i < 24; i++) {
      while (bits < 5) {
        acc = ((acc << 8) | codeword[wi++]) & 0xFFFF;
        bits += 8;
      }
      bits -= 5;
      out += ALPHABET.charAt((acc >>> bits) & 31);
    }
    return out;
  }

  /** 24 字符 → 15 字节 */
  function decodeBody(body) {
    var bytes = new Uint8Array(15);
    var acc = 0, bits = 0, bi = 0;
    for (var i = 0; i < body.length; i++) {
      var idx = ALPHABET.indexOf(body.charAt(i));
      if (idx < 0) return null;
      acc = ((acc << 5) | idx) & 0xFFFF;
      bits += 5;
      while (bits >= 8) {
        bits -= 8;
        bytes[bi++] = (acc >>> bits) & 0xFF;
      }
    }
    return bi === 15 ? bytes : null;
  }

  function checkChar(body) {
    var sum = 0;
    for (var i = 0; i < body.length; i++) sum += ALPHABET.indexOf(body.charAt(i));
    return ALPHABET.charAt(sum % 32);
  }

  function hmacEqual(a, b) {
    if (a.length !== b.length) return false;
    var diff = 0;
    for (var i = 0; i < a.length; i++) diff |= a[i] ^ b[i];
    return diff === 0;
  }

  /* ------------------------------------------------------------- 生成 / 校验 */

  function fail(code, message) {
    var err = new Error(message || code);
    err.code = code;
    err.capyCode = code;
    return err;
  }

  var ERROR_TEXT = {
    'CAPY-LIC-001': '激活码格式不正确',
    'CAPY-LIC-002': '激活码有误，请核对',
    'CAPY-LIC-003': '激活码无效',
    'CAPY-LIC-004': '此激活码不属于本机',
    'CAPY-LIC-005': '授权已到期',
    'CAPY-LIC-006': '激活码已过期（存在更新的码）'
  };

  /**
   * 生成激活码
   * @param {object} opts { deviceCode, planId, expiry:"yyyy-MM-dd", isPerpetual?, seq?, backend? }
   * @returns {Promise<object>} 成功对象；输入非法时 reject（err.code = DEVICE_CODE_INVALID / PLAN_ID_INVALID / EXPIRY_INVALID / SEQ_INVALID）
   */
  function createActivation(opts) {
    opts = opts || {};
    var backend = pickBackend(opts.backend);
    var normDev = normalizeDeviceCode(opts.deviceCode);
    if (!normDev) return Promise.reject(fail('DEVICE_CODE_INVALID', '设备码必须是 16 位十六进制'));

    var planId = Number(opts.planId);
    if (!Number.isInteger(planId) || planId < 1 || planId > 15) {
      return Promise.reject(fail('PLAN_ID_INVALID', 'planId 必须是 1–15'));
    }

    var seq = opts.seq === undefined || opts.seq === null ? 0 : Number(opts.seq);
    if (!Number.isInteger(seq) || seq < 0 || seq > 255) {
      return Promise.reject(fail('SEQ_INVALID', 'seq 必须是 0–255'));
    }

    var days;
    var isPerpetual = !!opts.isPerpetual;
    if (isPerpetual) {
      days = PERPETUAL_DAYS;
    } else {
      days = isoToDays(opts.expiry);
      if (days === null) return Promise.reject(fail('EXPIRY_INVALID', '到期日必须是合法的 yyyy-MM-dd'));
      if (days < 0 || days > MAX_EXPIRY_DAYS) {
        return Promise.reject(fail('EXPIRY_INVALID', '到期日必须落在 2000-01-01 与 2179-05-10 之间'));
      }
    }

    var tag = parseDeviceTag(normDev);
    var payload = new Uint8Array(8);
    payload[0] = ((PAYLOAD_VERSION << 4) | planId) & 0xFF;
    payload[1] = (days >>> 8) & 0xFF;
    payload[2] = days & 0xFF;
    payload[3] = (tag >>> 24) & 0xFF;
    payload[4] = (tag >>> 16) & 0xFF;
    payload[5] = (tag >>> 8) & 0xFF;
    payload[6] = tag & 0xFF;
    payload[7] = seq & 0xFF;

    var keyBytes = utf8(KEY_TEXT);
    return hmacSha256(keyBytes, payload, backend).then(function (macFull) {
      var mac = macFull.slice(0, 7);
      var codeword = new Uint8Array(15);
      codeword.set(payload, 0);
      codeword.set(mac, 8);
      var body = encodeBody(codeword);
      var check = checkChar(body);
      var plain = body + check;
      return {
        ok: true,
        backend: backend,
        code: groupCode(plain),
        plain: plain,
        body24: body,
        check: check,
        payloadBytes: Array.prototype.slice.call(payload),
        payloadHex: toHex(payload),
        macHex: toHex(mac),
        deviceCode: formatDeviceCode(normDev),
        deviceTag: ('0000000' + tag.toString(16).toUpperCase()).slice(-8),
        planId: planId,
        seq: seq,
        expiryDays: days,
        expiry: isPerpetual ? null : daysToIso(days),
        isPerpetual: isPerpetual
      };
    });
  }

  /**
   * 校验激活码（契约 §3.7 的严格顺序）
   * @param {string} code
   * @param {object} opts { deviceCode, today:"yyyy-MM-dd", storedSeq?:number, backend? }
   * @returns {Promise<object>} { ok, error?:{code,message}, planId, seq, expiry, isPerpetual, deviceTag }
   */
  function verifyActivation(code, opts) {
    opts = opts || {};
    var backend;
    try {
      backend = pickBackend(opts.backend);
    } catch (e) {
      return Promise.resolve({ ok: false, error: { code: 'BACKEND_UNAVAILABLE', message: e.message } });
    }

    var norm = normalizeActivationCode(code);
    if (norm.length !== 25) {
      return Promise.resolve({ ok: false, error: { code: 'CAPY-LIC-001', message: ERROR_TEXT['CAPY-LIC-001'] } });
    }
    var body = norm.slice(0, 24);
    var expectCheck = checkChar(body);
    if (expectCheck !== norm.charAt(24)) {
      return Promise.resolve({
        ok: false,
        error: {
          code: 'CAPY-LIC-002',
          message: ERROR_TEXT['CAPY-LIC-002'],
          detail: '校验字符应为 ' + expectCheck + '，实际为 ' + norm.charAt(24)
        }
      });
    }
    var decoded = decodeBody(body);
    if (!decoded) {
      return Promise.resolve({ ok: false, error: { code: 'CAPY-LIC-001', message: ERROR_TEXT['CAPY-LIC-001'] } });
    }
    var payload = decoded.slice(0, 8);
    var mac = decoded.slice(8, 15);

    return hmacSha256(utf8(KEY_TEXT), payload, backend).then(function (full) {
      if (!hmacEqual(full.slice(0, 7), mac)) {
        return { ok: false, error: { code: 'CAPY-LIC-003', message: ERROR_TEXT['CAPY-LIC-003'] } };
      }
      var version = (payload[0] >> 4) & 0x0F;
      var planId = payload[0] & 0x0F;
      if (version !== PAYLOAD_VERSION) {
        return { ok: false, error: { code: 'CAPY-LIC-003', message: ERROR_TEXT['CAPY-LIC-003'] + '（不支持的版本 ' + version + '）' } };
      }
      var days = (payload[1] << 8) | payload[2];
      var tag = ((payload[3] << 24) | (payload[4] << 16) | (payload[5] << 8) | payload[6]) >>> 0;
      var seq = payload[7];
      var isPerpetual = days === PERPETUAL_DAYS;
      var expiry = isPerpetual ? null : daysToIso(days);

      if (opts.deviceCode) {
        var devTag = parseDeviceTag(opts.deviceCode);
        if (devTag === null) {
          return { ok: false, error: { code: 'DEVICE_CODE_INVALID', message: '设备码必须是 16 位十六进制' } };
        }
        if (devTag !== tag) {
          return { ok: false, error: { code: 'CAPY-LIC-004', message: ERROR_TEXT['CAPY-LIC-004'] } };
        }
      }
      var today = opts.today ? String(opts.today) : todayIsoUtc();
      if (!isPerpetual && expiry < today) {
        return { ok: false, error: { code: 'CAPY-LIC-005', message: ERROR_TEXT['CAPY-LIC-005'], expiry: expiry } };
      }
      if (opts.storedSeq !== undefined && opts.storedSeq !== null && seq < Number(opts.storedSeq)) {
        return { ok: false, error: { code: 'CAPY-LIC-006', message: ERROR_TEXT['CAPY-LIC-006'] } };
      }
      return {
        ok: true,
        backend: backend,
        planId: planId,
        seq: seq,
        expiryDays: days,
        expiry: expiry,
        isPerpetual: isPerpetual,
        deviceTag: ('0000000' + tag.toString(16).toUpperCase()).slice(-8),
        version: version,
        today: today
      };
    });
  }

  /* -------------------------------------------------------------- 自检向量 */

  var VECTORS = [
    {
      name: '向量 1（plan=2，到期 2027-06-30，seq=1）',
      machineGuid: '3f2504e0-4f89-11d3-9a0c-0305e82c3301',
      boardSerial: 'PF0ABCDE',
      cpuId: 'BFEBFBFF000906EA',
      deviceCode: 'B4BE-45EB-CDFD-86DB',
      planId: 2,
      expiry: '2027-06-30',
      seq: 1,
      expected: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M6',
      expectedBody: '28KKND5Y8QNG3QGMTKAXW74M',
      expectedCheck: '6'
    },
    {
      name: '向量 2（plan=1，到期 2026-03-15，seq=2）',
      machineGuid: '9a1b7c22-1111-4abc-8def-0123456789ab',
      boardSerial: 'MB-7788-XZ',
      cpuId: 'A50654FF00100F20',
      deviceCode: '77B8-E35E-C923-F63B',
      planId: 1,
      expiry: '2026-03-15',
      seq: 2,
      expected: '24JP4-XXRWD-F049J-XG9B0-6RVPB',
      expectedBody: '24JP4XXRWDF049JXG9B06RVP',
      expectedCheck: 'B'
    },
    {
      name: '向量 3（plan=3，主板序列号为占位串，seq=7）',
      machineGuid: 'c0ffee00-2222-4bcd-9abc-fedcba987654',
      boardSerial: 'To be filled by O.E.M.',
      cpuId: 'BFEBFBFF000A0653',
      deviceCode: '4EBF-4D00-0FD4-F593',
      planId: 3,
      expiry: '2028-12-31',
      seq: 7,
      expected: '2CMP0-KNZ9M-00EZM-9R44N-2X0E8',
      expectedBody: '2CMP0KNZ9M00EZM9R44N2X0E',
      expectedCheck: '8'
    }
  ];

  // 负向用例：{ name, code, opts, expect }
  var NEGATIVES = [
    {
      name: 'N1 末位改为 A → CAPY-LIC-002',
      code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74MA',
      opts: { deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15' },
      expect: 'CAPY-LIC-002'
    },
    {
      name: 'N2 换设备码 1111-1111-1111-1111 → CAPY-LIC-004',
      code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M6',
      opts: { deviceCode: '1111-1111-1111-1111', today: '2025-01-15' },
      expect: 'CAPY-LIC-004'
    },
    {
      name: 'N3 校验日期取 2028-01-01 → CAPY-LIC-005',
      code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M6',
      opts: { deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2028-01-01' },
      expect: 'CAPY-LIC-005'
    },
    {
      name: 'N4 少一位 → CAPY-LIC-001',
      code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M',
      opts: { deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15' },
      expect: 'CAPY-LIC-001'
    },
    {
      name: 'N5 小写+空格 → 归一化后通过',
      code: '28kkn d5y8q ng3qg mtkax w74m6',
      opts: { deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15' },
      expect: 'OK'
    },
    {
      name: 'N6 字母 O 代替 0 → 归一化后校验符或 MAC 失败',
      code: '28KKO-D5Y8Q-NG3QG-MTKAX-W74M6',
      opts: { deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15' },
      expect: ['CAPY-LIC-002', 'CAPY-LIC-003']
    }
  ];

  function firstDiff(a, b) {
    var n = Math.max(a.length, b.length);
    for (var i = 0; i < n; i++) {
      if (a.charAt(i) !== b.charAt(i)) {
        return '第 ' + (i + 1) + ' 个字符不同：期望 "' + a.charAt(i) + '"（' + a.charCodeAt(i) + '），实际 "' +
          b.charAt(i) + '"（' + b.charCodeAt(i) + '）';
      }
    }
    return '无差异';
  }

  /**
   * 自检：密钥 SHA256 + 3 组向量逐字符 + 6 条负向用例
   * @param {object} [opts] { backend }
   * @returns {Promise<object>} { ok, backend, key, vectors, negatives, failures:[] }
   */
  function selfTest(opts) {
    opts = opts || {};
    var backend;
    try {
      backend = pickBackend(opts.backend);
    } catch (e) {
      return Promise.resolve({
        ok: false, backend: 'none',
        key: { ok: false, actual: null, expected: KEY_SHA256_HEX },
        vectors: [], negatives: [],
        failures: ['后端不可用：' + e.message]
      });
    }

    var result = { ok: true, backend: backend, key: null, vectors: [], negatives: [], failures: [] };

    return sha256Hex(KEY_TEXT, backend).then(function (digest) {
      result.key = { ok: digest === KEY_SHA256_HEX, actual: digest, expected: KEY_SHA256_HEX };
      if (!result.key.ok) {
        result.ok = false;
        result.failures.push('密钥自检失败：SHA256(key) 期望 ' + KEY_SHA256_HEX + '，实际 ' + digest);
      }

      var chain = Promise.resolve();
      VECTORS.forEach(function (v) {
        chain = chain.then(function () {
          // 设备码自检：用本文件的向量设备码（客户端 ComputeFrom 由 A 侧单测覆盖）
          var tagOk = parseDeviceTag(v.deviceCode) === parseInt(v.deviceCode.replace(/-/g, '').slice(0, 8), 16);
          return createActivation({
            deviceCode: v.deviceCode, planId: v.planId, expiry: v.expiry, seq: v.seq, backend: backend
          }).then(function (r) {
            var charOk = r.code === v.expected;
            var bodyOk = r.body24 === v.expectedBody;
            var checkOk = r.check === v.expectedCheck;
            var entry = {
              name: v.name,
              deviceCode: v.deviceCode,
              expected: v.expected,
              actual: r.code,
              expectedBody: v.expectedBody,
              actualBody: r.body24,
              expectedCheck: v.expectedCheck,
              actualCheck: r.check,
              ok: charOk && bodyOk && checkOk && tagOk,
              diff: charOk ? (checkOk && bodyOk ? '无差异' : 'body/check 分组不一致') : firstDiff(v.expected, r.code)
            };
            if (!entry.ok) {
              result.ok = false;
              result.failures.push(v.name + ' 不一致：' + entry.diff + '（实际 ' + r.code + '）');
            }
            result.vectors.push(entry);
            return verifyActivation(r.code, {
              deviceCode: v.deviceCode, today: '2025-01-15', backend: backend
            }).then(function (vr) {
              entry.verifyOk = vr.ok === true && vr.planId === v.planId && vr.seq === v.seq;
              if (!entry.verifyOk) {
                result.ok = false;
                result.failures.push(v.name + ' 回环校验失败：' + (vr.error ? vr.error.code : '返回值不符'));
              }
            });
          });
        });
      });

      NEGATIVES.forEach(function (n) {
        chain = chain.then(function () {
          return verifyActivation(n.code, {
            deviceCode: n.opts.deviceCode, today: n.opts.today, backend: backend
          }).then(function (vr) {
            var actual = vr.ok ? 'OK' : (vr.error && vr.error.code);
            var expectList = Array.isArray(n.expect) ? n.expect : [n.expect];
            var pass = expectList.indexOf(actual) >= 0;
            result.negatives.push({
              name: n.name, expected: expectList.join(' 或 '), actual: actual, ok: pass
            });
            if (!pass) {
              result.ok = false;
              result.failures.push(n.name + '：期望 ' + expectList.join('/') + '，实际 ' + actual);
            }
          });
        });
      });

      return chain.then(function () { return result; });
    });
  }

  return {
    ALPHABET: ALPHABET,
    KEY_TEXT: KEY_TEXT,
    KEY_SHA256_HEX: KEY_SHA256_HEX,
    PAYLOAD_VERSION: PAYLOAD_VERSION,
    PERPETUAL_DAYS: PERPETUAL_DAYS,
    VECTORS: VECTORS,
    NEGATIVES: NEGATIVES,
    ERROR_TEXT: ERROR_TEXT,
    isNode: isNode,
    hasSubtle: hasSubtle,
    pickBackend: pickBackend,
    sha256Hex: sha256Hex,
    hmacSha256: hmacSha256,
    utf8: utf8,
    utf8Decode: utf8Decode,
    toHex: toHex,
    isoToDays: isoToDays,
    daysToIso: daysToIso,
    todayIsoUtc: todayIsoUtc,
    addDays: addDays,
    normalizeDeviceCode: normalizeDeviceCode,
    formatDeviceCode: formatDeviceCode,
    parseDeviceTag: parseDeviceTag,
    nextSeqFor: nextSeqFor,
    isPerpetualPlan: isPerpetualPlan,
    normalizeActivationCode: normalizeActivationCode,
    groupCode: groupCode,
    createActivation: createActivation,
    verifyActivation: verifyActivation,
    selfTest: selfTest
  };
});
