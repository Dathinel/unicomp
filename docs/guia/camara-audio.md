# Cámara y audio virtuales

Unicomp trae dos entradas y salidas de verdad para los programas del alumno: una **cámara** que cualquier programa de visión abre por la red local como si fuera una webcam, y un **audio** que suena por el altavoz del PC y que un micrófono simulado oye. Es lo que hace falta para probar el código del proyecto de las monedas (OpenCV y ArUco) o un detector de aplausos sin comprar nada.

## La cámara

### Poner una webcam en el montaje

En el catálogo, sección **sensores**, están `Webcam 720p` (como una Logitech C270: 1280×720, campo de 55° en diagonal) y `Webcam 1080p anillo` (como una C920: 1920×1080, 78°). Suéltala en la mesa. Su lente es el pivote «óptica» del modelo y **mira hacia abajo** (como las cámaras cenitales del proyecto), con el arriba de la imagen hacia el rótulo de la pieza; gírala con R o con el giro fino del inspector para orientar la imagen. Para tener algo que ver, suelta al lado el `Marcador ArUco 4x4 id7`: una tarjeta de 60 mm con un marcador del diccionario `DICT_4X4_50` de OpenCV (lado de 40 mm, id 7).

La cámara ve lo que hay sobre la mesa: las piezas con su modelo 3D y las protoboards. **No ve** los cables ni las piezas de la pestaña Mecánica (todavía), ni la luz de la escena: el sombreado es el del 3D.

### Mirar por la cámara

Con la webcam elegida (o la primera que haya), **Vista › Mirar por la cámara** o **Ctrl+Num 0** (el de Blender) pone la vista 3D en su lente: el mismo campo de visión y, dentro del visor, un marco con las proporciones del sensor y su nombre («U7 · 1280×720 · f 4 mm · 48,8°»). Lo que queda dentro del marco es lo que llega al programa. Orbitar, desplazar, la rueda, F o la vista cenital la sueltan; Ctrl+Num 0 otra vez también.

### Abrirla desde Python

Al elegir la webcam, el inspector enseña su sección **Cámara y audio** con la dirección, por ejemplo `http://127.0.0.1:8090/U7.mjpg`, y los botones **Copiar dirección** y **Mirar por la cámara**. Con OpenCV:

```python
import cv2
cap = cv2.VideoCapture("http://127.0.0.1:8090/U7.mjpg")
ok, cuadro = cap.read()          # 1280×720, BGR
```

Sin instalar nada más: es MJPEG sobre HTTP. Además de `U7.mjpg`:

| Dirección | Qué da |
|---|---|
| `…/U7.mjpg` | el flujo de cuadros (`multipart/x-mixed-replace`) |
| `…/U7.jpg` | un solo cuadro |
| `…/U7.json` | la matriz de la cámara (`fx`, `fy`, `cx`, `cy`) y los coeficientes de distorsión `[k1, k2, p1, p2, 0]`, como los daría `cv2.calibrateCamera`; `cx` y `cy` son los de OpenCV, `(ancho − 1)/2` y `(alto − 1)/2` |

La referencia del nombre (`U7`) es la de la pieza en el montaje; si la renombras cambia la dirección. El servidor **solo escucha en 127.0.0.1**, rechaza cabeceras `Host` de otro nombre y no abre el puerto hasta que el montaje tiene una webcam; si el 8090 está ocupado (otra copia de Unicomp) usa uno libre y el inspector lo dice. Se apaga en Preferencias › Simulación («Cámaras virtuales por MJPEG local»), donde también se cambia el puerto; sin cámaras en el montaje, o con la casilla apagada, el servidor se cierra y suelta el puerto. Si renombras la pieza con espacios o acentos, la dirección lleva el nombre codificado (`Cam%201.mjpg`).

### Detectar un marcador ArUco

`guias\camara\aruco_pose.py` abre el flujo, detecta los marcadores del diccionario `DICT_4X4_50` con las esquinas refinadas a subpíxel y da la posición de cada uno con `cv2.solvePnP`, usando la calibración del propio `.json`:

```
python guias\camara\aruco_pose.py http://127.0.0.1:8090/U7.mjpg --lado-mm 40 --id 7
{"id": 7, "tvec_mm": [15.02, 10.04, 300.49], "rvec": [...], "esquinas_px": [...]}
```

`tvec_mm` es el centro del marcador en el marco de OpenCV (x a la derecha, y hacia abajo, z hacia delante, desde el centro óptico). Con la cámara a 30 cm del marcador, la posición sale a menos de 1 mm de la real (0,2–0,5 mm en las pruebas, con JPEG de calidad 85 y ruido de sensor). El programa del alumno corre fuera de Unicomp, sin cambios.

### Qué se simula del sensor

