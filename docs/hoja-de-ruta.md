# Hoja de ruta: Unicomp para sacar un proyecto universitario entero (Daniel, 15-nov-2026)

La idea de Unicomp, en palabras de Daniel: **que un universitario saque su proyecto usando solo una app**: electrónica, mecánica, materiales, planos e informe. Esto son ideas apuntadas para armarlas con el tiempo; no hay fechas. Lo que se vaya haciendo pasa a `plan.md` y `CHANGELOG.md`.

## El nombre

**Unicomp** junta dos mitades, y la app va enfocada a lo que dicen:

- **Uni:** único (una sola app para todo el proyecto) y universidad (hecha para universitarios).
- **Comp:** componente (las piezas reales, electrónicas y mecánicas), completo (el proyecto entero, de la idea al informe y a los planos) y compilar (reunir todo y sacarlo armado, como un compilador).

Toda función nueva se mide contra eso: ¿acerca a que un universitario saque su proyecto completo, con sus componentes, en una única app?

## Proyectos de prueba (cada uno es una «prueba de fuego» como la de la estación)

| Orden | Proyecto | Dónde está | Qué pone a prueba |
|---|---|---|---|
| 1 | Estación meteorológica (Sensores, guía 8) | `D:\cosas uni\Sensores\estacion_meteorologica` | En curso: `prueba-estacion.md` |
| 2 | Organizador de monedas, «Sistema de Logística de Monedas Inteligentes» (Micros, proyecto final) | `D:\cosas uni\Micros\Micros teoria\github\Sensores-Teoria\proyecto-final` (lista y justificación de componentes en `D:\cosas uni\Micros\Micros teoria\github\`) | Mecánica con piezas impresas o cortadas, actuadores, sensores de paso, micro |
| 3 | Proyecto de Sensores teoría, monitor de estrés y fatiga: electrodos y guantes (ECG, humedad de la piel/GSR, temperatura) | `D:\cosas uni\Proyecto Final Sensores` (`Canal1_ECG…`, `Canal2_GSR_Piel`, `Canal3_Temperatura_DS18B20`, `diseno`, `manual_armado`) | Amplificador de instrumentación, señales pequeñas, filtros, electrodos |

## Ideas

### Informe
- Exportar el informe con el formato de la skill de informes de Física (IEEE a dos columnas, Word), **sin logo de la universidad ni datos personales**: resumen, marco, montaje, tabla de conexiones, esperado frente a medido, gráficas, conclusiones y bibliografía.

### Mecánica y materiales
- Saber de qué es cada pieza: madera (MDF, triplex), metal (acero, aluminio), plásticos de impresión 3D (PLA, PETG, ABS), acrílico, cartón, y piezas comerciales (rodamientos, tornillos, tuercas, arandelas, imanes, ejes, resortes). Modelarlas en 3D como el resto de la biblioteca.
- Propiedades de cada material (densidad, módulo, límite elástico, resistencia a tracción y flexión; en impresión 3D, según relleno y orientación) con sus fuentes.
- Ecuaciones de esfuerzo por pieza: tracción, compresión, flexión, cortante, torsión, pandeo, aplastamiento en uniones, factor de seguridad. Un análisis de capacidades «a lo SolidWorks» con motor propio: cargas y apoyos, esfuerzo y deformación, y dónde falla la pieza y por qué.
- Buscar siempre lo comercial: tornillería métrica, imanes, arandelas, rodamientos por referencia (608, 623…), perfiles y láminas en los espesores que se consiguen.

### Fabricación
- Sacar cada pieza en el formato de su proceso: STL/3MF para impresión 3D, SVG/DXF para corte láser y corte de madera, plantillas 1:1 en PDF para cortar a mano.
- Planos lo bastante pulidos para mandarlos a hacer a una empresa: vistas, cotas, tolerancias, material, acabado, cantidad y cajetín, por pieza suelta y de conjunto (explosionado con lista de materiales), siguiendo las Normas Técnicas Colombianas de dibujo técnico (NTC, equivalentes a ISO). Antes de exportar, la app pregunta lo que falte: material, espesor, tolerancias, acabado.

### Alternativas y cambios en cadena
- Buscar varias opciones para un componente o material y cambiarlo de una vez en todo el proyecto: lista de materiales, planos, simulación e informe se actualizan solos.

### Micros, código y mundo físico (Daniel, 15-nov, tarde)
- Emular el microcontrolador según la placa real (ESP32, Arduino Uno o Nano, Raspberry Pi Pico…), con sus capacidades: pines, ADC, PWM, I²C, SPI, UART, temporizadores, Wi-Fi y ESP-NOW.
- Un entorno de programación dentro de la app, al estilo del Arduino IDE o de Thonny: editor, compilar o interpretar, subir al micro emulado, monitor serie y depurador. Varios lenguajes: C++ de Arduino, MicroPython y los que tengan sentido después.
- Modelos de comportamiento y animaciones para cada componente que lo necesite (servos, paso a paso, PCA9685, sensores I²C, pantallas, cámaras…), con un sistema abierto para añadir más en el futuro, y una pestaña por componente donde va su código o su comportamiento y cómo interactúa con el resto del circuito.
- Física: que un servo mueva una pieza de madera, que esa pieza pulse un botón y el botón active el micro. Gravedad, contactos, fricción, bandas, ruedas.
- Una cámara virtual (como la cámara de Blender) que ve la escena y alimenta al micro o al programa de visión; un micrófono con entrada de audio (senoidal o archivo); otros sensores con su estímulo físico.
- Herramientas al estilo de Blender para crear desde cero las piezas que no existan (no un Blender entero: lo que haga falta para modelar componentes).

### Animación, trabajo en grupo y otras plataformas (Daniel, 15-nov, tarde)
- Animaciones exportables con la lógica de Blender: línea de tiempo con fotogramas clave, cámara, explosionado, montaje paso a paso, la simulación grabada, y vídeo.
- Trabajo en grupo: varias personas en un mismo proyecto, más allá de pasarse el archivo: comentarios, versiones, ramas, trabajo simultáneo, roles y quién hizo qué.
- Compatibilidad con Mac y Linux.
Diseño en `diseno-equipo-animacion-plataformas.md`.

### Nunca dejar pasar un error
- No se exporta a fabricación una pieza que no aguanta su carga: se indica dónde falla y por qué.
- Un corto en la simulación se señala en el sitio exacto (qué red, entre qué pines) y la simulación se detiene ahí en vez de seguir con datos falsos.

## Orden de trabajo

Daniel lo confirmó el 15-nov por la tarde: pasar las tres pruebas de fuego e implementar **todas** las ideas de arriba, en este orden. Cada bloque va en su rama, con revisión independiente, y lo mecánico se reparte con la Cuadrilla.

1. Cerrar la estación (rondas 1 a 3 de `prueba-estacion.md`).
2. Corto localizado y simulación detenida; informe con formato IEEE.
3. Biblioteca mecánica y de materiales, con exportación a STL, SVG y DXF (el proyecto de la estación ya trae mecánica en cartón y MDF para ensayarlo).
4. Esfuerzos por ecuaciones de resistencia de materiales; después, análisis por elementos.
5. Planos con norma NTC.
6. Pruebas de fuego 2 y 3.
