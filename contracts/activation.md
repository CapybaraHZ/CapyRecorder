# 激活契约：设备码 / 激活码算法与测试向量

版本 **v1**（载荷 `version` 字段 = 1）· 适用范围：客户端 `CapyRecorder.Core.Licensing` 与 GitHub Pages 管理端 `web/assets/activation.js`
本文件是**唯一事实来源**。两端实现已按本文（绝对到期日版）落地并复核通过，**不得再改格式**。

> 格式裁决（team-lead）：载荷装**绝对到期日**（码内含的唯一日期事实），不装任何生成时间戳；续费顺延由**管理端生成时**计算（§3.9）。套餐只有 `planId 1 = 月度（30 天）`、`2 = 永久`（永久必用 `0xFFFF`），价格与文案不进载荷。

---

## 1. 术语

| 术语 | 定义 |
|---|---|
| 设备码 deviceCode | 机器指纹 SHA256 的前 8 字节，展示为 `XXXX-XXXX-XXXX-XXXX`（16 个十六进制字符，4 组） |
| 设备后四位 | 设备码最后 4 个十六进制字符（= 最后一组），用于显示名称与工单，不暴露完整设备码 |
| 设备标签 deviceTag | 设备码哈希的**前 4 字节**，即前 8 个十六进制字符解码后的 4 字节；写入载荷 → 一机一码的绑定依据 |
| 载荷 payload | 8 字节：version+planId / 到期日 / deviceTag / seq |
| 到期日 expiry | 由管理端在**生成时**确定，以"自 2000-01-01 的天数"写入载荷；客户端只读不推算 |
| 期次 seq | 同设备同套餐每次重发 `+1`，用于防回滚（§3.9） |
| 显示名称 displayName | `yyyy-MM-dd-XXXX`（使用日期 + 设备后四位），见 `data-model.md` §3.6 |

---

## 2. 设备码

### 2.1 组件采集（客户端）

按**固定顺序**采集三项，任一缺失按 §2.2 归零：

| # | 组件 | 来源 | 备注 |
|---|---|---|---|
| 1 | machineGuid | 注册表 `HKLM\SOFTWARE\Microsoft\Cryptography` 的 `MachineGuid`（REG_SZ） | 64 位进程读 64 位视图即可 |
| 2 | boardSerial | WMI `Win32_BaseBoard.SerialNumber`；空/占位则试 `Win32_BIOS.SerialNumber` | 需 `System.Management` 10.0.0 |
| 3 | cpuId | WMI `Win32_Processor.ProcessorId`（第一个实例） | 同型号 CPU 相同，只靠前两项区分机器 |

**不纳入**：计算机名（可改）、磁盘卷序列号（格式化即变）、网卡 MAC（虚拟网卡多）、`Windows ProductId`（可批量重复）。

### 2.2 规范化与占位串

```csharp
public static string NormalizeComponent(string? raw)
{
    if (raw is null) return "0";
    Span<char> buf = stackalloc char[raw.Length];
    int n = 0;
    foreach (char c0 in raw)
    {
        char c = char.ToUpperInvariant(c0);
        if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) buf[n++] = c;
    }
    var s = new string(buf[..n]);
    return Placeholders.Contains(s) ? "0" : s;   // 空串也命中 Placeholders
}

private static readonly HashSet<string> Placeholders = new(StringComparer.Ordinal)
{
    "", "0", "TOBEFILLEDBYOEM", "DEFAULTSTRING", "NONE", "NOTSPECIFIED", "SYSTEMSERIALNUMBER"
};
```

规则（两端必须完全一致）：
1. 仅保留 `A-Z` 与 `0-9`（用 `ToUpperInvariant`，避免土耳其语 `i` 问题）。
2. 空串或命中 7 个占位串之一 → 统一成 `"0"`。这样"主板序列号是 `To be filled by O.E.M.`"与"读不到"得到**同一**设备码。
3. 不截断、不保留分隔符。示例：`"To be filled by O.E.M."` → `TOBEFILLEDBYOEM` → 占位 → `"0"`。

### 2.3 拼接与哈希

```
raw       = "CRFP1|" + norm(machineGuid) + "|" + norm(boardSerial) + "|" + norm(cpuId)
hash      = SHA256(UTF8(raw))          // 32 字节
deviceTag = hash[0..4]                 // 4 字节
hex16     = HEXUPPER(hash[0..8])       // 16 个字符
```

