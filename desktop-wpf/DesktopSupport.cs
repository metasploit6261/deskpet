// 原 SEU_Token_Guard.cs 里引用了 SystemMonitor 与 PetState，但没有给出定义
// （Gitee 原仓库只有单个 .cs 文件）。这里补上最小实现，使工程可编译。
//
// 真实数据源接入后，可以整体替换本文件。接口约定：
//   SystemMonitor.Sample() / .Cpu (0~100) / .Mem (0~100)
//   PetState.Update(intervalSec, path) / .Quota (0~100, -1=未知) / .Progress
//            / .AgentError / .FileLive
//   Progress 取值：idle / thinking / generating / stuck / error

using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace DeskPet
{
    /// <summary>系统 CPU 占用与内存占用（Win32 API，无第三方依赖）。</summary>
    public class SystemMonitor
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FILETIME
        {
            public uint Low;
            public uint High;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

        ulong _prevIdle, _prevKernel, _prevUser;

        /// <summary>CPU 占用百分比（0~100）。</summary>
        public double Cpu { get; private set; }

        /// <summary>内存占用百分比（0~100）。</summary>
        public double Mem { get; private set; }

        public void Sample()
        {
            FILETIME idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user))
            {
                ulong i = ((ulong)idle.High << 32) | idle.Low;
                ulong k = ((ulong)kernel.High << 32) | kernel.Low;
                ulong u = ((ulong)user.High << 32) | user.Low;

                if (_prevKernel != 0)
                {
                    ulong di = i - _prevIdle;
                    ulong dk = k - _prevKernel;
                    ulong du = u - _prevUser;
                    ulong total = dk + du;
                    if (total > 0)
                    {
                        double busy = (double)(total - di) / total * 100.0;
                        Cpu = Math.Max(0, Math.Min(100, busy));
                    }
                }
                _prevIdle = i;
                _prevKernel = k;
                _prevUser = u;
            }

            var ms = new MEMORYSTATUSEX();
            ms.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref ms))
                Mem = Math.Max(0, Math.Min(100, (double)ms.dwMemoryLoad));
        }
    }

    /// <summary>从文本文件读取 AI 状态与额度。文件格式：每行 key=value。</summary>
    public class PetState
    {
        const double ReadInterval = 0.5;   // 秒
        double _elapsed;

        /// <summary>剩余额度百分比（0~100）；-1 表示未知。</summary>
        public double Quota { get; private set; } = -1;

        /// <summary>idle / thinking / generating / stuck / error</summary>
        public string Progress { get; private set; } = "idle";

        /// <summary>是否处于出错状态。</summary>
        public bool AgentError { get; private set; }

        /// <summary>状态文件是否成功读取。</summary>
        public bool FileLive { get; private set; }

        /// <summary>由窗口每帧调用；内部限频读取状态文件。</summary>
        public void Update(double intervalSec, string path)
        {
            _elapsed += intervalSec;
            if (_elapsed < ReadInterval) return;
            _elapsed = 0;

            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    FileLive = false;
                    return;
                }

                bool live = false;
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();

                    switch (key)
                    {
                        case "quota":
                            double q;
                            if (double.TryParse(val, NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out q))
                                Quota = Math.Max(0, Math.Min(100, q));
                            live = true;
                            break;
                        case "progress":
                            if (val.Length > 0) Progress = val.ToLowerInvariant();
                            live = true;
                            break;
                        case "agenterror":
                        case "error":
                            AgentError = (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase));
                            live = true;
                            break;
                    }
                }
                FileLive = live;
            }
            catch
            {
                FileLive = false;
            }
        }
    }
}
