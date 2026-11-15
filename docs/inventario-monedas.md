# Inventario: organizador de monedas frente al catálogo de Unicomp

Prueba de fuego 2 (`hoja-de-ruta.md`). Inventario de solo lectura hecho por Gemini (Cuadrilla) el 15-nov-2026 contra el catálogo de 164 piezas; sin verificar a mano.


## 1. Componentes eléctricos del proyecto frente a `catalogo.json`

| Referencia / Nombre en proyecto | Cant. | Pines usados | Estado en `catalogo.json` (`id`) |
|---|:---:|---|---|
| ESP32 DevKit V1 (38 pines, estación fija) | 1 | 33 pines (19 GPIOs, buses I2C, alimentación 3.3V/GND, USB) | **Existe** (`ESP32_DevKit_38P`) |
| ESP32 DevKit V1 (30 pines, carro móvil) | 1 | 34 pines (14 GPIOs, I2C, Jack Vin 7.4V, 5V, GND) | **Existe** (`ESP32_DevKit_30P`) |
| Motor paso a paso NEMA 17 17HS4401 (cintas) | 2 | 4 hilos c/u (A+, A-, B+, B-) | **Existe** (`NEMA17_17HS4401`) |
| Placa drivers paso a paso A4988 / TMC2208 | 2 | 17 pines (VMOT, VDD, GND, GNDP, EN, STEP/DIR M y V, 8 a bobinas) | **Existe** (`Placa_drivers_A4988x2`, `A4988`, `TMC2208`) |
| Controlador I2C PWM 16 canales PCA9685 | 1 | 24 pines (I2C: SDA, SCL, VCC, GND; T.V+, T.GND; 6× PWM/V+/GND) | **Existe** (`PCA9685`) |
| Servomotor Micro SG90 (desvío, obturador, tapas, escape) | 4 | 3 hilos c/u (PWM, V+, GND) | **Existe** (`Servo_SG90`) |
| Servomotor MG996R alto torque (prensa, empujador) | 2 | 3 hilos c/u (PWM, V+, GND) | **Existe** (`Servo_MG996R`) |
| Motor paso a paso 28BYJ-48 (5 V) con driver ULN2003 | 1 | 5 hilos motor / 7 pines driver (IN1..IN4, +, -, motor) | **Existe** (`28BYJ-48` + `ULN2003`) |
| Motorreductores TT 1:48 con encoder (carro) | 2 | 2 hilos motor c/u + 3 hilos sensor encoder c/u | **Existe** (`Motor_TT_1-48`, `Disco_encoder_20`, `H206_encoder`) |
| Driver puente H TB6612FNG (carro) | 1 | 15 pines (PWMA/B, AIN1/2, BIN1/2, STBY, VM, VCC, GND, AO1/2, BO1/2) | **Existe** (`TB6612FNG`) |
| Sensor infrarrojo reflectivo FC-51 (presencia / cuna) | 2 | 3 pines c/u (VCC, GND, OUT) | **Existe** (`FC-51`) |
| Sensor inductivo M18 LJ18A3-8-Z/BX (NPN) | 1 | 3 hilos (Café +12V, Azul GND, Negro OUT a ESP32 vía diodo) | **Existe** (`LJ18A3-8-Z-BX`) |
| Sensor capacitivo M18 LJC18A3-H-Z/BX (NPN) | 1 | 3 hilos (Café +12V, Azul GND, Negro OUT a ESP32 vía diodo) | **Existe** (`LJC18A3-H-Z-BX`) |
| Sensor Hall digital A3144 / módulo KY-003 (carrusel) | 1 | 3 pines (VCC, GND, S) | **Existe** (`KY-003_A3144`) |
| Sensor láser tiempo de vuelo VL53L0X (interior vaso y cortina) | 2 | 5 pines c/u (VIN, GND, SDA, SCL, XSHUT) | **Existe** (`VL53L0X_GY-VL53L0XV2`) |
| Sensor láser VL53L0X frontal (carro) | 1 | 4 pines (VIN, GND, SDA, SCL) | **Existe** (`VL53L0X_GY-VL53L0XV2`) |
| Módulo seguidor de línea 5 canales TCRT5000 | 1 | 7 pines (VCC, GND, OUT1..OUT5) | **Existe** (`TCRT5000_x5_linea`) |
| Sensor ultrasónico HC-SR04 (respaldo carro) | 1 | 4 pines (VCC, GND, TRIG, ECHO) | **Existe** (`HC-SR04`) |
| Webcam USB 1080p + anillo LED (cenital monedas) | 1 | Puerto USB directo a PC + 2 hilos anillo (+5V, GND) | **Existe** (`Webcam_1080p_anillo`) |
| Webcam USB 720p (silueta vasos y ArUco) | 1 | Puerto USB directo a PC | **Existe** (`Webcam_720p`) |
| Tira LED panel de luz contraluz (5 V) | 1 | 2 hilos (+5V con resistencia 3.3Ω, GND) | **Falta** (en catálogo solo LEDs individuales/RGB, no tira blanca) |
| Fuente conmutada 12 V 5 A (60 W) | 1 | 5 bornes (L, N, PE, +V, -V) | **Existe** (`Fuente_12V_5A` / `LRS-150-12`) |
| Regulador reductor Buck XL4015 (6 V 5 A, servos) | 1 | 4 bornes (IN+, IN-, OUT+, OUT-) | **Existe** (`Buck_XL4015`) |
| Regulador reductor Buck LM2596 (5 V 3 A, lógica/luz) | 1 | 4 bornes (IN+, IN-, OUT+, OUT-) | **Existe** (`Buck_LM2596`) |
| Portafusible 5x20 / ATO + fusibles (5 A estación, 3 A carro) | 2 | 2 terminales c/u | **Existe** (`Portafusible_ATO_x1`, `Fusible_5x20`) |
| Batería 2S Li-ion 18650 (7.4 V) para carro | 1 | 2 terminales (B+, B-) | **Existe** (`Porta_18650_x2_BMS`) |
| Interruptor de palanca/balancín SPDT / KCD11 | 1 | 2 terminales usados | **Existe** (`Interruptor_fusible_KCD11` / `Interruptor_SPDT_SS12D00`) |
| Ventilador 4010 5 V (refrigeración caja) | 1 | 2 hilos (+5V, GND) | **Existe** (`Ventilador_4010`) |
| Cable de poder trifilar IEC/enchufe | 1 | 3 conductores (Fase, Neutro, Tierra) | **Existe** (`IEC_C14_interruptor`) |
| Diodos Schottky BAT85 (acoplo 12V a 3.3V) | 2 | 2 terminales c/u | **Falta** (hay 1N4148/1N4007, falta Schottky BAT85) |
| Resistencias (pull-ups 10k, 2.2k; panel 3.3Ω 1W) | 5 | 2 terminales c/u | **Existe** (`Resistencia_10k`, `Resistencia_2k2`; 3.3Ω falta exacto) |

