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
| 4 | **Modo caos** (Daniel, 22-nov: «igual que en Rodaje», para sacar la 0.0.1 lo más pulida posible) | Los tres proyectos de arriba, en el exe AOT publicado | Que nada rompa a Unicomp: ver abajo |

### Prueba de fuego 4: modo caos

Va la última, antes del repaso final con ratón, y se repite tras cada arreglo hasta que una pasada larga no deje fallos. Se hace **igual que el de Rodaje** (PR Dathinel/rodaje#704, `docs/caos.md`, `src/Rodaje.App/Shell/ChaosRun.Windows.cs`, `build/caos.ps1`): aparte de la autoprueba pero con su misma base (el exe AOT publicado, ventana oculta, datos aislados), con `Unicomp.exe --caos <semilla> <minutos>` y `build\caos.ps1`, que corre varias semillas y resume.

- **Acciones al azar con semilla** (un `Random` con esa semilla; cada paso se escribe con *flush* en `caos.log`, así que cualquier fallo se reproduce igual): teclas y atajos, comandos del catálogo y de la paleta, controles a la vista y en menús y diálogos por `AutomationPeer` (abrir desplegables y elegir al azar, escribir valores absurdos en los campos), clics y arrastres en el 3D y el esquema, cambiar de pestaña y de página (Preferencias, Exportar, Atajos), tamaños de ventana, abrir y cerrar paneles, editar el código, Ctrl+Z/Ctrl+Y en ráfaga, simular/pausar/reiniciar, compilar y cargar, depurar y pasos, generar animaciones y tomas, exportar (STL, STEP, DXF, PDF, informe), guardar, abrir, guardar como, cerrar con cambios. Sobre un corpus generado de proyectos raros (vacío, enorme, con cientos de piezas, de una versión vieja, dañado).
- **Sin rastro:** todo en `%TEMP%\unicomp-caos\<semilla>` y se borra al final; diálogos de archivo, portapapeles, programas externos (navegador, explorador) y carpetas del usuario simulados; sin red. Al final compara antes y después (datos de la app, Documentos, TEMP, HKCU) y falla si queda algo.
- **Interrupciones a destiempo:** Cancelar en mitad de cada operación con barra; matar QEMU, gdb, arduino-cli, clangd y OpenSCAD mientras trabajan; cortar el puerto 3333 y la cámara; cerrar la ventana a mitad de un guardado.
- **Datos hostiles:** abrir proyectos dañados, truncados, de una versión futura o con archivos que faltan (mallas, firmware, tomas, comentarios); catálogo y bibliotecas con entradas rotas; disco lleno y carpeta sin permiso de escritura; rutas largas y con tildes, espacios y emojis; dos instancias sobre la misma carpeta.
- **Invariantes que se comprueban tras cada acción:** el proceso no muere y no hay excepciones no manejadas; el hilo de la interfaz no se cuelga más de 10 s (un vigilante saca un minivolcado si pasa); deshacer todo devuelve el proyecto exacto del principio (huella del `montaje.json`); guardar y abrir da el mismo proyecto; nada se pierde ni se corrompe (los archivos del proyecto siempre se leen); la memoria y los procesos hijos no crecen sin límite; ningún proceso hijo queda huérfano al cerrar; los avisos dicen la causa en español.
- **En CI** nocturno y manual, no bloqueante, como en Rodaje, cuando Unicomp tenga remoto.
- **Terminado cuando:** 3 corridas de 60 min con semillas distintas sobre cada proyecto de prueba sin un solo fallo, y cada fallo encontrado por el camino arreglado con su prueba que antes fallaba (y su semilla convertida en prueba de regresión).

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
