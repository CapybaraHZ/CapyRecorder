# CapyRecorder（卡皮录屏）

Windows 桌面录屏工具 + GitHub Pages 静态管理端。**一机一码激活**：屏幕 / 摄像头 / 音频录制，
激活码在本地离线校验并绑定本机设备码。

- 用户侧页面：`web/index.html`（套餐、唯一收款码、生成订购信息、激活三步、隐私承诺、客服）
- 管理端页面：`web/admin.html`（激活码生成、订单台账、用户问题、授权视频查看、安全设置、数据导入导出）
- 算法契约：`contracts/activation.md`（唯一事实来源，含 3 组测试向量 + N1–N9 负向用例）
- 数据契约：`contracts/data-model.md`（字段 camelCase，时间 UTC 带 `Z`）
- 需求基线：`docs/requirements.md`（F-01…F-28、AC-01…AC-33）
- 架构说明：`docs/architecture.md`

> 本 README 由前端/站点侧（B）维护。客户端实现细节以 `docs/architecture.md` 与 `src/` 的实际代码为准。

---

## 1. 目录结构

```
CapyRecorder/
├─ CapyRecorder.slnx               解决方案（Core / App / ContractTests）
├─ Directory.Build.props           公共编译属性
├─ assets/pay-qr.jpg               唯一收款码原图（只读；web 目录另有一份副本）
├─ contracts/
│  ├─ activation.md                激活算法契约 + 测试向量（双端必须一致）
│  └─ data-model.md                共享数据模型 / localStorage 键表 / URL 载荷
├─ docs/
│  ├─ requirements.md              需求基线与验收标准
│  └─ architecture.md              模块、管线、Web 侧与部署
├─ src/
│  ├─ CapyRecorder.Core/           抓屏 / 音频 / 摄像头 / 编码 / AVI mux / 授权
│  └─ CapyRecorder.App/            WPF 壳（登录、录制、设置、媒体库、激活、工单）
├─ tests/CapyRecorder.ContractTests/  契约一致性测试（控制台，退出码 0/1）
├─ web/                            ← GitHub Pages 站点根目录（本项目交付的静态站点）
│  ├─ index.html                   用户侧：套餐 / 购买 / 激活引导 / 隐私 / 客服
│  ├─ admin.html                   管理端（noindex）
│  ├─ 404.html                     兜底页（回首页）
│  ├─ .nojekyll                    必须提交，避免 Pages 走 Jekyll 处理
│  ├─ assets/
│  │  ├─ app.css                   两页共用样式（深灰 + 卡皮巴拉金 #D9A441）
│  │  ├─ app.js                    购买页逻辑
│  │  ├─ admin.js                  管理端逻辑
│  │  ├─ activation.js             激活算法（浏览器 WebCrypto / Node node:crypto / 纯 JS 三种后端）
│  │  └─ pay-qr.jpg                收款码副本（与 assets/pay-qr.jpg 同一张图）
│  ├─ data/
│  │  ├─ plans.json                两档套餐（planId=1 月度 10 元 30 天；planId=2 永久 25 元）
│  │  └─ site.json                 客服微信/邮箱、版本、公告、管理端密码哈希
│  └─ config/README.txt            改密码后如何覆盖 site.json 的完整说明
├─ tools/
│  ├─ check-web.mjs                零依赖静态站点 + 算法校验（Actions 部署前必跑）
│  └─ sync-web-to-docs.ps1         转发到 packaging/deploy-pages.ps1
├─ packaging/deploy-pages.ps1      把 web/ 镜像到 docs/ 的兜底脚本（纯 ASCII）
└─ .github/workflows/pages.yml     checkout → node 20 → check-web → upload → deploy
```

`docs/` 目录本身属于架构/需求文档所有；**只有当你要走 `docs/` 发布兜底时**才会被脚本写入（内容是 `web/` 的镜像）。

---

## 2. 客户端构建（A 侧负责，本节命令未在本轮验证）

```powershell
# 还原 + 编译整个解决方案
dotnet build CapyRecorder.slnx -c Release

# 契约一致性测试（3 组激活向量 + 负向用例 + AVI 冒烟）
dotnet run --project tests\CapyRecorder.ContractTests -c Release

# 运行客户端
dotnet run --project src\CapyRecorder.App -c Release
```

