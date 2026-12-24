using System;
using System.IO;
using System.Text;

namespace Island
{
    /// <summary>极简文件日志：GUI 程序没有控制台，排障只能靠它（输出到 exe 同目录 island.log）。</summary>
    public static class Log
    {
        private static readonly object Gate = new object();
        private static readonly string Path = System.IO.Path.Combine(AppContext.BaseDirectory, "island.log");

        /// <summary>日志文件绝对路径（关于页显示 / "打开日志"按钮用）。</summary>
        public static string LogPath { get { return Path; } }

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(Path,
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine,
                        new UTF8Encoding(false));
                }
            }
            catch
            {
                // 日志失败绝不影响主流程
            }
        }

        public static void Error(string where, Exception ex)
        {
            Write("[ERR] " + where + ": " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);
        }
    }
}
