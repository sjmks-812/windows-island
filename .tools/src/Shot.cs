// Shot.cs — 截图工具（验证 UI 用）
// 用法:
//   dotnet exec Shot.dll out.png                     全屏
//   dotnet exec Shot.dll out.png x y w h             指定区域（物理像素）
//   dotnet exec Shot.dll out.png --pid 1234 [pad]    截某个进程的顶层窗口（含阴影留白 pad 默认 24）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Island
{
    public static class ShotTool
    {
        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr p);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        private static readonly IntPtr PerMonitorV2 = new IntPtr(-4);

        public static int Main(string[] args)
        {
            if (args.Length < 1) { Console.WriteLine("usage: Shot.dll <out.png> [x y w h | --pid <pid> [pad]]"); return 2; }
            try { SetProcessDpiAwarenessContext(PerMonitorV2); } catch { }

            string outPath = args[0];
            int x = 0, y = 0, w = 0, h = 0;

            if (args.Length >= 2 && args[0] == "--rect")
            {
                RECT rr;
                if (!TryFindWindow(int.Parse(args[1]), out rr)) { Console.WriteLine("none"); return 1; }
                Console.WriteLine(rr.Left + " " + rr.Top + " " + (rr.Right - rr.Left) + " " + (rr.Bottom - rr.Top));
                return 0;
            }

            if (args.Length >= 8 && args[0] == "--burst")
            {
                // 连拍：--burst <dir> <count> <intervalMs> <x> <y> <w> <h>
                string dir = args[1];
                int count = int.Parse(args[2]);
                int interval = int.Parse(args[3]);
                int bx = int.Parse(args[4]), by = int.Parse(args[5]);
                int bw = int.Parse(args[6]), bh = int.Parse(args[7]);
                System.IO.Directory.CreateDirectory(dir);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < count; i++)
                {
                    using (var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(bx, by, 0, 0, new Size(bw, bh), CopyPixelOperation.SourceCopy);
                        bmp.Save(System.IO.Path.Combine(dir, "f" + i.ToString("00") + ".png"), ImageFormat.Png);
                    }
                    int wait = interval - (int)sw.ElapsedMilliseconds;
                    if (wait > 0) System.Threading.Thread.Sleep(wait);
                }
                Console.WriteLine("burst done in " + sw.ElapsedMilliseconds + "ms");
                return 0;
            }

            if (args.Length >= 3 && args[1] == "--pid")
            {
                int pid = int.Parse(args[2]);
                int pad = args.Length >= 4 ? int.Parse(args[3]) : 24;
                RECT r;
                if (!TryFindWindow(pid, out r)) { Console.WriteLine("no visible top-level window for pid " + pid); return 1; }
                x = r.Left - pad; y = r.Top - pad;
                w = (r.Right - r.Left) + pad * 2; h = (r.Bottom - r.Top) + pad * 2;
                if (x < 0) { w += x; x = 0; }
                if (y < 0) { h += y; y = 0; }
            }
            else if (args.Length >= 5)
            {
                x = int.Parse(args[1]); y = int.Parse(args[2]); w = int.Parse(args[3]); h = int.Parse(args[4]);
            }
            else
            {
                w = GetSystemMetrics(0); h = GetSystemMetrics(1);
            }

            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
                bmp.Save(outPath, ImageFormat.Png);
            }
            Console.WriteLine("saved " + outPath + " (" + w + "x" + h + " at " + x + "," + y + ")");
            return 0;
        }

        private static bool TryFindWindow(int pid, out RECT rect)
        {
            RECT found = new RECT();
            bool ok = false;
            EnumWindows((h, p) =>
            {
                uint wpid;
                GetWindowThreadProcessId(h, out wpid);
                if (wpid != (uint)pid || !IsWindowVisible(h)) return true;
                RECT r;
                if (!GetWindowRect(h, out r)) return true;
                if (r.Right - r.Left < 4 || r.Bottom - r.Top < 4) return true;
                found = r; ok = true;
                return false;
            }, IntPtr.Zero);
            rect = found;
            return ok;
        }
    }
}