要求：.NET 10 SDK、Windows x64（`Directory.Build.props` 已固定 `win-x64`）。
默认使用 `Capybara` 登录，登录后未激活只能看到激活页与客服；激活后才能录制。

---

## 3. 本地预览站点（不需要装任何依赖）

```powershell
# 任意一个静态服务器都行，推荐 Python（Windows 自带 launcher 时）
python -m http.server 8080 --directory web

# 或者 Node 一行（需 Node 18+）
npx --yes serve web
```

打开：

- 购买/激活页：`http://localhost:8080/`
- 管理端：`http://localhost:8080/admin.html`（默认密码 `Capybara`）

必须用 http(s) 打开而不是双击 `file://`：`crypto.subtle` 只在安全上下文（https / localhost）可用；
`file://` 下页面会**回退到纯 JS 实现**并在顶部给出提示，`data/*.json` 也读不到（浏览器禁止本地 fetch）。

站点自检（部署前必跑，Actions 也会跑）：

```powershell
node tools/check-web.mjs
```

它会检查：必需文件、`data/*.json` 可解析且字段合规、`.nojekyll` 存在、
`admin.html` 带 `noindex`、`index.html` 不含 PAT、页面无外部 CDN、本地引用都存在、
以及**用 `node:crypto` 和纯 JS 两种后端各跑一遍 3 组测试向量（逐字符）+ N1–N6 负向用例**。
任一项失败 → 退出码 1 → Actions 失败 → 不会部署。

---

## 4. 部署到 GitHub Pages（三种方式，任选一种）

站点根目录是 `web/`，全部使用相对路径，不依赖仓库名，因此项目页
（`https://<user>.github.io/CapyRecorder/`）与自定义域都能直接用。

> 当前已上线：仓库 `CapybaraHZ/CapyRecorder`，用户页
> <https://capybarahz.github.io/CapyRecorder/>，管理端
> <https://capybarahz.github.io/CapyRecorder/admin.html>（Pages Source = GitHub Actions）。
> 管理端默认口令仍是 `Capybara`；`web/data/site.json` 是公开文件，哈希可离线爆破，
> 正式对外前务必按 `web/config/README.txt` 改口令。

### 方式一：GitHub Actions（推荐，已在仓库里）

`.github/workflows/pages.yml` 已就绪：

1. 把仓库推到 GitHub 的 `main` 分支；
2. 仓库 **Settings → Pages → Build and deployment → Source** 选 **GitHub Actions**；
3. 推送后到 **Actions** 看 `Deploy GitHub Pages`：`build` 会先跑 `node tools/check-web.mjs`，
   绿了才会 `upload-pages-artifact`（`path: web`）→ `deploy-pages`；
4. 首次部署完成后 Pages 页面会给出 `page_url`，等 1–2 分钟生效。

> 工作流只在 `web/**`、`tools/check-web.mjs`、本工作流、`README.md` 变更时触发；
> 也可以在 Actions 页面点 **Run workflow** 手动触发（`workflow_dispatch`）。

### 方式二：Edge / 浏览器网页上传（不用 git 命令）

1. 打开仓库页面 → **Add file → Upload files**；
2. 把 `web/` 里的内容（`index.html`、`admin.html`、`404.html`、`.nojekyll`、`assets/`、`data/`、`config/`）
   拖进上传框。注意：网页上传会**保留目录结构**，`.nojekyll` 这类以点开头的文件在资源管理器里
   需要打开「显示隐藏的项目」才能选中；
3. 提交后按方式一第 2 步把 Pages Source 设为 **GitHub Actions**（或按方式三设为分支目录）。

### 方式三：分支目录（`/docs` 兜底，不需要 Actions）

GitHub 的分支发布模式只接受**仓库根目录**或 **`/docs`**。如果当前账号不能用 Actions：

```powershell
# 把 web/ 镜像到 docs/（脚本为纯 ASCII，兼容 Windows PowerShell 5.1）
powershell -ExecutionPolicy Bypass -File packaging\deploy-pages.ps1

git add docs
git commit -m "chore: mirror web to docs for Pages"
git push
```

然后在 **Settings → Pages → Source: Deploy from a branch → `main` / `docs`**。
之后每次改完 `web/` 都要重跑脚本 + 提交（`docs/` 是生成物，不要手改）。

### 自定义域名（可选，未启用）

