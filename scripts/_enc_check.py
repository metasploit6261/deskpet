import json, io, os
base = r"D:\大肥鱼\deskpet\vendor\T-Display-S3"
for rel in [r".vscode\c_cpp_properties.json", r".pio\build\factory\idedata.json"]:
    p = os.path.join(base, rel)
    if not os.path.exists(p):
        print(rel, "-> 不存在"); continue
    raw = open(p, "rb").read()
    print("===", rel, len(raw), "bytes")
    try:
        txt = raw.decode("utf-8")
        print("  按 UTF-8 解码: 成功; 含'大肥鱼' =", ("大肥鱼" in txt), "; 含乱码'澶ц偉楸' =", ("澶ц偉楸" in txt))
    except UnicodeDecodeError as e:
        print("  按 UTF-8 解码失败:", e)
        txt = raw.decode("gbk", errors="replace")
        print("  按 GBK 解码: 含'大肥鱼' =", ("大肥鱼" in txt))
    # 打印第一条包含 deskpet 的 include
    for line in txt.splitlines():
        if "deskpet" in line:
            print("  样例:", line.strip()[:120])
            break
