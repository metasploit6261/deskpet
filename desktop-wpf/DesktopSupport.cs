// 原 SEU_Token_Guard.cs 引用了 SystemMonitor 与 PetState，但没有给出定义
// （Gitee 原仓库只有单个 .cs 文件）。这里补上实现，并接入真实数据源。
//
// 数据源（按优先级）：
//   1) host/daemon-status.json —— PC 守护进程写（host/nus_client.py）
//      {"connected":true,"state":"Energetic","source":"plugin","tokens":123,"updatedAtMs":...}
//   2) ~/.dsh/deskpet-state.json —— DSH 状态桥插件写
//      {"busy":true,"updatedAtMs":...,"lastEvent":"..."}
//   3) deskpet_state.txt —— 旧格式 key=value（兼容保留）
//
// 状态 → Progress 映射：
//   Energetic -> generating（生成中）
//   Tired     -> stuck（卡住了）
//   Anxious   -> error（报错）+ AgentError
//   Sleepy    -> idle
//   Content   -> idle
// DSH 插件只有 busy：busy -> generating，否则 idle。

using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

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

    /// <summary>读取 AI 状态与额度（真实数据源优先，文本文件兼容）。</summary>
    public class PetState
    {
        const double ReadInterval = 0.5;        // 秒
        const double DaemonFreshMs = 8000;      // 超过这么久没更新就认为守护进程离线
        const double PluginFreshMs = 12000;     // 插件心跳间隔 2 秒，留余量
        double _elapsed;

        /// <summary>剩余额度百分比（0~100）；-1 表示未知。</summary>
        public double Quota { get; private set; } = -1;

        /// <summary>idle / thinking / generating / stuck / error</summary>
        public string Progress { get; private set; } = "idle";

        /// <summary>是否处于出错状态。</summary>
        public bool AgentError { get; private set; }

        /// <summary>数据源是否可读（用于界面显示"实时/演示"）。</summary>
        public bool FileLive { get; private set; }

        /// <summary>自蓝牙连接以来的 token 数；-1 未知。</summary>
        public long Tokens { get; private set; } = -1;

        /// <summary>数据来源标识（daemon / plugin / txt / ""）。</summary>
        public string Source { get; private set; } = "";

        // 用于定位 host/daemon-status.json 的起点（desktop-wpf/bin/Release/net8.0-windows）
        static string _exeDir;

        public static void SetBaseDirectory(string dir)
        {
            _exeDir = dir;
        }

        /// <summary>由窗口每帧调用；内部限频读取状态文件。</summary>
        public void Update(double intervalSec, string path)
        {
            _elapsed += intervalSec;
            if (_elapsed < ReadInterval) return;
            _elapsed = 0;

            // 1) 守护进程状态（最权威）
            string daemon = FindDaemonStatus();
            if (daemon != null && TryDaemonStatus(daemon)) return;

            // 2) DSH 插件状态
            string plugin = FindPluginState();
            if (plugin != null && TryPluginState(plugin)) return;

            // 3) 兼容旧 key=value 文本
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && TryText(path)) return;

            FileLive = false;
            Source = "";
        }

        static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        static string FindDaemonStatus()
        {
            string env = Environment.GetEnvironmentVariable("DESKPET_HOST_DIR");
            if (!string.IsNullOrEmpty(env))
            {
                string p = Path.Combine(env, "daemon-status.json");
                if (File.Exists(p)) return p;
            }

            string dir = _exeDir;
            if (string.IsNullOrEmpty(dir)) dir = AppDomain.CurrentDomain.BaseDirectory;

            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string p = Path.Combine(dir, "host", "daemon-status.json");
                if (File.Exists(p)) return p;
                DirectoryInfo parent = Directory.GetParent(dir);
                if (parent == null) break;
                dir = parent.FullName;
            }
            return null;
        }

        static string FindPluginState()
        {
            try
            {
                string p = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".dsh", "deskpet-state.json");
                return File.Exists(p) ? p : null;
            }
            catch { return null; }
        }

        bool TryDaemonStatus(string path)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path)))
                {
                    JsonElement r = doc.RootElement;
                    long updated = 0;
                    if (r.TryGetProperty("updatedAtMs", out JsonElement um))
                        updated = um.GetInt64();
                    if (NowMs() - updated > DaemonFreshMs) return false;

                    string state = "";
                    if (r.TryGetProperty("state", out JsonElement st)) state = st.GetString() ?? "";
                    if (r.TryGetProperty("tokens", out JsonElement tk)) Tokens = tk.GetInt64();

                    AgentError = false;
                    switch (state)
                    {
                        case "Energetic": Progress = "generating"; break;
                        case "Tired":     Progress = "stuck"; break;
                        case "Anxious":   Progress = "error"; AgentError = true; break;
                        case "Sleepy":    Progress = "idle"; break;
                        case "Content":   Progress = "idle"; break;
                        default:          Progress = "idle"; break;
                    }
                    FileLive = true;
                    Source = "daemon";
                    return true;
                }
            }
            catch { return false; }
        }

        bool TryPluginState(string path)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path)))
                {
                    JsonElement r = doc.RootElement;
                    long updated = 0;
                    if (r.TryGetProperty("updatedAtMs", out JsonElement um))
                        updated = um.GetInt64();
                    if (NowMs() - updated > PluginFreshMs) return false;

                    bool busy = r.TryGetProperty("busy", out JsonElement b) && b.GetBoolean();
                    Progress = busy ? "generating" : "idle";
                    AgentError = false;
                    FileLive = true;
                    Source = "plugin";
                    return true;
                }
            }
            catch { return false; }
        }

        bool TryText(string path)
        {
            try
            {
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
                            break;
                        case "progress":
                            if (val.Length > 0) Progress = val.ToLowerInvariant();
                            break;
                        case "agenterror":
                        case "error":
                            AgentError = (val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase));
                            break;
                    }
                }
                FileLive = true;
                Source = "txt";
                return true;
            }
            catch { return false; }
        }
    }
}
