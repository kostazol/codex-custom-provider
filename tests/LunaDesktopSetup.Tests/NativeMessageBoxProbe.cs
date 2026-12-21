using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace LunaDesktopSetup.Tests;

internal sealed class NativeMessageBoxProbe : IDisposable
{
    private const int CloseMessage = 0x0010;
    private const int CommandMessage = 0x0111;
    private const int YesButton = 6;
    private const int NoButton = 7;
    private const uint OwnerWindow = 4;
    private const uint FirstChildWindow = 5;
    private const uint NextSiblingWindow = 2;
    private const uint EnabledPopupWindow = 6;
    private readonly Window window;
    private readonly string expectedTitle;
    private readonly object sync = new();
    private readonly HashSet<IntPtr> observed = [];
    private readonly Dictionary<IntPtr, long> firstSeen = [];
    private readonly List<(string Title, string Message, bool OwnerDisabled, bool DialogActive, bool FocusInsideDialog)> dialogs = [];
    private Timer? watchdog;
    private IntPtr owner;
    private Exception? failure;
    private uint uiThreadId;
    private int polling;
    private int nextConfirmationButton = NoButton;

    public NativeMessageBoxProbe(Window window)
    {
        this.window = window;
        expectedTitle = window.Title;
        window.SourceInitialized += SourceInitialized;
        window.Closed += WindowClosed;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            Attach(handle);
        }
    }

    public IReadOnlyList<(string Title, string Message, bool OwnerDisabled, bool DialogActive, bool FocusInsideDialog)> Dialogs
    {
        get
        {
            lock (sync)
            {
                return dialogs.ToArray();
            }
        }
    }

    public bool OwnerEnabled => owner != IntPtr.Zero && IsWindowEnabled(owner);

    public void AcceptNextConfirmation()
    {
        Interlocked.Exchange(ref nextConfirmationButton, YesButton);
    }

    public void AssertHealthy()
    {
        Exception? recordedFailure;
        lock (sync)
        {
            recordedFailure = failure;
        }

        if (recordedFailure is not null)
        {
            ExceptionDispatchInfo.Capture(recordedFailure).Throw();
        }

        Assert.All(Dialogs, dialog =>
        {
            Assert.Equal(expectedTitle, dialog.Title);
            Assert.False(string.IsNullOrWhiteSpace(dialog.Message));
            Assert.True(dialog.OwnerDisabled, "The native message box must disable its setup owner.");
            Assert.True(dialog.DialogActive, "The native message box must be active on the setup UI thread.");
            Assert.True(dialog.FocusInsideDialog, "Keyboard focus must be inside the native message box.");
        });
    }

    public void Dispose()
    {
        watchdog?.Dispose();
        watchdog = null;
        window.SourceInitialized -= SourceInitialized;
        window.Closed -= WindowClosed;
        Interlocked.Exchange(ref owner, IntPtr.Zero);
    }

    private void SourceInitialized(object? sender, EventArgs e)
    {
        Attach(new WindowInteropHelper(window).Handle);
    }

    private void WindowClosed(object? sender, EventArgs e)
    {
        Dispose();
    }

    private void Attach(IntPtr handle)
    {
        Interlocked.Exchange(ref owner, handle);
        uiThreadId = GetCurrentThreadId();
        watchdog = new Timer(PollOwnedWindow, null, TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50));
    }

    private void ObserveDialog(IntPtr dialog, IntPtr handle, bool force)
    {
        var title = ReadText(dialog);
        var text = ReadMessage(dialog);
        var disabled = !IsWindowEnabled(handle);
        var (activeWindow, focus) = ReadThreadFocus(uiThreadId);
        var active = activeWindow == dialog;
        var focusInside = focus == dialog || IsChild(dialog, focus);
        if (!force && (!disabled || !active || !focusInside || title.Length == 0 || text.Length == 0))
        {
            return;
        }

        lock (sync)
        {
            if (!observed.Add(dialog))
            {
                return;
            }

            dialogs.Add((title, text, disabled, active, focusInside));
        }

        DismissOwnedDialog(dialog, handle);
    }

    private void PollOwnedWindow(object? state)
    {
        if (Interlocked.Exchange(ref polling, 1) != 0)
        {
            return;
        }

        var handle = Interlocked.CompareExchange(ref owner, IntPtr.Zero, IntPtr.Zero);
        var dialog = IntPtr.Zero;
        try
        {
            if (handle == IntPtr.Zero)
            {
                return;
            }

            dialog = FindOwnedDialog(handle);
            if (dialog == IntPtr.Zero)
            {
                return;
            }

            long started;
            lock (sync)
            {
                if (!firstSeen.TryGetValue(dialog, out started))
                {
                    started = Stopwatch.GetTimestamp();
                    firstSeen.Add(dialog, started);
                }
            }

            var timedOut = Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(3);
            ObserveDialog(dialog, handle, timedOut);
            if (timedOut && IsOwnedDialog(dialog, handle))
            {
                RecordFailure(new InvalidOperationException("The owned native message box did not complete observation and dismissal within three seconds."));
                PostMessage(dialog, CloseMessage, IntPtr.Zero, IntPtr.Zero);
            }
        }
        catch (Exception error)
        {
            RecordFailure(error);
            if (IsOwnedDialog(dialog, handle))
            {
                PostMessage(dialog, CloseMessage, IntPtr.Zero, IntPtr.Zero);
            }
        }
        finally
        {
            Interlocked.Exchange(ref polling, 0);
        }
    }

    private void RecordFailure(Exception error)
    {
        lock (sync)
        {
            failure ??= error;
        }
    }

    private static IntPtr FindOwnedDialog(IntPtr handle)
    {
        var popup = GetLastActivePopup(handle);
        if (IsOwnedDialog(popup, handle))
        {
            return popup;
        }

        popup = GetWindow(handle, EnabledPopupWindow);
        return IsOwnedDialog(popup, handle) ? popup : IntPtr.Zero;
    }

    private static bool IsOwnedDialog(IntPtr dialog, IntPtr handle)
    {
        return handle != IntPtr.Zero && dialog != IntPtr.Zero && GetWindow(dialog, OwnerWindow) == handle && ReadClass(dialog) == "#32770";
    }

    private void DismissOwnedDialog(IntPtr dialog, IntPtr handle)
    {
        if (!IsOwnedDialog(dialog, handle))
        {
            return;
        }

        var dismissed = GetDlgItem(dialog, NoButton) == IntPtr.Zero
            ? PostMessage(dialog, CloseMessage, IntPtr.Zero, IntPtr.Zero)
            : PostMessage(dialog, CommandMessage, new IntPtr(Interlocked.Exchange(ref nextConfirmationButton, NoButton)), IntPtr.Zero);
        if (!dismissed)
        {
            RecordFailure(new InvalidOperationException("The test could not dismiss its owned native message box."));
        }
    }

    private static string ReadMessage(IntPtr dialog)
    {
        var texts = new List<string>();
        var child = GetWindow(dialog, FirstChildWindow);
        for (var count = 0; child != IntPtr.Zero && count < 64; count++)
        {
            if (ReadClass(child) == "Static" && ReadText(child) is { Length: > 0 } text)
            {
                texts.Add(text);
            }

            child = GetWindow(child, NextSiblingWindow);
        }

        return string.Join(Environment.NewLine, texts);
    }

    private static string ReadText(IntPtr handle)
    {
        var text = new StringBuilder(4096);
        SendMessageTimeout(handle, 0x000D, new IntPtr(text.Capacity), text, 0x0003, 200, out _);
        return text.ToString();
    }

    private static (IntPtr Active, IntPtr Focus) ReadThreadFocus(uint threadId)
    {
        // GUITHREADINFO begins with two DWORD fields and six HWND fields, followed by RECT.
        var size = 8 + 6 * IntPtr.Size + 16;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(buffer, size);
            if (!GetGUIThreadInfo(threadId, buffer))
            {
                throw new InvalidOperationException("The test could not inspect its UI thread focus. Win32 error " + Marshal.GetLastWin32Error());
            }

            return (Marshal.ReadIntPtr(buffer, 8), Marshal.ReadIntPtr(buffer, 8 + IntPtr.Size));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string ReadClass(IntPtr handle)
    {
        var text = new StringBuilder(256);
        GetClassName(handle, text, text.Capacity);
        return text.ToString();
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr handle, uint command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetLastActivePopup(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDlgItem(IntPtr dialog, int itemId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr handle, uint message, IntPtr wParam, StringBuilder text, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, IntPtr information);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr handle, StringBuilder text, int maximum);
}
