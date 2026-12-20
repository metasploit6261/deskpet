/*
 * 桌宠项目 · 固件 v0.2（bring-up + BLE 数据链路）
 *
 * 链路：PC(host/nus_client.py) --BLE(NUS)--> 板子 --> 屏幕
 * 协议：单行 JSON，见 docs/team-plan.md
 *   {"v":1,"t":12345,"l":200000,"c":37,"s":"think"}
 *   t=已用token  l=额度  c=CPU%  s=状态(idle/think/tool/err/done)
 * 板子回执：{"v":1,"ack":"pause"} / 心跳 {"v":1,"b":87,"r":-55}
 */

#include <Arduino.h>
#include <TFT_eSPI.h>
#include <Wire.h>
#include <TouchLib.h>
#include <esp_adc_cal.h>
#include <BLEDevice.h>
#include <BLEServer.h>
#include <BLEUtils.h>
#include <BLE2902.h>

#include "pin_config.h"
#include "pet_glyphs.h"      // 「万」「亿」的 16x16 点阵（字库没有中文）

/* ---------------- 配置 ---------------- */
#define DEVICE_NAME   "DeskPet"
#define SERVICE_UUID  "6E400001-B5A3-F393-E0A9-E50E24DCCA9E"
#define CHAR_RX_UUID  "6E400002-B5A3-F393-E0A9-E50E24DCCA9E"  // PC -> 板子（write）
#define CHAR_TX_UUID  "6E400003-B5A3-F393-E0A9-E50E24DCCA9E"  // 板子 -> PC（notify）

TFT_eSPI tft = TFT_eSPI();
TouchLib touch(Wire, PIN_IIC_SDA, PIN_IIC_SCL, CTS820_SLAVE_ADDRESS, PIN_TOUCH_RES);

RTC_DATA_ATTR int bootCount = 0;

/* ---------------- 屏幕初始化序列 ---------------- */
typedef struct { uint8_t cmd; uint8_t data[14]; uint8_t len; } lcd_cmd_t;

static const lcd_cmd_t lcd_init_seq[] = {
    {0x11, {0}, 0 | 0x80},
    {0x3A, {0X05}, 1},
    {0xB2, {0X0B, 0X0B, 0X00, 0X33, 0X33}, 5},
    {0xB7, {0X75}, 1},
    {0xBB, {0X28}, 1},
    {0xC0, {0X2C}, 1},
    {0xC2, {0X01}, 1},
    {0xC3, {0X1F}, 1},
    {0xC6, {0X13}, 1},
    {0xD0, {0XA7}, 1},
    {0xD0, {0XA4, 0XA1}, 2},
    {0xD6, {0XA1}, 1},
    {0xE0, {0XF0, 0X05, 0X0A, 0X06, 0X06, 0X03, 0X2B, 0X32, 0X43, 0X36, 0X11, 0X10, 0X2B, 0X32}, 14},
    {0xE1, {0XF0, 0X08, 0X0C, 0X0B, 0X09, 0X24, 0X2B, 0X22, 0X43, 0X38, 0X15, 0X16, 0X2F, 0X37}, 14},
};

static void lcdPanelInit() {
    for (uint8_t i = 0; i < (sizeof(lcd_init_seq) / sizeof(lcd_init_seq[0])); i++) {
        tft.writecommand(lcd_init_seq[i].cmd);
        for (int j = 0; j < (lcd_init_seq[i].len & 0x7f); j++) {
            tft.writedata(lcd_init_seq[i].data[j]);
        }
        if (lcd_init_seq[i].len & 0x80) delay(120);
    }
}

/* ---------------- 数据模型 ---------------- */
struct PetState {
    long  tokens   = -1;      // -1 = 未知
    long  limit    = -1;
    int   cpu      = -1;
    String state   = "idle";
    bool  connected = false;
    bool  paused   = false;
    uint32_t lastPacketMs = 0;
    int   rssi     = 0;
  bool  approving = false;   // 有任务在等板子授权
  String approvalId = "";
  String approvalTool = "";
    volatile bool uiDirty = true;   // 蓝牙任务只置位，绘制交给主循环
};

static PetState pet;
static BLEServer *bleServer = nullptr;
static BLECharacteristic *charTx = nullptr;

/* ---------------- 极简 JSON 取值（不做完整解析，够用即可） ---------------- */
static bool jsonLong(const String &s, const char *key, long &out) {
    String pat = String("\"") + key + "\"";
    int p = s.indexOf(pat);
    if (p < 0) return false;
    p = s.indexOf(':', p + pat.length());
    if (p < 0) return false;
    p++;
    while (p < (int)s.length() && (s[p] == ' ' || s[p] == '\t')) p++;
    if (p >= (int)s.length()) return false;
    const char c0 = s[p];
    // 不是数字或负号就别当成 0：否则 "t":"abc" 会被静默解析成 0
    if (c0 != '-' && (c0 < '0' || c0 > '9')) return false;
    out = strtol(s.c_str() + p, nullptr, 10);
    return true;
}

static bool jsonStr(const String &s, const char *key, String &out) {
    String pat = String("\"") + key + "\"";
    int p = s.indexOf(pat);
    if (p < 0) return false;
    p = s.indexOf(':', p + pat.length());
    if (p < 0) return false;
    p = s.indexOf('"', p);
    if (p < 0) return false;

    // 逐字符扫描并处理转义：否则 "a\"b" 会在 \" 处提前截断
    out = "";
    for (int i = p + 1; i < (int)s.length(); i++) {
        const char c = s[i];
        if (c == '\\' && i + 1 < (int)s.length()) {
            out += s[++i];
            continue;
        }
        if (c == '"') return true;      // 正常结束
        out += c;
    }
    return false;                       // 引号没闭合，按失败处理
}

/* ---------------- 界面 ---------------- */
static int batteryMv() {
    esp_adc_cal_characteristics_t adc_chars;
    esp_adc_cal_characterize(ADC_UNIT_1, ADC_ATTEN_DB_11, ADC_WIDTH_BIT_12, 1100, &adc_chars);
    uint32_t raw = analogRead(PIN_BAT_VOLT);
    return (int)(esp_adc_cal_raw_to_voltage(raw, &adc_chars) * 2);
}