没有提供域名，因此**仓库里没有 `web/CNAME`**（提交了 CNAME 但 DNS 未配会导致站点 404）。
真要启用：新建 `web/CNAME` 写单行域名 → DNS 加 `CNAME → <user>.github.io` → Pages 勾选 **Enforce HTTPS**。

### 发布后自检清单

- [ ] 无痕窗口打开站点首页：两档价格同屏、「10 元一个月 / 25 元永久」文案、**只有一张**收款码
- [ ] 用 `#/buy?device=B4BE-45EB-CDFD-86DB` 打开：设备码自动填入
- [ ] 填金额 + 支付单号 → 生成 `CR-yyyyMMdd-XXXX` 订单号 → 复制文本含显示名称 / 完整设备码 / 套餐 / 金额 / 单号
- [ ] 打开 `admin.html`：默认密码 `Capybara` 能进；**顶部没有红色自检失败横幅**
- [ ] 生成一条激活码 → 客户端粘贴激活成功（跨端一致性）
- [ ] 手机浏览器打开首页：布局不错位、按钮可点（扫码打开场景）

---

## 5. 默认密码与如何修改

管理端默认密码：**`Capybara`**（区分大小写）。

密码以 `SHA-256(salt + 明文密码)` 的**大写十六进制**形式存在 `web/data/site.json`：

```json
"admin": {
  "passwordVersion": 1,
  "passwordAlgo": "sha256-salt-prefix",
  "passwordSalt": "c1a9f0d34b7e5628",
  "passwordHash": "3160A4B5D2C8B5A89476AF7EF30FD40EDE3D47A64DB1DC735A16DDA8BAA53CBD"
}
```

改法（三种，含 PowerShell 计算哈希的完整命令、忘记密码如何恢复、无痕窗口如何验证）见
**`web/config/README.txt`**。最短路径：管理端 → 安全设置 → 输入新密码 →
把生成的 `password.json` 片段合并进 `web/data/site.json` → commit → 等 Pages 重新部署。

**注意（必须如实告知）**：这是纯前端校验，**不是真鉴权**。任何人拿到 `admin.html` 就能读源码、
在开发者工具里绕过闸门。它只能防"旁人顺手点开生成激活码"。管理端绝非账号体系，也不存任何服务端数据。

登录会话存 `localStorage["crfp.v1.admin.session"]`，有效期 **8 小时**；换浏览器 / 清缓存 / 无痕窗口即失效。

---

## 6. 隐私边界

**不采集**：视频画面、音频内容、录制时长、码率、帧数等任何使用统计；没有云端视频库，没有上传通道。
**仅本机保存**：设备码（硬件指纹 SHA-256 前 8 字节，不含个人信息）、套餐、激活状态、到期日、用户自设参数。

**只有用户主动授权某条录像，管理员才能看到那一条**：

1. 用户在客户端媒体库对某条录像点「授权此视频给管理员查看」；
2. 客户端在录像目录生成授权包（`auth.json` + 视频文件），由用户**自己**通过微信/邮件发送；
3. 管理员在管理端「用户问题」页聊天区**右上角 → 查看授权视频**，手动导入该包，
   页面校验 `auth.json`（`deviceCodeLast4` / `fileName` / `size` / `authorizedAt` / `sessionId`）后才会在页面内播放并显示元数据；
4. 没有导入任何包时该面板显示「用户未授权任何视频」——页面里**不存在**「查看所有录像 / 用户录像列表」这类入口。

未授权就不产生授权包；撤销授权只对本机生效，已经发出去的副本无法召回（这是设计代价，不是遗漏）。

### 安全能力边界（对外措辞请统一）

这套方案**能做到**：一机一码（激活码载荷绑定设备标签，把码搬到别的机器 → `CAPY-LIC-004`）；
套餐与到期日不可被纸面篡改（改动任何字段都会破坏 HMAC）；旧码回滚受 `seq` 单调约束。
这套方案**做不到**：阻止逆向客户端后自建激活码（密钥编在客户端里，HMAC 是对称的）；
阻止整机克隆；验证某个码"是否真的由管理员发过"；防系统时间回拨。

因此对外统一说「**防误用 / 防搬运**」，**不宣传为强 DRM**。需要更强保证就必须引入服务端
（名单或非对称签名），见 `contracts/activation.md` §6、§7。

---

## 7. 已知限制（写在这里，避免误解）

