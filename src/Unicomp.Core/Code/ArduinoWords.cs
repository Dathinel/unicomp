// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Frozen;

namespace Unicomp.Core.Code;

/// <summary>
/// Las palabras de C++ y de la API de Arduino (y del núcleo del ESP32) que colorea el léxico y que completa el autocompletado sin
/// LSP. Fuente: la referencia del lenguaje de Arduino (arduino.cc/reference) y los encabezados del núcleo esp32 3.x.
/// </summary>
public static class ArduinoWords
{
    public static readonly FrozenSet<string> Keywords = FrozenSet.ToFrozenSet(
    [
        "alignas", "alignof", "asm", "auto", "break", "case", "catch", "class", "const", "consteval", "constexpr", "constinit",
        "const_cast", "continue", "decltype", "default", "delete", "do", "dynamic_cast", "else", "enum", "explicit", "export",
        "extern", "false", "final", "for", "friend", "goto", "if", "inline", "mutable", "namespace", "new", "noexcept", "nullptr",
        "operator", "override", "private", "protected", "public", "register", "reinterpret_cast", "return", "sizeof", "static",
        "static_assert", "static_cast", "struct", "switch", "template", "this", "thread_local", "throw", "true", "try", "typedef",
        "typeid", "typename", "union", "using", "virtual", "volatile", "while", "PROGMEM", "IRAM_ATTR", "DRAM_ATTR", "RTC_DATA_ATTR",
        "concept", "requires", "co_await", "co_return", "co_yield", "import", "module", "RTC_SLOW_ATTR", "RTC_FAST_ATTR",
        "RTC_RODATA_ATTR", "RTC_NOINIT_ATTR", "DMA_ATTR", "EXT_RAM_ATTR",
    ], StringComparer.Ordinal);

    public static readonly FrozenSet<string> Types = FrozenSet.ToFrozenSet(
    [
        "void", "bool", "boolean", "char", "short", "int", "long", "float", "double", "signed", "unsigned", "byte", "word",
        "size_t", "String", "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t", "uint32_t", "uint64_t", "wchar_t",
        "char16_t", "char32_t", "intptr_t", "uintptr_t", "array", "SemaphoreHandle_t", "TaskHandle_t", "QueueHandle_t",
        "TimerHandle_t", "hw_timer_t", "portMUX_TYPE", "esp_err_t", "IPAddress", "WiFiClient", "WiFiServer", "WiFiUDP",
        "HardwareSerial", "TwoWire", "SPIClass", "Preferences", "File", "char8_t", "ptrdiff_t", "intmax_t", "uintmax_t",
        "int_least8_t", "int_least16_t", "int_least32_t", "int_least64_t", "uint_least8_t", "uint_least16_t", "uint_least32_t",
        "uint_least64_t", "int_fast8_t", "int_fast16_t", "int_fast32_t", "int_fast64_t", "uint_fast8_t", "uint_fast16_t",
        "uint_fast32_t", "uint_fast64_t", "Stream", "Print", "Printable", "Client", "Server", "UDP", "BaseType_t", "UBaseType_t",
        "TickType_t", "StackType_t", "TaskStatus_t", "EventGroupHandle_t", "TimerCallbackFunction_t", "esp_sleep_wakeup_cause_t",
        "esp_sleep_ext1_wakeup_mode_t", "wifi_mode_t", "wifi_auth_mode_t", "touch_pad_t", "touch_value_t", "ledc_mode_t",
        "ledc_channel_t", "ledc_timer_t", "ledc_timer_bit_t", "FS", "FileImpl", "FileSystem", "SDClass", "SPIFFSFS", "LittleFSFS",
    ], StringComparer.Ordinal);