/* 并口屏是逐字节写入的：一次写序列被打断，那一行像素就会花掉，而且不会自愈。
 * 三道防护：
 *   ① 每次绘制用 startWrite/endWrite 包住（让一次绘制在总线上成为整体）
 *   ② 内容没变就不重绘（减少写入窗口）
 *   ③ 连接状态变化时强制整体重绘（顺便擦掉可能残留的坏像素）
 */
static String lastLine[8];
static bool forceRedraw = true;

static void invalidateScreen() {
    for (int i = 0; i < 8; i++) lastLine[i] = "";
    forceRedraw = true;
}

static int charWidth(uint8_t font) {
    return (font == 1) ? 6 : (font == 2 ? 8 : (font == 4 ? 16 : 8));
}

static void putLine(int idx, int y, const String &text, uint16_t fg = TFT_GREEN, uint8_t font = 2) {
    if (!forceRedraw && lastLine[idx] == text) return;
    lastLine[idx] = text;

    // 补空格到固定宽度再画：否则文字变短时（100% -> 12%）右侧旧的字符
    // 不会被覆盖，屏上会留下"两个百分号"这种残影。
    const int maxChars = (320 - 8) / charWidth(font);
    String padded = text;
    while ((int)padded.length() < maxChars) padded += ' ';

    tft.startWrite();
    tft.setTextColor(fg, TFT_BLACK);
    tft.drawString(padded, 4, y, font);
    tft.endWrite();
}

static String lastHeader;
static void drawHeader() {
    String b = pet.connected ? "BLE:ON" : "BLE:--";
    if (!forceRedraw && lastHeader == b) return;
    lastHeader = b;
    tft.startWrite();
    tft.fillRect(0, 0, 320, 20, TFT_BLACK);
    tft.setTextColor(TFT_CYAN, TFT_BLACK);
    tft.drawString("DESK PET", 4, 2, 2);
    tft.setTextColor(pet.connected ? TFT_GREEN : TFT_DARKGREY, TFT_BLACK);
    tft.drawString(b, 250, 2, 2);
    tft.endWrite();
}

/* 注意：TFT_eSPI 自带字库里没有中文，屏幕上只能用 ASCII，
 * 否则会显示成乱码或什么都不显示。 */

/* token 数字可能上亿，按中文习惯用「万」「亿」作单位。
 * 返回单位：0=无 1=万 2=亿（单位字形由调用方画，字库没有中文）。
 * 必须在所有使用者之前定义（drawDashboard 会用到）。 */
static int formatTokens(long v, char *buf, size_t n) {
    if (v < 0) {
        snprintf(buf, n, "TOK --");
        return 0;
    }
    if (v >= 100000000L) {                 // 1 亿
        const long d = v / 10000000L;      // 以 0.1 亿为单位
        snprintf(buf, n, "TOK %ld.%ld", d / 10, d % 10);
        return 2;
    }
    if (v >= 1000000L) {                   // 100 万以上不用小数
        snprintf(buf, n, "TOK %ld", v / 10000L);
        return 1;
    }
    if (v >= 10000L) {
        const long d = v / 1000L;          // 以 0.1 万为单位
        snprintf(buf, n, "TOK %ld.%ld", d / 10, d % 10);
        return 1;
    }
    snprintf(buf, n, "TOK %ld", v);
    return 0;
}

/* 把 16x16 点阵画到画布上。
 * 不用 drawBitmap：它在旋转过的 sprite 上和文字方向不一致，字形会被画歪。
 * fillRect 会跟随画布旋转，所以这里按行合并成连续段再填。 */
static void drawGlyph(TFT_eSPI *g, int x, int y, const uint8_t *glyph, uint16_t color) {
    for (int row = 0; row < PET_GLYPH_H; row++) {
        const int lo = glyph[row * 2];
        const int hi = glyph[row * 2 + 1];
        const uint32_t bits = ((uint32_t)lo << 8) | (uint32_t)hi;   // 16 位，最高位最左
        int col = 0;
        while (col < PET_GLYPH_W) {
            const bool on = (bits >> (15 - col)) & 1;
            int run = 1;
            while (col + run < PET_GLYPH_W && (((bits >> (15 - (col + run))) & 1) == (on ? 1u : 0u))) run++;
            if (on) g->fillRect(x + col, y + row, run, 1, color);
            col += run;
        }
    }
}

/* 5x5 爱心点阵（摸头时冒出来的小爱心） */
static const uint8_t HEART_5[5] = {0b01010, 0b11111, 0b11111, 0b01110, 0b00100};

static void drawHeart(TFT_eSPI *g, int x, int y, uint16_t color) {
    for (int row = 0; row < 5; row++) {
        const uint8_t bits = HEART_5[row];
        int col = 0;
        while (col < 5) {
            const bool on = (bits >> (4 - col)) & 1;
            int run = 1;
            while (col + run < 5 && (((bits >> (4 - (col + run))) & 1) == (on ? 1u : 0u))) run++;
            if (on) g->fillRect(x + col, y + row, run, 1, color);
            col += run;
        }
    }
}
/* 把 token 数字 + 单位字形画到指定画布上 */
static void drawTokenValue(TFT_eSPI *g, int x, int y, uint16_t color, int unit, const char *buf) {
    g->drawString(buf, x, y, 2);
    if (unit) {
        const int gx = x + g->textWidth(buf) + 3;
        drawGlyph(g, gx, y, unit == 2 ? glyph_yi : glyph_wan, color);
    }
}

