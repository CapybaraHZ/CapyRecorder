# 共享数据模型（客户端 ↔ GitHub Pages 管理端）

版本 `schemaVersion = 1` · 字段统一 **camelCase** · 时间统一 **UTC ISO-8601 带 `Z`**
配套：[activation.md](activation.md)（算法）、[../docs/architecture.md](../docs/architecture.md)（模块与接口）、[../docs/requirements.md](../docs/requirements.md)（PM 基线）

本文件定义四层数据：
1. **客户端本地文件**（`%LOCALAPPDATA%\CapyRecorder\*.json`）
2. **共享记录**（订单 / 激活台账 / 工单，管理端与导出包共用）
3. **搬运通道**（工单文本、URL 载荷、二维码、授权包 `auth.json`）
4. **远端配置**（`web/data/site.json` 的 `admin` 口令对象）

> 与 PM 基线的关系：套餐、状态、门控一律以 `docs/requirements.md` §2/§3.2 为准。历史上曾把"本机是否存时长/码率"写成偏离项，PM F-18/AC-24 修订后已确认**允许本机存、禁止外传**，现口径见 §3.3，不再算偏离。

---

## 1. 全局约定

| 约定 | 规则 |
|---|---|
| 字段名 | camelCase，不允许 PascalCase 或下划线 |
| 时间 | `"2025-01-15T08:30:00Z"`；UTC；不用本地时间、不用 `+08:00` |
| 日期 | `"2025-01-15"`（`yyyy-MM-dd`），用于订单日期、显示名称时间与到期日 |
| 金额 | `priceFen`：**整数分**（`1000` = ¥10.00），禁止浮点 |
| 币种 | `currency`：`"CNY"` |
| 布尔 | `true`/`false`，禁止 `"true"`/`1` |
| 数组 | 空数组 `[]`，禁止 `null` |
| 空值 | 字符串"未填写"用 `""`；结构性缺失用 `null` |
| ID | `sessionId`/`ticketId`/`messageId`/`activationId`/`orderId` 见各自表格 |
| `orderId` | `CAPY-yyyy-NNNN`（例 `CAPY-2025-0001`），管理端分配，**不复用** |
| 版本 | 每个文件必须有 `schemaVersion`；只做加字段的兼容，删改字段必须升版并写迁移 |
| 未知字段 | 读时忽略；写时丢弃（本地文件不期望被外部工具编辑） |

---

## 2. 套餐目录（唯一口径 = PM `requirements.md` §3.2）

`web/data/plans.json`：

```json
{
  "schemaVersion": 1,
  "updatedAt": "2025-01-15T08:00:00Z",
  "plans": [
    { "planId": 1, "code": "monthly",  "name": "月度版", "label": "10 元一个月", "priceFen": 1000, "currency": "CNY", "durationDays": 30,    "active": true },
    { "planId": 2, "code": "lifetime", "name": "永久版", "label": "25 元永久",   "priceFen": 2500, "currency": "CNY", "durationDays": 65535, "active": true }
  ]
}
```

| 字段 | 类型 | 含义 | 约束 |
|---|---|---|---|
| `planId` | int | 写入激活码 4 bit | **只能 1 或 2**；`0` 保留为未授权；**3–15 为 reserved，不定义语义** |
| `code` | string | 程序标识 | `monthly` / `lifetime`，不改 |
| `name` | string | 内部/列表用短名 | `月度版` / `永久版` |
| `label` | string | 购买页展示文案 | 与 PRD §3.2「10 元一个月」「25 元永久」逐字一致 |
| `priceFen` | int | 价格（分） | 1000 / 2500 |
| `currency` | string | `"CNY"` | 固定 |
| `durationDays` | int | 时长 | `30`；`65535` 是**永久哨兵**，**不参与任何日期运算**（见下） |
| `active` | bool | 是否在售 | `false` 不影响已发授权 |

**永久哨兵的语义（不得含糊）**：`durationDays = 65535`（= `0xFFFF`）仅表示"永久"，客户端遇到 `planId = 2` 时**直接置 `isPerpetual = true`、`expiry = null`，不做 `激活日 + durationDays` 的日期加法**；任何代码路径都不得把 65535 当天数用（否则会算出 2179 年的假到期日）。展示层把 `expiry == null` 渲染为"永久"。

**不设画质/设备数档位**（PM §3.2 明确）：画质由本地设置控制，设备绑定由一机一码强制，二者都不是售卖维度。

---

## 3. 客户端本地文件

