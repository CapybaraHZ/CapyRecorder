using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace CapyRecorder.App.Services.Stub
{
    /// <summary>
    /// Core 未就绪时的占位实现（仅 UseCore=false 时编译）：
    /// 录制与授权动作一律明确失败，不生成任何文件、不伪造 license.json / auth.json。
    /// 设置、媒体库、工单使用本地 JSON（与契约字段一致），因此界面仍可完整查看与操作。
    /// </summary>
    internal sealed class StubServices : IAppServices
    {
        public StubServices()
        {
            Settings = new JsonSettingsGateway();
            Library = new JsonLibraryGateway(() => ServiceHub.Settings?.OutputDirectory);
            Support = new JsonSupportGateway();
            License = new StubLicenseGateway();
            Recording = new StubRecordingGateway();
        }

        public ILicenseGateway License { get; }
        public IRecordingGateway Recording { get; }
        public ILibraryGateway Library { get; }
        public ISupportGateway Support { get; }
        public ISettingsGateway Settings { get; }

        public string RuntimeNote =>
            "UI 占位构建：Core 的录制引擎与授权校验尚未接入（Services/Stub），录制、激活、授权视频均会明确提示未就绪。";
    }

    internal sealed class StubLicenseGateway : ILicenseGateway
    {
        private readonly EntitlementInfo _current = EntitlementInfo.Unlicensed();
        private DeviceIdentity _device;

        public EntitlementInfo Current => _current;

        public EntitlementInfo Reload() => _current;

        public DeviceIdentity Device => _device ??= BuildPlaceholder();

        public LicenseDetails Details => new(null, null, 0);

        public ActivateOutcome Activate(string code)
            => ActivateOutcome.Fail("CAPY-LIC-000",
                "授权校验未就绪：Core 的 ILicenseService 尚未接入，本机未写入任何授权文件。");

        /// <summary>仅用于界面排版的占位设备码（形如真实格式），UI 会标注"占位"。</summary>
        private static DeviceIdentity BuildPlaceholder()
        {
            try
            {
                var raw = $"STUB|{Environment.MachineName}|{Environment.UserName}|{Environment.OSVersion.VersionString}";
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
                var hex = Convert.ToHexString(hash, 0, 8);
                return new DeviceIdentity($"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}", false,
                    "占位设备码（Core 未就绪）");
            }
            catch
            {
                return new DeviceIdentity("0000-0000-0000-0000", true, "占位设备码");
            }
        }
    }

    internal sealed class StubRecordingGateway : IRecordingGateway
    {
#pragma warning disable CS0067 // 占位实现不上报事件
        public event EventHandler<PreviewFrame> PreviewReady;
        public event EventHandler<RecordingStatusInfo> StatsChanged;
        public event EventHandler<EngineErrorInfo> ErrorRaised;
        public event EventHandler<StopInfo> StoppedNaturally;
#pragma warning restore CS0067

        public bool IsRecording => false;
        public bool IsPaused => false;
        public bool SupportsMicrophoneMute => false;

        public IReadOnlyList<MonitorChoice> GetMonitors() => new[]
        {
            new MonitorChoice(1, "主显示器（占位，Core 未就绪）")
        };

        public IReadOnlyList<CameraChoice> GetCameras() => new[]
        {
            new CameraChoice(0, "未接入设备枚举（占位）")
        };

        public Task StartAsync(StartRecordingOptions options)
            => throw new NotReadyException("录制引擎未就绪", "Core 的 RecordingEngine 尚未接入，未创建任何文件。");

        public Task PauseAsync() => throw new NotReadyException("录制引擎未就绪");
        public Task ResumeAsync() => throw new NotReadyException("录制引擎未就绪");
        public Task<StopInfo> StopAsync() => throw new NotReadyException("录制引擎未就绪");

        public void SetMicrophoneMuted(bool muted) { }

        public AudioLevels GetAudioLevels() => new(0, 0, false);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
