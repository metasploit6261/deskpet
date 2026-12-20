// Clawd 播片库：帧序列动画（assets/clawd/clips.json + PNG 帧）。
// 素材来源于 reference/physics-clawd-pet 的官方演示 GIF，由 scripts/make_desktop_clips.py
// 统一抠成透明底、裁到 240x168、按角色尺寸对齐。

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace DeskPet
{
    public class Clip
    {
        public BitmapSource[] Frames;
        public int[] Delays;          // 每帧毫秒
        public double H = 168;        // 画布高度（默认 168；typing 用 208，向上借用头顶空间）
    }

    public class ClipLibrary
    {
        class Entry
        {
            public string Dir;
            public int Frames;
            public int[] Delays;
            public double H;
        }

        readonly Dictionary<string, Entry> _index = new Dictionary<string, Entry>();
        readonly string _baseDir;       // .../assets
        string _loadedName;
        Clip _loaded;                    // 只缓存当前动画，避免一次性占太多内存

        public ClipLibrary(string assetsDir)
        {
            _baseDir = assetsDir;
            string manifest = Path.Combine(assetsDir, "clawd", "clips.json");
            if (!File.Exists(manifest)) return;

            try
            {
                using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifest)))
                {
                    JsonElement clips = doc.RootElement.GetProperty("clips");
                    foreach (JsonProperty p in clips.EnumerateObject())
                    {
                        JsonElement e = p.Value;
                        var delays = new List<int>();
                        foreach (JsonElement d in e.GetProperty("delays").EnumerateArray())
                            delays.Add(d.GetInt32());
                        _index[p.Name] = new Entry
                        {
                            Dir = e.GetProperty("dir").GetString(),
                            Frames = e.GetProperty("frames").GetInt32(),
                            Delays = delays.ToArray(),
                            H = e.TryGetProperty("h", out JsonElement he) ? he.GetDouble() : 168.0,
                        };
                    }
                }
            }
            catch { /* 素材缺失/损坏时静默禁用动画 */ }
        }

        public bool Has(string name)
        {
            return _index.ContainsKey(name);
        }

        public Clip Get(string name)
        {
            if (name == _loadedName) return _loaded;
            Entry e;
            if (!_index.TryGetValue(name, out e)) return null;

            var frames = new BitmapSource[e.Frames];
            for (int i = 0; i < e.Frames; i++)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(Path.Combine(_baseDir, "clawd", e.Dir,
                    "frame_" + i.ToString("000") + ".png"));
                bmp.EndInit();
                bmp.Freeze();
                frames[i] = bmp;
            }

            _loadedName = name;
            _loaded = new Clip { Frames = frames, Delays = e.Delays, H = e.H };
            return _loaded;
        }
    }
}