static void drawDashboard() {
    char buf[64];

    // 主数据全部用 font 2（16px 高），比 font 1 大一倍
    if (pet.tokens < 0) {
        putLine(0, 22, "TOK --");
    } else if (pet.limit > 0) {
        snprintf(buf, sizeof(buf), "TOK %ld/%ld %d%%",
                 pet.tokens, pet.limit, (int)(pet.tokens * 100 / pet.limit));
        putLine(0, 22, buf);
    } else {
        const int unit = formatTokens(pet.tokens, buf, sizeof(buf));
        putLine(0, 22, buf);
        if (unit) {                       // 单位字形：putLine 只画 ASCII
            tft.startWrite();
            tft.setTextFont(2);           // textWidth 依赖当前字库状态
            tft.setTextSize(1);
            drawGlyph(&tft, 6 + tft.textWidth(buf) + 6, 22,
                      unit == 2 ? glyph_yi : glyph_wan, TFT_GREEN);
            tft.endWrite();
        }
    }

    snprintf(buf, sizeof(buf), "CPU %d%%", pet.cpu);
    putLine(1, 42, buf);

    String stateLine = String("ST ") + pet.state + (pet.paused ? " PAUSE" : "");
    putLine(2, 62, stateLine, pet.state == "Anxious" ? TFT_RED : TFT_GREEN);

    int mv = batteryMv();
    if (mv > 4300) snprintf(buf, sizeof(buf), "BAT USB");
    else           snprintf(buf, sizeof(buf), "BAT %dmV", mv);
    putLine(3, 82, buf);

    uint32_t age = (millis() - pet.lastPacketMs) / 1000;
    if (pet.lastPacketMs == 0)      putLine(4, 102, "LAST --", TFT_YELLOW);
    else if (age > 30)              putLine(4, 102, String("LOST ") + age + "s", TFT_RED);
    else                            putLine(4, 102, String("LAST ") + age + "s", TFT_GREEN);

    forceRedraw = false;
}

static void drawTouch(int x, int y) {
    char buf[40];
    snprintf(buf, sizeof(buf), "TOUCH %3d,%3d            ", x, y);
    tft.startWrite();
    tft.setTextColor(TFT_YELLOW, TFT_BLACK);
    tft.drawString(buf, 4, 128, 2);      // font 2：16px 高，比 font 1 大一倍
    tft.endWrite();
}

/* ---------------- 双界面：宠物脸 / 数据面板 ----------------
 * BOOT 键单击切换。宠物界面按情绪改变颜色、呼吸、眨眼、嘴型。
 */
static uint8_t screenIdx = 0;          // 0 = 宠物脸，1 = 数据面板

static uint16_t moodColor() {
    if (pet.state == "Energetic") return tft.color565(0, 200, 255);
    if (pet.state == "Anxious")   return tft.color565(255, 96, 48);
    if (pet.state == "Tired")     return tft.color565(120, 132, 150);
    if (pet.state == "Sleepy")    return tft.color565(40, 80, 170);
    return tft.color565(46, 204, 113);      // Content
}

/* 双缓冲画布：整张脸先画在内存里，再一次性推到屏上。
 * 这是消除"擦一整块再重画"造成闪烁的唯一干净办法。
 * 320x120x2 = 75 KB，TFT_eSprite 在检测到 PSRAM 时会自动用 ps_calloc 分配。 */
static TFT_eSprite petCanvas(&tft);
static bool petCanvasOk = false;

/* ---------------- 宠物形象：官方 Clawd 动画 ----------------
 * 素材来自 clawd-on-desk 主题仓库的官方 GIF（clawd-idle / typing / thinking /
 * happy / sleeping / annoyed / error），由 scripts/make_clawd_states.py 转成
 * 16 色 + 4bit 索引，存到 pet_states.h（70 帧，约 120 KB Flash）。
 */
#include "pet_states.h"

static const int PST_OX = (320 - PST_W) / 2;    // 96 宽居中
static const int PST_OY = 20;                   // 画布 120 高，80 高居中

static uint32_t jumpStartMs = 0;
static bool touchWasDown = false;
static int previousTouchX = -1;
static uint32_t pettingStartMs = 0;
static uint32_t pettingUntilMs = 0;
static int pettingX = 0;
static bool pettingActive = false;
static uint32_t lastPetHeartMs = 0;

/* 连续抚摸：最多同时飘 3 颗爱心，每颗独立计时与横向偏移 */
static const uint8_t HEART_SLOTS = 3;
static uint32_t heartStart[HEART_SLOTS] = {0, 0, 0};
static int8_t   heartDx[HEART_SLOTS] = {0, 0, 0};
static uint8_t  heartNext = 0;

static void spawnHeart() {
    heartStart[heartNext] = millis();
    heartDx[heartNext] = (int8_t)random(-22, 23);
    heartNext = (uint8_t)((heartNext + 1) % HEART_SLOTS);
}

/* 有没有爱心正在飘（决定是否需要持续重绘） */
static bool heartsAlive(uint32_t now) {
    for (uint8_t i = 0; i < HEART_SLOTS; i++) {
        if (heartStart[i] && (now - heartStart[i]) < 800) return true;
    }
    return false;
}

static void drawHearts(TFT_eSPI *g, uint32_t now, int ox, int oy) {
    const uint16_t pink = g == (TFT_eSPI *)&petCanvas
                          ? petCanvas.color565(255, 120, 160)
                          : tft.color565(255, 120, 160);
    for (uint8_t i = 0; i < HEART_SLOTS; i++) {
        if (!heartStart[i]) continue;
        const uint32_t e = now - heartStart[i];
        if (e >= 800) { heartStart[i] = 0; continue; }
        const int y = oy - 10 - (int)(e / 40);       // 缓缓上浮
        const int x = ox + 34 + heartDx[i];
        if (y < 0 || x < 0 || x > 312) continue;
        drawHeart(g, x, y, pink);
    }
}
static void triggerJump() { jumpStartMs = millis(); }

/* 整屏被清空后必须强制重画一次，否则"内容没变就跳过"会让宠物区一片空白 */
static bool petForceRedraw = true;

/* 睡眠/唤醒相关的两个时间戳（pickState 里要用，所以放在它前面） */
static uint32_t awakeUntilMs = 0;        // 睡着被摸醒后的清醒期
static uint32_t ignoreTouchUntil = 0;    // 唤醒屏幕那一下，别当成"摸头"
static uint32_t noticeUntilMs = 0;       // "被戳了一下"的轻反馈（只抖位置，不换动画）
static bool petOffline = false;          // 连接着但 30 秒收不到数据（协议 2.5）

