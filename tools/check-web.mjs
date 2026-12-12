#!/usr/bin/env node
/**
 * CapyRecorder 静态站点校验（零依赖，Node 18+）
 * ------------------------------------------------------------------
 * GitHub Actions 在部署前执行本脚本；本地也可以直接跑：
 *
 *   node tools/check-web.mjs
 *
 * 校验项（任一失败即退出码 1，Actions 变红，不部署）：
 *   A. 必需文件存在且非空（html / js / css / json / 收款码图 / .nojekyll / workflow）
 *   B. web/data/*.json 全部可 JSON.parse，字段与 contracts/data-model.md 一致
 *   C. web/assets/activation.js 在 Node 里跑 3 组测试向量（逐字符）+ N1–N6 负向用例
 *      并且对 "node:crypto" 与 "纯 JS 回退" 两种后端各跑一遍（证明两条路径一致）
 *   D. admin.html 带 noindex；index.html 不含任何 PAT 读取代码
 *   E. 页面无外部 CDN（不出现指向外部主机的 http/https 引用），本地引用的资源都真实存在
 *   F. index.html 只有一张收款码图片（AC-18）；admin.html 不出现"录像列表"类入口
 *   G. .github/workflows/pages.yml 仍然调用本脚本并上传 web/ 目录
 */
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createRequire } from 'node:module';

const __filename = fileURLToPath(import.meta.url);
const ROOT = path.resolve(path.dirname(__filename), '..');
const WEB = path.join(ROOT, 'web');

const checks = [];
let failed = 0;

function ok(name, detail) {
  checks.push({ ok: true, name, detail });
  console.log(`  ✓ ${name}${detail ? ' — ' + detail : ''}`);
}

function bad(name, detail) {
  failed++;
  checks.push({ ok: false, name, detail });
  console.log(`  ✗ ${name}${detail ? ' — ' + detail : ''}`);
}

function section(title) {
  console.log(`\n${title}`);
}

function rel(p) {
  return path.relative(ROOT, p).split(path.sep).join('/');
}

function read(file) {
  return fs.readFileSync(file, 'utf8');
}

function exists(file) {
  try {
    return fs.statSync(file).isFile();
  } catch {
    return false;
  }
}

function existsAny(target) {
  try {
    const st = fs.statSync(target);
    return st.isFile() || st.isDirectory();
  } catch {
    return false;
  }
}

/* ------------------------------------------------------------ A. 文件清单 */

section('A. 必需文件');

const REQUIRED = [
  'web/index.html',
  'web/admin.html',
  'web/404.html',
  'web/.nojekyll',
  'web/assets/app.css',
  'web/assets/app.js',
  'web/assets/admin.js',
  'web/assets/activation.js',
  'web/assets/pay-qr.jpg',
  'web/data/plans.json',
  'web/data/site.json',
  'web/config/README.txt',
  'tools/check-web.mjs',
  'tools/sync-web-to-docs.ps1',
  'packaging/deploy-pages.ps1',
  '.github/workflows/pages.yml',
  'README.md'
];

for (const p of REQUIRED) {
  const abs = path.join(ROOT, p);
  if (!exists(abs)) {
    bad(`缺少文件 ${p}`);
    continue;
  }
  const size = fs.statSync(abs).size;
  if (p.endsWith('.nojekyll')) {
    ok(`${p} 存在`, `${size} 字节（内容无要求）`);
  } else if (size === 0) {
    bad(`${p} 是空文件`);
  } else {
    ok(`${p} 存在`, `${size} 字节`);
  }
}

/* -------------------------------------------------------------- B. JSON */

section('B. JSON 可解析与字段约束');

function parseJson(p) {
  const abs = path.join(ROOT, p);
  try {
    return JSON.parse(read(abs));
  } catch (e) {
    bad(`${p} 不是合法 JSON`, e.message);
    return null;
  }
}

const plansDoc = parseJson('web/data/plans.json');
const siteDoc = parseJson('web/data/site.json');

