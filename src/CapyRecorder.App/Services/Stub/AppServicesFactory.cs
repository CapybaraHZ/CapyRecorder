using CapyRecorder.App.Services.Stub;

namespace CapyRecorder.App.Services
{
    internal static class AppServicesFactory
    {
        public static IAppServices Create() => new StubServices();
    }
}