目录：`%LOCALAPPDATA%\CapyRecorder\`（`C:\Users\<user>\AppData\Local\CapyRecorder\`）。日志：`logs\capyrecorder-yyyyMMdd.log`（单文件 2 MB，保留 5 个）。

### 3.1 `config.json`

```json
{
  "schemaVersion": 1,
  "firstRunAt": "2025-01-15T08:00:00Z",
  "capture": { "mode": "monitor", "monitorIndex": 1, "windowTitle": "", "region": { "x": 0, "y": 0, "width": 1280, "height": 720 } },
  "quality": { "preset": "balanced", "width": 1280, "height": 720, "fps": 30, "jpegQuality": 75 },
  "audio": { "systemAudio": true, "microphone": true, "systemVolume": 1.0, "microphoneVolume": 1.0, "microphoneDeviceIndex": 0, "sampleRate": 48000, "preferNativeRate": false },
  "camera": { "enabled": false, "deviceIndex": 0, "boxWidth": 320, "boxHeight": 180, "corner": "bottomRight", "customX": 0, "customY": 0, "mirrorHorizontal": false },
  "watermark": { "enabled": true, "text": "CapyRecorder {date}", "fontFamily": "Microsoft YaHei", "fontSize": 18, "margin": 16, "position": "bottomRight", "customX": 0, "customY": 0, "opacity": 0.85 },
  "keyboardGuard": { "enabled": false, "blockWinKey": true, "blockWinCombos": true, "blockCtrlEsc": true, "blockAltTab": false, "blockAltF4": false, "blockTaskManager": false },
  "output": { "directory": "C:\\Users\\allen\\Videos\\CapyRecorder", "maxSegmentBytes": 1800000000 },
  "ui": { "language": "zh-CN", "lastOpenTab": "record", "countdownSeconds": 3 },
  "auth": { "appliedConfigVersion": 0 }
}
```

| 字段 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `firstRunAt` | string | 首次写入 | 首次启动时间；**显示名称**在未激活时用它（PM Q-11） |
| `capture.mode` | string | `"monitor"` | `fullscreen`/`monitor`/`window`/`region`（F-05） |
| `capture.monitorIndex` | int | 1 | `0` = 全部显示器；`1..n` = 指定屏 |
| `capture.windowTitle` | string | `""` | `window` 模式的窗口标题匹配串 |
| `capture.region` | object | 1280×720 | `region` 模式的矩形（虚拟屏坐标，偶数化后使用） |
| `quality.preset` | string | `"balanced"` | `smooth`/`balanced`/`hd`/`ultra` → 映射到 `width/height/fps/jpegQuality`（映射表由客户端内置） |
| `quality.width/height` | int | 1280/720 | 偶数；高级参数可覆盖预设 |
| `quality.fps` | int | 30 | 15/20/24/25/30 |
| `quality.jpegQuality` | int | 75 | 1–100；AVI-MJPG 路线用它近似"码率"控制 |
| `audio.*Volume` | number | 1.0 | 0.0–1.0，混音增益 |
| `watermark.text` | string | `CapyRecorder {date}` | 变量：`{date}`→`yyyy-MM-dd`，`{device4}`→设备后四位，`{time}`→`HH:mm:ss` |
| `keyboardGuard.*` | bool | 见上 | 与 PM `requirements.md` §3.1 默认值一致：Win 键/组合键/Ctrl+Esc 开，Alt+Tab、Alt+F4、任务管理器关 |
| `output.directory` | string | 用户视频目录 | 输出目录 |
| `output.maxSegmentBytes` | long | 1.8 GB | 分段阈值（RIFF 上限 4 GiB 的安全值） |
| `ui.countdownSeconds` | int | 3 | 开始录制倒计时（可设 0） |
| `auth.appliedConfigVersion` | int | 0 | 已应用的远端口令配置版本（= `site.json` 的 `admin.passwordVersion`）；`0` = 内置默认 |

> **默认画质档的定位**：首启默认是 `width=1280, height=720, fps=30, jpegQuality=75`——它是**写进 `config.json` 的值**，不是代码常量。1080p/30 保留在预设里可手动选。若后续实测达标，只改首启默认值与预设映射表，契约与验收（AC-11 用显式 1280×720/30）都不用动。

> **AVI-MJPG 路线下不可用的高级参数**：`编码器`、`容器格式`、`关键帧间隔`、独立 `码率` 在 MJPG 全关键帧容器里没有对应实现。UI 必须置灰并给出说明（`architecture.md` §14 记录了与 PM F-09/Q-13 的差异），不得假装生效。

### 3.2 `license.json`（防篡改）

```json
{
  "schemaVersion": 1,
  "deviceCode": "77B8-E35E-C923-F63B",
  "deviceLast4": "F63B",
  "planId": 1,
  "planCode": "monthly",
  "activations": 1,
  "expiry": "2026-03-15",
  "isPerpetual": false,
  "seq": 2,
  "activationCode": "24JP4-XXRWD-F049J-XG9B0-6RVPB",
  "activatedAt": "2025-01-20T10:12:00Z",
  "lastVerifiedAt": "2025-01-21T09:00:00Z",
  "check": "A0C1F8E5B2D73649A4C8E1F0B3D6A927C5E8F1B4D7A0C3E6F9B2D5A8C1E4F7B0"
}
```

| 字段 | 类型 | 说明 |
|---|---|---|
| `deviceCode` | string | 激活时的设备码（4 组形式），换机即失效 |
| `deviceLast4` | string | 后四位，冗余存储便于显示名称/工单（不用于校验） |
| `planId` | int | 1 或 2（码里解出的原值，未知值原样保留并展示"未知套餐"） |
| `planCode` | string | `monthly`/`lifetime`，仅展示 |
| `activations` | int | 本机成功激活（含续费换码）次数，仅统计 |
| `expiry` | string? | **直接取自激活码的绝对到期日**；永久时必须是 `null`（不写假日期），展示为"永久" |
| `isPerpetual` | bool | 码内 `expiryDays = 0xFFFF` 时为 `true` |
| `seq` | int | 码内期次，防回滚单调键（§3.2 校验第 10 步） |
| `activationCode` | string | 最近一次生效的 25 字符码（客服核对用） |
| `activatedAt` | string | **首次**激活时间，续费不覆盖（显示名称用它） |
| `lastVerifiedAt` | string | 最近一次校验/启动时间，用于时间回拨检测（§5.3） |
| `check` | string | 64 位大写 hex HMAC，见 §5 |

> 本文件**不含**任何"码的生成时间"字段：码里只有到期日，`activatedAt` 是本机首次激活时间、`lastVerifiedAt` 是校验时间，二者都不参与授权判定。激活码与到期日以码为准，客户端不做日期推算。

### 3.3 `sessions.json`（媒体库索引）

```json
{
  "schemaVersion": 1,
  "sessions": [
    {
      "sessionId": "6f1a93c2b7e04d5a9c8e2b1f0a3d4c5e",
      "title": "未命名录像 1",
      "files": ["CapyRecorder_20250115_163012_6f1a93.avi"],
      "createdAt": "2025-01-15T16:30:12Z",
      "durationMs": 328400,
      "width": 1280,
      "height": 720,
      "fps": 30,
      "bitrateKbps": 4376,
      "totalBytes": 573450112,
      "hasAudio": true,
      "authorized": false,
      "authExportedAt": null,
      "authRevokedAt": null,
      "stopReason": "userStop"
    }
  ]
}
```

| 字段 | 类型 | 说明 |
|---|---|---|
| `sessionId` | string | Guid `"n"`，唯一；文件名含其前 6 位 |
| `title` | string | 用户可改，默认 `"未命名录像 N"` |
| `files` | string[] | 相对 `output.directory` 的文件名，按分段顺序；**非空** |
| `createdAt` | string | 录制开始时间 |
| `durationMs` | int | 总时长（毫秒，各段之和）；媒体库直接读。**只在本机**，不上传、不提供给管理端 |
| `bitrateKbps` | int | `totalBytes*8/durationMs`（四舍五入）；同样只在本机 |
| `totalBytes` | long | 各段文件大小之和 |
| `width`/`height`/`fps` | int | 录制参数（设置项类，属技术元数据） |
| `hasAudio` | bool | 是否含音轨 |
| `authorized` | bool | 是否已点"授权此视频给管理员查看"（F-16） |
| `authExportedAt` | string? | 授权包生成时间；`null` = 未生成 |
| `authRevokedAt` | string? | 撤销时间；非 `null` 后不再导出（本机） |
| `stopReason` | string | `userStop`/`captureFatal`/`audioFatal`/`diskFull`/`appExit`/`fatal` |

**权限边界（PM F-18 / AC-24 修订后口径）**：用户约束的是"**后台默认不得查看**用户视频、时长与码率"，不是本机存储。因此 `durationMs`/`bitrateKbps` **可以落盘供媒体库展示**，但：

- 绝不上传、不写进任何对外文件（`auth.json` 不含时长/码率，由管理端播放器自行解析）；
- 客户端任何网络请求都不得携带它们（AC-24 前半：抓包不含视频/时长/码率）；
- 管理端未导入授权包时，任何页面都不显示这些值（AC-24 后半）。

`AviProbe.TryGetDuration(path, ...)` 保留为兜底：`sessions.json` 缺失或损坏时用读 AVI 头部的方式恢复显示（不写回文件）。

### 3.4 `tickets.json`

```json
{
  "schemaVersion": 1,
  "lastSyncAt": "2025-01-16T02:10:00Z",
  "tickets": [
    {
      "ticketId": "c3a1e5f70b9d4e2a8c6f1b3d5e7a9c0b",
      "subject": "激活码未收到",
      "category": "activation",
      "status": "open",
      "displayName": "2025-01-20-F63B",
      "createdAt": "2025-01-16T02:10:00Z",
      "updatedAt": "2025-01-16T02:12:30Z",
      "messages": [
        { "messageId": "1a2b3c4d5e6f47a8b9c0d1e2f3a4b5c6", "role": "user", "text": "付款后没收到激活码", "createdAt": "2025-01-16T02:10:00Z" },
        { "messageId": "9f8e7d6c5b4a439281706f5e4d3c2b1a", "role": "admin", "text": "已重发，请用新码", "createdAt": "2025-01-16T02:12:30Z" }
      ]
    }
  ]
}
```

| 字段 | 类型 | 说明 |
|---|---|---|
| `ticketId` | string | Guid `"n"` |
| `category` | string | `activation`/`payment`/`bug`/`other` |
| `status` | string | `open`/`answered`/`closed` |
| `displayName` | string | 显示名称（**不存完整设备码**，AC-25） |
| `messages[].role` | string | `user`/`admin` |
| `messages[].messageId` | string | 去重键：重复导入同一 `messageId` 只留一条 |

### 3.5 `auth.json`（授权包，跟着视频走）

用户在媒体库点"授权此视频给管理员查看"时，写入**该录像所在目录**：

```json
{
  "schemaVersion": 1,
  "deviceLast4": "F63B",
  "displayName": "2025-01-20-F63B",
  "sessionId": "6f1a93c2b7e04d5a9c8e2b1f0a3d4c5e",
  "fileName": "CapyRecorder_20250115_163012_6f1a93.avi",
  "fileSizeBytes": 573450112,
  "authorizedAt": "2025-01-21T09:30:00Z",
  "appVersion": "1.0.0",
  "note": ""
}
```

| 字段 | 类型 | 说明 |
|---|---|---|
| `deviceLast4` | string | 设备码后四位（**不含完整设备码**，AC-22） |
| `displayName` | string | 显示名称，管理端列表直接用 |
| `sessionId` | string | 录像标识 |
| `fileName` | string | 同目录下的视频文件名 |
| `fileSizeBytes` | long | 导出时的文件大小，管理端可核对是否被替换 |
| `authorizedAt` | string | 授权时间 |
| `appVersion` | string | 客户端版本 |

规则：
- **不含时长/码率**：PM 裁定授权包不带这两项，管理端播放器自行解析（减少"授权包里到底放了什么"的解释成本）。加字段即违约。
- **未点击授权 → 目录里不存在任何授权文件**（AC-21）。
- 收录多段录像时每个文件一个 `auth.json` 会重名 → 命名 `auth.{sessionId前6位}.json`；`fileName` 指向具体段。
- 撤销 = 删除本机 `auth.json` 并写 `authRevokedAt`；已发出的副本不可召回（PM R-6）。
- 管理端**只按用户导入的包展示**，不做任何自动发现（无服务端）。

### 3.6 显示名称（F-19 / Q-11 基线）

```
displayName = 使用日期(yyyy-MM-dd) + "-" + deviceLast4
示例：2025-01-20-F63B
```

- 使用日期 = `license.activatedAt` 的 UTC 日期；未激活时用 `config.firstRunAt` 的 UTC 日期。
- 只出现在：工单文本、管理端列表、台账 CSV、授权包。
- **不出现**在：除客户端激活页以外的任何界面（完整设备码只在激活页给用户本人复制）。

### 3.7 `auth-cache.json`（远端站点配置缓存：口令盐与哈希）

```json
{
  "schemaVersion": 1,
  "fetchedAt": "2025-01-21T08:00:00Z",
  "etag": "W/\"abc123\"",
  "admin": {
    "passwordVersion": 2,
    "passwordAlgo": "sha256-salt-prefix",
    "passwordSalt": "c1a9f0d34b7e5628",
    "passwordHash": "3160A4B5D2C8B5A89476AF7EF30FD40EDE3D47A64DB1DC735A16DDA8BAA53CBD",
    "updatedAt": "2025-01-20T00:00:00Z"
  }
}
```

拉取失败（离线/404/超时）→ 用内置默认，界面提示"离线，使用内置密码"（PM AC-03）。缓存文件仅作加速，不做校验权威；`admin` 对象直接来自 `web/data/site.json`（§8.1）。

---

## 4. 共享记录（管理端 + 导出包）

### 4.1 `OrderRecord`

```json
{
  "orderId": "CAPY-2025-0001",
  "displayName": "2025-01-20-F63B",
  "deviceCode": "77B8-E35E-C923-F63B",
  "planId": 1,
  "priceFen": 1000,
  "currency": "CNY",
  "payTxnId": "4200001234202501201234567890",
  "status": "paid",
  "channel": "manual-qr",
  "buyerContact": "wx:capy_user",
  "createdAt": "2025-01-20T10:00:00Z",
  "paidAt": "2025-01-20T10:08:00Z",
  "activationCode": "24JP4-XXRWD-F049J-XG9B0-6RVPB",
  "note": "已核对微信收款"
}
```

| 字段 | 类型 | 约束 |
|---|---|---|
| `orderId` | string | `^CAPY-\d{4}-\d{4}$`，唯一 |
| `displayName` | string | 显示名称（不含完整设备码） |
| `deviceCode` | string? | **只有 `pending`（尚未绑定设备）可为 `null`**；一旦有值即不可修改（改则新建订单）。`paid`/`issued` 必须非空，激活与重发码都依赖它 |
| `payTxnId` | string | 用户填写的微信支付单号；可能与实际不符（PM R-3），需人工核对 |
| `status` | string | **只描述订单**：`pending`/`paid`/`issued`/`refunded`。授权是否过期**不混入**订单状态，那是运行时 S3 判定 |
| `channel` | string | `manual-qr`/`wechat`/`gift`/`other` |
| `activationCode` | string? | 发码后回填 |

### 4.2 `ActivationRecord`（台账，F-22）

```json
{
  "activationId": "7d2c4b1a9e8f4306b5a2c1d0e9f8a7b6",
  "displayName": "2025-01-20-F63B",
  "deviceCode": "77B8-E35E-C923-F63B",
  "planId": 1,
  "expiry": "2026-03-15",
  "isPerpetual": false,
  "seq": 2,
  "activationCode": "24JP4-XXRWD-F049J-XG9B0-6RVPB",
  "issuedAt": "2025-01-20T10:20:00Z",
  "orderId": "CAPY-2025-0001",
  "status": "active",
  "note": ""
}
```

| 字段 | 类型 | 约束 |
|---|---|---|
| `deviceCode` | string | 完整设备码只存在**管理端台账**（生成码必须用它）；不进入工单文本；已发出码对应的记录不可为 `null` |
| `expiry` | string? | **写入码内的绝对到期日**（永久为 `null`）。续费预填时读它算"max(已有到期, 今天) + 30"（`activation.md` §3.9） |
| `isPerpetual` | bool | 是否永久（`expiryDays=0xFFFF`） |
| `seq` | int | 重发时 `+1`，用于防回滚 |
| `status` | string | `active`/`revoked`（撤销后客户端离线感知不到，需人工告知） |
| 唯一键 | — | `(deviceCode, planId, seq)` 唯一；**同参数（含 seq）必得同码**（AC-20） |

> 台账没有独立"码的生成日期"字段：到期日由 `expiry` 表达；`issuedAt` 记录管理员**生成该码的时间**（可审计，**不进码**）。展示与 CSV 的列名统一写「生成时间」。英文键沿用 `issuedAt`（B 已按此实现，改名要两端同步，故不在本轮动）。

**CSV 导出列**（F-22）：`显示名称, 设备码, 套餐, 实付金额(元), 支付单号, 生成时间, 到期日, 激活码, 状态, 备注`。

### 4.3 `ExportBundle`

```json
{
  "schemaVersion": 1,
  "exportedAt": "2025-01-21T03:00:00Z",
  "source": "admin",
  "plans": [],
  "orders": [],
  "activations": [],
  "tickets": []
}
```

导入按主键 upsert（`orderId`/`activationId`/`ticketId`），不删除已有记录；`exportedAt` 更旧的包不覆盖更新的记录。

---

## 5. 防篡改：`license.json` 的 HMAC

### 5.1 派生文件密钥

```
licKey = SHA256( UTF8("CapyRecorder/License/File/v1|" + deviceCode) )      // 32 字节
```

含 `deviceCode` → 整个目录拷到别的机器后 `check` 立刻不成立。

### 5.2 `check` 的计算（字段拼接，禁止依赖 JSON 键序）

```
material = deviceCode + "|" + planId + "|" + expiry + "|"
         + seq + "|" + activations + "|" + activationCode + "|" + activatedAt