Lo que lleva la cámara hoy: la lente de agujero con la focal y el tamaño del sensor de su hoja, la distorsión de Brown–Conrady (`k1`, `k2`, `p1`, `p2`; las webcams del catálogo salen sin ella), ruido de lectura y de disparo, ganancia de exposición y compresión JPEG a la calidad dada (85). El ritmo es el del **tiempo virtual**: con la simulación en marcha, a ×0,2 el programa recibe 6 cuadros por segundo de pared, como con una webcam lenta; en reposo, a los fps de la cámara. Si nadie mira, no se pinta nada. Un cuadro de 720p tarda unos 120 ms de CPU (el pintado y el JPEG), así que lo normal son 3–6 cuadros por segundo, no 30.

**No entró todavía:** profundidad de campo, desenfoque de movimiento, *rolling shutter*, balance de blancos, la luz del anillo LED como luz de la escena, la cámara como pieza de la pestaña Mecánica y la cámara virtual de Windows (`cv2.VideoCapture(1)`).

## El audio

### Sonido de salida: zumbadores

Con **Sonido** encendido (Simulación › Sonido, o Preferencias › Simulación) los zumbadores suenan por el dispositivo de reproducción predeterminado de Windows:

- el **activo** (`Buzzer 12mm`) suena a **2300 Hz** mientras lo alimentes (desde ~2,3 V), con un volumen que sigue su corriente;
- el **pasivo** (`Buzzer pasivo 9mm`) suena a la **frecuencia y el ciclo exactos del PWM** que le saque el micro: `tone(25, 440)` en el ESP32 emulado da 440 Hz, medidos con una FFT sobre lo que se entrega a la salida.

No se «remuestrea» la corriente del circuito (a 10 kHz no representa un tono con armónicos): se sintetiza la onda cuadrada del dispositivo, con banda limitada para que no haya pitidos fantasma. El sonido va al ritmo **virtual**: a ×0,5 la simulación produce la mitad de las muestras por segundo y el tono sale una octava más grave, que es lo honesto; por debajo de ×0,25 el audio se calla. Sin salida de sonido en el equipo, la preferencia se queda apagada y un aviso lo dice; el multímetro y el LED quemado siguen con sus pitidos de siempre.

### Sonido de entrada: el micrófono

`Micrófono MAX4466` (sensores) es un módulo de tres pines (`OUT`, `GND`, `VCC`) con una cápsula electret y su amplificador: la salida está **polarizada a VCC/2** (1,65 V con 3,3 V) y el sonido se suma encima con la sensibilidad de la cápsula (6,3 mV/Pa, −44 dBV/Pa) por la ganancia del módulo (25 de fábrica): 94 dB SPL, un pascal eficaz, dan unos 220 mV de pico. La salida se recorta a 0,1 V de cada riel. Conéctalo a una entrada analógica de ADC1 del ESP32 (G34, por ejemplo) y alimentalo con el 3V3.

En el inspector, **Sonido que oye** elige la fuente:

| Fuente | Qué es |
|---|---|
| Tono de 1 kHz | el de siempre: con el nivel del deslizador **Estímulo** (dB SPL); 0 es silencio |
| Micrófono del PC | tu micrófono real por WASAPI compartido (Windows respeta su ajuste de privacidad y la primera vez puede pedir permiso); ±1,0 de fondo de escala son 10 Pa de pico. **Solo a ×1 y sin micro emulado**: va en tiempo de pared y con la simulación lenta llegaría cortado; con el ESP32 emulado usa un WAV, el aplauso o un generador |
| Aplauso cada 3 s | un aplauso sintético de unos 6 Pa de pico |
| Ruido rosa o blanco | de 70 dB SPL |
| Barrido | de 100 Hz a 5 kHz a 80 dB SPL |
| Archivo WAV | PCM de 8, 16, 24 o 32 bits, o `float`; en bucle |

La banda útil es de **5 kHz**: la simulación muestrea a 10 kHz y la señal se promedia en cada paso, así que la voz y los tonos entran y los ultrasonidos no. El ejemplo de la prueba: `guias\firmware\f6_aplauso\f6_aplauso.ino` lee el micrófono en G34, sigue su nivel medio y enciende el LED de G2 durante 300 ms cuando la lectura se aparta del medio más de 250 cuentas; con un aplauso el LED se enciende a los 10 ms. Y `guias\firmware\f6_tono\f6_tono.ino` es el `tone(25, 440)`.

**No entró todavía:** un selector de dispositivo de audio, el medidor de nivel, MP3 (solo WAV), el sonido de la escena (que un micrófono oiga el zumbador de al lado según la distancia), el AGC del MAX9814, el micrófono I²S y el audio con estiramiento temporal («mantener tono»).