---

## 2. Piezas mecánicas

| Pieza / Descripción | Cant. | Material | Proceso | Archivo de origen |
|---|:---:|---|---|---|
| Chasis base carro, soportes motor/encoder/rodillos | 1 kit | PLA | Impresión 3D FDM | [chasis.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/chasis_impreso/chasis.scad), STLs en `chasis_impreso/salida/stl_con_membrana/` |
| Cuna de carga del carro (paredes izq/der, mampara, lengüeta) | 1 kit | PLA | Impresión 3D FDM | [chasis.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/chasis_impreso/chasis.scad) |
| Tubos de estructura (16×16 mm), nodos, codos y empalmes | 1 kit | PLA | Impresión 3D FDM | [estructura.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/estructura.scad), [estructura_gen.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/estructura_gen.scad) |
| Remaches impresos de unión rápida | ~200 | PLA | Impresión 3D FDM | [comun.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/comun.scad) |
| Cinta de monedas (mesa, rodillos, laterales, embudos, desvío) | 1 kit | PLA | Impresión 3D FDM | [cinta_monedas.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/cinta_monedas.scad) |
| Almacén revólver (carrusel 6 tubos, puente, obturador) | 1 kit | PLA | Impresión 3D FDM | [almacen.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/almacen.scad) |
| Cinta de vasos (mesa, rodillos, cuna, soportes) | 1 kit | PLA | Impresión 3D FDM | [cinta_vasos.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/cinta_vasos.scad) |
| Pórtico superior (tubo tapas, leva/plato prensa, empujador) | 1 kit | PLA | Impresión 3D FDM | [tapas_prensa_empujador.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/tapas_prensa_empujador.scad) |
| Canaleta de entrega por gravedad y guías muelle de carga | 1 kit | PLA | Impresión 3D FDM | [canaleta_muelle.scad](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/maqueta_impresa/scad/canaleta_muelle.scad) |
| Caja de control / gabinete (360×240×80 mm) | 1 | Acrílico 3 mm | Corte láser | [precios.yaml](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/config/precios.yaml#L330) |
| Rodamientos 608ZZ (8×22×7 mm) para rodillos de cintas | 8 | Acero | Comercial | Catálogo ferretería |
| Rodamiento con brida KFL08 (eje 8 mm cinta vasos) | 1 | Acero/Zinc | Comercial | Catálogo ferretería |
| Rodamientos 623ZZ (3×10×4 mm, rodillos guía del carro) | 4 | Acero | Comercial | Catálogo ferretería |
| Rueda loca de bola metálica 3/4" (apoyo carro) | 1 | Acero | Comercial | Catálogo ferretería |
| Acoples flexibles aluminio 5 a 8 mm (NEMA17 → rodillo) | 2 | Aluminio | Comercial | Catálogo ferretería |
| Acople rígido 5 a 8 mm (28BYJ-48 → carrusel) | 1 | Latón/Aluminio | Comercial | Catálogo ferretería |
| Barras de acero calibrado Ø8 mm (~1,2 m en cortes) | 2 | Acero | Comercial/Corte | Catálogo ferretería |
| Resorte de compresión Ø15×38 mm (prensa) | 1 | Acero | Comercial | Catálogo ferretería |
| Imán de neodimio N35 6×3 mm (indexado carrusel) | 1 | Neodimio | Comercial | `catalogo.json`: `Iman_N35_6x3` |
| Tornillería métrica comercial (M3×10, M3×12, M4×16, M4×20, M5×10, tuercas M3/M4/M5, prisioneros M3, 1/4" webcam) | ~40 | Acero | Comercial | Especificado en `config/precios.yaml` y `chasis_impreso/salida/lista_materiales.md` |
| Bandas de transporte (monedas 55 mm y vasos 75 mm con separadores) | 2 | Goma / PVC | Fabricación propia / ensamble | Modeladas en SCAD |

---

## 3. Conexiones del proyecto

- **Ubicación del esquema y tabla de conexiones:**
  - Código fuente único: [sim/conexiones.py](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/sim/conexiones.py)
  - Documento generado y tabla pin a pin: [docs/conexiones.md](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/docs/conexiones.md)
  - Esquema eléctrico global y tablas de pines: [docs/electrica.md](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/docs/electrica.md) y [docs/revision-final.md](file:///D:/cosas%20uni/Micros/Micros%20teoria/github/Sensores-Teoria/proyecto-final/docs/revision-final.md)
- **Número de conexiones:**
  - Contabiliza exactamente **44 grupos de cables** que suman **150 hilos individuales pin a pin** (107 hilos en la estación fija / caja de potencia y 43 hilos en el subsistema móvil del carro).

---

## 4. Limitaciones actuales de Unicomp para este proyecto

1. **Emulación de firmware MicroPython:** Unicomp no ejecuta código MicroPython/C++ en los microcontroladores simulados (requiere emulador QEMU/Wokwi o puente TCP).
2. **Controlador I2C PCA9685:** La pieza `PCA9685` carece de modelo de comportamiento eléctrico/lógico (`behavior: null`), por lo que no puede recibir comandos I2C ni modular los 6 servomotores.
3. **Control de servos por tren de pulsos PWM:** Unicomp no calcula cinemática angular ni rotación mecánica derivada del ancho de pulso PWM en `Servo_SG90` y `Servo_MG996R`.
4. **Cámaras web y procesamiento de visión artificial:** Las piezas `Webcam_1080p_anillo` y `Webcam_720p` son elementos pasivos sin captura de frames ni enlace con OpenCV / ArUco.
5. **Comportamiento de drivers paso a paso A4988 y TMC2208:** No implementan lógica de micropasos por pulsos STEP/DIR para girar cinemáticamente los NEMA 17.
6. **Sensor láser de distancia ToF VL53L0X:** Carece de emulación del bus I2C (comandos de registro, cambio de dirección con pin XSHUT) y de cálculo de distancia por raycast.
7. **Red y enlace de comunicación inalámbrico ESP-NOW:** No existe capa de emulación de radio RF entre los dos ESP32 (fijo y carro).
8. **Cinemática diferencial y física de contacto:** Unicomp no resuelve la física de avance por fricción de bandas, gravedad en canaletas, empuje de vasos ni dinámica de ruedas del carro.

---

**Hecho:** Inventario completo y cruce exhaustivo pieza por pieza entre el proyecto final de monedas y Unicomp.
**Archivos tocados:** Ninguno (modo estricto de solo lectura).
**Cómo lo probaste:** Lectura y verificación programática de `sim/catalogos.py`, `sim/conexiones.py`, `docs/componentes.md`, `docs/sensores.md`, `config/precios.yaml` y revisión de piezas en los scripts SCAD.
**Pendiente:** Nada; entregable completo y ajustado al encargo.