check    = HEXUPPER( HMAC-SHA256(licKey, UTF8(material)) )        // 64 字符
```

- `planId`/`seq`/`activations` 用不带前导零的十进制；日期用 `yyyy-MM-dd`；字符串原样；**`expiry` 为 `null`（永久）时该段写空串**（不得写 `9999-12-31` 之类假日期）。
- 校验失败 → `LicenseStatus.Tampered`，按未授权处理（S1，禁止录制），文件改名 `license.bad-{yyyyMMddHHmmss}.json` 保留现场。

### 5.3 时间回拨（PM B8 的处理方式）

每次启动与校验写 `lastVerifiedAt`。若 `UtcNow < lastVerifiedAt`，视为系统时间异常：**按 `lastVerifiedAt` 计算剩余天数**，并提示"系统时间异常"。不引入服务端授时（离线事实）。

---

## 6. 搬运通道

### 6.1 工单文本（**基线通道**，PM B5/AC-27）

用户在客服面板点"复制工单"，剪贴板得到纯文本；管理端"用户问题"页粘贴后按行解析。**格式必须逐字符固定**：

```
[CapyRecorder 工单 v1]
显示名称: 2025-01-20-F63B
设备后四位: F63B
套餐: monthly 到期 2025-02-19
客户端版本: 1.0.0
问题类型: activation
问题描述: 付款后没收到激活码
提交时间: 2025-01-16T02:10:00Z
```

解析规则（管理端）：
1. 首行必须精确等于 `[CapyRecorder 工单 v1]`，否则拒绝并提示。
2. 其余为 `键: 值`，键固定为上面 7 个，顺序固定；多余行并入 `问题描述` 的续行。
3. `问题描述` 允许多行（粘贴时可能被微信换行），解析到下一个 `键:` 行或结尾。
4. `显示名称` 正则 `^\d{4}-\d{2}-\d{2}-[0-9A-F]{4}$`，不合法则整条标为"待人工核对"，不丢弃。
5. 解析结果写入 `tickets`（`category` 由 `问题类型` 映射），`ticketId` 新生成。

### 6.2 URL 载荷（**可选增强**，替代手工粘贴）

编码：UTF-8 minified JSON → **base64url**（RFC 4648 §5，去 `=`）。参数名 `p`，单参数 ≤ 600 字符（QR 版本 ≤ 15、纠错 M）。超长拆 `p1..pn`，每片 `{"v":1,"chunk":i,"of":n,"crc":"<crc32 hex>","data":"<片段>"}`。

| 路由 | 方向 | 用途 |
|---|---|---|
| `index.html#/buy?p=…` | 页面内 | 选套餐后生成订购信息 |
| `index.html#/activate?p=…` | 客户端 → 网页 | 带上设备码请求发码 |
| `admin.html#/tickets?p=…` | 客户端 → 管理端 | 带上结构化工单 |
| `admin.html#/issued?p=…` | 管理端 → 二维码 | 把激活码回给客户端扫 |

