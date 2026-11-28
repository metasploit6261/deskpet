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

static void putLine(int idx, int y, const String &text, uint16_t fg = TFT_GREEN) {
    if (!forceRedraw && lastLine[idx] == text) return;
    lastLine[idx] = text;

    // 补空格到固定宽度再画：否则文字变短时（100% -> 12%）右侧旧的字符
    // 不会被覆盖，屏上会留下"两个百分号"这种残影。
    String padded = text;
    while (padded.length() < 46) padded += ' ';

    tft.startWrite();
    tft.setTextColor(fg, TFT_BLACK);
    tft.drawString(padded, 4, y, 1);
    tft.endWrite();
}

static String lastHeader;
static void drawHeader() {
    String b = pet.connected ? "BLE: connected" : "BLE: waiting";
    if (!forceRedraw && lastHeader == b) return;
    lastHeader = b;
    tft.startWrite();
    tft.fillRect(0, 0, 320, 22, TFT_BLACK);
    tft.setTextColor(TFT_CYAN, TFT_BLACK);
    tft.drawString("DESK PET  v0.2", 4, 4, 2);
    tft.setTextColor(pet.connected ? TFT_GREEN : TFT_DARKGREY, TFT_BLACK);
    tft.drawString(b, 210, 8, 1);
    tft.endWrite();
}

/* 注意：TFT_eSPI 自带字库里没有中文，屏幕上只能用 ASCII，
 * 否则会显示成乱码或什么都不显示。 */

static void drawDashboard() {
    char buf[64];

    if (pet.tokens < 0) {
        putLine(0, 30, "tokens: --");
    } else if (pet.limit > 0) {
        snprintf(buf, sizeof(buf), "tokens: %ld / %ld  (%d%%)",
                 pet.tokens, pet.limit, (int)(pet.tokens * 100 / pet.limit));
        putLine(0, 30, buf);
    } else {
        snprintf(buf, sizeof(buf), "tokens: %ld", pet.tokens);
        putLine(0, 30, buf);
    }

    snprintf(buf, sizeof(buf), "cpu   : %d%%", pet.cpu);
    putLine(1, 44, buf);

    String stateLine = String("state : ") + pet.state + (pet.paused ? "  [PAUSED]" : "");
    putLine(2, 58, stateLine, pet.state == "err" ? TFT_RED : TFT_GREEN);

    int mv = batteryMv();
    if (mv > 4300) snprintf(buf, sizeof(buf), "bat   : USB power");
    else           snprintf(buf, sizeof(buf), "bat   : %d mV", mv);
    putLine(3, 72, buf);

    snprintf(buf, sizeof(buf), "rssi  : %d dBm   boot: %d", pet.rssi, bootCount);
    putLine(4, 86, buf);

    uint32_t age = (millis() - pet.lastPacketMs) / 1000;
    if (pet.lastPacketMs == 0)      putLine(5, 100, "last  : no data yet", TFT_YELLOW);
    else if (age > 30)              putLine(5, 100, String("last  : LOST ") + age + "s", TFT_RED);
    else                            putLine(5, 100, String("last  : ") + age + "s ago", TFT_GREEN);

    forceRedraw = false;
}

static void drawTouch(int x, int y) {
    char buf[40];
    snprintf(buf, sizeof(buf), "touch : %3d, %3d", x, y);
    tft.startWrite();
    tft.setTextColor(TFT_YELLOW, TFT_BLACK);
    tft.drawString(buf, 4, 130, 1);
    tft.endWrite();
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
    Serial.println("\n=== desk pet v0.2 ===");
    bootCount++;

    tft.begin();
    lcdPanelInit();
    tft.setRotation(3);
    tft.fillScreen(TFT_BLACK);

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

    drawDashboard();
}

void loop() {
    static uint32_t lastTouch = 0;
    static uint32_t lastBeat = 0;
    static uint32_t lastRefresh = 0;

    if (touch.read()) {
        uint8_t n = touch.getPointNum();
        if (n > 0) {
            TP_Point p = touch.getPoint(0);
            drawTouch(p.x, p.y);
            lastTouch = millis();
        }
    }

    // 心跳：每 5 秒给 PC 回一条，PC 端据此判断链路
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

    // 蓝牙改了数据就置脏标记，这里统一重绘（只有一个线程碰屏幕）
    if (pet.uiDirty) {
        pet.uiDirty = false;
        invalidateScreen();      // 连接状态变化时整体重绘，顺便擦掉可能的坏像素
        drawHeader();
        drawDashboard();
    }

    // 每秒刷新一次仪表盘（主要为了更新 "last: Ns ago"）
    if (millis() - lastRefresh > 1000) {
        lastRefresh = millis();
        drawDashboard();
        if (millis() - lastTouch > 3000) {
            tft.startWrite();
            tft.setTextColor(TFT_DARKGREY, TFT_BLACK);
            tft.drawString("touch : ---, ---", 4, 130, 1);
            tft.endWrite();
        }
    }

    delay(10);
}