`"CRFP1|"` 是域分隔前缀，**发布后不得修改**；未来换指纹算法用载荷 `version` 升版并双版并存。

### 2.4 显示、复制与解析

- 显示与复制都用分组形式 `B4BE-45EB-CDFD-86DB`（"16 位大写十六进制"指有效字符 16，连字符仅分组）。
- 显示名称取**最后一组**：`B4BE-45EB-CDFD-86DB` → `86DB`。
- 解析（粘贴/管理端输入/工单文本）：`ToUpperInvariant` → 删除非 `0-9A-F` → 长度必须 16。

### 2.5 接口签名（客户端）

```csharp
public static class DeviceCodeComputer
{
    public static DeviceCodeResult Compute();                                  // 读注册表 + WMI，硬超时 800 ms
    public static string ComputeFrom(string machineGuid, string boardSerial, string cpuId);  // 测试路径
    public static bool TryParseTag(string deviceCode, out uint tag);           // 前 8 hex → 4 字节
    public static bool TryParseLast4(string deviceCode, out string last4);
}
public sealed record DeviceCodeResult(string DeviceCode, uint Tag, string Last4, bool HardwareRestricted, string[] Components);
```

---

## 3. 激活码

### 3.1 字母表（Crockford Base32，无 I/L/O/U）

```
idx : 0  1  2  3  4  5  6  7  8  9 10 11 12 13 14 15 16 17 18 19 20 21 22 23 24 25 26 27 28 29 30 31
char: 0  1  2  3  4  5  6  7  8  9  A  B  C  D  E  F  G  H  J  K  M  N  P  Q  R  S  T  V  W  X  Y  Z
```

**输入归一化**（必须先做，两端一致）：`ToUpperInvariant` → `O→0`、`I→1`、`L→1` → **删除所有不在字母表中的字符**（空格、连字符、`U`）→ 长度必须 25。误输入 `U` 会因长度变 24 报 `CAPY-LIC-001`。

### 3.2 载荷布局（8 字节，字节对齐）

| 字节 | 位 | 字段 | 编码 |
|---|---|---|---|
| b0 | [7..4] | version | 固定 `0x1` |
| b0 | [3..0] | planId | 产品语义：`1` = 月度、`2` = 永久；`0` = 未授权（码中不得出现）；`3–15` 为 legacy/未定义。**校验端只要求 MAC 与设备绑定成立，不按 planId 取值拒绝**（否则会作废已发出的向量 3 码，见 §4.3）；生成端 UI 只用 1/2 |
| b1..b2 | 16 | expiryDays | **绝对到期日** = `expiry - 2000-01-01` 的天数，大端 uint16；`0xFFFF` = 永久 |
| b3..b6 | 32 | deviceTag | 设备码哈希前 4 字节，大端 |
| b7 | 8 | seq | 期次 0–255，重发时 `+1` |

- 到期日范围：`2000-01-01` … `2179-06-05`（`0xFFFE`）；`0xFFFF` 专用于永久，**不参与日期运算**。
- **`planId = 2` 的生成规则**：管理端 UI 对"永久版"必须强制 `expiryDays = 0xFFFF`（不允许填日期）。校验端**不**因"planId=2 却带有限到期日"而拒绝——这种码在字段层是合法的，且已发出的向量 1 就是该组合（§4.1）；客户端按到期日照常处理，展示层可提示"永久版但到期日异常，请联系客服"。
- `planId ∈ {3..15}` 同理：码合法，展示"未知套餐"，按到期日处理。
- 为什么不装时间戳：两端实现已按本格式复核通过；"续费从原到期日顺延"由管理端在生成时算（§3.9），码内到期日因此是确定的、可离线验的单一事实。

### 3.3 MAC

```
mac = HMAC-SHA256(key, payload)[0..7]        // 56 bit 截断
```

- 输入**仅** 8 字节 payload：到期日、套餐、设备绑定都因此不可纸面篡改。
- 比较用 `CryptographicOperations.FixedTimeEquals`（C#）/ 常量时间比较（JS）。
- 56 bit 的定位：客户端密钥本来可被逆向，瓶颈不在 MAC 长度；加长会挤占 25 字符预算。

### 3.4 编码：120 bit → 24 字符 + 1 个校验字符