`activate` 示例（实测长度 **164**，用这组输入在管理端生成的码应为 `24JP4-XXRWD-F049J-XG9B0-6RVPB`，即 `activation.md` §4.2 向量 2；请求载荷**不带日期**，到期日由管理端生成时决定）：

```json
{"v":1,"t":"activate","device":"77B8-E35E-C923-F63B","plan":1,"seq":2,"order":"CAPY-2025-0001","ts":"2025-01-15T10:15:00Z"}
```

```
eyJ2IjoxLCJ0IjoiYWN0aXZhdGUiLCJkZXZpY2UiOiI3N0I4LUUzNUUtQzkyMy1GNjNCIiwicGxhbiI6MSwic2VxIjoyLCJvcmRlciI6IkNBUFktMjAyNS0wMDAxIiwidHMiOiIyMDI1LTAxLTE1VDEwOjE1OjAwWiJ9
```

`issued` 示例（管理端回传，二维码内容为完整 https URL；实测长度 **116**；`exp` 仅用于界面显示"什么时候到期"，**客户端不得用它替代对码内到期日的校验**）：

```json
{"v":1,"t":"issued","code":"24JP4-XXRWD-F049J-XG9B0-6RVPB","plan":1,"exp":"2026-03-15"}
```

```
eyJ2IjoxLCJ0IjoiaXNzdWVkIiwiY29kZSI6IjI0SlA0LVhYUldELUYwNDlKLVhHOUIwLTZSVlBCIiwicGxhbiI6MSwiZXhwIjoiMjAyNi0wMy0xNSJ9
```

