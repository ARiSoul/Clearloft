using static Clearloft.Agent.NativeMethods;

namespace Clearloft.Agent;

/// <summary>One item of the tray menu. A separator has no id and no text.</summary>
internal sealed record TrayMenuItem(int Id, string Text, bool Checked = false, bool Separator = false);

/// <summary>
/// The agent's icon in the notification area (version 4 behaviour). Its events arrive at the owner window as
/// the callback message; a chosen menu item arrives as <c>WM_COMMAND</c> with the item id.
/// </summary>
internal sealed unsafe class TrayIcon : IDisposable
{
    private const uint IconId = 1;
    private const string Tooltip = "Clearloft";

    private readonly nint _hwnd;
    private readonly uint _callbackMessage;
    private readonly nint _icon;
    private readonly bool _ownsIcon;
    private bool _added;

    /// <param name="hwnd">The window that receives the icon's callback messages.</param>
    /// <param name="callbackMessage">The message id for the icon's events.</param>
    /// <param name="iconPath">The .ico file. When it cannot be loaded, the standard application icon is used.</param>
    public TrayIcon(nint hwnd, uint callbackMessage, string iconPath)
    {
        _hwnd = hwnd;
        _callbackMessage = callbackMessage;
        _icon = File.Exists(iconPath)
            ? LoadImage(0, iconPath, IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), LR_LOADFROMFILE)
            : 0;
        _ownsIcon = _icon != 0;
        if (_icon == 0)
        {
            _icon = LoadIcon(0, IDI_APPLICATION);
        }
    }

    /// <summary>Shows the icon. Safe to call again, for example after Explorer restarts.</summary>
    public void Add()
    {
        NOTIFYICONDATAW data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = _callbackMessage;
        data.hIcon = _icon;
        Copy(Tooltip, data.szTip, 128);

        // When the shell still has the icon, NIM_ADD fails: update it instead, so there is never a second one.
        _added = Shell_NotifyIcon(NIM_ADD, &data) || Shell_NotifyIcon(NIM_MODIFY, &data);
        if (_added)
        {
            data.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, &data);
        }
    }

    /// <summary>Takes the icon away.</summary>
    public void Remove()
    {
        if (!_added)
        {
            return;
        }

        NOTIFYICONDATAW data = NewData();
        Shell_NotifyIcon(NIM_DELETE, &data);
        _added = false;
    }

    /// <summary>Shows a notice from the icon. A click on it arrives as <c>NIN_BALLOONUSERCLICK</c>.</summary>
    /// <returns>True when the shell took the notice; false when the icon is not there (for example Explorer restarts).</returns>
    public bool ShowNotice(string title, string text)
    {
        if (!_added)
        {
            return false;
        }

        NOTIFYICONDATAW data = NewData();
        data.uFlags = NIF_INFO;
        data.dwInfoFlags = NIIF_INFO;
        Copy(title, data.szInfoTitle, 64);
        Copy(text, data.szInfo, 256);
        return Shell_NotifyIcon(NIM_MODIFY, &data);
    }

    /// <summary>Shows the menu at the given screen point and returns when it closes.</summary>
    public void ShowMenu(IReadOnlyList<TrayMenuItem> items, int x, int y)
    {
        nint menu = CreatePopupMenu();
        if (menu == 0)
        {
            return;
        }

        try
        {
            foreach (TrayMenuItem item in items)
            {
                if (item.Separator)
                {
                    AppendMenu(menu, MF_SEPARATOR, 0, null);
                }
                else
                {
                    AppendMenu(menu, MF_STRING | (item.Checked ? MF_CHECKED : 0), (nuint)item.Id, item.Text);
                }
            }

            // The documented rule for notification-area menus: the owner must be in the foreground, or the menu
            // does not close when the user clicks elsewhere; and a posted message afterwards lets it close cleanly.
            SetForegroundWindow(_hwnd);
            TrackPopupMenuEx(menu, TPM_RIGHTBUTTON, x, y, _hwnd, 0);
            PostMessage(_hwnd, WM_NULL, 0, 0);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        Remove();
        if (_ownsIcon)
        {
            DestroyIcon(_icon);
        }
    }

    private NOTIFYICONDATAW NewData() => new()
    {
        cbSize = (uint)sizeof(NOTIFYICONDATAW),
        hWnd = _hwnd,
        uID = IconId,
    };

    /// <summary>Copies the text into a fixed buffer, cut to fit, with a terminating null.</summary>
    private static void Copy(string text, char* buffer, int capacity)
    {
        int length = Math.Min(text.Length, capacity - 1);
        text.AsSpan(0, length).CopyTo(new Span<char>(buffer, capacity));
        buffer[length] = '\0';
    }
}