if (plansDoc) {
  ok('web/data/plans.json 可解析');
  if (plansDoc.schemaVersion === 1) ok('plans.json schemaVersion = 1');
  else bad('plans.json schemaVersion 必须是 1', String(plansDoc.schemaVersion));

  if (typeof plansDoc.updatedAt === 'string' && /Z$/.test(plansDoc.updatedAt)) {
    ok('plans.json updatedAt 是带 Z 的 UTC 时间', plansDoc.updatedAt);
  } else {
    bad('plans.json updatedAt 必须以 Z 结尾', String(plansDoc.updatedAt));
  }

  const plans = Array.isArray(plansDoc.plans) ? plansDoc.plans : [];
  if (plans.length === 2) ok('plans.json 恰好两档套餐', plans.map((p) => p.planId).join(','));
  else bad('plans.json 必须恰好两档套餐（planId=1 月度版 / planId=2 永久版）', `实际 ${plans.length} 档`);

  // 只允许这几个字段：不接受 basic/pro/team、365 天、19/49/199 元，也不接受按套餐限制画质的字段
  const ALLOWED_KEYS = ['planId', 'code', 'name', 'priceFen', 'currency', 'durationDays', 'active'];
  const FORBIDDEN_KEYS = ['maxWidth', 'maxDurationSeconds', 'watermarkForced', 'isPerpetual', 'priceCents', 'days'];
  const FORBIDDEN_CODES = ['basic', 'pro', 'team'];
  const FORBIDDEN_PRICES = [1900, 4900, 19900, 19000, 49000, 199000];

  const expect = new Map([
    [1, { code: 'monthly', name: '月度版', priceFen: 1000, durationDays: 30 }],
    [2, { code: 'lifetime', name: '永久版', priceFen: 2500, durationDays: 65535 }]
  ]);

  for (const plan of plans) {
    const tag = `planId=${plan.planId}`;
    if (!Number.isInteger(plan.planId) || plan.planId < 1 || plan.planId > 15) {
      bad(`${tag} planId 必须是 1–15 的整数`);
      continue;
    }
    const e = expect.get(plan.planId);
    if (!e) {
      bad(`${tag} 不在产品基线里（本期只有 1=月度版 / 2=永久版）`);
      continue;
    }
    // 字段白名单
    const extra = Object.keys(plan).filter((k) => !ALLOWED_KEYS.includes(k));
    if (extra.length === 0) ok(`${tag} 字段只有 ${ALLOWED_KEYS.join('/')}`);
    else bad(`${tag} 出现了不该有的字段`, extra.join(', '));
    const forbidden = Object.keys(plan).filter((k) => FORBIDDEN_KEYS.includes(k));
    if (forbidden.length) bad(`${tag} 含已作废字段`, forbidden.join(', '));

    if (plan.code !== e.code) bad(`${tag} code 应为 ${e.code}`, String(plan.code));
    if (FORBIDDEN_CODES.includes(plan.code)) bad(`${tag} code 不能是 basic/pro/team`, String(plan.code));
    if (plan.name !== e.name) bad(`${tag} name 应为「${e.name}」`, String(plan.name));
    if (!Number.isInteger(plan.priceFen)) bad(`${tag} priceFen 必须是整数（分）`, String(plan.priceFen));
    else if (plan.priceFen !== e.priceFen) bad(`${tag} priceFen 应为 ${e.priceFen}`, String(plan.priceFen));
    else ok(`${tag} priceFen = ${plan.priceFen} 分（${(plan.priceFen / 100).toFixed(2)} 元）`);
    if (FORBIDDEN_PRICES.includes(plan.priceFen)) bad(`${tag} 出现了作废价格`, String(plan.priceFen));
    if (plan.currency !== 'CNY') bad(`${tag} currency 必须是 CNY`, String(plan.currency));
    if (plan.durationDays !== e.durationDays) bad(`${tag} durationDays 应为 ${e.durationDays}`, String(plan.durationDays));
    else ok(`${tag} durationDays = ${plan.durationDays}${plan.durationDays === 65535 ? '（永久哨兵值）' : ''}`);
    if (plan.durationDays === 365) bad(`${tag} 不允许 365 天`, '365');
    if (plan.active !== true) bad(`${tag} active 应为 true`, String(plan.active));
  }
}

