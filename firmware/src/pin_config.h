#pragma once

// T-Display-S3 (触控版) 引脚定义
// 来源：官方仓库 vendor/T-Display-S3/examples 下各例程的 pin_config.h
// 本机实测：1.9 寸 ST7789 170x320（8 位并口）+ CST816 触摸
//
// 注意：注释里不要写 "examples" 加星号加斜杠的组合，那会提前结束块注释，
// 编译器会把后面的文字当代码（这个坑真踩过）。

/* ESP32-S3 */
#define PIN_LCD_BL      38   // 背光

#define PIN_LCD_D0      39
#define PIN_LCD_D1      40
#define PIN_LCD_D2      41
#define PIN_LCD_D3      42
#define PIN_LCD_D4      45
#define PIN_LCD_D5      46
#define PIN_LCD_D6      47
#define PIN_LCD_D7      48

#define PIN_POWER_ON    15   // 外设总电源，必须拉高，否则电池供电黑屏

#define PIN_LCD_RES      5
#define PIN_LCD_CS       6
#define PIN_LCD_DC       7
#define PIN_LCD_WR       8
#define PIN_LCD_RD       9

#define PIN_BUTTON_1     0   // BOOT
#define PIN_BUTTON_2    14
#define PIN_BAT_VOLT     4   // 电池电压 ADC（分压 1/2，插着 USB 读的是充电电压）

#define PIN_IIC_SCL     17
#define PIN_IIC_SDA     18

#define PIN_TOUCH_INT   16
#define PIN_TOUCH_RES   21