```
codeword = payload(8B) || mac(7B)                  // 15 字节 = 120 bit
body     = 24 × Base32(每 5 bit, MSB-first)
check    = Σ(ALPHABET.IndexOf(body[i])) mod 32     // i = 0..23
display  = (body + check) 按 5 字符分组，用 "-" 连接
```

`check` 是**手抄纠错**用途（挡任意单字符错误与多数换位），不是安全特性。25 字符 = 125 bit 容量 = 120 有效 + 5 校验。

### 3.5 密钥（客户端与管理端必须完全相同）

```
keyText = "CapyRecorder-Activation-Key-v1-DoNotShip"      // 40 个 ASCII 字符
key     = UTF8(keyText)                                    // 40 字节
        = 436170795265636F726465722D41637469766174696F6E2D4B65792D76312D446F4E6F7453686970
SHA256(key) = B679E79D8097E8280A32DA4C233DD407B1A7F96C5AA2B88E6E409B9B90CEE9DD
```

两端启动时**必须**自检 `SHA256(key)` 等于上面的摘要，不符立即报错（防止复制时混入换行/全角字符）。

### 3.6 生成（C#；管理端 JS 逻辑同构）

```csharp
public static string Create(ReadOnlySpan<byte> key, string deviceCode, byte planId, DateOnly? expiry, byte seq = 0)
{
    // 生成端只出 1/2；校验端更宽容（见 §3.7）。expiry = null 表示永久（写 0xFFFF）
    if (planId is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(planId));
    if (!DeviceCodeComputer.TryParseTag(deviceCode, out uint tag)) throw new FormatException("device code");

    int days = expiry is null
             ? 0xFFFF
             : expiry.Value.DayNumber - new DateOnly(2000, 1, 1).DayNumber;
    if (days is < 0 or > 0xFFFF) throw new ArgumentOutOfRangeException(nameof(expiry));
    if (planId == 2 && days != 0xFFFF) throw new ArgumentException("永久版必须用 0xFFFF");   // 仅生成端约束

    Span<byte> payload = stackalloc byte[8];
    payload[0] = (byte)((1 << 4) | planId);
    payload[1] = (byte)(days >> 8);
    payload[2] = (byte)days;
    BinaryPrimitives.WriteUInt32BigEndian(payload[3..], tag);
    payload[7] = seq;

    Span<byte> mac = stackalloc byte[32];
    HMACSHA256.HashData(key, payload, mac);

    Span<byte> codeword = stackalloc byte[15];
    payload.CopyTo(codeword);
    mac[..7].CopyTo(codeword[8..]);

    Span<char> body = stackalloc char[24];
    int acc = 0, bits = 0, wi = 0;
    for (int i = 0; i < 24; i++)
    {
        while (bits < 5) { acc = (acc << 8) | codeword[wi++]; bits += 8; }
        bits -= 5;
        body[i] = Alphabet[(acc >> bits) & 31];
    }
    int sum = 0; foreach (char c in body) sum += Alphabet.IndexOf(c);
    var all = new string(body) + Alphabet[sum % 32];
    return string.Join('-', all.Chunk(5).Select(c => new string(c)));
}
```

**确定性（AC-20）**：同一组输入参数（`deviceCode + planId + expiry + seq`）必得同一串，无随机数、无时间戳。"同设备同套餐重发"若 `seq` 不变则输出完全一致——所以重发时 `seq+1` 才能得到不同的码（§3.9）。这是"参数相同则结果相同"，不是"seq 恒为 0"。

### 3.7 校验（客户端，严格顺序）

```
1) 归一化输入（§3.1）                失败 → CAPY-LIC-001 "格式不正确"
2) 长度 == 25                        失败 → CAPY-LIC-001
3) check 字符比对                    失败 → CAPY-LIC-002 "有误，请核对"
4) 解码 24 字符 → 15 字节
5) 重算 HMAC，FixedTimeEquals        失败 → CAPY-LIC-003 "无效"
6) version != 1                      失败 → CAPY-LIC-003
7) planId == 0                       失败 → CAPY-LIC-003（其余取值 1..15 一律放行，见 §3.2）
8) deviceTag != 本机 tag             失败 → CAPY-LIC-004 "不属于本机"
9) expiryDays != 0xFFFF 且 expiry < 今天(UTC) → CAPY-LIC-005 "已到期"
10) 已存同设备同套餐的 seq：相等 → AlreadyActive（幂等，不改 activatedAt/expiry）
                            更小 → CAPY-LIC-006 "已有更新的码"
                            更大 → 正常写入
11) 通过 → 写 license.json（expiry 直接取自码；永久写 null + isPerpetual=true）
```

