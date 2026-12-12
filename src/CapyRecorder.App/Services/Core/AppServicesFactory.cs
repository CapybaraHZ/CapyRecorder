using CapyRecorder.App.Services.Core;

namespace CapyRecorder.App.Services
{
    internal static class AppServicesFactory
    {
        public static IAppServices Create() => new CoreServices();
    }
}