if (siteDoc) {
  ok('web/data/site.json 可解析');
  if (siteDoc.schemaVersion === 1) ok('site.json schemaVersion = 1');
  else bad('site.json schemaVersion 必须是 1', String(siteDoc.schemaVersion));

  for (const key of ['siteName', 'supportWechat', 'adminPath']) {
    if (typeof siteDoc[key] === 'string' && siteDoc[key]) ok(`site.json 有 ${key}`, siteDoc[key]);
    else bad(`site.json 缺少 ${key}`);
  }
  if (siteDoc.adminPath === 'admin.html') ok('site.json adminPath = admin.html');
  else bad('site.json adminPath 应为 admin.html', String(siteDoc.adminPath));

  const admin = siteDoc.admin || {};
  const hash = String(admin.passwordHash || '');
  const salt = String(admin.passwordSalt || '');
  if (admin.passwordAlgo === 'sha256-salt-prefix') ok('site.json 密码算法 = sha256-salt-prefix');
  else bad('site.json admin.passwordAlgo 必须是 sha256-salt-prefix', String(admin.passwordAlgo));
  if (/^[0-9A-F]{64}$/.test(hash)) ok('site.json passwordHash 是 64 位大写十六进制');
  else bad('site.json passwordHash 必须是 64 位大写十六进制', hash);
  if (/^[0-9a-f]{16}$/.test(salt)) ok('site.json passwordSalt 是 16 位小写十六进制');
  else bad('site.json passwordSalt 必须是 16 位小写十六进制', salt);
  if (Number.isInteger(admin.passwordVersion) && admin.passwordVersion >= 1) ok('site.json passwordVersion 是正整数');
  else bad('site.json passwordVersion 必须是正整数', String(admin.passwordVersion));

  // 客户端按 site.json 的 password 段读取，管理端按 admin.* 读取：两份必须完全一致
  const pw = siteDoc.password || {};
  if (!pw.algo) {
    bad('site.json 缺少 password 段（客户端登录校验要读它）');
  } else {
    const same = pw.algo === admin.passwordAlgo && String(pw.salt || '') === salt &&
      String(pw.hash || '').toUpperCase() === hash;
    if (same) ok('site.json password 段与 admin 段完全一致（客户端/管理端同一份哈希）');
    else bad('site.json password 段与 admin 段不一致', `password=${pw.algo}/${pw.salt}/${pw.hash} admin=${admin.passwordAlgo}/${salt}/${hash}`);
  }

  // 引用的客服字段（页面展示用）
  const wechat = siteDoc.supportWechat || (siteDoc.contact && siteDoc.contact.wechat);
  const email = siteDoc.supportEmail || (siteDoc.contact && siteDoc.contact.email);
  if (wechat) ok('site.json 有客服微信号占位', wechat);
  else bad('site.json 缺少 supportWechat');
  if (email) ok('site.json 有客服邮箱占位', email);
  else bad('site.json 缺少 supportEmail');

  // 默认密码哈希必须真的等于 SHA256(salt + "Capybara")，否则"默认密码 Capybara"是假的
  const crypto = await import('node:crypto');
  const expectDefault = crypto.createHash('sha256').update(salt + 'Capybara', 'utf8').digest('hex').toUpperCase();
  if (hash === expectDefault) {
    ok('默认密码哈希与 SHA256(salt + "Capybara") 一致');
  } else {
    // 允许上线前改过密码，但要能说清楚
    ok('默认密码哈希已被修改（非 Capybara）', '若这是有意改密可忽略；如需恢复默认见 web/config/README.txt');
  }
}

/* ------------------------------------------- C. 激活算法：向量 + 负向用例 */

section('C. 激活算法（contracts/activation.md）');