日期判定用 **UTC**（`DateOnly.FromDateTime(DateTime.UtcNow)`）。校验链**只有** 11 步（§3.7），没有"生成后 N 天作废"这类时限检查：码能不能用只取决于码内到期日与今天。时间回拨的设备级处理见 `data-model.md` §5.3。

### 3.8 管理端（JS）实现要点

```js
const ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
const KEY_TEXT = "CapyRecorder-Activation-Key-v1-DoNotShip";
// 1) 密钥自检：SHA-256(key) 必须等于 §3.5 摘要（crypto.subtle.digest）
// 2) tag = parseInt(deviceCode.replace(/[^0-9A-Fa-f]/g,"").slice(0,8), 16) >>> 0
// 3) days = Math.floor((Date.UTC(y, m-1, d) - Date.UTC(2000,0,1)) / 86400000)   // 永久传 65535
// 4) payload = Uint8Array([0x10|plan, days>>8&0xFF, days&0xFF, tag>>>24&0xFF, tag>>>16&0xFF, tag>>>8&0xFF, tag&0xFF, seq])
// 5) mac = (await crypto.subtle.sign("HMAC", keyHandle, payload)).slice(0,7)
// 6) 15 字节 → 24 字符（BigInt 一次装载，见 §3.8.1）
// 7) check = Σ(indexOf(body[i])) % 32
```

两个必须注意的坑：
1. `crypto.subtle` 只在**安全上下文**可用（`https://` 或 `http://localhost`）；`file://` 双击打开会得到 `undefined`，页面必须检测并提示。
2. 日期用 `Date.UTC(...)`，不要用本地时区 `new Date()` 差值。

### 3.8.1 已校验的参考实现（临时工程验证，非项目内测试）

```js
const big = codeword15bytes.reduce((a, b) => (a << 8n) | BigInt(b), 0n);   // 120 bit
let body = "";
for (let i = 0; i < 24; i++) {
  const shift = 120n - 5n * BigInt(i + 1);          // MSB-first
  body += ALPHABET[Number((big >> shift) & 31n)];
}
let sum = 0; for (const c of body) sum += ALPHABET.indexOf(c);
const code25 = body + ALPHABET[sum % 32];
const display = [0,1,2,3,4].map(i => code25.slice(i*5, i*5+5)).join("-");
```

> 该片段与 §3.6 的 C# 实现已在仓库外临时工程互相核对（`node` 与 `dotnet run`），对 §4 三组向量逐字符一致；`tests/` 尚未创建，落地以 `tests/CapyRecorder.ContractTests` 为准。

### 3.9 幂等、单调键与续费顺延（管理端职责）

**单调键** = 同 `(deviceCode, planId)` 下的 `seq`。相等 → `AlreadyActive`（不改 `activatedAt`/`expiry`）；更小 → `CAPY-LIC-006`；更大 → 正常写入。

**重发规则**：管理员对同一设备同套餐再生成一码时，`seq = 已有最大值 + 1`（默认 `0` 起）。若管理员手动填了相同 `seq` 与相同到期日，输出必然与上次完全一致（确定性），此时应提示"参数未变，将得到同一激活码"。

**续费顺延（生成时的辅助算法，不在码格式里）**：

```
如果台账存在同设备同套餐记录：
    基准 = max(该记录 expiry（永久则为 null/跳过）, 今天)
    建议 expiry = 基准 + 30 天      // 月度套餐
否则：
    建议 expiry = 今天 + 30 天
永久套餐：expiryDays 恒为 0xFFFF，不做加法
```

管理端把这作为**预填值**，允许管理员手改（例如补几天宽限、或按自然月顺延）。客户端只认码内到期日，因此顺延的正确性完全由管理端预填逻辑负责——这是本格式的已知代价，换来的是码自洽、可离线验、无额外字段。

---

## 4. 测试向量

组成员值虚构、可公开。**两端都必须逐字符比对**。

### 4.1 向量 1（planId 2 + 有限到期日，覆盖"非永久但 planId≠1"的字段组合）

