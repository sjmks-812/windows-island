using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Island
{
    /// <summary>
    /// 置物架用的文件图标/元信息：走 shell 的 SHGetFileInfo 拿 32×32 大图标，
    /// 结果按路径缓存（同一个文件重复渲染不重复取图标）。图标在 UI 线程取，单次 1–3ms，一屏 5 个可接受。
    /// </summary>
    internal static class FileIcons
    {
        private const uint SHGFI_ICON = 0x00000100;
        private const uint SHGFI_LARGEICON = 0x00000000;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x00000010;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
            ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly Dictionary<string, ImageSource> _icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> _metas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static bool Exists(string path)
        {
            try { return !string.IsNullOrEmpty(path) && (File.Exists(path) || Directory.Exists(path)); }
            catch { return false; }
        }

        /// <summary>32×32 图标；取不到时退回按扩展名的通用图标，再取不到返回 null（页面用首字母/字形兜底）。</summary>
        public static ImageSource Icon(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            ImageSource cached;
            if (_icons.TryGetValue(path, out cached)) return cached;

            ImageSource image = null;
            try
            {
                var info = new SHFILEINFO();
                if (Exists(path))
                {
                    SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(typeof(SHFILEINFO)), SHGFI_ICON | SHGFI_LARGEICON);
                }
                else
                {
                    // 文件已经不在了：按扩展名给一个"这类文件"的通用图标，至少不让格子空着
                    string ext = Path.GetExtension(path);
                    if (string.IsNullOrEmpty(ext)) ext = ".txt";
                    info = new SHFILEINFO();
                    SHGetFileInfo("island-missing" + ext, FILE_ATTRIBUTE_NORMAL, ref info,
                        (uint)Marshal.SizeOf(typeof(SHFILEINFO)), SHGFI_ICON | SHGFI_LARGEICON | SHGFI_USEFILEATTRIBUTES);
                }

                if (info.hIcon != IntPtr.Zero)
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    image = src;
                    DestroyIcon(info.hIcon);
                }
            }
            catch (Exception ex) { Log.Error("FileIcons.Icon", ex); }

            _icons[path] = image;
            return image;
        }

        /// <summary>第二行小字：文件夹 → "文件夹"；文件 → 大小；不存在 → "已丢失"。</summary>
        public static string Meta(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string cached;
            if (_metas.TryGetValue(path, out cached)) return cached;

            string meta = "";
            try
            {
                if (Directory.Exists(path)) meta = "文件夹";
                else if (File.Exists(path))
                {
                    long len = new FileInfo(path).Length;
                    meta = SizeText(len);
                }
                else meta = "已丢失";
            }
            catch { meta = ""; }

            _metas[path] = meta;
            return meta;
        }

        public static string DisplayName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try
            {
                string trimmed = path.TrimEnd('\\', '/');
                string name = Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(name) ? trimmed : name;
            }
            catch { return path; }
        }

        private static string SizeText(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB";
            if (bytes < 1024L * 1024 * 1024) return (bytes / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB";
            return (bytes / 1073741824.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " GB";
        }

        /// <summary>文件真的被移走/删掉后，清掉缓存，下次重新取（页面会显示"已丢失"）。</summary>
        public static void Forget(string path)
        {
            if (path == null) return;
            _icons.Remove(path);
            _metas.Remove(path);
        }
    }
}
