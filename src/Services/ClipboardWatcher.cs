using System;
using System.IO;
using System.Windows;

namespace Island
{
    /// <summary>
    /// 系统剪贴板监听：在岛窗口上挂 <c>AddClipboardFormatListener</c>，变化时 Windows 发
    /// <c>WM_CLIPBOARDUPDATE</c>（由 IslandWindow 的 ShellHook 转进来），这里负责"能不能记、记什么"。
    /// 不用轮询，剪贴板不变时零唤醒。
    /// </summary>
    internal sealed class ClipboardWatcher : IDisposable
    {
        private IntPtr _hwnd;

        public ClipboardWatcher(IntPtr hwnd)
        {
            _hwnd = hwnd;
            if (!Native.AddClipboardListener(hwnd))
                Log.Write("剪贴板监听注册失败 hwnd=" + hwnd);
        }

        public void Dispose()
        {
            try { Native.RemoveClipboardListener(_hwnd); } catch { }
            _hwnd = IntPtr.Zero;
        }

        public static bool IsInternalCopy(IDataObject data)
        {
            try
            {
                return data != null && data.GetDataPresent(ClipboardStore.InternalCopyFormat);
            }
            catch { return false; }
        }

        /// <summary>
        /// 读当前剪贴板文字；不是文字、或者是密码管理器/远程桌面标记为"不要进历史"的内容就返回 null。
        /// 这些排除格式和 Daozai 一致：ExcludeClipboardContentFromMonitorProcessing / Clipboard Viewer Ignore /
        /// CanIncludeInClipboardHistory = 0。
        /// </summary>
        public static string ReadText()
        {
            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null) return null;
                // 自己"点历史再复制"塞进去的标记：别再记一遍
                if (data.GetDataPresent(ClipboardStore.InternalCopyFormat)) return null;
                if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return null;
                if (data.GetDataPresent("Clipboard Viewer Ignore")) return null;
                if (data.GetDataPresent("CanIncludeInClipboardHistory") && !MayInclude(data)) return null;
                if (!data.GetDataPresent(DataFormats.UnicodeText)) return null;
                return data.GetData(DataFormats.UnicodeText) as string;
            }
            catch (Exception ex)
            {
                // 剪贴板被别的程序占着很常见，下一次复制会再来，不需要打扰用户
                Log.Error("ClipboardWatcher.ReadText", ex);
                return null;
            }
        }

        private static bool MayInclude(IDataObject data)
        {
            object v = null;
            try { v = data.GetData("CanIncludeInClipboardHistory"); }
            catch { }

            if (v == null) return true;
            if (v is int) return (int)v != 0;
            if (v is uint) return (uint)v != 0;

            var bytes = v as byte[];
            if (bytes == null)
            {
                var stream = v as Stream;
                if (stream != null)
                {
                    try
                    {
                        var buf = new byte[4];
                        if (stream.Read(buf, 0, 4) >= 4) bytes = buf;
                    }
                    catch { }
                }
            }
            if (bytes != null && bytes.Length >= 4)
                return bytes[0] != 0 || bytes[1] != 0 || bytes[2] != 0 || bytes[3] != 0;
            return true;
        }
    }
}