| 项 | 值 |
|---|---|
| machineGuid | `3f2504e0-4f89-11d3-9a0c-0305e82c3301` |
| boardSerial | `PF0ABCDE` |
| cpuId | `BFEBFBFF000906EA` |
| 拼接 raw | `CRFP1|3F2504E04F8911D39A0C0305E82C3301|PF0ABCDE|BFEBFBFF000906EA` |
| SHA256 | `B4BE45EBCDFD86DB3D7BCE9946572AACA31A89DAF093C3DFC63812B6423F1D67` |
| **设备码** | **`B4BE-45EB-CDFD-86DB`**（后四位 `86DB`） |
| deviceTag | `B4BE45EB` |
| planId / 到期日 / seq | `2` / `2027-06-30`（days=10042=`0x273A`）/ `1` |
| payload | `12 27 3A B4 BE 45 EB 01` |
| mac(7B) | `DE 14 D4 D5 DE 1C 94` |
| body24 | `28KKND5Y8QNG3QGMTKAXW74M` |
| check | `6` |
| **激活码** | **`28KKN-D5Y8Q-NG3QG-MTKAX-W74M6`** |

> **为什么向量 1 用 planId=2 却带有限到期日**：该组合是两端实现**已复核通过**的固定向量（不能改，否则两端都要返工测例）。它只用于覆盖"planId 非 1 且 expiry≠0xFFFF"的字段组合；**产品发码时 `planId=2` 必须落 `0xFFFF`**（管理端生成器强制，见 §3.2）；校验端对有限到期日的 planId=2 保持宽容（按到期日走，不判非法）。

### 4.2 向量 2（planId 1 月度）

| 项 | 值 |
|---|---|
| machineGuid | `9a1b7c22-1111-4abc-8def-0123456789ab` |
| boardSerial | `MB-7788-XZ` |
| cpuId | `A50654FF00100F20` |
| 拼接 raw | `CRFP1|9A1B7C2211114ABC8DEF0123456789AB|MB7788XZ|A50654FF00100F20` |
| SHA256 | `77B8E35EC923F63B696282F65FF89FE79DE5C5829DC1CD0B031869F1F10B7241` |
| **设备码** | **`77B8-E35E-C923-F63B`**（后四位 `F63B`） |
| deviceTag | `77B8E35E` |
| planId / 到期日 / seq | `1` / `2026-03-15`（days=9570=`0x2562`）/ `2` |
| payload | `11 25 62 77 B8 E3 5E 02` |
| mac(7B) | `26 5D 82 56 03 63 76` |
| body24 | `24JP4XXRWDF049JXG9B06RVP` |
| check | `B` |
| **激活码** | **`24JP4-XXRWD-F049J-XG9B0-6RVPB`** |

### 4.3 向量 3（planId 1，主板序列号为占位串）

| 项 | 值 |
|---|---|
| machineGuid | `c0ffee00-2222-4bcd-9abc-fedcba987654` |
| boardSerial | `To be filled by O.E.M.`（→ `0`） |
| cpuId | `BFEBFBFF000A0653` |
| 拼接 raw | `CRFP1|C0FFEE0022224BCD9ABCFEDCBA987654|0|BFEBFBFF000A0653` |
| SHA256 | `4EBF4D000FD4F593A691CB2003F0FBC14C440CDB37D15E255E8981DF4612463D` |
| **设备码** | **`4EBF-4D00-0FD4-F593`**（后四位 `F593`） |
| deviceTag | `4EBF4D00` |
| planId / 到期日 / seq | `1` / `2028-12-31`（days=10592=`0x2960`）/ `7` |
| payload | `13 29 60 4E BF 4D 00 07` |
| mac(7B) | `7E 89 C1 09 51 74 0E` |
| body24 | `2CMP0KNZ9M00EZM9R44N2X0E` |
| check | `8` |
| **激活码** | **`2CMP0-KNZ9M-00EZM-9R44N-2X0E8`** |

> 本向量的载荷解出 `planId = 3`（`3–15` 无产品语义），用于验证"校验端不按 planId 拒绝"。它也是两端已复核通过的固定向量，故保留；产品不会生成 planId=3 的码。

### 4.4 负向用例