    public static readonly FrozenSet<string> Constants = FrozenSet.ToFrozenSet(
    [
        "HIGH", "LOW", "INPUT", "OUTPUT", "INPUT_PULLUP", "INPUT_PULLDOWN", "OUTPUT_OPEN_DRAIN", "LED_BUILTIN", "CHANGE", "RISING",
        "FALLING", "ONLOW", "ONHIGH", "LSBFIRST", "MSBFIRST", "DEC", "HEX", "OCT", "BIN", "PI", "HALF_PI", "TWO_PI", "DEG_TO_RAD",
        "RAD_TO_DEG", "EULER", "NULL", "ADC_0db", "ADC_2_5db", "ADC_6db", "ADC_11db", "WIFI_STA", "WIFI_AP", "WIFI_AP_STA",
        "WIFI_OFF", "WL_CONNECTED", "WL_DISCONNECTED", "WL_IDLE_STATUS", "WL_NO_SSID_AVAIL", "WL_CONNECT_FAILED", "SERIAL_8N1",
        "SPI_MODE0", "SPI_MODE1", "SPI_MODE2", "SPI_MODE3", "A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7", "SDA", "SCL", "SS",
        "MOSI", "MISO", "SCK", "TX", "RX", "ESP_OK", "ESP_FAIL", "portMAX_DELAY", "pdTRUE", "pdFALSE", "pdPASS", "DEFAULT",
        "EXTERNAL", "INTERNAL", "INTERNAL1V1", "INTERNAL2V56", "A8", "A9", "A10", "A11", "A12", "A13", "A14", "A15", "A16",
        "A17", "A18", "A19", "DAC1", "DAC2", "SERIAL_5N1", "SERIAL_6N1", "SERIAL_7N1", "SERIAL_5N2", "SERIAL_6N2", "SERIAL_7N2",
        "SERIAL_8N2", "SERIAL_5E1", "SERIAL_6E1", "SERIAL_7E1", "SERIAL_8E1", "SERIAL_5E2", "SERIAL_6E2", "SERIAL_7E2",
        "SERIAL_8E2", "SERIAL_5O1", "SERIAL_6O1", "SERIAL_7O1", "SERIAL_8O1", "SERIAL_5O2", "SERIAL_6O2", "SERIAL_7O2",
        "SERIAL_8O2", "SPI_CLOCK_DIV2", "SPI_CLOCK_DIV4", "SPI_CLOCK_DIV8", "SPI_CLOCK_DIV16", "SPI_CLOCK_DIV32",
        "SPI_CLOCK_DIV64", "SPI_CLOCK_DIV128", "WIFI_SCAN_RUNNING", "WIFI_SCAN_FAILED", "WIFI_MODE_NULL", "WIFI_MODE_STA",
        "WIFI_MODE_AP", "WIFI_MODE_APSTA", "WIFI_AUTH_OPEN", "WIFI_AUTH_WEP", "WIFI_AUTH_WPA_PSK", "WIFI_AUTH_WPA2_PSK",
        "WIFI_AUTH_WPA_WPA2_PSK", "WIFI_AUTH_WPA2_ENTERPRISE", "WIFI_AUTH_WPA3_PSK", "WIFI_AUTH_WPA2_WPA3_PSK",
        "WL_CONNECTION_LOST", "WL_SCAN_COMPLETED", "WL_NO_SHIELD", "ADC_ATTEN_DB_0", "ADC_ATTEN_DB_2_5", "ADC_ATTEN_DB_6",
        "ADC_ATTEN_DB_12", "ADC_ATTEN_DB_11", "ESP_SLEEP_WAKEUP_UNDEFINED", "ESP_SLEEP_WAKEUP_ALL", "ESP_SLEEP_WAKEUP_EXT0",
        "ESP_SLEEP_WAKEUP_EXT1", "ESP_SLEEP_WAKEUP_TIMER", "ESP_SLEEP_WAKEUP_TOUCHPAD", "ESP_SLEEP_WAKEUP_ULP",
        "ESP_SLEEP_WAKEUP_GPIO", "ESP_SLEEP_WAKEUP_UART", "ESP_EXT1_WAKEUP_ALL_LOW", "ESP_EXT1_WAKEUP_ANY_HIGH", "ESP_ERR_NO_MEM",
        "ESP_ERR_INVALID_ARG", "ESP_ERR_INVALID_STATE", "ESP_ERR_INVALID_SIZE", "ESP_ERR_NOT_FOUND", "ESP_ERR_NOT_SUPPORTED",
        "ESP_ERR_TIMEOUT", "portTICK_PERIOD_MS", "pdFAIL", "errQUEUE_EMPTY", "errQUEUE_FULL", "LEDC_AUTO_CLK", "LEDC_USE_APB_CLK",
        "LEDC_USE_RTC8M_CLK", "LEDC_USE_REF_TICK", "LEDC_LOW_SPEED_MODE", "LEDC_HIGH_SPEED_MODE",
    ], StringComparer.Ordinal);