/* 按行合并同色像素再 fillRect：比逐像素少几十倍调用 */
static void drawPstFrame(uint8_t idx, int ox, int oy) {
    if (idx >= PST_FRAMES) return;
    const uint8_t *buf = pst_data[idx];
    const int rowBytes = PST_W / 2;

    for (int y = 0; y < PST_H; y++) {
        const int rowOff = y * rowBytes;
        int x = 0;
        while (x < PST_W) {
            const int p0 = rowOff + (x >> 1);
            uint8_t v = (x & 1) ? (buf[p0] >> 4) : (buf[p0] & 0x0F);
            int run = 1;
            while (x + run < PST_W) {
                const int p1 = rowOff + ((x + run) >> 1);
                const uint8_t v2 = ((x + run) & 1) ? (buf[p1] >> 4) : (buf[p1] & 0x0F);
                if (v2 != v) break;
                run++;
            }
            if (v) petCanvas.fillRect(ox + x, oy + y, run, 1, pst_palette[v]);
            x += run;
        }
    }
}

/* 状态 → 官方动画
 *   Content    → idle      站立、轻微动
 *   Energetic  → typing    敲键盘（带键盘和代码窗口）
 *   Anxious    → annoyed   冒问号
 *   Tired      → thinking  思考气泡（蔫）
 *   Sleepy     → sleeping  趴下 + Zzz
 *
 * 注意：这里刻意不再把"摸头"映射到 happy 动图——
 * happy 那套素材里螃蟹本身画得偏小/偏大，切换时会显得大小跳变。
 * 摸头改成"当前动画 + 纯位移跳起"，螃蟹尺寸绝对不变。
 */
static const PstState *pickState() {
    if (petOffline)               return &PST_IDLE;    // 失联：站着不动，不假装在干活
    if (pet.state == "Energetic") return &PST_TYPING;
    if (pet.state == "Anxious")   return &PST_ANNOYED;
    if (pet.state == "Tired")     return &PST_THINKING;
    // 睡着时被摸一下 → 先"醒过来站着"，5 秒内不再趴回去
    if (pet.state == "Sleepy") {
        return (millis() < awakeUntilMs) ? &PST_IDLE : &PST_SLEEPING;
    }
    return &PST_IDLE;
}

static String prevStateStr = "";
static const PstState *curStatePtr = nullptr;
static uint8_t  curFrameInState = 0;
static uint32_t nextFrameMs = 0;

static void drawPetFrame(uint32_t now) {
    if (!petCanvasOk) return;

    if (prevStateStr != pet.state) prevStateStr = pet.state;

    const PstState *want = pickState();
    if (want != curStatePtr) {          // 换状态 → 从第 0 帧开始
        curStatePtr = want;
        curFrameInState = 0;
        nextFrameMs = now;
    }

    // 帧推进
    if (now >= nextFrameMs) {
        nextFrameMs = now + curStatePtr->interval_ms;
        curFrameInState = (uint8_t)((curFrameInState + 1) % curStatePtr->count);
    }

    // 起跳：预压时缩小一点，落地时缓冲回弹，保留原始逐帧角色轮廓。
    int lift = 0;
    float jumpScale = 1.0f;
    if (jumpStartMs) {
        const uint32_t e = now - jumpStartMs;
        if (e < 90) {
            lift = 4;
            jumpScale = 0.90f;
        } else if (e < 390) {
            const float t = (e - 90) / 300.0f;
            lift = -(int)(sinf(t * (float)PI) * 24.0f);
        } else if (e < 530) {
            const float t = (e - 390) / 140.0f;
            lift = (int)(3.0f * (1.0f - t));
            jumpScale = 0.90f + 0.10f * t;
        } else {
            jumpStartMs = 0;
        }
    }

    const int jx = (pet.state == "Anxious") ? (int)random(-2, 3) : 0;
    const uint8_t f = (uint8_t)(curStatePtr->first + curFrameInState);

    // 轻反馈：被戳时左右晃两下（不换帧、不动纵向）
    int nx = 0;
    if (now < noticeUntilMs) {
        const uint32_t e = noticeUntilMs - now;
        nx = (e > 150) ? 3 : -3;          // 先右后左，各约 150ms
    }

    const bool petting = pettingActive && (int32_t)(pettingUntilMs - now) > 0;
    const int scaleQ = (int)(jumpScale * 100.0f + 0.5f);
    static int lastScaleQ = 100;
    static bool lastPetting = false;
    // 内容没变就不重画
    static int    lastF = -1, lastLift = 0, lastJx = 0, lastNx = 0;
    static long   lastTok = -2;
    static String lastState = "";
    if (!petForceRedraw && f == lastF && lift == lastLift && jx == lastJx &&
        nx == lastNx && scaleQ == lastScaleQ && petting == lastPetting &&
        pet.tokens == lastTok && pet.state == lastState &&
        !heartsAlive(now)) return;
    petForceRedraw = false;
    lastF = f; lastLift = lift; lastJx = jx; lastNx = nx;
    lastScaleQ = scaleQ; lastPetting = petting;
    lastTok = pet.tokens; lastState = pet.state;

    petCanvas.fillSprite(TFT_BLACK);      // 纯黑底
    if (scaleQ == 100) {
        drawPstFrame(f, PST_OX + jx + nx, PST_OY + lift);
    } else {
        // 最近邻缩放点阵帧，并按连续同色像素合并绘制。
        const int drawW = PST_W * scaleQ / 100;
        const int drawH = PST_H * scaleQ / 100;
        const int sx = PST_OX + jx + nx + (PST_W - drawW) / 2;
        const int sy = PST_OY + lift + PST_H - drawH;
        const uint8_t *src = pst_data[f];
        for (int dy = 0; dy < drawH; dy++) {
            const int srcY = dy * 100 / scaleQ;
            int dx = 0;
            while (dx < drawW) {
                const int pos = srcY * PST_W + dx * 100 / scaleQ;
                const uint8_t b0 = src[pos >> 1];
                const uint8_t ci = (pos & 1) ? b0 >> 4 : b0 & 0x0F;
                int run = 1;
                while (dx + run < drawW) {
                    const int np = srcY * PST_W + (dx + run) * 100 / scaleQ;
                    const uint8_t b1 = src[np >> 1];
                    const uint8_t ni = (np & 1) ? b1 >> 4 : b1 & 0x0F;
                    if (ni != ci) break;
                    run++;
                }
                if (ci) petCanvas.fillRect(sx + dx, sy + dy, run, 1, pst_palette[ci]);
                dx += run;
            }
        }
    }
    if (petting) {
        const uint32_t elapsed = now - pettingStartMs;
        const int bob = (int)(sinf((elapsed / 180.0f) * (float)PI) * 3.0f);
        drawHeart(&petCanvas, constrain(pettingX - 2, 4, 314), max(2, PST_OY - 10 - bob),
                  petCanvas.color565(255, 120, 160));
    }

    // 左上角文字
    char buf[48];
    petCanvas.setTextColor(petCanvas.color565(140, 160, 180), TFT_BLACK);
    const int tokUnit = formatTokens(pet.tokens, buf, sizeof(buf));
    petCanvas.setTextFont(2);      // 必须显式设字库：textWidth 用的是当前字库状态
    petCanvas.setTextSize(1);
    petCanvas.drawString(buf, 6, 6, 2);
    if (tokUnit) {
        // 留 6px 间距，避免字形压住小数点后的数字
        drawGlyph(&petCanvas, 6 + petCanvas.textWidth(buf) + 6, 6,
                  tokUnit == 2 ? glyph_yi : glyph_wan,
                  petCanvas.color565(140, 160, 180));
    }

    // 状态文字要用"显示状态"：睡着被摸醒时画面上已经站起来了，
    // 文字还写 Sleepy 会前后矛盾
    // 授权请求：整屏改成两栏，左拒绝、右允许
    if (pet.approving) {
        petCanvas.fillSprite(TFT_BLACK);
        petCanvas.setTextColor(TFT_WHITE, TFT_BLACK);
        petCanvas.drawString("ALLOW?", 6, 4, 4);

        char tl[24];
        snprintf(tl, sizeof(tl), "%.16s", pet.approvalTool.c_str());
        petCanvas.setTextColor(petCanvas.color565(150, 170, 190), TFT_BLACK);
        petCanvas.drawString(tl, 6, 30, 2);

        petCanvas.fillRect(0, 62, 158, 56, petCanvas.color565(120, 40, 40));
        petCanvas.fillRect(162, 62, 158, 56, petCanvas.color565(30, 110, 60));
        petCanvas.setTextColor(TFT_WHITE, petCanvas.color565(120, 40, 40));
        petCanvas.drawString("NO", 58, 80, 4);
        petCanvas.setTextColor(TFT_WHITE, petCanvas.color565(30, 110, 60));
        petCanvas.drawString("YES", 196, 80, 4);
        petCanvas.pushSprite(0, 22);
        return;
    }

    if (petOffline) {
        petCanvas.setTextColor(petCanvas.color565(230, 180, 60), TFT_BLACK);
        petCanvas.drawString("Offline", 6, 28, 2);
        petCanvas.pushSprite(0, 22);
        return;
    }

    const bool shownSleepy = (pet.state == "Sleepy") && (now < awakeUntilMs);
    petCanvas.setTextColor(shownSleepy ? petCanvas.color565(46, 204, 113) : moodColor(), TFT_BLACK);
    petCanvas.drawString(shownSleepy ? "Content" : pet.state.c_str(), 6, 28, 2);

    drawHearts(&petCanvas, now, PST_OX + jx + nx, PST_OY + lift);

    petCanvas.pushSprite(0, 22);          // 一次性贴上去，无闪烁
}