**禁止**把 PAT、管理员口令、手机号放载荷里（URL 会进浏览器历史/剪贴板）。客户端扫到 `issued` 载荷后**仍要走完整校验**，不得因来源是二维码就跳过 MAC/设备绑定/到期日检查。

### 6.3 二维码

- 内容 = 完整 URL（`https://<user>.github.io/CapyRecorder/#/issued?p=…`），不是裸 base64。
- 纠错 M，显示 ≥ 240×240 px。
- 客户端扫描用 OpenCvSharp `Cv2.QRCodeDetector`（复用摄像头管线），用户点"扫码"才开，2 秒超时。

### 6.4 授权包搬运（PM B6/F-17）

用户自行通过微信/邮件把 `auth.json` + 视频文件发给客服；管理端"人工客服聊天右上角 → 查看授权视频"**导入文件**（`<input type=file multiple>` 或拖放），校验 `auth.json` 的 `schemaVersion`/`deviceLast4` 后，用 `URL.createObjectURL` 在 `<video>` 里播放。不导入就看不到（AC-21/AC-23）。

---

## 7. `localStorage` 键表

前缀 `crfp.` + 版本段 `.v1.`，值为 JSON 字符串。

| 键 | 内容 | 谁写 | 说明 |
|---|---|---|---|
| `crfp.v1.orders` | `OrderRecord[]` | admin | 订单 |
| `crfp.v1.activations` | `ActivationRecord[]` | admin | 台账 |
| `crfp.v1.tickets` | `TicketRecord[]` | admin/index | 工单 |
| `crfp.v1.plans` | `PlanRecord[]` | admin | 覆盖 `web/data/plans.json`（本地改价/文案） |
| `crfp.v1.gh.pat` | string | admin | fine-grained PAT；**只在 `admin.html` 读** |
| `crfp.v1.gh.repo` | `{"owner":"…","name":"…","branch":"main"}` | admin | 目标仓库 |
| `crfp.v1.gh.lastSync` | string | admin | 上次同步时间 |
| `crfp.v1.admins` | `{"list":[{"name":"allen","role":"owner","addedAt":"…"}]}` | admin | **名册，不存密码/令牌**；真正凭据是 PAT |
| `crfp.v1.admin.session` | `{"verifiedAt":"2025-01-21T08:00:00Z","expiresAt":"2025-01-21T16:00:00Z","passwordVersion":2}` | admin | 口令校验通过后的**会话标记**。`expiresAt = verifiedAt + 8 小时`（**固定时长，不滑动**：页内刷新续用，满 8 小时必须重新输入）。仅防误触，**不是鉴权**：清掉这个键即可重试口令，改浏览器存储即可伪造 |
| `crfp.v1.ui` | `{"tab":"orders","theme":"auto"}` | 两者 | 界面状态 |
| `crfp.v1.device` | string | index | 最近一次收到的设备码（便于复用） |

