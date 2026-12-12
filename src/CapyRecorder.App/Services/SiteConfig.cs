using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CapyRecorder.App.Services
{
    /// <summary>随包（或本地数据目录）的站点配置：客服联系方式、默认密码校验值。</summary>
    public sealed class SiteConfig
    {
        public ProductInfo Product { get; set; } = new();
        public ContactInfo Contact { get; set; } = new();
        public AdminInfo Admin { get; set; } = new();

        public sealed class ProductInfo
        {
            public string Name { get; set; }
            public string NameZh { get; set; }
            public string Version { get; set; }
            public string Tagline { get; set; }
        }

        public sealed class ContactInfo
        {
            public string Wechat { get; set; }
            public string Email { get; set; }
            public string Hours { get; set; }
        }

        public sealed class AdminInfo
        {
            public int PasswordVersion { get; set; }
            public string PasswordAlgo { get; set; }
            public string PasswordSalt { get; set; }
            public string PasswordHash { get; set; }
            public string PasswordHint { get; set; }
        }

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static SiteConfig _cached;
        private static string _source;

        /// <summary>配置来源说明，登录页底部与设置页展示，便于排查"密码为什么不对"。</summary>
        public static string SourceDescription => _source ?? "未加载";

        public static SiteConfig Current => _cached ??= LoadCore();

        public static void Reload()
        {
            _cached = null;
            _source = null;
            _ = Current;
        }

        private static SiteConfig LoadCore()
        {
            // 1) 用户本地覆盖（管理员把最新 site.json 放到数据目录，无需重装）
            var local = Path.Combine(Infrastructure.AppPaths.DataDirectory, "site.json");
            var fromLocal = TryRead(local, "本地配置 " + local);
            if (fromLocal != null) return fromLocal;

            // 2) 随包配置
            var bundled = Infrastructure.AppPaths.BundledSiteConfig;
            var fromBundle = TryRead(bundled, "随包配置");
            if (fromBundle != null) return fromBundle;

            // 3) 内置默认（Capybara）
            _source = "内置默认（未找到 site.json，离线模式）";
            return new SiteConfig
            {
                Product = new ProductInfo { Name = Infrastructure.AppInfo.ProductName, NameZh = Infrastructure.AppInfo.ProductNameZh, Version = Infrastructure.AppInfo.Version },
                Contact = new ContactInfo { Wechat = "请向管理员索取客服微信", Email = "请向管理员索取客服邮箱", Hours = "工作日 10:00–20:00（人工回复，非即时）" },
                Admin = new AdminInfo
                {
                    PasswordVersion = 0,
                    PasswordAlgo = "sha256-plain",
                    PasswordSalt = string.Empty,
                    PasswordHash = Sha256Hex("Capybara"),
                    PasswordHint = "默认密码 Capybara"
                }
            };
        }

        private static SiteConfig TryRead(string path, string label)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var json = File.ReadAllText(path, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<SiteConfig>(json, Options);
                if (cfg == null) return null;
                _source = label;
                return cfg;
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Warn($"读取 site.json 失败：{path} / {ex.Message}");
                return null;
            }
        }

        public static string Sha256Hex(string text)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty));
            return Convert.ToHexString(bytes);
        }
    }

    /// <summary>
    /// 登录校验：优先使用管理端下发的密码配置（salt + SHA256），缺失时回退内置默认密码 Capybara。
    /// 校验值只在本地比对，不上报任何内容。
    /// </summary>
    public static class PasswordGate
    {
        private const string BuiltinPassword = "Capybara";

        public static bool UsingBuiltinConfig => string.IsNullOrWhiteSpace(SiteConfig.Current.Admin?.PasswordHash);

        public static bool Verify(string input, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(input))
            {
                error = "请输入密码";
                return false;
            }

            var admin = SiteConfig.Current.Admin;
            try
            {
                if (admin != null && !string.IsNullOrWhiteSpace(admin.PasswordHash))
                {
                    var algo = admin.PasswordAlgo ?? "sha256-salt-prefix";
                    var computed = algo.Equals("sha256-plain", StringComparison.OrdinalIgnoreCase)
                        ? SiteConfig.Sha256Hex(input)
                        : SiteConfig.Sha256Hex((admin.PasswordSalt ?? string.Empty) + input);

                    // 有配置时只认配置哈希：管理员改过密码后旧默认密码必须失效（AC-03）
                    if (string.Equals(computed, admin.PasswordHash?.Trim(), StringComparison.OrdinalIgnoreCase))
                        return true;

                    error = "密码错误";
                    return false;
                }

                // 完全无配置：只接受内置默认密码
                if (string.Equals(input, BuiltinPassword, StringComparison.Ordinal)) return true;
                error = "密码错误";
                return false;
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Error("PasswordGate.Verify", ex);
                error = "登录校验异常，请查看日志";
                return false;
            }
        }
    }
}