| # | 输入 | 期望 |
|---|---|---|
| N1 | `28KKN-D5Y8Q-NG3QG-MTKAX-W74MA`（末位改 A） | `CAPY-LIC-002` |
| N2 | 向量 1 的码，设备码换成 `1111-1111-1111-1111` | `CAPY-LIC-004` |
| N3 | 向量 1 的码，校验日期取 `2028-01-01`（晚于 2027-06-30） | `CAPY-LIC-005` |
| N4 | `28KKN-D5Y8Q-NG3QG-MTKAX-W74M`（少一位） | `CAPY-LIC-001` |
| N5 | `28kkn d5y8q ng3qg mtkax w74m6`（小写 + 空格） | 归一化后**通过**（等于向量 1） |
| N6 | `28KK0-D5Y8Q-NG3QG-MTKAX-W74M6`（第 5 位 N→0） | `CAPY-LIC-002` 或 `003` |
| N7 | 向量 1 连点两次激活 | 第二次 `AlreadyActive`，`activatedAt` 不变 |
| N8 | 已有 `seq=1` 后导入 `seq=0` 的码 | `CAPY-LIC-006` |
| N9 | 把某码的 planId 位改成 0（伪造） | `CAPY-LIC-003` 或 `002`（MAC 不成立；planId=0 亦非法） |

---

## 5. 有效期语义

| expiryDays | 语义 | `license.json` |
|---|---|---|
| `0xFFFF` | 永久 | `isPerpetual = true`、`expiry = null`，展示"永久" |
| 正常值 | 到期日**当天仍可用**；`today > expiry` 才拒绝 | `expiry = "yyyy-MM-dd"` |
| `< 2000-01-01` 的值 | 非法（生成器不得产出） | — |

- 不设离线宽限天数；剩余 ≤ 7 天客户端本地提醒（PM F-28，不联网）。
- 续费顺延见 §3.9（管理端预填），客户端不做任何累加。
- 时间回拨：见 `data-model.md` §5.3。

---

## 6. 安全边界（如实告知）

**能做到**：一机一码（载荷绑定设备码哈希前 4 字节）；套餐、到期日、设备绑定都不可纸面篡改（MAC 覆盖）；`license.json` 手工编辑会被文件级 HMAC 发现；旧码回滚受 `seq` 单调约束；重复激活无副作用。

**做不到**：阻挡逆向客户端后自建码（对称密钥在客户端）；识别整机克隆；离线查名单（不知道码是否真由管理员生成）；防系统时间回拨（只能按上次运行时间折算）。

对外措辞统一为"防误用 / 防搬运"，不宣传强 DRM。客户端**不存**管理员口令、PAT、订单列表。

---

## 7. 密钥轮换与迁移

1. 新密钥 `keyText v2`，管理端先同时支持 v1/v2 生成（默认发 v2）。
2. 客户端新版 `verify` 接受 `version ∈ {1,2}`，按载荷 version 选密钥；老客户端继续只认 v1。
3. 已发出的 v1 码永久有效。
4. 若要"码生成后超过 N 天作废"这类能力，**本格式做不到**（载荷没有生成时间戳字段）；必须升 `version` 并扩展字段，届时重算全部向量——不要在现有格式上打补丁。

---

## 8. 双端一致性检查清单

- [ ] 字母表 32 字符逐字复制，无 `I L O U`
- [ ] 占位串 7 项内容相同
- [ ] `CRFP1|` 前缀、组件顺序（guid / board / cpu）
- [ ] 设备码 4 组展示；后四位 = 最后一组
- [ ] epoch = `2000-01-01`，`expiryDays` 大端 16 bit；`0xFFFF` = 永久
- [ ] 生成端对 `planId=2` 强制 `0xFFFF`；校验端不因 planId 取值（1..15）或 plan2 带有限到期日而拒绝
- [ ] `deviceTag` = 哈希前 4 字节 = 设备码前 8 hex
- [ ] `payload[0] = (1<<4) | planId`
- [ ] MAC 输入是 **8 字节 payload**，取前 **7 字节**
- [ ] 24 字符编码 MSB-first
- [ ] `check = Σ(idx 0..23) % 32`
- [ ] 密钥 40 字节 + `SHA256(key)` 自检
- [ ] 归一化：大写、`O→0`、`I/L→1`、删非字母表字符、长度 25
- [ ] 日期全程 UTC；到期判定只看码内到期日与今天
- [ ] 重发时 `seq+1`；`seq` 相等 → `AlreadyActive`
- [ ] 3 组向量逐字符相等；N1–N9 错误码一致