规则：
- 只有 `admin.html` 读 PAT；`index.html` 出现读 PAT 的代码视为违规。
- 管理端"登录"= 本文 §8.1 的口令校验 + `crfp.v1.admin.session` 标记；**不存密码明文、不存密码哈希的另一份副本**（哈希在 `site.json` 里，是会随站点发布的公开值，读走也没有额外价值）。
- `crfp.v1.admins` 只是名册（谁在用这台浏览器），**不参与登录判定**，没有密码/令牌字段。
- 清缓存即丢数据（PM R-4），以 CSV / `ExportBundle` 兜底。
- `activations` 超 2000 条时提示导出并清理（`localStorage` ≈ 5 MB）。

---

## 8. 远端配置与管理端 → GitHub 映射

### 8.1 `web/data/site.json` 的 `admin` 对象（口令配置，F-21/F-29/B7）

> 团队裁决（唯一口径）：`site.json` 是**唯一**的口令配置文件（口令不放进任何其它文件），哈希算法 **`sha256-salt-prefix`**，默认口令 `Capybara`。客户端与管理端都已按这个对象实现；字段名以本节为准，改名等于改协议。

```json
{
  "schemaVersion": 1,
  "admin": {
    "passwordVersion": 1,
    "passwordAlgo": "sha256-salt-prefix",
    "passwordSalt": "c1a9f0d34b7e5628",
    "passwordHash": "3160A4B5D2C8B5A89476AF7EF30FD40EDE3D47A64DB1DC735A16DDA8BAA53CBD",
    "updatedAt": "2025-01-20T00:00:00Z"
  },
  "site": { "contactWechat": "…", "contactEmail": "…" }
}
```