static void redrawCurrentScreen() {
    tft.fillScreen(TFT_BLACK);
    petForceRedraw = true;              // 屏已清空，必须重画宠物
    if (screenIdx == 1) {
        invalidateScreen();
        drawHeader();
        drawDashboard();
    } else {
        drawPetFrame(millis());
    }
}

#define AUTO_OFF_MS 45000UL      // 45 秒没动静就息屏

static bool screenOn = true;
static bool softOff  = false;    // 软关机：只关屏，MCU/BLE 仍运行，按 BOOT 唤醒
static uint32_t lastActiveMs = 0;
static volatile bool approvalWakeRequested = false;
// TFT rotation(3) 横屏 320x170 下的触摸坐标映射。
// 2026-12-20 实机校准：点屏幕右侧 YES（按钮区 x=162..320, y=84..140）
//   CST816 raw=(118,97) → display=(222,118)   allow
//   CST816 raw=(121,88) → display=(231,121)   allow
// 结论：x = 319 - rawY，y = rawX。
static constexpr bool TOUCH_ROT3_MIRROR_X = false;
static constexpr bool TOUCH_ROT3_MIRROR_Y = false;
static void mapTouchToDisplay(int rawX, int rawY, int &x, int &y) {
    x = 319 - rawY;
    y = rawX;
    if (TOUCH_ROT3_MIRROR_X) x = 319 - x;
    if (TOUCH_ROT3_MIRROR_Y) y = 169 - y;
    x = constrain(x, 0, 319);
    y = constrain(y, 0, 169);
}

static void toggleScreen() {
    screenIdx = (screenIdx + 1) % 2;
    lastActiveMs = millis();
    if (screenOn) redrawCurrentScreen();
    Serial.printf("[ui] screen -> %s\n", screenIdx == 0 ? "pet" : "data");
}

/* ---------------- 背光开关 ----------------
 * 这里刻意用 digitalWrite 而不是 PWM 调光：
 * 实测 ledcWrite(ch, 0) 没能把背光真正拉到 0（息屏后屏还发亮），
 * 而 digitalWrite(LOW) 是验证过能彻底熄掉的。亮度就不调了。
 */
static void backlightSet(uint8_t level) {
    digitalWrite(PIN_LCD_BL, level ? HIGH : LOW);
}

static void backlightInit() {
    pinMode(PIN_LCD_BL, OUTPUT);
    digitalWrite(PIN_LCD_BL, HIGH);
}

/* ---------------- 自动息屏 ----------------
 * 只关显示和背光，MCU 和 BLE 继续工作：
 *   - 背光约 40 mA，关掉之后待机电流只剩 BLE 的 1~2 mA
 *   - 数据还在收，摸一下屏幕立刻亮，AI 开始干活时也会自动亮
 * 注意：这不是深睡（深睡会断 BLE），两者分开。
 */

