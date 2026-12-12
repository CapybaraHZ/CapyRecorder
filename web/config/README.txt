CapyRecorder 管理端配置说明（web/config/README.txt）
====================================================

本目录不放代码，只放"改了密码之后怎么办"的说明。
真正的配置在 web/data/site.json。


一、管理端密码是怎么工作的（先读这段，别抱幻想）
------------------------------------------------
1. 管理端（web/admin.html）没有任何服务端，密码校验在浏览器里完成。
   因此它只是"别让人随手点开就生成激活码"，不是账号体系，也不是权限控制。
   任何人下载 admin.js 就能看到校验逻辑；真正需要保密的是激活密钥，而它同样内置在
   web/assets/activation.js 里。整套方案对外只能说"防误用 / 防搬运"，不是强 DRM。

2. 默认密码是 Capybara（区分大小写），对应 web/data/site.json 里：

     "admin": {
       "passwordVersion": 1,
       "passwordAlgo": "sha256-salt-prefix",
       "passwordSalt": "c1a9f0d34b7e5628",
       "passwordHash": "3160A4B5D2C8B5A89476AF7EF30FD40EDE3D47A64DB1DC735A16DDA8BAA53CBD"
     }

   passwordAlgo = "sha256-salt-prefix" 的定义：
     passwordHash = HEXUPPER( SHA-256( UTF8( passwordSalt + 明文密码 ) ) )
   即"盐在前、密码在后"直接拼接后求 SHA-256，输出 64 位大写十六进制。
   这是**非密码学强度的 KDF**（无迭代、无内存硬化）。它能防止"密码明文躺在仓库里"，
   但不能防离线暴力破解。请用足够长的密码，不要复用你在别处用的密码。

3. 登录成功后，会话存在浏览器 localStorage 键 crfp.v1.admin.session，有效期 8 小时；
   换浏览器、清缓存、无痕窗口都会失效。这同样是纯前端行为。

4. 攻击者不输入密码也能绕过：打开 admin.html 后在开发者工具里把 gate 去掉即可。
   所以"改密码"唯一实际收益是：防止旁人借你的电脑顺手生成激活码。
   如果你需要真正的访问控制，唯一办法是别把管理端放在公开 Pages 上（见第五节）。


二、改密码的三种做法
--------------------
做法 A（推荐，页面里点）：在管理端 → 安全设置 → 输入新密码两次 →
  - 勾选"同时把新密码应用到这个浏览器"：立刻在本浏览器生效，仅本浏览器。
  - 不勾选：页面给出 password.json 片段，你手动合并到 site.json 并提交。

做法 B（手动）：本地算哈希再改 site.json。PowerShell 5.1 / 7 均可：

  $salt = -join ((1..16) | ForEach-Object { '{0:x}' -f (Get-Random -Max 16) })
  $pwd  = 'your-new-password'
  $sha  = [System.Security.Cryptography.SHA256]::Create()
  $bytes = [System.Text.Encoding]::UTF8.GetBytes($salt + $pwd)
  $hash = ($sha.ComputeHash($bytes) | ForEach-Object { $_.ToString('x2') }) -join ''
  $hash.ToUpper()
  "salt=$salt"
  "hash=$hash"

  把得到的 salt / hash 写进 site.json，并把 passwordVersion 加 1（便于你自己记录改过几次）。
  注意：salt 是 16 个十六进制字符（8 字节），hash 是 64 位大写十六进制。两者都不要带空格。

做法 C（忘记密码）：把 site.json 的 admin 节点整段删掉或改回上面的默认值即可恢复 Capybara；
  如果忘了本浏览器内改过的密码（crfp.v1.admin.password），在浏览器控制台执行
    localStorage.removeItem('crfp.v1.admin.password')
  然后刷新——就会回到 site.json（或默认）的密码。


三、改完必须做的事
------------------
1. 把 site.json 提交到仓库（GitHub Pages 只认仓库里的文件，本地改 localStorage 不影响别人）。
2. 等 Pages 重新部署（Actions 绿勾，或分支模式下 1–2 分钟）。
3. 用**无痕窗口**打开 admin.html 验证：
   - 旧密码登录失败；
   - 新密码登录成功。
   无痕窗口的 localStorage 是独立的，正好用来排除"本浏览器残留的旧配置"干扰。
4. 改密码不影响已经发出去的激活码（激活码只依赖设备码 + 套餐 + 到期日 + seq + 密钥）。


四、site.json 其它字段
----------------------
contact.wechat / contact.email   用户侧页面显示的客服联系方式（点击可复制）
contact.hours                    服务时间文案
announcement.enabled / level     首页/管理端顶部公告（level: info | warning | danger）
announcement.text                公告正文（纯文本）
product.version                  客户端版本号文案（仅展示）
product.tagline                  首页一句话说明

改这些不需要动密码；保存后刷新页面即可（Pages 上要等部署完成）。


五、如果确实需要真正的访问控制
------------------------------
本项目的基线（docs/requirements.md R-2 / Q-10）明确接受"管理端纯前端校验"这一取舍。
若要更强的保证，可选路径（都需要额外基建，不在本期范围）：
  - 把仓库设为 private，用 GitHub Pages 的访问控制（需要组织版）；
  - 或把管理端部署在内网 / 本机（打包脚本 packaging/deploy-pages.ps1 也可用于本地目录）；
  - 或引入服务端签发（激活码改非对称签名或在线名单），见 contracts/activation.md §7。