| 字段 | 说明 |
|---|---|
| `admin.passwordVersion` | 单调递增。客户端 `auth.appliedConfigVersion` 小于它才更新缓存；管理端比较会话里的 `passwordVersion`，不一致则下次进入管理页时强制重登 |
| `admin.passwordAlgo` | 只支持 `"sha256-salt-prefix"`；其它值 → 配置视为无效，回退内置默认（不猜测别的算法） |
| `admin.passwordSalt` | 16 hex 小写前缀串（示例 `c1a9f0d34b7e5628`）。**不是**逐用户随机盐，只用于避免"裸 sha256(密码)"被彩虹表直接命中 |
| `admin.passwordHash` | `HEXUPPER(SHA256(UTF8(passwordSalt + password)))`，64 hex 大写 |
| `admin.updatedAt` | 生成时间（UTC） |

读端宽容：只依赖 `admin.passwordSalt` / `admin.passwordHash` / `admin.passwordAlgo`；`schemaVersion`、`site`、`updatedAt` 缺失按默认处理，未知键忽略。

**校验函数（两端必须同一实现）**：

```csharp
static bool VerifyPassword(string password, string salt, string expectedHashHex) =>
    CryptographicOperations.FixedTimeEquals(
        Convert.FromHexString(expectedHashHex),
        SHA256.HashData(Encoding.UTF8.GetBytes(salt + password)));
```

```js
const buf = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(salt + pwd));
const h = [...new Uint8Array(buf)].map(b => b.toString(16).padStart(2, "0")).join("").toUpperCase();
// 与 passwordHash 逐字符比较（前端无侧信道意义，定长比较即可）
```

**内置默认（`auth.appliedConfigVersion = 0`）**，用于离线/404 回退：`passwordSalt = "c1a9f0d34b7e5628"`、`passwordHash = 3160A4B5…`、口令 `Capybara`——即上表的值，已核对 `SHA256("c1a9f0d34b7e5628" + "Capybara")` 命中。

改密链路：管理端"安全设置"输入新口令 → 页内算出新的 `passwordSalt/passwordHash` 片段 → 管理员提交 `web/data/site.json` → 部署 → 客户端/管理端下次拉取生效（AC-03）。**口令明文不出页面、不进 URL、不写 localStorage。**

拉取：`GET <pagesBase>/data/site.json`，`HttpClient` 必须 `UseProxy=false`、5 秒超时、`If-None-Match` 用 ETag；失败回退内置并提示离线。本地不保存明文口令。

> **未来可换（本期不实现、不保留任何常量）**：若将来要把口令强度从"防误入"提到"真防护"，应换成慢哈希 KDF（如 Argon2 一类），必须同时改客户端与管理端、升 `passwordVersion`，并按 §9 清旧缓存。当前 `passwordAlgo` 只有 `sha256-salt-prefix` 一个合法值，不要写半套多算法分支。

