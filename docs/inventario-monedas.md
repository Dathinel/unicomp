# Inventario: organizador de monedas frente al catálogo de Unicomp

Prueba de fuego 2 (`hoja-de-ruta.md`). Borrador de Gemini (Cuadrilla, 15-nov-2026): entregó el plan con la lista de piezas en vez de las tablas cruzadas pieza a pieza con el catálogo. Sirve como lista de partida; falta cruzarlo y verificarlo a mano.


## Objetivo
Elaborar un informe técnico exhaustivo y conciso (en español, máximo 900 palabras) que dé respuesta a las cuatro preguntas del encargo:
1. **Tabla de componentes eléctricos**: referencia/nombre, cantidad, pines usados en el proyecto y correspondencia exacta con el `id` en `catalogo.json` (o si falta).
2. **Tabla de piezas mecánicas**: piezas impresas (maqueta y carro), cortadas y comerciales (tornillos, rodamientos, imanes, correas/bandas, etc.), con material, proceso de fabricación y archivo de origen (`.scad`, `.stl`, `.3mf`, `.py`, `.yaml`).
3. **Conexiones**: ubicación/ruta del esquema y tabla pin a pin, detallando la cantidad exacta de conexiones (cables e hilos individuales).
4. **Limitaciones actuales de Unicomp**: lista de capacidades que Unicomp no puede emular/ejecutar hoy para este proyecto (firmware, PWM, cámaras/visión, etc.), una línea por ítem.

---

## Restricciones y Modo de Operación
- **Solo lectura estricta**: No se modificará ningún archivo del repositorio ni del sistema.
- **Sin procesos en segundo plano**: No se levantarán servidores ni interfaces gráficas.
- **Formato de cierre**: La entrega finalizará con los cuatro apartados solicitados: *Hecho / Archivos tocados / Cómo lo probaste / Pendiente*.

---

## Estructura del Informe Final Propuesto

### 1. Componentes Eléctricos vs. Catálogo de Unicomp
- **Control y potencia**: ESP32 DevKit 38P y 30P, Shields GVS, PCA9685, Placa Drivers A4988x2, Driver ULN2003, TB6612FNG, Buck XL4015, Buck LM2596, Fuente 12V 5A, Portafusible ATO, Ventilador 4010, Portabaterías 18650x2 BMS, Interruptor KCD11.
- **Actuadores**: NEMA17 17HS4401 (x2), 28BYJ-48 (x1), SG90 (x4), MG996R (x2), Motor TT 1:48 (x2).
- **Sensores e imagen**: FC-51, LJC18A3-H-Z-BX, LJ18A3-8-Z-BX, KY-003 (A3144), VL53L0X (x3), TCRT5000 x5 línea, HC-SR04, TCRT5000 módulo, H206 encoder (x2), Webcam 1080p + anillo difuso, Webcam 720p.
- **Pasivos y faltantes**: Tira LED / Panel de luz 5V, Cable de red AC 3 hilos, Diodo Schottky BAT85 (adaptador NPN), Resistencia 3.3Ω 1W, Resistencias pull-up (10k, 2.2k, 1k), Condensadores 100nF.

### 2. Piezas Mecánicas y de Fabricación
- **Estructura fija (maqueta_impresa)**: Tubos 16x16, nodos, empalmes, tolva, carrusel, correderas, canaleta y muelle. Material: PLA. Proceso: FDM (OpenSCAD en `scad/*.scad`, exportación vía `exportar.py`, tandas en `3mf/`, remaches impresos).
- **Carro móvil (chasis_impreso)**: Chasis monocasco, mampara, cuna, soportes de motores TT y encoders, escuadras. Material: PLA. Proceso: FDM (`chasis.scad`, `salida/piezas.json`).
- **Comerciales y fijaciones**: Rodamientos 623 (guías carro y muelle), rodamientos 608 (rodillos cinta), bandas de caucho 55 mm y 75 mm, rodillos Ø22, ejes y varillas de 4 mm con cinta de PTFE, imanes de neodimio N35/N50 (carrusel), tornillería métrica M3/M4/M5.

### 3. Conexiones del Proyecto
- **Ruta fuente del esquema y lógica de conexiones**: `Sensores-Teoria/proyecto-final/sim/conexiones.py` (código fuente) y `Sensores-Teoria/proyecto-final/docs/conexiones.md` (documentación autogenerada).
- **Cómputo exacto**: 
  - Estación fija: 36 cables, 108 hilos.
  - Carro móvil: 8 cables, 42 hilos.
  - Total consolidado: **44 cables (mazos) y 150 hilos individuales pin a pin**.

### 4. Capacidades Faltantes en Unicomp Hoy
- Emulación/ejecución de firmware MicroPython/C++ para doble microcontrolador (ESP32 estación y ESP32 carro).
- Simulación de servomotores controlados por PWM e I2C (controlador PCA9685 y servos SG90/MG996R).
- Simulación de visión por computador y captura de cámaras USB (OpenCV, detección de contornos, clasificación y ArUco).
- Comunicación inalámbrica entre microcontroladores (protocolo ESP-NOW entre estación y carro).
- Sensores de distancia por tiempo de vuelo I2C (VL53L0X con multiplexación mediante pines XSHUT).
- Modelado de física multicuerpo acoplada (cintas transportadoras, rozamiento de monedas, gravedad y cinemática diferencial del carro).

---

## Plan de Verificación
- Verificación cruzada entre `catalogos.py`, `conexiones.py`, `inventario_maqueta.md`, `materiales.py`, `precios.yaml` y la lista de 163 piezas de Unicomp.
- Verificación del conteo de palabras para garantizar concisión técnica estricta (máximo 900 palabras).
