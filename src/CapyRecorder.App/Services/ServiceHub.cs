using System;

namespace CapyRecorder.App.Services
{
    /// <summary>
    /// 服务定位（进程级单例）。AppServicesFactory 有两份实现：
    /// Services/Stub（UseCore=false）与 Services/Core（UseCore=true），编译时只保留其一。
    /// </summary>
    public static class ServiceHub
    {
        private static IAppServices _services;

        public static IAppServices Services
        {
            get
            {
                _services ??= AppServicesFactory.Create();
                return _services;
            }
        }

        /// <summary>当前生效的设置快照（启动时加载，保存时更新），供媒体库解析输出目录等使用。</summary>
        public static AppSettings Settings { get; set; }

        public static void LoadSettings()
        {
            try
            {
                Settings = Services.Settings.Load();
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Error("ServiceHub.LoadSettings", ex);
                Settings = new AppSettings().Normalize();
            }
        }

        public static bool SaveSettings()
        {
            try
            {
                Services.Settings.Save(Settings);
                return true;
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Error("ServiceHub.SaveSettings", ex);
                return false;
            }
        }
    }
}