    public static readonly FrozenSet<string> Functions = FrozenSet.ToFrozenSet(
    [
        "setup", "loop", "pinMode", "digitalWrite", "digitalRead", "analogRead", "analogReadMilliVolts", "analogWrite",
        "analogReadResolution", "analogWriteResolution", "analogSetAttenuation", "analogSetPinAttenuation", "analogReference",
        "delay", "delayMicroseconds", "millis", "micros", "pulseIn", "pulseInLong", "shiftIn", "shiftOut", "tone", "noTone",
        "attachInterrupt", "detachInterrupt", "digitalPinToInterrupt", "interrupts", "noInterrupts", "map", "constrain", "min",
        "max", "abs", "pow", "sqrt", "sq", "sin", "cos", "tan", "random", "randomSeed", "bit", "bitRead", "bitWrite", "bitSet",
        "bitClear", "highByte", "lowByte", "isAlpha", "isAlphaNumeric", "isDigit", "isSpace", "isUpperCase", "isLowerCase",
        "ledcAttach", "ledcAttachChannel", "ledcWrite", "ledcWriteTone", "ledcDetach", "ledcRead", "ledcChangeFrequency",
        "touchRead", "yield", "xTaskCreate", "xTaskCreatePinnedToCore", "vTaskDelay", "vTaskDelete", "esp_restart",
        "esp_deep_sleep_start", "esp_sleep_enable_timer_wakeup", "timerBegin", "timerAttachInterrupt", "timerAlarm",
        "Serial", "Serial1", "Serial2", "Wire", "Wire1", "SPI", "WiFi", "ESP", "isAscii", "isControl", "isGraph",
        "isHexadecimalDigit", "isPrintable", "isPunct", "isWhitespace", "atan", "atan2", "ledcWriteNote", "ledcReadFreq",
        "esp_sleep_enable_ext0_wakeup", "esp_sleep_enable_ext1_wakeup", "esp_sleep_enable_touchpad_wakeup",
        "esp_sleep_enable_ulp_wakeup", "esp_sleep_enable_gpio_wakeup", "esp_sleep_enable_uart_wakeup",
        "esp_sleep_disable_wakeup_source", "esp_light_sleep_start", "esp_sleep_get_wakeup_cause",
        "esp_sleep_get_ext1_wakeup_status", "esp_sleep_get_touchpad_wakeup_status", "esp_deep_sleep", "analogSetWidth",
        "analogSetClockDiv", "analogSetVRefPin", "timerEnd", "timerWrite", "timerRead", "timerReadMicros", "timerReadMillis",
        "timerGetFrequency", "timerRestart", "timerAlarmWrite", "timerAlarmEnable", "timerAlarmDisable", "esp_random",
        "esp_get_free_heap_size", "esp_get_minimum_free_heap_size", "vTaskDelayUntil", "xTaskGetCurrentTaskHandle",
        "uxTaskPriorityGet", "vTaskPrioritySet", "vTaskSuspend", "vTaskResume", "xSemaphoreCreateBinary",
        "xSemaphoreCreateCounting", "xSemaphoreCreateMutex", "xSemaphoreCreateRecursiveMutex", "xSemaphoreGive",
        "xSemaphoreTake", "xSemaphoreGiveFromISR", "xSemaphoreTakeFromISR", "vSemaphoreDelete", "xQueueCreate", "xQueueSend",
        "xQueueReceive", "xQueueSendToBack", "xQueueSendToFront", "xQueueSendFromISR", "xQueueReceiveFromISR", "vQueueDelete",
        "xQueueReset", "uxQueueMessagesWaiting", "uxQueueSpacesAvailable", "portENTER_CRITICAL", "portEXIT_CRITICAL",
        "portENTER_CRITICAL_ISR", "portEXIT_CRITICAL_ISR", "LittleFS", "SPIFFS", "SD",
    ], StringComparer.Ordinal);

    /// <summary>Todas, en orden alfabético, para el autocompletado sin LSP.</summary>
    public static IEnumerable<string> All => Keywords.Concat(Types).Concat(Constants).Concat(Functions).Order(StringComparer.Ordinal);
}