static void sleepScreen() {
    tft.writecommand(0x28);          // ST7789 关显示
    backlightSet(0);                 // 关背光
    screenOn = false;
    Serial.println("[ui] auto screen off");
}

static void wakeScreen() {
    tft.writecommand(0x29);          // 开显示
    backlightSet(1);                 // 开背光
    screenOn = true;
    lastActiveMs = millis();
    redrawCurrentScreen();
    Serial.println("[ui] screen on");
}

/* ---------------- 长按 BOOT = 软关机 ----------------
 * 为什么不进真深睡：深睡会断 BLE、断 USB，而且这块板在"USB 边缘供电 + BLE + 电池"
 * 的组合下，ext0 唤醒容易被引脚浮空误触发，表现就是"睡了瞬间又醒"或"干脆不睡"。
 *
 * 软关机：只关显示和背光，MCU 和 BLE 继续工作。
 *   - 电流从 ~45mA 降到 ~2mA（400mAh 能撑好几天）
 *   - BLE 在线 → 它"睡着但耳朵还竖着"，AI 干活时仍能感知
 *   - 按 BOOT 唤醒，行为稳定、可预测
 */
static void goToSleep() {
    softOff = true;
    tft.startWrite();
    tft.fillScreen(TFT_BLACK);
    tft.writecommand(0x28);          // ST7789 关显示
    tft.endWrite();
    backlightSet(0);                 // 背光彻底熄掉（和 PWM 用同一套接口）
    screenOn = false;
    Serial.println("[sys] soft off (press BOOT to wake)");
}

/* ---------------- 按键轮询 ----------------
 * 不用 OneButton：它的长按判定依赖 tick() 的调用节奏，主循环里一帧画脸
 * 要占几十毫秒，容易漏判。这里直接读电平自己计时，行为完全可预测。
 */
static bool     btnDown   = false;
static uint32_t btnDownMs = 0;

static void pollButton() {
    const bool raw = (digitalRead(PIN_BUTTON_1) == LOW);   // 按下 = 低电平
    const uint32_t now = millis();

    if (raw && !btnDown) {          // 按下沿
        btnDown = true;
        btnDownMs = now;
    } else if (!raw && btnDown) {   // 松开沿
        btnDown = false;
        const uint32_t held = now - btnDownMs;
        if (held < 40) return;      // 抖动，忽略
        if (held >= 1200) {
            Serial.printf("[btn] hold %lums -> soft off\n", (unsigned long)held);
            goToSleep();
        } else if (softOff) {
            Serial.printf("[btn] click %lums -> wake\n", (unsigned long)held);
            softOff = false;
            wakeScreen();
        } else {
            Serial.printf("[btn] click %lums -> toggle\n", (unsigned long)held);
            toggleScreen();
        }
    }
}

/* ---------------- KEY 键：一键呼叫 PC 端 AI ----------------
 * GPIO14 上的第二个按键。单击 → 通过 BLE 给 PC 发一条事件，
 * PC 端收到后就去请求 AI（没配 API key 时进入"模拟干活"）。
 * 板子自己不做网络请求：token 统计必须走 PC 端代理，否则数字不准。
 */
static bool     keyDown   = false;
static uint32_t keyDownMs = 0;

static void sendBoardEvent(const char *json) {
    if (!charTx) return;
    charTx->setValue((uint8_t *)json, strlen(json));
    charTx->notify();
    Serial.printf("[ble] evt -> %s\n", json);
}

static void pollKeyButton() {
    const bool raw = (digitalRead(PIN_BUTTON_2) == LOW);
    const uint32_t now = millis();

    if (raw && !keyDown) {              // 按下
        keyDown = true;
        keyDownMs = now;
    } else if (!raw && keyDown) {       // 松开
        keyDown = false;
        const uint32_t held = now - keyDownMs;
        if (held < 40) return;          // 抖动
        Serial.printf("[btn] KEY %lums -> ask AI\n", (unsigned long)held);
        sendBoardEvent("{\"v\":1,\"evt\":\"key\"}");
        triggerJump();                  // 本地先给个"按下去了"的反馈
    }
}

/* ---------------- BLE 回调 ----------------
 * 重要：回调运行在蓝牙协议栈任务里（core 0），主循环在 core 1。
 * 两边同时操作并口屏 = 总线打架 = 花屏。所以回调里【只改数据、只置脏标记】，
 * 一切绘制都留给 loop() 去做。这是“雪花屏”的真正根因。
 */
class ServerCallbacks : public BLEServerCallbacks {
    void onConnect(BLEServer *s) override {
        pet.connected = true;
        pet.uiDirty = true;
        Serial.println("[ble] connected");
    }
    void onDisconnect(BLEServer *s) override {
        pet.connected = false;
        pet.uiDirty = true;
        Serial.println("[ble] disconnected, restart advertising");
        BLEDevice::startAdvertising();   // 断连后必须重新广播，否则再也连不上
    }
};

class RxCallbacks : public BLECharacteristicCallbacks {
    void onWrite(BLECharacteristic *c) override {
        String v = c->getValue().c_str();
        v.trim();
        if (v.isEmpty()) return;
        Serial.printf("[ble] rx: %s\n", v.c_str());

        long n;
        String s;

        // 协议版本：不认识就整包忽略，避免用旧格式误改状态
        if (jsonLong(v, "v", n) && n != 1) {
            Serial.printf("[ble] ignore packet: unsupported v=%ld\n", n);
            return;
        }

        if (jsonStr(v, "cmd", s)) {
            if (s == "pause")  pet.paused = true;
            if (s == "resume") pet.paused = false;
            if (s == "sleep")  goToSleep();          // 与文档 2.3 一致：远程软关机
            if (charTx) {
                String ack = String("{\"v\":1,\"ack\":\"") + s + "\"}";
                charTx->setValue((uint8_t *)ack.c_str(), ack.length());
                charTx->notify();
            }
            pet.uiDirty = true;
            return;
        }

        if (jsonLong(v, "ap", n)) {
            bool wasApproving = pet.approving;
            pet.approving = (n == 1);
            if (pet.approving && !wasApproving) approvalWakeRequested = true;
            if (!pet.approving) { pet.approvalId = ""; pet.approvalTool = ""; }
        }
        if (jsonStr(v, "ai", s)) pet.approvalId = s;
        if (jsonStr(v, "at", s)) pet.approvalTool = s;

        if (jsonLong(v, "t", n)) pet.tokens = n;
        if (jsonLong(v, "l", n)) pet.limit  = n;
        if (jsonLong(v, "c", n)) pet.cpu    = (int)n;
        if (jsonStr(v, "s", s))  pet.state  = s;

        pet.lastPacketMs = millis();
        pet.uiDirty = true;
    }
};