const require_ = createRequire(import.meta.url);
const actPath = path.join(WEB, 'assets', 'activation.js');
let act = null;
try {
  act = require_(actPath);
  ok('activation.js 可在 Node 中加载（CJS/UMD 写法）');
} catch (e) {
  bad('activation.js 无法在 Node 中加载', e.message);
}

if (act) {
  if (typeof act.createActivation === 'function' &&
      typeof act.verifyActivation === 'function' &&
      typeof act.selfTest === 'function') {
    ok('导出 createActivation / verifyActivation / selfTest');
  } else {
    bad('activation.js 缺少必需导出');
  }

  const VECTORS = [
    { name: '向量 1', deviceCode: 'B4BE-45EB-CDFD-86DB', planId: 2, expiry: '2027-06-30', seq: 1, expected: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M6' },
    { name: '向量 2', deviceCode: '77B8-E35E-C923-F63B', planId: 1, expiry: '2026-03-15', seq: 2, expected: '24JP4-XXRWD-F049J-XG9B0-6RVPB' },
    { name: '向量 3', deviceCode: '4EBF-4D00-0FD4-F593', planId: 3, expiry: '2028-12-31', seq: 7, expected: '2CMP0-KNZ9M-00EZM-9R44N-2X0E8' }
  ];

  const NEG = [
    { name: 'N1 末位改 A', code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74MA', deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15', expect: 'CAPY-LIC-002' },
    { name: 'N2 换设备码', code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M6', deviceCode: '1111-1111-1111-1111', today: '2025-01-15', expect: 'CAPY-LIC-004' },
    { name: 'N4 少一位', code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M', deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15', expect: 'CAPY-LIC-001' }
  ];
  const NEG_EXTRA = [
    { name: 'N3 已过期', code: '28KKN-D5Y8Q-NG3QG-MTKAX-W74M6', deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2028-01-01', expect: 'CAPY-LIC-005' },
    { name: 'N5 小写+空格归一化后通过', code: '28kkn d5y8q ng3qg mtkax w74m6', deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15', expect: 'OK' },
    { name: 'N6 字母 O 归一化后失败', code: '28KKO-D5Y8Q-NG3QG-MTKAX-W74M6', deviceCode: 'B4BE-45EB-CDFD-86DB', today: '2025-01-15', expect: 'FAIL' }
  ];

  for (const backend of ['node', 'js']) {
    console.log(`\n  —— 后端：${backend === 'node' ? 'node:crypto' : '纯 JS 回退（无 WebCrypto 环境）'} ——`);

    // 密钥自检
    let keyDigest = null;
    try {
      keyDigest = await act.sha256Hex(act.KEY_TEXT, backend);
    } catch (e) {
      bad(`[${backend}] 密钥 SHA256 计算失败`, e.message);
    }
    if (keyDigest === 'B679E79D8097E8280A32DA4C233DD407B1A7F96C5AA2B88E6E409B9B90CEE9DD') {
      ok(`[${backend}] 密钥自检 SHA256(key) 一致`);
    } else if (keyDigest !== null) {
      bad(`[${backend}] 密钥自检失败`, keyDigest);
    }

    for (const v of VECTORS) {
      try {
        const r = await act.createActivation({ ...v, backend });
        if (r.code === v.expected) {
          ok(`[${backend}] ${v.name} 逐字符一致`, r.code);
        } else {
          const n = Math.max(r.code.length, v.expected.length);
          let pos = -1;
          for (let i = 0; i < n; i++) {
            if (r.code[i] !== v.expected[i]) { pos = i; break; }
          }
          bad(`[${backend}] ${v.name} 不一致`,
            `期望 ${v.expected} / 实际 ${r.code}（第 ${pos + 1} 个字符起不同）`);
        }
        // 回环校验
        const vr = await act.verifyActivation(r.code, { deviceCode: v.deviceCode, today: '2025-01-15', backend });
        if (vr.ok) ok(`[${backend}] ${v.name} 回环校验通过`, `planId=${vr.planId} seq=${vr.seq} expiry=${vr.isPerpetual ? '永久' : vr.expiry}`);
        else bad(`[${backend}] ${v.name} 回环校验失败`, vr.error && vr.error.code);
      } catch (e) {
        bad(`[${backend}] ${v.name} 生成抛异常`, e.message);
      }
    }

    for (const n of [...NEG, ...NEG_EXTRA]) {
      try {
        const vr = await act.verifyActivation(n.code, { deviceCode: n.deviceCode, today: n.today, backend });
        const actual = vr.ok ? 'OK' : (vr.error && vr.error.code);
        if (n.expect === 'FAIL') {
          if (actual && actual !== 'OK' && /^CAPY-LIC-00[123]$/.test(actual)) ok(`[${backend}] ${n.name}`, actual);
          else bad(`[${backend}] ${n.name} 期望失败`, actual);
        } else if (actual === n.expect) {
          ok(`[${backend}] ${n.name}`, actual);
        } else {
          bad(`[${backend}] ${n.name} 期望 ${n.expect}`, actual);
        }
      } catch (e) {
        bad(`[${backend}] ${n.name} 抛异常`, e.message);
      }
    }
  }

  // 整体自检（页面用的就是这一条路径）
  const self = await act.selfTest();
  if (self.ok) ok('selfTest() 整体通过', `后端 ${self.backend}`);
  else bad('selfTest() 失败', (self.failures || []).join(' | '));

  /* --- 回归：连续两次签发同一设备同套餐，台账 seq 必须等于码内 payload[7] --- */
  if (typeof act.nextSeqFor === 'function') {
    const dev = 'B4BE-45EB-CDFD-86DB';
    const ledger = [];
    const seen = [];
    let seqChainOk = true;
    for (let round = 0; round < 2; round++) {
      const seq = act.nextSeqFor(ledger, dev, 2);
      const r = await act.createActivation({ deviceCode: dev, planId: 2, isPerpetual: true, seq, backend: 'node' });
      const vr = await act.verifyActivation(r.code, { deviceCode: dev, today: '2025-01-15' });
      const payloadSeq = r.payloadBytes[7];
      const seqInCode = vr.ok ? vr.seq : null;
      const expectSeq = round; // 首次 0，第二次 1
      const pass = payloadSeq === seq && seqInCode === seq && seq === expectSeq;
      if (!pass) seqChainOk = false;
      seen.push({ round, seq, payloadSeq, seqInCode, code: r.code });
      // 台账记录形态与 admin.js 写的一致
      ledger.push({ activationId: 'a' + round, deviceCode: r.deviceCode, planId: 2, seq, activationCode: r.code });
    }
    if (seqChainOk) {
      ok('连续两次签发：台账 seq = 码内 payload[7]，第二次 = 第一次 +1',
        seen.map((s) => `#${s.round} seq=${s.seq}/payload=${s.payloadSeq}/${s.code.slice(-5)}`).join(' → '));
    } else {
      bad('连续两次签发的 seq 与码内 payload[7] 不一致',
        seen.map((s) => `#${s.round} 期望 seq=${s.round}，台账 seq=${s.seq}，payload[7]=${s.payloadSeq}`).join('；'));
    }
    // 不同套餐独立计数
    const seqPlan1 = act.nextSeqFor(ledger, dev, 1);
    if (seqPlan1 === 0) ok('不同套餐的 seq 独立计数（planId=1 仍为 0）');
    else bad('不同套餐 seq 未独立计数', `planId=1 得到 ${seqPlan1}`);
  } else {
    bad('activation.js 未导出 nextSeqFor（生成与入账无法保证同值）');
  }
}

/* ------------------------------------------------------ D. 页面必备标签 */

section('D. 页面标签与权限边界');

const indexHtml = read(path.join(WEB, 'index.html'));
const adminHtml = read(path.join(WEB, 'admin.html'));

if (/<meta\s+name="robots"\s+content="noindex"/i.test(adminHtml)) ok('admin.html 带 <meta name="robots" content="noindex">');
else bad('admin.html 缺少 noindex meta');

if (/crfp\.v1\.gh\.pat/.test(indexHtml)) bad('index.html 出现 PAT 读取相关代码（权限契约禁止）');
else ok('index.html 不含 crfp.v1.gh.pat（PAT 只在 admin 页）');

const appJs = read(path.join(WEB, 'assets', 'app.js'));
if (/crfp\.v1\.gh\.pat|gh\.pat/.test(appJs)) bad('app.js 出现 gh.pat 引用');
else ok('app.js 不引用 gh.pat');

// 收款码唯一性（AC-18）
const imgs = indexHtml.match(/<img\b[^>]*>/gi) || [];
const qrImgs = imgs.filter((t) => /pay-qr\.jpg/.test(t));
if (imgs.length === 1 && qrImgs.length === 1) ok('index.html 只有 1 张图片，且是唯一收款码 pay-qr.jpg');
else bad('index.html 收款码必须唯一', `img 标签 ${imgs.length} 个，pay-qr 引用 ${qrImgs.length} 个`);

// 两个价格同屏出现
if (/10/.test(indexHtml) && /25/.test(indexHtml) && /永久/.test(indexHtml) && /一个月/.test(indexHtml)) {
  ok('index.html 同屏出现「10 元一个月」与「25 元永久」');
} else {
  bad('index.html 缺少两档价格文案');
}

if (/购买|付款/.test(indexHtml) && /支付单号|支付单/.test(indexHtml)) ok('index.html 含实付金额 / 支付单号填写说明');
else bad('index.html 缺少支付单号相关文案');

// 套餐只体现价格与时长：页面不得出现"按套餐限制画质 / 强制水印"的说法
// （用肯定式黑名单，避免把"没有按画质另外加价"这种否定说明误判成违规）
const PLAN_CLAIMS = ['画质上限', '最高画质', '分辨率上限', '强制水印', '套餐限制画质', '水印按套餐', '按套餐限制', '套餐包含水印'];
const planLimitClaims = PLAN_CLAIMS.filter((w) => indexHtml.includes(w));
if (planLimitClaims.length === 0) ok('index.html 未把画质/水印/分辨率与套餐绑定', `${PLAN_CLAIMS.length} 个禁用说法已检查`);
else bad('index.html 出现了按套餐限制画质/水印的说法', planLimitClaims.join(' / '));

// 管理端不得出现"录像列表"类入口（只检查可点击元素，正文里的否定说明允许存在）
const clickable = [...adminHtml.matchAll(/<(button|a)\b[^>]*>([\s\S]*?)<\/\1>/gi)].map((m) => m[2].replace(/<[^>]+>/g, ''));
const forbidden = ['查看所有录像', '用户录像列表', '全部录像', '录像列表'];
const hits = clickable.filter((text) => forbidden.some((w) => text.includes(w)));
if (hits.length === 0) {
  ok('admin.html 没有「录像列表」类可点击入口', `${clickable.length} 个按钮/链接已检查`);
} else {
  bad('admin.html 出现禁止的录像列表入口', hits.join(' / '));
}

// 「查看授权视频」必须在用户问题页的聊天区
if (/id="open-auth-video"/.test(adminHtml) && /查看授权视频/.test(adminHtml)) {
  const ticketPanel = adminHtml.split('id="panel-tickets"')[1] || '';
  if (/id="open-auth-video"/.test(ticketPanel)) ok('「查看授权视频」按钮位于「用户问题」页聊天区');
  else bad('「查看授权视频」按钮不在用户问题页内');
} else {
  bad('admin.html 缺少「查看授权视频」按钮');
}

// 头脑清醒的提示必须存在
for (const [label, re] of [
  ['纯前端校验说明', /不是真鉴权|纯前端/],
  ['存储会丢的提醒', /清缓存会丢|换浏览器|定期.*导出/]
]) {
  if (re.test(adminHtml)) ok(`admin.html 含「${label}」`);
  else bad(`admin.html 缺少「${label}」提示`);
}

/* ------------------------------------------------ E. 无外部依赖 / 资源存在 */

section('E. 无外链 CDN / 本地资源存在');

const SCAN_EXT = new Set(['.html', '.js', '.css', '.json', '.txt']);
const filesToScan = [];
(function walk(dir) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const abs = path.join(dir, entry.name);
    if (entry.isDirectory()) walk(abs);
    else if (SCAN_EXT.has(path.extname(entry.name).toLowerCase())) filesToScan.push(abs);
  }
})(WEB);

const EXTERNAL = /https?:\/\/[A-Za-z0-9._~-]+/g;
const ALLOW_HOSTS = [
  /^https?:\/\/localhost[:/]/,
  /^https?:\/\/127\.0\.0\.1[:/]/,
  // XML 命名空间不是网络请求：内联 SVG favicon 的 xmlns 必须写这个 URI
  /^https?:\/\/www\.w3\.org(\/|$)/
];
const externalHits = [];
for (const file of filesToScan) {
  const text = read(file);
  const lines = text.split(/\r?\n/);
  lines.forEach((line, i) => {
    const m = line.match(EXTERNAL);
    if (!m) return;
    for (const raw of m) {
      if (ALLOW_HOSTS.some((re) => re.test(raw))) continue;
      externalHits.push(`${rel(file)}:${i + 1}  ${raw}`);
    }
  });
}
if (externalHits.length === 0) {
  ok(`web/ 下 ${filesToScan.length} 个文本文件无任何外部 CDN 引用`);
} else {
  bad('发现外部主机引用（离线/国内网络会挂）', '\n      ' + externalHits.join('\n      '));
}

// 本地引用必须存在（防止改名后页面 404）
for (const htmlFile of ['web/index.html', 'web/admin.html', 'web/404.html']) {
  const absHtml = path.join(ROOT, htmlFile);
  const html = read(absHtml);
  const refs = [...html.matchAll(/(?:src|href)="([^"]+)"/g)].map((m) => m[1]);
  const missing = [];
  for (const ref of refs) {
    if (/^(#|mailto:|tel:|javascript:|data:)/i.test(ref)) continue;
    if (/^https?:/i.test(ref)) continue;
    const clean = ref.split('#')[0].split('?')[0];
    if (!clean) continue;
    const abs = path.resolve(path.dirname(absHtml), clean);
    if (!existsAny(abs)) missing.push(ref);
  }
  if (missing.length === 0) ok(`${htmlFile} 的本地引用全部存在`, `${refs.length} 个引用`);
  else bad(`${htmlFile} 引用了不存在的文件`, missing.join(', '));
}

/* ------------------------------------------------------- F. workflow 一致性 */

section('F. GitHub Actions workflow');

const wfPath = path.join(ROOT, '.github', 'workflows', 'pages.yml');
if (exists(wfPath)) {
  const wf = read(wfPath);
  const wfChecks = [
    [/node tools\/check-web\.mjs/, '调用 node tools/check-web.mjs'],
    [/actions\/upload-pages-artifact@v[34]/, '使用 upload-pages-artifact'],
    [/path:\s*web/, '上传 path: web'],
    [/actions\/deploy-pages@v[34]/, '使用 deploy-pages'],
    [/pages:\s*write/, '权限含 pages: write'],
    [/id-token:\s*write/, '权限含 id-token: write'],
    [/workflow_dispatch/, '支持手动触发 workflow_dispatch']
  ];
  for (const [re, label] of wfChecks) {
    if (re.test(wf)) ok(`pages.yml ${label}`);
    else bad(`pages.yml 缺少：${label}`);
  }
} else {
  bad('缺少 .github/workflows/pages.yml');
}

/* -------------------------------------------------------------- 汇总 */

const total = checks.length;
const passed = total - failed;
console.log('\n' + '='.repeat(64));
if (failed === 0) {
  console.log(`全部通过：${passed}/${total} 项检查 ✓`);
  console.log('可以部署：web/ 将作为 Pages 站点根目录。');
  process.exit(0);
} else {
  console.log(`失败 ${failed} 项 / 共 ${total} 项 ✗`);
  console.log('部署已中止。请按上面 ✗ 的条目修正后重跑。');
  process.exit(1);
}
