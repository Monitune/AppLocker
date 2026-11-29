using System.Drawing;
using System.Windows.Forms;

namespace AppLock;

/// <summary>程序自身图标（从 exe 的 Win32 资源里取，取不到就用系统盾牌）。</summary>
public static class AppIcon
{
    private static Icon? _value;

    public static Icon Value
    {
        get
        {
            if (_value != null) return _value;
            try
            {
                _value = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Shield;
            }
            catch
            {
                _value = SystemIcons.Shield;
            }
            return _value;
        }
    }
}