static void bleStart() {
    BLEDevice::init(DEVICE_NAME);
    BLEDevice::setMTU(247);

    bleServer = BLEDevice::createServer();
    bleServer->setCallbacks(new ServerCallbacks());

    BLEService *svc = bleServer->createService(SERVICE_UUID);

    charTx = svc->createCharacteristic(CHAR_TX_UUID, BLECharacteristic::PROPERTY_NOTIFY);
    charTx->addDescriptor(new BLE2902());

    BLECharacteristic *charRx = svc->createCharacteristic(
        CHAR_RX_UUID, BLECharacteristic::PROPERTY_WRITE | BLECharacteristic::PROPERTY_WRITE_NR);
    charRx->setCallbacks(new RxCallbacks());

    svc->start();

    BLEAdvertising *adv = BLEDevice::getAdvertising();
    adv->addServiceUUID(SERVICE_UUID);
    adv->setScanResponse(true);
    adv->setMinPreferred(0x06);
    adv->setMinPreferred(0x12);
    BLEDevice::startAdvertising();

    Serial.println("[ble] advertising as " DEVICE_NAME);
}

/* ---------------- 主流程 ---------------- */
void setup() {
    pinMode(PIN_POWER_ON, OUTPUT);
    digitalWrite(PIN_POWER_ON, HIGH);
    pinMode(PIN_LCD_BL, OUTPUT);
    backlightInit();                 // PWM 调光，默认 55%，颜色更准也更省电

    Serial.begin(115200);
    delay(200);
    Serial.printf("\n=== desk pet built %s %s (autooff %lus) ===\n",
                  __DATE__, __TIME__, (unsigned long)(AUTO_OFF_MS / 1000));
    Serial.printf("[sys] 唤醒原因=%d  boot=%d\n",
                  (int)esp_sleep_get_wakeup_cause(), bootCount);
    bootCount++;

    tft.begin();
    lcdPanelInit();
    tft.setRotation(3);
    tft.fillScreen(TFT_BLACK);

    // 宠物界面双缓冲（75 KB，从 PSRAM 分配）
    petCanvas.setColorDepth(16);
    petCanvasOk = (petCanvas.createSprite(320, 120) != nullptr);
    Serial.printf("pet canvas: %s\n", petCanvasOk ? "ok (PSRAM)" : "FAILED - 无缓冲");
    if (petCanvasOk) {
        petCanvas.setTextColor(TFT_WHITE, TFT_BLACK);
    }

    drawHeader();
    drawDashboard();

    // 触摸
    gpio_hold_dis((gpio_num_t)PIN_TOUCH_RES);
    pinMode(PIN_TOUCH_RES, OUTPUT);
    digitalWrite(PIN_TOUCH_RES, LOW);
    delay(50);
    digitalWrite(PIN_TOUCH_RES, HIGH);
    delay(50);
    Wire.begin(PIN_IIC_SDA, PIN_IIC_SCL);
    Serial.printf("touch init %s\n", touch.init() ? "OK" : "FAILED");

    // 蓝牙
    bleStart();

    // BOOT 键：上拉输入，程序里自己判断短按/长按
    pinMode(PIN_BUTTON_1, INPUT_PULLUP);
    pinMode(PIN_BUTTON_2, INPUT_PULLUP);   // KEY 键：一键呼叫 PC 端 AI

    // 开机默认显示宠物脸
    lastActiveMs = millis();
    drawPetFrame(millis());
}

