// Mouse.cs — 用 SendInput 产生"真实"鼠标事件（SetCursorPos 不会触发 WM_MOUSEMOVE，做 UI 自动化测试要靠它）
// 用法: dotnet exec .tools/bin/Mouse.dll move <x> <y> | click <x> <y> | down | up | get
using System;
using System.Runtime.InteropServices;

namespace Island
{
    public static class MouseTool
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint Type;
            public MOUSEINPUT Mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int Dx;
            public int Dy;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr v);

        private const uint InputMouse = 0;
        private const uint Move = 0x0001;
        private const uint LeftDown = 0x0002;
        private const uint LeftUp = 0x0004;
        private const uint Wheel = 0x0800;
        private const uint Absolute = 0x8000;
        private const uint VirtualDesk = 0x4000;

        public static int Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            if (args.Length == 0) { Usage(); return 2; }

            switch (args[0])
            {
                case "get":
                    POINT p;
                    GetCursorPos(out p);
                    Console.WriteLine(p.X + " " + p.Y);
                    return 0;
                case "move":
                    MoveTo(int.Parse(args[1]), int.Parse(args[2]));
                    return 0;
                case "click":
                    MoveTo(int.Parse(args[1]), int.Parse(args[2]));
                    System.Threading.Thread.Sleep(120);
                    Click();
                    return 0;
                case "wheel":
                    // wheel <x> <y> <notches>：正数 = 向前滚（页面向上/上一页），负数 = 向后滚（下一页）
                    MoveTo(int.Parse(args[1]), int.Parse(args[2]));
                    System.Threading.Thread.Sleep(120);
                    ScrollWheel(int.Parse(args[3]));
                    return 0;
                case "down":
                    Send(new INPUT { Type = InputMouse, Mi = new MOUSEINPUT { Flags = LeftDown } });
                    return 0;
                case "up":
                    Send(new INPUT { Type = InputMouse, Mi = new MOUSEINPUT { Flags = LeftUp } });
                    return 0;
                default:
                    Usage();
                    return 2;
            }
        }

        private static void Usage()
        {
            Console.WriteLine("usage: Mouse.dll move x y | click x y | wheel x y notches | down | up | get");
        }

        private static void MoveTo(int x, int y)
        {
            int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
            var input = new INPUT
            {
                Type = InputMouse,
                Mi = new MOUSEINPUT
                {
                    Dx = (int)Math.Round(x * 65535.0 / (w - 1)),
                    Dy = (int)Math.Round(y * 65535.0 / (h - 1)),
                    Flags = Move | Absolute | VirtualDesk
                }
            };
            Send(input);
            // SendInput 绝对坐标只在多屏/虚拟桌面下精确；单屏时再兜底校正一次
            SetCursorPos(x, y);
        }

        private static void Click()
        {
            Send(new INPUT { Type = InputMouse, Mi = new MOUSEINPUT { Flags = LeftDown } });
            System.Threading.Thread.Sleep(40);
            Send(new INPUT { Type = InputMouse, Mi = new MOUSEINPUT { Flags = LeftUp } });
        }

        /// <summary>滚轮：一格 = 120（WHEEL_DELTA），正数向前滚（内容向上/上一页）。</summary>
        private static void ScrollWheel(int notches)
        {
            int amount = notches * 120;
            Send(new INPUT
            {
                Type = InputMouse,
                Mi = new MOUSEINPUT { MouseData = unchecked((uint)amount), Flags = Wheel }
            });
        }

        private static void Send(INPUT input)
        {
            INPUT[] arr = { input };
            uint sent = SendInput(1, arr, Marshal.SizeOf(typeof(INPUT)));
            if (sent == 0) Console.WriteLine("SendInput failed: " + Marshal.GetLastWin32Error());
        }
    }
}
