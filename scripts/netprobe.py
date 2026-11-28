import time
import urllib.request

targets = [
    ("NCSI 探测(Windows 判断有无网就靠它)", "http://www.msftconnecttest.com/connecttest.txt"),
    ("PlatformIO Registry API", "https://api.registry.platformio.org/v3/packages"),
    ("PlatformIO 下载源", "https://dl.registry.platformio.org/"),
    ("GitHub", "https://github.com/"),
]

for name, url in targets:
    t0 = time.time()
    try:
        req = urllib.request.Request(url, headers={"User-Agent": "probe/1.0"})
        with urllib.request.urlopen(req, timeout=15) as r:
            n = len(r.read(4096))
            print(f"[OK ] {name:38s} HTTP {r.status}  {len(str(n)) and str(n)+'B':>6}  {time.time()-t0:.1f}s")
    except Exception as e:
        print(f"[ERR] {name:38s} {type(e).__name__}: {str(e)[:80]}  {time.time()-t0:.1f}s")