void loop() {
    static uint32_t lastTouch = 0;
    static uint32_t lastBeat = 0;
    static uint32_t lastRefresh = 0;
    static uint32_t lastFrame = 0;

    pollButton();           // BOOT：短按切界面 / 长按软关机
    pollKeyButton();        // KEY：一键呼叫 PC 端 AI

    // ---- 触摸：任何一次触摸都算"有人在"，并会点亮屏幕 ----
    bool touched = false;
    bool wokeByTouch = false;      // 这次触摸只是把屏幕叫醒，不应该再触发"摸头"动作
    int tx = 0, ty = 0;
    if (touch.read()) {
        uint8_t n = touch.getPointNum();
        if (n > 0) {
            TP_Point p = touch.getPoint(0);
            const int rawX = p.x, rawY = p.y;
            mapTouchToDisplay(rawX, rawY, tx, ty);
            static uint32_t lastTouchLog = 0;
            if (millis() - lastTouchLog > 100) {
                lastTouchLog = millis();
                Serial.printf("[touch] raw=(%d,%d) display=(%d,%d)\n", rawX, rawY, tx, ty);
            }
            touched = true;
            const bool touchEdge = !touchWasDown;
            touchWasDown = true;
            if (touchEdge) previousTouchX = tx;
            lastTouch = millis();
            lastActiveMs = millis();
            awakeUntilMs = millis() + 5000;    // 摸一下就算"醒着"，5 秒内不趴回去
            if (!screenOn && (!softOff || pet.approving)) {
                if (pet.approving) softOff = false;
                wakeScreen();          // 软关机时不响应触摸，只按 BOOT 醒
                wokeByTouch = true;    // 这一下只负责"亮屏"
                // 一次点击会在多次循环里都报触摸事件，唤醒后要把这一整段都忽略掉
                ignoreTouchUntil = millis() + 500;
            }
        } else {
            touchWasDown = false;
            previousTouchX = -1;
            pettingActive = false;
        }
    } else {
        touchWasDown = false;
        previousTouchX = -1;
        pettingActive = false;
    }

    // BLE callback only requests this transition; screen work remains on loop().
    if (approvalWakeRequested) {
        approvalWakeRequested = false;
        softOff = false;
        screenIdx = 0;
        lastActiveMs = millis();
        if (!screenOn) wakeScreen();
        else redrawCurrentScreen();
        Serial.println("[approval] screen forced on; pet page selected");
    }

    // ---- AI 干活 / 出错时把屏幕叫醒（软关机时不打扰）----
    // 注意：这段必须放在下面"息屏就 return"之前，否则息屏状态下永远醒不过来
    if (pet.uiDirty && (pet.state == "Energetic" || pet.state == "Anxious")) {
        lastActiveMs = millis();
        if (!screenOn && !softOff) wakeScreen();
    }

    // ---- 心跳：息屏时也要发，否则 PC 端会误判为掉线 ----
    if (pet.connected && millis() - lastBeat > 5000) {
        lastBeat = millis();
        if (charTx) {
            int mv = batteryMv();
            char buf[48];
            snprintf(buf, sizeof(buf), "{\"v\":1,\"b\":%d,\"r\":%d}", mv, pet.rssi);
            charTx->setValue((uint8_t *)buf, strlen(buf));
            charTx->notify();
        }
    }

    // ---- 广播看门狗 ----
    // 实测 ESP32 的 BLE 广播会在一段时间后自己失效（板子看起来正常，但扫不到），
    // 所以未连接时每 15 秒重新拉起一次广播，让板子能自愈，不用按 RST。
    static uint32_t lastAdvPoke = 0;
    if (!pet.connected && millis() - lastAdvPoke > 15000) {
        lastAdvPoke = millis();
        BLEDevice::startAdvertising();
    }

    // ---- 自动息屏 ----
    if (screenOn && millis() - lastActiveMs > AUTO_OFF_MS) {
        sleepScreen();
    }

    // 调试：每 5 秒打印一次"空闲了多久"，用来判断息屏为什么没触发
    static uint32_t lastDbg = 0;
    if (millis() - lastDbg > 5000) {
        lastDbg = millis();
        Serial.printf("[ui] idle=%lus screen=%d touch_evt=%d btn_raw=%d\n",
                      (unsigned long)((millis() - lastActiveMs) / 1000), screenOn, touched,
                      (digitalRead(PIN_BUTTON_1) == LOW) ? 1 : 0);
    }

    if (!screenOn) {
        delay(10);
        return;                 // 息屏后不画任何东西，省电
    }

    if (screenIdx == 0) {
        // 协议 2.5：连接着但 30 秒没有数据 → 失联（不重启，只换表情）
        petOffline = pet.connected && pet.lastPacketMs != 0 &&
                     (millis() - pet.lastPacketMs > 30000UL);

        // ---- 宠物界面：形象动画 ----
        if (touched && (pet.approving || (!wokeByTouch && millis() > ignoreTouchUntil))) {
            const bool overHead = tx >= PST_OX + 12 && tx <= PST_OX + PST_W - 12 &&
                                  ty >= PST_OY + 4 && ty <= PST_OY + 42;
            const int dx = previousTouchX >= 0 ? abs(tx - previousTouchX) : 0;
            if (overHead && dx >= 2 && !pet.approving) {
                if (!pettingActive || (int32_t)(millis() - pettingUntilMs) >= 0)
                    pettingStartMs = millis();
                pettingActive = true;
                pettingX = tx;
                pettingUntilMs = millis() + 240;
                if (millis() - lastPetHeartMs >= 180) {
                    spawnHeart();
                    lastPetHeartMs = millis();
                }
            } else if (!overHead) {
                pettingActive = false;
            }
            previousTouchX = tx;
            if (pet.approving) {
                // 授权：左半屏拒绝，右半屏允许（模态，优先于其它触摸行为）
                const bool allow = (tx >= 160);
                Serial.printf("[approval] touch display=(%d,%d) decision=%s id=%s\n",
                              tx, ty, allow ? "allow" : "deny", pet.approvalId.c_str());
                char ev[128];
                snprintf(ev, sizeof(ev),
                         "{\"v\":1,\"evt\":\"approval\",\"id\":\"%s\",\"ok\":%d}",
                         pet.approvalId.c_str(), allow ? 1 : 0);
                sendBoardEvent(ev);
                pet.approving = false;      // 立刻收起，等下一包确认
                pet.uiDirty = true;
            } else if (pet.state == "Sleepy") {
                // 睡着的时候摸它 = 叫醒，不该跳起来
                sendBoardEvent("{\"v\":1,\"evt\":\"touch\"}");
            } else if (pet.state == "Content" || pet.state.length() == 0) {
                // 只有"站着"的时候摸它才跳；干活/焦虑/累的时候不打断它
                triggerJump();
                if (!pettingActive) spawnHeart();
            } else {
                // 其它状态：只给一个很轻的反馈——左右抖一下，动画照常播
                noticeUntilMs = millis() + 300;
            }
        }
        if (millis() - lastFrame > 66) {       // ~15 fps，够顺滑又不占满总线
            lastFrame = millis();
            drawPetFrame(millis());
        }
    } else {
        // ---- 数据界面：触摸坐标 ----
        if (touched) {
            drawTouch(tx, ty);
        }
    }

    // 蓝牙改了数据就置脏标记，这里统一重绘（只有一个线程碰屏幕）
    if (pet.uiDirty) {
        pet.uiDirty = false;
        if (screenIdx == 1) {
            invalidateScreen();      // 连接状态变化时整体重绘，顺便擦掉可能的坏像素
            drawHeader();
            drawDashboard();
        }
    }

    // 数据界面每秒刷新一次（主要为了更新 "last: Ns ago"）
    if (screenIdx == 1 && millis() - lastRefresh > 1000) {
        lastRefresh = millis();
        drawDashboard();
        if (millis() - lastTouch > 3000) {
            tft.startWrite();
            tft.setTextColor(TFT_DARKGREY, TFT_BLACK);
            tft.drawString("TOUCH ---,---          ", 4, 128, 2);   // 与活动态同字号，不留小字残影
            tft.endWrite();
        }
    }

    delay(10);
}
