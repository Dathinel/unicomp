# Pruebas a mano (Daniel, con el ratón)

La app nunca se ha abierto con nadie delante: todo lo de abajo está sin confirmar. Si algo falla, queda un informe en `%LOCALAPPDATA%\Unicomp\fallos\` y el InfoBar dice «Algo falló» con la ruta.

## Abrir

1. Doble clic en `Unicomp.bat` (publica si cambió `src\` y abre `dist\Unicomp\Unicomp.exe`).
2. Debe verse: barra de título propia con «Unicomp», panel «Catálogo» a la izquierda con 131 componentes (nombre · categoría), la barra de herramientas (Abrir, Guardar, 3D | Esquema, Cable, paleta), la Protoboard 830 en el centro y la barra de estado abajo con el nombre de la GPU.
3. El tema (claro/oscuro) tiene que seguir al del sistema; cámbialo en Windows con la app abierta.

## Tras la ronda D (6-nov): sin confirmar con ratón

### D5: portada de arranque y presupuesto

1. **Sin cuadro blanco:** abre `dist\Unicomp\Unicomp.exe` (mejor grabándolo o mirando con atención): antes del primer cuadro de WinUI tiene que verse una ventana oscura con los paneles en su sitio (catálogo, lienzo, panel derecho y banco con los anchos guardados) y el icono en el centro del lienzo; luego la ventana real aparece en el mismo lugar, sin salto ni parpadeo. Mide ~40 ms en caliente (`arranque.armazon_visible_ms` en `dist\medir.txt`, tras `Unicomp.bat -Medir`).
2. **Cifras:** `Unicomp.bat -Medir` deja `dist\medir.txt` con los hitos `arranque.*_ms` y `primer_cuadro_ms` (≤ 1 s en caliente); compara con `docs\experimentos.md` §8. El exe pesa 14,2 MB y la carpeta `dist\Unicomp` 71,3 MB (presupuesto 0.2: ≤ 80 MB).

### D2: osciloscopio

1. **Con señal:** monta el divisor con potenciómetro (guía «Divisor con potenciómetro») o una fuente con `Waveform` Sine/Pulse, simula (`F5`) y abre el banco en la pestaña Osciloscopio. Modo Medir (`M`): clic en un hueco para CH1 y otro en otro nodo para CH2: aparecen las dos trazas (CH1 en acento, CH2 en ámbar) moviéndose. Sal del modo Medir: las trazas siguen grabando.
2. **Controles:** «Base de tiempo» cambia la escala horizontal y «V/div» la vertical (valores 1-2-5); «Autoescala» encuadra la señal; «Pausa» congela las trazas y se reanuda al soltar. Un clic en la gráfica pone el cursor con su lectura en la línea de abajo; la frecuencia estimada sale junto a los botones con señales periódicas.
3. **CSV:** «Exportar CSV…» guarda `t (s);Canal 1 (V);Canal 2 (V)` separado por punto y coma (Excel español lo abre en columnas). Recuerda la última carpeta de exportaciones.

### D4: exportar y diálogos con memoria

1. **Menú:** Archivo › Exportar lista PNG del montaje…, SVG del esquema…, Materiales CSV…, Copiar materiales como tabla y Medidas CSV…. Cada uno recuerda su carpeta la próxima vez (las exportaciones comparten una, distinta de la de abrir/guardar/informes).
2. **PNG:** al exportar pregunta tamaño (pantalla o doble) y fondo (con el del lienzo o transparente); el transparente se comprueba pegándolo sobre fondo de color en Word/PowerPoint.
3. **SVG:** el archivo no lleva rectángulo de fondo (`background="none"`): sobre una página oscura se ve sin caja.
4. **Medidas CSV:** con medidas anotadas, exporta etiqueta, puntas +/−, lectura y hora por fila.

### D3: vértices de cable en 3D

1. **Arrastrar un doblez:** con un cable seleccionado en el 3D salen unos tiradores en su trazado; arrastra uno: el cable se dobla por ahí y al soltar queda un solo paso de deshacer («vértice del cable»). Con dos puntos movidos queda un arco suave; con tres o más, una poligonal.
2. **Persistir:** guarda, cierra y abre: los dobleces vuelven igual, con los extremos vivos (mueve un componente al que llega el cable y el tramo se adapta sin perder los puntos).
3. **Enderezar:** menú contextual del cable › «Enderezar» quita los puntos y vuelve al trazado calculado; `Ctrl+Z` devuelve los dobleces. En Esquema el cable seleccionado en 3D sigue resaltando su red en cian.

### D1: informe HTML

1. **Abrir:** `Ctrl+I` (o Archivo › Informe…, o «Hacer el informe» al terminar una guía): a la izquierda el formulario (alumno, asignatura, título, fecha, notas) y las casillas de secciones; a la derecha la vista previa sobre «papel» claro en cualquier tema.
2. **Contenido:** marca y desmarca casillas (cenital, perspectiva, esquema, materiales, medidas, osciloscopio, avisos, guía, notas) y mira que la vista previa las refleja.
3. **Guardar:** «Guardar HTML…» escribe un archivo autocontenido (imágenes `data:` dentro); ábrelo en el navegador sin red e imprime a PDF: tiene que quedar en un par de páginas. Referencia: `dist\autoprueba-informe.html` (56 KB con capturas). La carpeta se recuerda aparte.

## Tras la ronda C (1-nov): sin confirmar con ratón

### C1: avisos con explicación

1. **Lista:** monta un LED directo a los rieles (sin resistencia) y un cable rojo que acabe en el riel `top-`. La pestaña dice «Avisos (2)» y la barra de estado «⚠ 2»; en la lista, «Errores» con «LED1 · LED sin resistencia» (icono rojo) y «Avisos» con «c3 · Color de cable confuso» (icono ámbar). Al desplegar salen tres líneas en negrita: «Qué pasa», «Por qué» y «Cómo arreglarlo», y se leen de un tirón sin cortar palabras con el panel a su ancho de fábrica (320).
2. **Clic:** un clic en la fila selecciona el LED y lo centra en el 3D sin cambiar el zoom; en Esquema, centra el símbolo. Un clic en la fila del cable selecciona el cable (el inspector muestra su color) y la cámara va a su mitad. Clic en el icono ⚠ que flota sobre el LED en el 3D: se abre la pestaña Avisos con esa fila ya desplegada.
3. **Arreglar:** en «LED sin resistencia», pulsa «Arreglar»: aparece una resistencia de 220 Ω clavada en un sitio libre, el cable rojo que iba al ánodo va ahora a la resistencia y otro cable une la resistencia con el ánodo; la lista queda sin ese aviso y `Ctrl+Z` lo deshace todo en un paso («resistencia para LED1»). Si otra pieza comparte la tira del ánodo, la barra de estado explica por qué no se arregla solo. Para «Pata fuera de un hueco»: clava una resistencia en c61 (la pata 2 queda fuera de la placa), «Arreglar» la deja a 2 huecos.
4. **Solo errores:** con el filtro marcado desaparece el aviso del color y queda el del LED; sin ningún error, el panel dice «Sin errores: solo hay avisos».
5. **Sin tirones:** con 20 piezas y 30 cables, cablear seguido no tiene que notarse más lento que antes; el contador de la pestaña puede ir un instante por detrás del cable recién puesto, nunca quedarse atrás.

### C2: guía paso a paso

1. **Seguir una guía de principio a fin:** abre «LED básico» desde Guía › Guías instaladas (o desde Inicio). La pestaña Guía se pone delante con «Paso 1 de 7» y su explicación. Pulsa «Colocar» en cada paso de colocar: el fantasma nace ya en el hueco sugerido (la resistencia en c10, el LED en c20) y el magenta marca la huella; para la fuente aparece colocada junto a la placa. En los de conectar, cablea los pines que nombra el panel (los puntos magenta en 3D, los pines rodeados en el esquema) con el color pedido: «Siguiente» solo se enciende al cumplirse; un cable de otro color no vale y el paso lo dice en la barra del panel. Ctrl+→ y Ctrl+← hacen lo mismo que los botones.
2. **El pulsador de verdad:** en «LED con pulsador», «Colocar» deja el fantasma en e10 **girado 90°** (a caballo del canal, patas en las columnas 8 y 10): la explicación dice por qué (los pares internos 1-3 y 2-4, hipótesis de la D-004 pendiente de tu multímetro). Recto no cabría en los huecos.
3. **«Mostrar dónde» y atrás:** con un paso de cablear, «Mostrar dónde» lleva la cámara a los puntos magenta en 3D; en Esquema centra el símbolo. «Anterior» vuelve un paso sin perder el montaje; Guía › Reiniciar guía vuelve al paso 1. Al terminar sale «Lab completado» con «Hacer el informe» (el informe es de la ronda D).
4. **Guía y paso en el archivo:** guarda a mitad de guía y reabre: la guía vuelve en el paso en que estabas.
5. **Validar guía…:** escribe un JSON con fallos a mano (un componente que no existe, un hueco `c99`, un pin inventado, un color que no es de la paleta) y ábrelo con Guía › Validar guía…: el diálogo lista cada fallo con su línea («línea 4: paso 1: el componente … no está en el catálogo»). Con una guía buena sale «Guía correcta» con botón «Abrir».

### C3: simulación interactiva

1. **El ciclo:** monta el LED con su resistencia y pulsa `F5` (o Simular › Simular): la barra de estado dice «● Simulando 0,xx s ×1» en acento y el LED se ilumina con su corriente. `Mayús+F5` lo deja en «■ En pausa» con el tiempo guardado; `F6` da un paso del tamaño de Preferencias › Simulación (la hora sube y el LED no cambia a saltos raros); `Ctrl+F5` limpia la hora y el estado. El botón «▶ Simular» de la barra pasa a «Parar» mientras corre. `Espacio` con el foco en el lienzo hace lo mismo que `F5`; con una pieza seleccionada, sigue escribiendo su dígito en el inspector.
2. **El ratón sobre las piezas:** el puntero es una mano sobre pulsador, interruptor y potenciómetro (colócalos desde «Entrada» del catálogo). Mantén pulsado el pulsador simulando: el LED se enciende solo mientras aprietas y se apaga al soltar, sin paso de deshacer. Un clic en el interruptor lo alterna (un paso «cerrar S1») y la hora de la simulación no vuelve a cero ni se apaga el resto del montaje. La rueda sobre el potenciómetro mueve su cursor un 5 % por muesca (la barra dice «RV1: cursor al 55 %») sin acercar la cámara, y al apartar el ratón queda un solo «girar RV1» para Ctrl+Z — girar dos potenciómetros seguidos deja dos pasos.
3. **El quemado con cifras:** quita la resistencia y deja el LED directo a los rieles con F5: al instante se apaga y se oscurece, le sale una nube gris encima y el InfoBar dice «LED quemado — D1: xx mA, máximo 20,00 mA; pon una resistencia de al menos xxx Ω» con botón «Ver D1» (va a la pieza). No se repite hasta Ctrl+F5. Referencia: `dist\autoprueba-humo.png`.
4. **La resistencia al rojo:** una `Resistencia_330` sola entre los rieles se tiñe rojiza (0,44 W > 0,25 W); con una de 1 kΩ no pasa.
5. **El zumbador y el sonido:** un `Buzzer_12mm` detrás de una resistencia de 330 Ω en serie (va de sobra a sus 5 V): simulando lleva un altavoz que late encima. Simular › Sonido lo hace pitar y el LED quemado chasquea; apagado por defecto. Di si el pitido de `Console.Beep` llega sin tirones o si conviene otra vía (pendientes.md).
6. **Velocidad:** Simular › Velocidad › ×0,1 avanza la hora diez veces más lenta (la barra dice «×0,1») y «Lo más rápido» enseña «×máx»; con «(lento)» en ámbar si el equipo no da abasto. Preferencias › Simulación › Guardar deja paso, velocidad y sonido como los elegiste al reabrir.

### C0-doc: revisión 0+A

1. **Guardar mientras llega otro montaje:** con un montaje guardado en `a.unicomp` y un cambio hecho, Ctrl+S y, antes de que la barra diga «Guardado», Ctrl+N (o abre un reciente) y responde «No guardar». `a.unicomp` tiene que seguir con el montaje anterior (ábrelo) y, si el guardado llegó tarde, el InfoBar dice «No se guardó: el montaje cambió mientras se guardaba». Con un montaje pequeño la miniatura tarda poco: prueba también con el de autoprueba (20 piezas).
2. **Cola del InfoBar:** arranca con `catalogo.json` renombrado y `ajustes.json` dañado (`%LOCALAPPDATA%\Unicomp\`): primero «No está la biblioteca» y, al cerrarlo (X o 6 s), «Ajustes». Con «Recuperable» a la vista (punto 4 de B3), guarda otra cosa o provoca una pista («Guardado…»): «Recuperable» no se pisa; la pista sale al pulsar Recuperar, Descartar o la X. Di si el ritmo (6 s por aviso) se hace lento.
3. **Animar corriente:** pulsa `I` (o Preferencias › Lienzo › Animar corriente) y reinicia: la animación arranca como la dejaste; la barra dice «Corriente animada.» / «Corriente sin animar.».
4. **Orbitar y volver:** con una pieza seleccionada, arrastra desde el vacío lejos y vuelve a soltar casi donde empezaste: la cámara orbita y la pieza sigue seleccionada (antes se deseleccionaba). Un clic con pulso (menos de 4 px) sí deselecciona.
5. **Nuevo con el esquema a medias:** en Esquema, selecciona R1 y empieza a arrastrarlo; sin soltar, Ctrl+N (No guardar) y añade una resistencia desde el catálogo: el R1 nuevo no sale seleccionado ni se mueve solo.

### C5: esquema

1. **Etiquetas:** en Esquema, arrastra la referencia «R1» (o su valor) de un símbolo: se mueve en rejilla y el símbolo se queda; Ctrl+Z la devuelve; guardar y abrir la conserva. Si al pulsar sobre la etiqueta se arrastra el símbolo (o al revés), di a qué zoom pasa: la zona de agarre es de unas dos líneas de texto y el cuerpo manda si se pisan. Capas › Etiquetas (botón de capas de la barra o Ver › Capas) las oculta en el esquema y quita los rótulos de valor del 3D; Cables, Avisos y Marcadores de guía ocultan lo suyo en las dos vistas, y todo se recuerda al reiniciar.
2. **Ratsnest:** con R1 y un LED cableados, arrastra un módulo grande (ESP32) encima del pin del LED y vuelve a cablear otro par de pines tapados por el módulo (o Ctrl+Z y Ctrl+Y sobre el cable): la conexión sale como recta discontinua de pin a pin en vez de un cable que atraviesa el módulo; aparta el módulo (o Ctrl+L) y se traza en L.
3. **Red resaltada:** clic en un cable del esquema: él va en acento y los demás de su red en cian, y en Montaje (Dividido lo enseña a la vez) los tubos de esa red también en cian. Clic en un cable del 3D tiñe de cian los cables de su red en el esquema. Clic en el vacío lo quita.
4. **Copiar y pegar:** selecciona R2 y un LED cableados entre sí (rectángulo o Ctrl+clic), Ctrl+C y Ctrl+V dos veces: aparecen R3+LED2 y R4+LED3 con su cable, cada pareja dos pasos más abajo y a la derecha, seleccionadas; en Montaje están clavadas en huecos libres. Ctrl+D duplica en un paso; Ctrl+X corta y Ctrl+V lo devuelve con otra referencia. Editar › y el menú contextual (Duplicar en la pieza, Pegar en el vacío) hacen lo mismo. En Montaje, Ctrl+C sigue copiando la imagen 3D y Pegar/Duplicar avisan que son del esquema.
5. **Flechas:** con símbolos seleccionados y el foco en el esquema (clic en él), las flechas los mueven una unidad y Mayús+flechas cuatro; cada pulsación es un paso de deshacer y los cables se vuelven a trazar. Con el foco en un botón o en el catálogo no deben moverse.

### C4: banco y multímetro

1. **Multímetro:** M abre el banco en la pestaña Multímetro; clic en un hueco y luego en una pata: las puntas dicen «+ Fila a · columna 10» y «− R1.1» y la lectura grande cambia con el selector V/A/Ω (en A, con las puntas abrazando un nudo, dice «varias ramas»; en Ω simulando, «Ω: pausa la simulación»). Di si la lectura de 28 px se lee desde lejos y si el selector se entiende sin rótulo.
2. **Anotar:** escribe una etiqueta y pulsa «Anotar medida» (o Simular › Anotar medida): la barra dice «Anotada: 12,00 V (entre rieles) · 1 medida anotada», el contador del banco sube y Ctrl+Z la quita. Guarda, cierra y abre: el contador sigue (la lista de medidas llega con el informe, D1/D4). Renombra desde el inspector la pieza de una punta: la medida la sigue; bórrala: desaparece (decisión provisional; las de hueco a hueco se quedan).
3. **Sonda:** con la simulación en marcha, pasa el ratón por un cable o por una pata clavada: globo «3,28 V · 12,40 mA» junto al puntero sin clics, que se va al salir; sobre un hueco vacío o colocando una pieza no sale nada. Di si simulando parpadea (el globo se reabre con cada valor nuevo) o si estorba al cablear o arrastrar.
4. **Materiales:** la pestaña muestra la tabla (Componente · Cantidad · Valor, y los cables por color con su largo); «Copiar como tabla» y pegar en Word y en Excel: tiene que salir como tabla de tres columnas, no como texto corrido; «Exportar CSV…» guarda el CSV de siempre. Referencias: `dist\autoprueba-sonda.png` (globo sobre el cable con el banco abierto) y `dist\autoprueba-materiales.tsv`.

## Tras las rondas B y B′ (1-nov): sin confirmar con ratón

Lo que el verificador no pudo juzgar, un recorrido por tarea; las capturas de referencia las deja `Unicomp.bat -Autoprueba` en `dist\` (no tapar la ventana de Unicomp mientras corre: la captura de Claro lee la pantalla).

### B1 y B2: catálogo y miniaturas

1. **Buscar:** Ctrl+F lleva el foco a la caja del catálogo; «led», «resistor», «R», «10k», «pulsador», «botón» e «infrarrojo» (FC-51) dejan solo lo esperado y abren las secciones; vacía la caja y vuelven los plegados que tenías.
2. **Secciones:** Pasivos, Semiconductores, Entrada, Protoboard y cables, Sensores, Alimentación, Actuadores, Drivers, Módulos y Microcontroladores; clic en la cabecera pliega y al reiniciar sigue plegada. El botón de la cabecera del panel alterna cuadrícula (3 por fila) y lista, y también se recuerda.
3. **Favoritos y recientes:** al pasar el ratón por una celda aparece la estrella; pulsarla la lleva a «Favoritos» (arriba) y sobrevive a reiniciar. Cada pieza colocada entra en «Recientes» (8 como mucho).
4. **Celda:** pista con la descripción y los pines al pasar el ratón; clic derecho da Colocar · Favorito · Ficha…; doble clic abre la Ficha (pines con su papel, límites, huella, guías que la usan) y «Colocar» desde ella arranca el fantasma. Editar › Ficha del componente… y el menú contextual de una pieza clavada abren la de la seleccionada.
5. **Arrastrar:** arrastra una resistencia desde el catálogo hasta la protoboard: el fantasma sigue al puntero y al soltar sobre un hueco libre se clava (la barra lo dice); sobre un hueco ocupado no se clava y la barra explica por qué; soltar sobre el esquema añade el símbolo.
6. **Miniaturas (B2):** cada celda muestra la pieza renderizada en 3D con fondo transparente en vez del gris con las iniciales (captura de referencia `dist\autoprueba-catalogo.png`), y al reabrir la app salen al instante (caché en disco). En frío, el primer lote baja a 10 fps un instante: di si se nota el tirón en el primer segundo tras abrir.
7. **Biblioteca regenerada en caliente:** con la app abierta, corre `build\exportar-biblioteca.py` (o toca un `.glb` de `dist\biblioteca`) y cambia el texto de búsqueda del catálogo: la celda de esa pieza se repinta con el modelo nuevo (no con el viejo bajo otro nombre en `miniaturas\`). Con `%LOCALAPPDATA%\Unicomp\miniaturas` convertida en archivo de solo lectura, el catálogo abre con las celdas grises, sin colgarse ni avisar en cada pieza.

### B3: inicio, recientes y autoguardado

1. **Inicio:** al abrir la app sale la página Inicio encima del editor (captura de referencia `dist\autoprueba-inicio.png`): «Nuevo montaje» y «Abrir…» a la izquierda, «Recientes» en el centro y «Guías» (las 4 de `guias\`) a la derecha. Esc o la × la cierran; «No mostrar al inicio» se recuerda al reiniciar; Archivo › Cerrar (Ctrl+W) la vuelve a abrir con un montaje vacío detrás. Clic en una guía abre un montaje nuevo con ella en el panel derecho.
2. **Recientes:** guarda un montaje con alguna pieza: entra el primero en Inicio con su miniatura (la vista 3D de cuando guardaste) y en Archivo › Recientes. Borra o mueve el archivo desde el Explorador: en Inicio sale atenuado, la pista lo dice y un clic lo quita de la lista.
3. **Pregunta al cerrar:** con cambios sin guardar, la ×, Alt+F4, Archivo › Salir, Nuevo, Abrir, Cerrar y los recientes preguntan «¿Guardar los cambios?» con Guardar / No guardar / Cancelar. Guardar sin ruta abre el diálogo de guardar; cancelar ese diálogo deja la app como estaba. Sin cambios, nada pregunta.
4. **Autoguardado tras un apagón:** coloca una pieza, espera 2 minutos (Preferencias › General cambia los minutos) y mata `Unicomp.exe` desde el Administrador de tareas. Al reabrir, el InfoBar dice «Recuperable» con Recuperar / Descartar: Recuperar devuelve la pieza y deja el montaje con «•» (Guardar lo escribe donde estaba). Lo mismo con un archivo guardado: edítalo, espera, mata la app y vuelve a abrirlo (desde Recientes); la entrada de Inicio ya decía «Recuperable · copia de las hh:mm». Guardar o «No guardar» borran la copia, que vive en `%LOCALAPPDATA%\Unicomp\autoguardado\`.

### B4: protoboard legible y aviso en pieza

1. **Rótulos:** acerca la cámara (rueda) a una esquina de la protoboard: letras a–j a los dos lados, números 1, 5, 10… 60 arriba y abajo, «+» y «−» en los extremos de cada riel con su línea roja o azul. Una pieza encima los tapa. La captura de referencia es `dist\autoprueba-cenital.png` (tecla 7 + Exportar PNG debería dar lo mismo).
2. **Tira bajo el ratón:** en cualquier modo, la tira de 5 huecos (o el riel entero) bajo el puntero se marca en verde y la barra de estado dice «Fila c · columna 12» (o «Riel + superior · 5»); al salir del lienzo se borra. Con un cable a medias, pasar por la misma tira (o una unida a ella por cables) la pone en rojo; colocando una pieza, se pone en rojo donde no cabe (hueco ocupado o pata fuera).
3. **Rejilla:** G o el botón Rejilla quitan y ponen la rejilla sutil bajo la protoboard; el botón refleja el estado y sobrevive a reiniciar. No sale en Exportar PNG ni en Ctrl+C.
4. **Rueda:** acerca hacia el punto que hay bajo el puntero (ese punto se queda quieto), también en cenital (7).
5. **Aviso en la pieza:** monta un LED directo a la fuente sin resistencia: sobre el LED aparece un círculo tachado rojo (triángulo amarillo para los de severidad media, círculo con «i» para informativos). Al pasar el ratón sale un globo con la causa junto al puntero y la pista en la barra de estado; clic en el icono selecciona la pieza (abrir la pestaña Avisos llega con C1).

### B6: inspector

1. **Pestaña:** el panel derecho abre en Inspector (Inspector · Guía · Avisos) y recuerda la pestaña y las secciones plegadas al reiniciar. Sin nada seleccionado enseña el montaje: cambia el nombre e Intro: la barra de título pone «•» y Ctrl+Z lo deshace; marca «Rieles partidos por la mitad» y comprueba que un cable de un extremo a otro del riel deja de unir.
2. **Edición directa:** clic en una resistencia clavada y, con el lienzo enfocado (borde verde), teclea `4,7k`: al primer dígito el campo Valor del inspector se abre con el «4» y el cursor detrás; Intro aplica y la barra dice «R1 = 4,7 kΩ (ahora Resistencia 4k7)»; las bandas del inspector y las de la pieza en 3D pasan a amarillo · violeta · rojo · dorado; Ctrl+Z vuelve a la de antes. Teclea `390` e Intro: la pieza no cambia de modelo pero sus bandas en 3D pasan a naranja · blanco · marrón · dorado. Esc a medias de escribir deja el valor que había y devuelve el foco al lienzo. Con una pieza seleccionada, 7 ya no es Cenital (sigue en Ver y en la barra). Captura de referencia: `dist\autoprueba-inspector.png`.
3. **Referencia y modelo:** cambia «R1» por «R7» e Intro: la pieza se sigue llamando así en el esquema y en los cables; escribir una referencia repetida avisa y la deja como estaba. En un LED, «Modelo del catálogo» cambia el color (rojo → verde) conservando hueco y cables.
4. **Varias piezas:** Ctrl+clic sobre dos resistencias distintas: el valor dice «—»; escribe `1k` e Intro: las dos cambian y Ctrl+Z las devuelve en un solo paso. Las notas también se aplican a todas.
5. **Ver en la otra vista:** con una pieza seleccionada, «Ver en esquema» (botón, menú contextual) pasa al esquema con el símbolo seleccionado y centrado; «Ver en montaje» vuelve con la pieza seleccionada. Ctrl+Inicio centra la selección en la vista activa.
6. **Lectura en vivo:** con F5 y una pieza seleccionada aparece «Lectura en vivo» con la tensión de cada pin, la corriente, la potencia y, en el LED, su estado y la barra frente a su máximo; se mueve mientras simula.
7. **Cable:** clic en un cable 3D: el inspector dice de dónde a dónde va, el largo estimado y los pines que une; la paleta cambia su color (Ctrl+Z lo deshace). «Forma» cambia el trazado del cable seleccionado (Arco, Puente, Recto) y marca la actual. Un cable que empieza en el «+» de la fuente sale rojo y en el «−» negro sin tocar la paleta.

### B7: temas en caliente y Preferencias

1. **Tema en caliente:** Archivo › Preferencias (Ctrl+,) › General › Tema: Claro. Sin pulsar Guardar, la ventana entera, el fondo del 3D, la rejilla, el esquema, la barra de título con sus botones y el propio diálogo pasan a claro; Cancelar devuelve Grafito; Guardar lo deja y sobrevive a reiniciar. Prueba Alto contraste (negro, blanco y cian) y Seguir a Windows (cambia el modo claro/oscuro en Ajustes de Windows con la app abierta: debe seguirlo sin reiniciar). Captura de referencia: `dist\autoprueba-claro.png`.
2. **Menús y desplegables:** cambia el tema con un menú de la barra de título y el desplegable del color del cable abiertos, y vuelve a abrirlos después: salen en el tema nuevo, sin texto claro sobre fondo claro ni al revés.
3. **Acento:** Preferencias › General › Elegir…: el selector cambia el verde de botones, pestañas, casillas y la marca de la barra de título al momento; con un acento flojo (amarillo claro) sobre Claro sale la nota «no llega a 3:1; se usa #…» y el color se oscurece solo. «Del tema» vuelve al verde.
4. **Escala:** Ver › Escala › 125 %: todo crece (menús y diálogos no), la ventana se sigue pudiendo arrastrar por el centro de la barra de título y minimizar/maximizar/cerrar responden; al 90 % igual; el 3D no se ve borroso. Preferencias › Escala solo se aplica al Guardar.
5. **Presentación:** Ctrl+Mayús+P: trazos del esquema el doble de gruesos, texto más grande, cables 3D más gordos; otra vez lo quita y sobrevive a reiniciar.
6. **Preferencias:** las cinco pestañas (General, Lienzo, Simulación, Atajos, Avanzado). Lienzo › «Abrir el banco al medir» desmarcada: Medir ya no despliega el banco. Alumno y asignatura, protoboard por defecto y autoguardado se guardan. Atajos muestra la misma lista que F1 (las teclas no se cambian todavía). Captura de referencia: `dist\autoprueba-preferencias.png`.

### B8: cables con formas y colores

1. **Desplegable del cable:** el botón pequeño junto a Cable abre 12 colores en dos filas y debajo Automática · Arco · Puente · Recto. Elige «rosa» y «Puente» y tiende un cable de hueco a hueco: sale rosa y en ángulo recto pegado a la placa; con «Automática», un jumper de 5 huecos o menos sale puente y uno más largo, arco. La muestra del botón y su pista dicen el color y la forma.
2. **Por encima de las piezas:** coloca un ESP32 (o un LCD) y tiende un arco de un lado al otro: el cable pasa por encima del módulo sin atravesarlo; míralo desde varios ángulos (captura de referencia `dist\autoprueba-cables.png`) y orbita por debajo del nivel de la placa: ningún cable se hunde en la protoboard. Un cable que sale de un pin de lado (FC-51) sale recto del pin antes de subir.
3. **Menú contextual:** clic derecho sobre un cable en Montaje: Color ▸ (12) y Forma ▸ (Arco, Puente, Recto) lo cambian al momento; Ctrl+Z lo deshace (el tooltip de Deshacer dice «forma del cable c3»). En Esquema el menú del cable solo trae Borrar.
4. **Esquinas:** acerca la cámara a un puente: el tubo dobla en ángulo recto con un pequeño inglete; si se ve pinzado o feo, dilo (es la esquina más barata).

### B9: separación de patas

1. **Arrastrar la pata:** clava una Resistencia 330 (c20–c24), selecciónala y arrastra la pata derecha (pulsa sobre el alambre, no sobre el cuerpo) hasta c27: la tira bajo el ratón va en verde mientras valga y en rojo en otra fila o sobre un hueco ocupado; al soltar, la pata se dobla como un tubo del cuerpo al hueco y la barra de Deshacer dice «patas de R1». Arrastra ahora la pata izquierda (la de anclaje) a c21: la pieza se reclava ahí y la derecha se queda en c27. Si al soltar en otra fila la barra no avisa «La pata tiene que ir en la fila o columna de la otra pata», dilo.
2. **Inspector:** con la pieza seleccionada, Colocación trae «Separación: 4 huecos» con ±; pon 3 e Intro y después 7: la pata se dobla y los cables que llegaban a su columna la siguen; con un hueco ocupado el campo vuelve a lo que había y la barra dice cuál. Referencia: `dist\autoprueba-patas.png` (3 y 7 huecos).
3. **Cómo se ve el doblez:** acerca la cámara: en una resistencia el tubo sale del cuerpo a la altura de la pata y baja en el hueco nuevo; en un LED o un electrolítico baja recto, dobla justo bajo el cuerpo y entra. Si la pata parece salir de dentro del cuerpo (a 3 huecos lo hace un poco, porque el cuerpo mide más que 2 huecos) o el color del tubo no es el del alambre, dilo.
4. **Valor y modelo:** cambia el valor de esa resistencia a 1k (modelo nuevo del catálogo): la separación se conserva; vuelve a poner 4 huecos y la pata vuelve a su sitio sin tubo.

### B10: esquema → montaje sin duplicados ni «sin sitio»

1. **La secuencia que fallaba:** en Esquema añade fuente, resistencia, LED, pulsador y otra resistencia y cabléalos; pasa a Montaje: cada pieza una sola vez, el pulsador clavado a caballo del canal (girado), nada encima de nada y un cable 3D por cable del esquema. Vuelve a Esquema, añade un LED y un ESP32 con sus cables y pasa a Montaje: 7 piezas, las nuevas en huecos libres cerca del centro. Cambia de vista diez veces seguidas: nada se mueve y el título no marca cambios.
2. **Sin sitio:** Archivo › Nuevo con la Protoboard 400 y añade desde Esquema tres ESP32. Al pasar a Montaje el InfoBar dice «2 piezas sin sitio (U2, U3): colócalas a mano» con el botón «Colocar U2»: púlsalo y la pieza sigue al ratón como fantasma (R gira, clic clava donde quepan las patas, Esc la deja sin colocar); clavada, el InfoBar pasa a «1 pieza sin sitio (U3)». Ctrl+Z la devuelve a la lista. Borrar en Esquema una de las clavadas hace que la que faltaba entre sola. Ninguna pieza aparece fuera de la protoboard salvo las que no tienen huella (fuente, módulos).

### B11: esquema sin solapes y Ordenar

1. Monta en 3D cinco o seis piezas con cables (vale la guía «LED básico» más un ESP32) y pasa a Esquema: ningún símbolo pisa a otro ni a su referencia o valor, y los cables van en L o Z rodeando los símbolos, nunca por dentro. Arrastra un vértice de un cable, luego arrastra otro símbolo (no el de ese cable): el vértice movido sigue donde lo dejaste.
2. Arrastra un símbolo encima de otro y pulsa Ctrl+L (o Editar › Ordenar): solo el que pisaba se mueve al sitio libre más cercano y sus cables se vuelven a trazar; los demás no se tocan, y las referencias y los valores se siguen leyendo. La barra dice cuántos cambiaron; con nada solapado dice «Esquema ya ordenado» y no añade paso de deshacer. Ctrl+Z lo deshace de golpe. Capturas de referencia: `dist\autoprueba-esquema-solapado.png` y `dist\autoprueba-esquema-ordenado.png`.
3. Arrastra un símbolo sobre un cable ajeno y Ctrl+L: el símbolo se queda y es el cable el que lo rodea.
4. **Fuente:** de los cinco pines sin usar solo salen +V2 y −V2, rotulados a la izquierda del símbolo (L, N y PE se ocultan: decisión provisional de C5). Cablea +V2 y −V2 a dos piezas: cada cable sale en horizontal de su propio punto, sin tramos en diagonal.

### B12: valor y modelo desde el esquema

1. Coloca una Resistencia 330 en la protoboard con dos cables, pasa a Esquema y haz doble clic en su símbolo: escribe `1k` e Intro. La barra dice «R1 = 1 kΩ (ahora Resistencia 1k)», el símbolo pone 1 kΩ y en Montaje la pieza es la 1k del catálogo en los mismos huecos con los mismos cables; Ctrl+Z devuelve la 330. Escribe `470` (sin modelo): el símbolo pone 470 Ω, la pieza 3D no cambia de modelo y sus bandas pasan a amarillo · violeta · marrón · dorado. Prueba también `4k7` (cambia a la Resistencia 4k7) y, en un condensador cerámico, `2,2 µF` (sin modelo): conserva la pieza y el símbolo pone el valor nuevo.

### B13: banco que se quita

1. **Cerrar del todo:** con el banco abierto (Ctrl+B o M), la × de su cabecera, Ctrl+B, Ver › Banco y el doble clic en el separador lo quitan entero: ni fila ni separador con pestaña (captura de referencia `dist\autoprueba-sin-banco.png`); la barra de estado dice cómo reabrirlo. Al reiniciar sigue cerrado.
2. **Arrastrar hasta abajo:** arrastra el separador hacia la barra de estado: el banco encoge hasta desaparecer y al soltar se cierra; suéltalo a media altura y vuelve a 120 px como mínimo. Ctrl+B lo reabre con la altura que tenía antes de cerrarlo arrastrando. Si al encoger el contenido del banco se ve feo (se recorta), dilo.
3. **Medir:** con el banco cerrado, M lo reabre; con Preferencias › Lienzo › «Abrir el banco al medir» desmarcada, M deja el banco cerrado y la lectura solo se ve junto a la punta en el 3D.

## Tras la ronda A (1-nov): armazón, sin confirmar con ratón

1. **Ventana:** cierra y vuelve a abrir: reabre con la misma posición, tamaño y maximizada. Cambia el ancho del catálogo y del panel derecho arrastrando el separador, pliega el banco: al reiniciar siguen igual.
2. **Barra de herramientas:** solo glifos (Seleccionar · Cable · Medir · Mano | Rotar · Voltear · Duplicar · Borrar | Deshacer · Rehacer | Encuadrar · Cenital · Rejilla · Nombres · Capas) y a la derecha Montaje · Esquema · Dividido. Cada botón tiene pista «Acción (tecla)» al pasar el ratón.
3. **Vistas:** Ctrl+1/2/3 cambian a Montaje/Esquema/Dividido y Ctrl+Tab rota. En Esquema el 3D desaparece y, quieto, la app no gasta GPU (Administrador de tareas); el esquema sale centrado. En Dividido vuelven las dos lado a lado.
4. **Menús:** barra de título propia con Archivo, Edición, Ver, Montaje, Simular, Guía, Ayuda; cada entrada muestra su tecla. Archivo › Nuevo pregunta si hay cambios. Clic derecho sobre pieza, cable o vacío abre el menú contextual.
5. **Avisos de la app:** el InfoBar bajo la barra de título se cierra solo a los 6 s cuando no tiene botón. Abrir un `.unicomp` roto da «No se pudo abrir el montaje» en el InfoBar y la app sigue.
6. **Portapapeles:** Ctrl+C con la vista 3D enfocada y pegar en Paint: aparece la imagen del montaje con fondo transparente (en Paint, blanco).
7. **Atajos:** F1 abre Ayuda › Atajos con búsqueda; con la página abierta solo funcionan los de Archivo y Esc la cierra. Escribir en un cuadro de texto no dispara atajos.

## Orbitar

- Arrastrar con el botón izquierdo gira alrededor de la protoboard; no debe pasar por el cenit ni dar la vuelta.
- La rueda acerca y aleja (cada tic un 10 %).
- Arrastrar con el derecho o el central desplaza la vista.
- Quieto, la app no debe gastar GPU (Administrador de tareas).

## Armar

Al abrir se ve la Protoboard 830 en el centro (en vez del cubo) y la barra de estado dice «0 componentes · 0 cables».

1. **Colocar:** clic en `Resistencia 330 · basicos`. Al mover el ratón sobre la protoboard aparece la resistencia en verde siguiendo al hueco más cercano (sus dos patas a cuatro columnas). `R` la gira 90° (las patas pasan a dos filas de la misma columna). Clic la clava y queda resaltada en amarillo; `Esc` antes del clic cancela. Repite con `LED 5mm Rojo` y con `FC-51 · sensores` (el FC-51 no tiene patas hacia abajo: se apoya sobre el hueco).
2. **Seleccionar y borrar:** clic sobre una pieza la resalta (la barra dice «Seleccionado R1»); clic en el vacío la suelta. `Supr` borra la seleccionada. `Ctrl+Z` deshace y `Ctrl+Y` rehace cada colocación, giro, borrado o cable.
3. **Cablear:** botón «Cable» (o volver a pulsarlo para salir). Elige un color de la paleta (rojo, negro, amarillo, verde, azul, blanco). Clic en un hueco (queda una marca naranja) y clic en otro hueco o en un pin: aparece un tubo del color elegido con forma de arco. El contador de cables sube. Clic en un pin del FC-51 y en un hueco: el cable sale por el lado del header.
4. **Red resaltada:** sin botones pulsados, al pasar el ratón por un hueco se marcan en cian los 5 huecos de su tira (o todo el riel) y las tiras unidas por cables hueco-hueco.
5. **Etiquetas:** acerca con la rueda hasta estar a menos de 12 cm: sobre cada pin de cada pieza aparece su nombre (GND, OUT, VCC, 1, 2, A, K) de cara a la cámara. Al alejar desaparecen.
6. **Guardar y abrir:** «Guardar…» (o `Ctrl+S`) pide un `.unicomp`; es un zip con `montaje.json` y `miniatura.png` (ábrelo con 7-Zip para verlo). «Abrir…» (o `Ctrl+O`) lo carga y los contadores vuelven.
7. Orbitar sigue igual: arrastrar con el izquierdo **en el vacío** gira (no cuenta como clic si te mueves más de 4 px), la rueda acerca, el derecho desplaza. Arrastrar **sobre una pieza clavada** no orbita: la mueve (punto 9).
8. **Cables:** en modo Cable, tras el primer clic el cable sale del hueco y sigue al ratón (tubo del color elegido) hasta el segundo clic. Fuera del modo Cable, clic sobre un tubo lo selecciona (se aclara; la barra dice «Cable c1 seleccionado») y `Supr` lo borra; `Ctrl+Z` lo devuelve. Clic en el vacío lo suelta.
9. **Mover:** pulsa sobre una pieza clavada y arrastra: aparece su fantasma verde imantado al hueco; `R` lo gira mientras arrastras; al soltar se clava ahí y sus cables se recalculan (el que llegaba a su columna la sigue). `Esc` durante el arrastre la deja donde estaba. Soltarla en el mismo sitio no añade paso de deshacer.
10. **Huecos ocupados:** intenta clavar una resistencia con una pata sobre otra ya clavada o sobre el extremo de un cable: no se clava, el fantasma sigue y la barra dice «El hueco c14 está ocupado.». Lo mismo al girar con `R` una pieza clavada si una pata caería en hueco ocupado, y si una pata cae fuera de la protoboard («No cabe…»).
11. **Cámara:** `7` pone la vista cenital ortográfica (protoboard recta, sin perspectiva); `F` encuadra toda la protoboard con lo colocado. Arrastrar con el izquierdo vuelve a perspectiva. «Exportar PNG…» abre Guardar como y escribe el cuadro actual (en cenital es la captura del informe).
12. **Miniatura:** al guardar, `miniatura.png` dentro del `.unicomp` mide 256 px de lado mayor.

## Simular, medir y avisos

1. **Ejecutar:** con resistencia + LED + fuente cableados (como la autoprueba: `+V1` al riel `top+`, `-V1` a `top-`, riel a la resistencia, resistencia al ánodo, cátodo al riel `top-`), pulsa «Ejecutar». El LED se aclara (más cuanta más corriente). «Pausar» lo congela y «Reiniciar» vuelve a t = 0. Quieto y en pausa, la app no debe gastar GPU; simulando, repinta seguido.
2. **Corriente:** con «Corriente» pulsado, puntos recorren cada cable: más rápido cuanta más corriente, azul cerca de 0 V y rojo en la tensión máxima.
3. **Avisos:** quita la resistencia y une el LED directo a los rieles. Sobre el LED aparece «AVISO» y abajo el panel «Avisos» con «LED1 va directo a la alimentación sin resistencia: se quema». Al pasar el ratón por el rótulo, el texto sale en la barra de estado. En «Esquema» el símbolo del LED lleva un borde rojo. Al ejecutar, el LED se pone blanco (sobrecorriente).
4. **Medir:** botón «Medir»; clic en un hueco del riel `top+` (marca roja) y otro en `top-` (marca negra): sobre la segunda punta y a la derecha de la barra de estado sale «12,00 V» y, en pausa, los Ω vistos desde los rieles; simulando, además los mA de la fuente. Con las puntas en los dos extremos de la resistencia: 330 Ω en pausa y ≈10 mA simulando. Un tercer clic empieza otra medida; `Esc` o el botón salen del modo.
5. **Pulsador:** coloca `Pulsador 6x6` en serie con el LED. Un clic sobre él lo cierra (y otro lo abre): simulando, el LED se enciende y se apaga; `Ctrl+Z` deshace el cambio.

## Esquema (D-001: las dos vistas son el mismo montaje)

1. **Ida:** con lo armado en 3D, pulsa «Esquema». Tienen que estar los mismos componentes (R1, D1, S1…) con sus símbolos y los cables lógicos que la protoboard y los cables físicos hayan unido (dos piezas en la misma tira de 5 huecos cuentan como unidas).
2. **Editar:** arrastra un símbolo (se mueve en rejilla, un solo paso de deshacer). Arrastra desde un punto azul (pin) hasta otro pin: aparece un cable rojo. Clic selecciona símbolo o cable (en color de acento); `Supr` lo borra. Rueda acerca sobre el cursor; botón central desplaza. `Ctrl+Z`/`Ctrl+Y` deshacen igual que en 3D (es la misma historia).
3. **Añadir:** clic en el catálogo estando en Esquema añade el componente al esquema (la barra dice «R2 (Resistencia 330) añadido»).
4. **Vuelta:** pulsa «3D». Lo añadido o cableado en el esquema tiene que aparecer en la protoboard: piezas con huella clavadas en huecos libres, las que no tienen huella (fuente, módulos) fuera de la protoboard, y cada cable del esquema como un tubo. Borrar en el esquema borra la pieza en 3D.
5. **Exportar SVG:** en Esquema, «Exportar SVG…» abre Guardar como; ábrelo en el navegador y compara con lo que ves (giros y volteos incluidos).
6. **Guardar/abrir con esquema:** guarda, cierra, abre: las dos vistas vuelven iguales (con giros, volteos, vértices movidos y valores).
7. **Girar y voltear:** con un símbolo seleccionado, `R` lo gira un cuarto de vuelta y `V` lo voltea; sus cables se vuelven a trazar a los pines nuevos. Cada tecla es un paso de deshacer.
8. **Vértices:** clic en un cable lo selecciona y muestra un cuadrado en su codo; arrástralo (va en rejilla) y el cable queda con dos tramos nuevos. Mover un símbolo vuelve a trazar sus cables en L (se pierde el vértice movido: es lo esperado).
9. **Valor:** doble clic sobre un símbolo (resistencia, condensador, fuente) abre un cuadro con su valor; escribe `4.7k`, `100n`, `12` o `4,7 kΩ` e Intro: el texto bajo la referencia cambia, `Ctrl+Z` lo deshace, y en el `.unicomp` queda en `montaje.json` (`value`). `Esc` o un texto que no es número lo deja como estaba. Mientras escribes, `Supr`, `R`, `V` y `Ctrl+Z` actúan en el cuadro, no en el esquema.

## Foco del teclado

- En 3D: haz clic en el visor y pulsa `Supr`, `Ctrl+Z`, `Ctrl+Y`, `R`, `7`, `F`: tienen que actuar aunque el último clic haya sido en el catálogo o en un botón (los atajos son de la ventana).
- En Esquema: igual, con el esquema enfocado (clic en él) y después de haber usado el catálogo.
- Con el cuadro de valor abierto, las mismas teclas van al cuadro (punto 9 del esquema).
- «Ayuda» en la barra de herramientas abre el panel de atajos; compáralo con lo que hace cada tecla.

## Guía y lista de materiales

1. **Abrir guía:** en el panel «Guía» de la derecha, «Abrir guía…» y elige `guias\led-basico.json`. Aparecen el título y los pasos; el primero va en negrita con «→» y en la protoboard se marcan en magenta los huecos donde va la resistencia (c10 a c14). «Siguiente» está apagado.
2. **Cumplir un paso:** coloca la resistencia de 1 kΩ en cualquier sitio (no hace falta el sugerido): el paso pasa a «✓», el estado dice «Paso cumplido» y «Siguiente» se enciende. Púlsalo: el paso 2 se resalta y las marcas pasan al LED.
3. **Conectar:** en un paso «Cable…», los dos pines a unir se marcan en magenta en 3D y, en «Esquema», con un anillo magenta. Al cablearlos (por huecos o pin a pin) el paso se cumple.
4. **Sobra:** pon un cable entre dos pines que la guía no pida: el estado lo dice («Sobra el cable…») y el paso «Comprueba» no se cumple hasta que lo quites (Ctrl+Z).
5. **Lista de materiales:** botón «Lista de materiales…» pide un `.csv`; ábrelo con Excel o el Bloc de notas: componentes con cantidad, valor y referencias, y cables por color con el largo total en cm. `dist\autoprueba-bom.csv` es el de la autoprueba (3 piezas, 3 colores).
6. **Autoprueba:** `Unicomp.bat -Autoprueba` arma el montaje de `led-basico.json` sin ratón y deja `dist\autoprueba.png` (LED encendido, puntos de corriente y lectura «12,00 V»), `.svg`, `.txt` y `-bom.csv`; si algo de arriba falla, compara con lo que ella consigue.

Qué no hay todavía: texturas (las serigrafías salen en color plano), aviso de colisión entre cuerpos de piezas (solo entre patas), orbitar arrastrando desde encima de una pieza clavada (mueve la pieza).