### 8.2 管理端 → GitHub（可选、非基线）

> 团队拍板：**本期不做 GitHub Issue 自动写入**（客户端没有 token；工单走"复制文本 → 粘贴解析"）。下表仅用于管理员自愿备份台账，不进入任何验收项。

| 本地记录 | 载体 | 映射 |
|---|---|---|
| `ActivationRecord` / `OrderRecord` | 仓库文件 `web/data/activations.json`、`orders.json`（contents API，`sha` 乐观并发，409 重取重试）或 Release 资产 | 仅当仓库 `private == true` 才允许写入（含个人信息） |
| `TicketRecord` | **不写 Issue**（本期不做）。备份方式：`ExportBundle` 导出 JSON / CSV | — |
| 安装包 | Release 资产 | `CapyRecorder-{version}-win-x64.zip` |

管理端登录闸门（团队拍板必须有，F-29/AC-34）：`admin.html` 首屏校验，**未通过不进任何管理页**（生成激活码、用户问题、查看授权视频、安全设置、台账全部拦在登录页后）。校验读 `data/site.json` 的 `admin` 对象（§8.1，与客户端同一算法同一实现），失败回退内置 `Capybara`。通过后写 `crfp.v1.admin.session`，`expiresAt = 当前时间 + 8 小时`（固定时长、不滑动；页内刷新保持登录，满 8 小时或清存储需重登）。**明确写进页面**：这是纯前端校验，只能挡住误入者，不能挡住有心人（改 localStorage 或读 JS 即可绕过）；真正的写操作保护仍依赖 GitHub PAT 权限。页面不得把口令或哈希写进 URL、不得把口令明文写进 localStorage。

---

## 9. 迁移与兼容

| 变更 | 做法 |
|---|---|
| 加字段 | 直接加，读端给默认值，`schemaVersion` 不变 |
| 改语义/删字段 | `schemaVersion += 1`，启动时读旧版 → 重写为新结构，原文件留 `.v1.bak` |
| 激活码载荷变更 | 走 `activation.md` §7 的 `version` 位，与文件 `schemaVersion` 无关 |
| 本地授权丢失 | 用原激活码重新激活即可（MAC 只依赖设备码与载荷）；**换硬件/重装导致设备码变化则必须由管理端重发**（PM R-10） |

---

## 10. 校验清单（B 自查；A 只实现客户端侧同名结构）

- [ ] 所有示例可 `JSON.parse`，字段名与本文一字不差
- [ ] `plans.json` 只有 planId 1、2，价格 1000/2500 分，`durationDays` 30/65535；`name` 为「月度版/永久版」，`label` 为「10 元一个月/25 元永久」
- [ ] 永久（planId=2）时 `license.expiry` 为 `null`，代码里没有任何"65535 天加法"；展示为"永久"
- [ ] 管理端首屏要求口令，校验走 `data/site.json` 的 `admin` 对象（`passwordAlgo/passwordSalt/passwordHash`，失败回退 `Capybara`），会话 8 小时固定、页面明示"纯前端校验、非鉴权"
- [ ] 全文无 `data/auth.json` 作为配置文件的引用（`auth.json` 只指用户授权视频包，§3.5）
- [ ] 工单不做 GitHub Issue 写入；`tickets.json` 无 `ghIssueNumber` 字段
- [ ] 时间全部带 `Z`；日期全部 `yyyy-MM-dd`
- [ ] `priceFen` 全为整数；页面显示时 `/100` 保留 2 位
- [ ] 用向量 2 的输入（设备 `77B8-E35E-C923-F63B` + plan 1 + 到期 `2026-03-15` + seq 2）生成，必须得到 `24JP4-XXRWD-F049J-XG9B0-6RVPB`；三组固定向量以 `activation.md` §4 为准
- [ ] 台账/导出/URL 载荷里**没有**"码的生成时间"字段；管理员操作时间只叫 `issuedAt`（生成时间），不进码
- [ ] 工单文本首行 `[CapyRecorder 工单 v1]` 精确匹配，7 个键顺序固定
- [ ] 显示名称正则 `^\d{4}-\d{2}-\d{2}-[0-9A-F]{4}$`；台账/工单/授权包中不出现完整设备码
- [ ] `auth.json` 导入前校验 `schemaVersion`；未导入时列表为空提示而非报错（AC-21/AC-31）
- [ ] `admin.html` 有 `noindex`；`index.html` 无 PAT 读取；`site.json` 拉取失败走内置口令
- [ ] CSV 导出列与 §4.2 一致（含「生成时间/到期日」），UTF-8 **带 BOM**（Excel 中文不乱码）
- [ ] `sessions.json` 保留 `durationMs`/`bitrateKbps`/`totalBytes`，且这些字段**不出机器**（不上传、不写 `auth.json`、管理端未导入时不显示；§3.3）
