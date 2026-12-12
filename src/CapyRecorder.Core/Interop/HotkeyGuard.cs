using System.Runtime.InteropServices;

namespace CapyRecorder.Core.Interop;

/// <summary>
/// 按键限制开关（默认全开）。语义说明：
/// <list type="bullet">
/// <item><see cref="BlockWinKey"/>：屏蔽 Win 键本身，因此 Win / Win+D / Win+E / Win+R 全部失效。</item>
/// <item><see cref="BlockWinShortcuts"/>：保留字段；both 为 true 时才阻止 Win 组合键（实现上等同屏蔽 Win 键）。</item>
/// <item>固定保留 <c>Ctrl+Alt+Shift+F12</c> 一键解除，不受任何开关影响。</item>
/// </list>
/// </summary>
public sealed record HotkeyGuardOptions(
    bool BlockWinKey = true,
    bool BlockWinShortcuts = true,
    bool BlockCtrlEsc = true,
    bool BlockAltTab = true,
    bool BlockAltF4 = true,
    bool BlockCtrlShiftEsc = true);

/// <summary>
/// 低级键盘钩子（WH_KEYBOARD_LL）按键限制，用于录制中屏蔽 Win 键、Win+D/E/R、Ctrl+Esc、Alt+Tab、Alt+F4、Ctrl+Shift+Esc。
///
/// 实现要点：
/// - 钩子必须装在<b>领有消息泵的线程</b>上，因此在独立后台线程里 SetWindowsHookEx + GetMessage 循环；
/// - 录制停止/异常时必须卸载（<see cref="Dispose"/> → PostThreadMessage(WM_QUIT) → UnhookWindowsHookEx）；
/// - 回调里只做按键判定，绝不做耗时操作（否则整机输入卡顿）；
/// - 回调内任何异常都必须吞掉并放行，否则会崩进程。
/// 固定后门：<c>Ctrl+Alt+Shift+F12</c> 解除限制（并触发 <see cref="UnlockRequested"/>）。
/// </summary>
public sealed class HotkeyGuard : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_QUIT = 0x0012;

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;   // Alt
    private const int VK_ESCAPE = 0x1B;
    private const int VK_TAB = 0x09;
    private const int VK_F4 = 0x73;
    private const int VK_F12 = 0x7B;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;

    private readonly HotkeyGuardOptions _options;
    private readonly ManualResetEventSlim _ready = new(false);

    private Thread _thread;
    private uint _threadId;
    private IntPtr _hook = IntPtr.Zero;
    private volatile bool _enabled = true;
    private volatile bool _disposed;
    private bool _installFailed;

    // 必须留引用：委托被 GC 回收会让钩子回调变成野指针
    private HookProcDelegate _procDelegate;

    public HotkeyGuard(HotkeyGuardOptions options = null)
    {
        _options = options ?? new HotkeyGuardOptions();
    }

    /// <summary>安装成功且钩子已就位。</summary>
    public bool IsInstalled { get; private set; }

    /// <summary>钩子安装失败的原因（安装成功时为 null）。</summary>
    public string LastError { get; private set; }

    /// <summary>解除请求：用户按了 Ctrl+Alt+Shift+F12。</summary>
    public event EventHandler UnlockRequested;

    /// <summary>临时开关（不影响钩子是否安装）。设为 false 后按键全部放行。</summary>
    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>在当前进程里安装钩子。失败返回 false（不抛异常），录制仍可继续。</summary>
    public bool TryInstall()
    {
        if (IsInstalled) return true;
        if (_disposed) return false;

        _thread = new Thread(MessageLoop)
        {
            IsBackground = true,
            Name = "CapyRecorder.HotkeyGuard"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        if (!_ready.Wait(TimeSpan.FromSeconds(3)) || _hook == IntPtr.Zero)
        {
            LastError = _installFailed ? "SetWindowsHookEx 失败（可能被安全软件拦截）" : "钩子线程未就绪";
            IsInstalled = false;
            StopThread();
            return false;
        }

        IsInstalled = true;
        return true;
    }

    private void MessageLoop()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            _procDelegate = HookProc;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _procDelegate, GetModuleHandle(null), 0);
            if (_hook == IntPtr.Zero)
            {
                _installFailed = true;
                _ready.Set();
                return;
            }

            _ready.Set();

            while (!_disposed)
            {
                int result = GetMessage(out MSG msg, IntPtr.Zero, 0, 0);
                if (result <= 0) break;   // 0 = WM_QUIT，-1 = 错误
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch
        {
            _installFailed = true;
            _ready.Set();
        }
        finally
        {
            if (_hook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_hook); } catch { }
                _hook = IntPtr.Zero;
            }

            IsInstalled = false;
        }
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && _enabled && !_disposed)
            {
                int msg = wParam.ToInt32();
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                if (isDown)
                {
                    var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    int vk = (int)info.vkCode;

                    bool ctrl = IsDown(VK_CONTROL);
                    bool shift = IsDown(VK_SHIFT);
                    bool alt = IsDown(VK_MENU);

                    // 固定后门：Ctrl+Alt+Shift+F12 → 解除限制（先放行，再通知上层）
                    if (vk == VK_F12 && ctrl && alt && shift)
                    {
                        _enabled = false;
                        try { UnlockRequested?.Invoke(this, EventArgs.Empty); } catch { }
                        return CallNextHookEx(_hook, nCode, wParam, lParam);
                    }

                    if (ShouldBlock(vk, ctrl, shift, alt))
                    {
                        return new IntPtr(1);   // 吞掉该键，不传给后续窗口
                    }
                }
            }
        }
        catch
        {
            // 钩子回调里的异常绝不能冒泡到 native 栈
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private bool ShouldBlock(int vk, bool ctrl, bool shift, bool alt)
    {
        switch (vk)
        {
            case VK_LWIN:
            case VK_RWIN:
                return _options.BlockWinKey || _options.BlockWinShortcuts;

            case VK_ESCAPE:
                if (ctrl && shift && _options.BlockCtrlShiftEsc) return true;
                if (ctrl && _options.BlockCtrlEsc) return true;
                return false;

            case VK_TAB:
                return alt && _options.BlockAltTab;

            case VK_F4:
                return alt && _options.BlockAltF4;

            default:
                return false;
        }
    }

    private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void StopThread()
    {
        var thread = _thread;
        if (thread == null) return;

        if (_threadId != 0)
        {
            try { PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); } catch { }
        }

        if (thread.IsAlive && thread.ManagedThreadId != Environment.CurrentManagedThreadId)
        {
            thread.Join(TimeSpan.FromSeconds(1));
        }

        _thread = null;
        _threadId = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _enabled = false;

        // 先让消息泵退出（finally 里会 UnhookWindowsHookEx），确保录制停止/异常时钩子一定被卸载
        StopThread();
        IsInstalled = false;
        _ready.Dispose();
    }

    // ---------------- Win32 ----------------

    private delegate IntPtr HookProcDelegate(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProcDelegate lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);
}
