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
    ], StringComparer.Ordinal);

    public static readonly FrozenSet<string> Types = FrozenSet.ToFrozenSet(
    [
        "void", "bool", "boolean", "char", "short", "int", "long", "float", "double", "signed", "unsigned", "byte", "word",
        "size_t", "String", "int8_t", "int16_t", "int32_t", "int64_t", "uint8_t", "uint16_t", "uint32_t", "uint64_t", "wchar_t",
        "char16_t", "char32_t", "intptr_t", "uintptr_t", "array", "SemaphoreHandle_t", "TaskHandle_t", "QueueHandle_t",
        "TimerHandle_t", "hw_timer_t", "portMUX_TYPE", "esp_err_t", "IPAddress", "WiFiClient", "WiFiServer", "WiFiUDP",
        "HardwareSerial", "TwoWire", "SPIClass", "Preferences", "File",
    ], StringComparer.Ordinal);

    public static readonly FrozenSet<string> Constants = FrozenSet.ToFrozenSet(
    [
        "HIGH", "LOW", "INPUT", "OUTPUT", "INPUT_PULLUP", "INPUT_PULLDOWN", "OUTPUT_OPEN_DRAIN", "LED_BUILTIN", "CHANGE", "RISING",
        "FALLING", "ONLOW", "ONHIGH", "LSBFIRST", "MSBFIRST", "DEC", "HEX", "OCT", "BIN", "PI", "HALF_PI", "TWO_PI", "DEG_TO_RAD",
        "RAD_TO_DEG", "EULER", "NULL", "ADC_0db", "ADC_2_5db", "ADC_6db", "ADC_11db", "WIFI_STA", "WIFI_AP", "WIFI_AP_STA",
        "WIFI_OFF", "WL_CONNECTED", "WL_DISCONNECTED", "WL_IDLE_STATUS", "WL_NO_SSID_AVAIL", "WL_CONNECT_FAILED", "SERIAL_8N1",
        "SPI_MODE0", "SPI_MODE1", "SPI_MODE2", "SPI_MODE3", "A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7", "SDA", "SCL", "SS",
        "MOSI", "MISO", "SCK", "TX", "RX", "ESP_OK", "ESP_FAIL", "portMAX_DELAY", "pdTRUE", "pdFALSE", "pdPASS",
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
        "Serial", "Serial1", "Serial2", "Wire", "Wire1", "SPI", "WiFi", "ESP",
    ], StringComparer.Ordinal);

    /// <summary>Todas, en orden alfabético, para el autocompletado sin LSP.</summary>
    public static IEnumerable<string> All => Keywords.Concat(Types).Concat(Constants).Concat(Functions).Order(StringComparer.Ordinal);
}