| # | 限制 | 说明 |
|---|---|---|
| 1 | **无服务端** | 没有支付回调、没有自动开通、没有账号体系；管理端不接收任何用户提交 |
| 2 | **无实时推送** | 工单、回复、激活结果都要人工转发/刷新；管理端看不到用户在线状态 |
| 3 | **支付靠人工核对** | 用户填的微信支付单号可伪造，必须由管理员比对微信收款记录；退款也不撤销已发激活码 |
| 4 | **只有一张收款码** | 全项目唯一一张微信赞赏码（图上文字「卡皮巴拉 的赞赏码」）。「10 元一个月」的收款方式未最终确认，页面按"同一张码 + 用户填实付金额"处理，不伪造第二张码、不写"官方支付" |
| 5 | **管理端数据只在当前浏览器** | `localStorage`（约 5 MB）：换浏览器、清缓存、无痕窗口都会丢，多个管理员之间不共享 → 请定期用「数据导入导出」备份 |
| 6 | **管理端密码 ≠ 鉴权** | 前端校验可被绕过；PAT 只存本浏览器、可一键清除，本期**没有**实现任何自动同步 |
| 7 | **授权视频是手动搬运** | 视频只在你当前标签页内存里，刷新即清除（需要留存请点下载）；没有任何自动上传或服务端转码 |
| 8 | **激活码算法不可随意改** | 字母表 / 载荷布局 / `CRFP1|` 前缀 / 密钥一旦变更，已发出的全部激活码失效；升级需走载荷 `version` 位 |
| 9 | **换硬件需重新发码** | 换主板/重装系统 → `MachineGuid` 变化 → 设备码变化 → 旧码失效（一机一码的硬约束） |
| 10 | **客户端构建未在本轮验证** | 第 2 节的 `dotnet build` 命令按解决方案结构与 `Directory.Build.props` 编写，实际编译结果以 A 侧的交付为准 |

---

## 8. 管理端使用要点

| 页面 | 能做什么 | 不会做什么 |
|---|---|---|
| 激活码生成 | 输入 16 位设备码（容错大小写/空格/连字符）→ 选套餐 → 签发日期默认今天可改 → 自动算到期日 → 生成 25 字符激活码（5×5 分组 + 一键复制）；同设备同套餐重发时 `seq+1`；每次写入台账 | 不联网、不上传设备码 |
| 订单台账 | 显示名称 + 掩码设备码 + 套餐 + 金额 + 支付单号 + 签发时间 + seq + 激活码；按套餐/状态筛选、搜索；导出 CSV（UTF-8 BOM） | 不展示完整 16 位设备码（AC-25）；不自动拉取支付记录 |
| 用户问题 | 粘贴 `[CapyRecorder 工单]` 开头的文本 → 解析成卡片；标记 待处理/处理中/已回复；写回复并复制；右侧聊天区右上角「查看授权视频」 | 不会自动收到工单，不与客户端同步 |
| 安全设置 | 改管理密码并生成 `password.json` 片段；可选填 GitHub PAT（只存本浏览器，可一键清除）；显示会话剩余时间 | 不是真鉴权；PAT 不会被使用（本期无同步功能） |
| 数据导入导出 | 导出 `capyrecorder-admin-backup.json`；导入按 `activationId` / `ticketId` / `sessionId` 去重合并，不删除已有记录 | 不导出 PAT；不包含任何视频文件 |

页面加载时会先跑**算法自检**（`SHA256(key)` + 3 组向量逐字符 + N1–N6）。
任何一项不符，顶部会出现**红色横幅**并列出具体差异，此时不要用这一页生成激活码。

工单文本格式（客户端「复制工单」应生成这个结构，解析器对此容错）：

```
[CapyRecorder 工单]
显示名称: 2025-12-12-86DB
套餐: 25 元永久
版本: 1.0.0
问题描述: 激活成功但点录制没反应
```

---

## 9. 契约一致性怎么保证

- 算法唯一事实来源是 `contracts/activation.md`；实现集中在 `web/assets/activation.js`，
  三组向量与负向用例在 **Node（`node:crypto`）与纯 JS 回退**两条路径上都跑通才算通过。
- `tools/check-web.mjs` 在 Actions 里作为部署门禁（退出码非 0 就不部署）。
- 客户端侧的对应验证在 `tests/CapyRecorder.ContractTests`（A 侧）。两端任何一边改了算法/密钥，
  另一边的向量会立刻对不上——这是本项目刻意保留的"最便宜的报警方式"。
