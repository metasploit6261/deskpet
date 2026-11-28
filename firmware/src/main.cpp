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
    int e = s.indexOf('"', p + 1);
    if (e < 0) return false;
    out = s.substring(p + 1, e);
    return true;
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
        snprintf(buf, sizeof(buf), "TOK %ld", pet.tokens);
        putLine(0, 22, buf);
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

static void drawPetFrame(uint32_t now) {
    if (!petCanvasOk) return;

    const int cx = 160, cy = 50;
    const bool energetic = pet.state == "Energetic";
    const bool anxious   = pet.state == "Anxious";
    const bool sleepy    = pet.state == "Sleepy";
    const bool tired     = pet.state == "Tired";

    // 不同情绪不同节奏：精神的跳得快，睡着的几乎不动
    float speed = energetic ? 260.0f : (anxious ? 200.0f : (sleepy ? 1500.0f : 700.0f));
    int bob = (int)(sinf(now / speed) * (energetic ? 3 : 2));
    int r   = 38 + (int)(sinf(now / (speed * 1.6f)) * 3);
    int jitter = anxious ? (int)random(-1, 2) : 0;

    const uint16_t body = moodColor();
    const uint16_t bg   = TFT_BLACK;
    const uint16_t ink  = TFT_BLACK;
    TFT_eSprite &g = petCanvas;

    g.fillSprite(bg);          // 只在内存里清屏，屏上看不到

    // 外圈光晕 + 身体
    g.fillSmoothCircle(cx, cy + bob, r + 6, g.color565(18, 22, 34), bg);
    g.fillSmoothCircle(cx + jitter, cy + bob, r, body, bg);

    // 眼睛：精神时睁大，困时半闭，睡时一条线
    const int ex = 14, ey = -7;
    const bool blink = (now % 3200) < 130;
    if (blink || sleepy) {
        g.fillRect(cx + jitter - ex - 7, cy + bob + ey - 1, 14, 3, ink);
        g.fillRect(cx + jitter + ex - 7, cy + bob + ey - 1, 14, 3, ink);
    } else if (tired) {
        g.fillRect(cx + jitter - ex - 7, cy + bob + ey - 4, 14, 6, ink);
        g.fillRect(cx + jitter + ex - 7, cy + bob + ey - 4, 14, 6, ink);
    } else {
        const int er = energetic ? 8 : 7;
        g.fillSmoothCircle(cx + jitter - ex, cy + bob + ey, er, ink, body);
        g.fillSmoothCircle(cx + jitter + ex, cy + bob + ey, er, ink, body);
        g.fillSmoothCircle(cx + jitter - ex - 2, cy + bob + ey - 2, 2, TFT_WHITE, ink);
        g.fillSmoothCircle(cx + jitter + ex - 2, cy + bob + ey - 2, 2, TFT_WHITE, ink);
    }

    // 嘴：用"椭圆挖空"做出笑弧
    const int my = cy + bob + 16;
    if (energetic) {
        g.fillEllipse(cx + jitter, my + 2, 10, 8, ink);     // 张嘴
    } else if (anxious) {
        g.fillRect(cx + jitter - 9, my + 4, 18, 3, ink);    // 一条直线
    } else if (sleepy) {
        g.fillRect(cx + jitter - 6, my + 3, 12, 2, ink);
    } else {
        g.fillEllipse(cx + jitter, my + 3, 12, 8, ink);
        g.fillEllipse(cx + jitter, my, 12, 8, body);        // 上半挖掉 → 笑脸弧
    }

    // 左上角：token 和情绪各占一行（脸在中间，左边这块是空的）
    char buf[48];
    g.setTextColor(g.color565(140, 160, 180), bg);
    if (pet.tokens < 0) snprintf(buf, sizeof(buf), "TOK --");
    else                snprintf(buf, sizeof(buf), "TOK %ld", pet.tokens);
    g.drawString(buf, 6, 6, 2);

    g.setTextColor(body, bg);            // 情绪词用身体同色，一眼能对上
    g.drawString(pet.state, 6, 28, 2);

    g.pushSprite(0, 22);       // 一次性贴上去，无闪烁
}

static void redrawCurrentScreen() {
    tft.fillScreen(TFT_BLACK);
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

static void toggleScreen() {
    screenIdx = (screenIdx + 1) % 2;
    lastActiveMs = millis();
    if (screenOn) redrawCurrentScreen();
    Serial.printf("[ui] screen -> %s\n", screenIdx == 0 ? "pet" : "data");
}

/* ---------------- 自动息屏 ----------------
 * 只关显示和背光，MCU 和 BLE 继续工作：
 *   - 背光约 40 mA，关掉之后待机电流只剩 BLE 的 1~2 mA
 *   - 数据还在收，摸一下屏幕立刻亮，AI 开始干活时也会自动亮
 * 注意：这不是深睡（深睡会断 BLE），两者分开。
 */

static void sleepScreen() {
    tft.writecommand(0x28);          // ST7789 关显示
    digitalWrite(PIN_LCD_BL, LOW);   // 关背光
    screenOn = false;
    Serial.println("[ui] auto screen off");
}

static void wakeScreen() {
    tft.writecommand(0x29);          // 开显示
    digitalWrite(PIN_LCD_BL, HIGH);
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
    digitalWrite(PIN_LCD_BL, LOW);   // 关背光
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

        if (jsonStr(v, "cmd", s)) {
            if (s == "pause")  pet.paused = true;
            if (s == "resume") pet.paused = false;
            if (charTx) {
                String ack = String("{\"v\":1,\"ack\":\"") + s + "\"}";
                charTx->setValue((uint8_t *)ack.c_str(), ack.length());
                charTx->notify();
            }
            pet.uiDirty = true;
            return;
        }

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
    digitalWrite(PIN_LCD_BL, HIGH);

    Serial.begin(115200);
    delay(200);
    Serial.println("\n=== desk pet v0.6 (autooff 45s) ===");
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

    // 开机默认显示宠物脸
    lastActiveMs = millis();
    drawPetFrame(millis());
}

void loop() {
    static uint32_t lastTouch = 0;
    static uint32_t lastBeat = 0;
    static uint32_t lastRefresh = 0;
    static uint32_t lastFrame = 0;

    pollButton();           // 自己轮询按键，短按切界面 / 长按深睡

    // ---- 触摸：任何一次触摸都算"有人在"，并会点亮屏幕 ----
    bool touched = false;
    int tx = 0, ty = 0;
    if (touch.read()) {
        uint8_t n = touch.getPointNum();
        if (n > 0) {
            TP_Point p = touch.getPoint(0);
            tx = p.x;
            ty = p.y;
            touched = true;
            lastTouch = millis();
            lastActiveMs = millis();
            if (!screenOn && !softOff) wakeScreen();   // 软关机时不响应触摸，只按 BOOT 醒
        }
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
        // ---- 宠物界面：动画帧 ----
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
