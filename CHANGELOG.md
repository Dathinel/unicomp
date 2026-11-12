# Cambios

## Sin publicar

Una entrada por tarea: qué cambia para quien usa la app y la evidencia. El detalle de clases está en el historial de git y el diseño en `docs/diseno.md`.

### Ronda D: informe y acabado (6-nov)

- Documentación al día (D6): `pruebas-a-mano.md` por los tres momentos del estudiante (107 puntos con su captura), `pendientes.md` por tema con la única lista de preguntas, `plan.md` con el estado de la fase 4 y este registro resumido.
- Revisión de bloque de la ronda D (codex), nueve arreglos: el informe pone la fecha en español; «Exportar CSV…» del osciloscopio funciona y está en Archivo › Exportar; un seno rápido ya no se dibuja recto y la pausa congela también el cursor; las sondas no graban el nodo equivocado al cambiar el circuito; la ventana aparece al primer cuadro en su posición guardada, sin esperar 3 s ni saltar; el aviso de ajustes dañados vuelve a salir. Evidencia: cada arreglo verificado por separado; 729 pruebas, 0 advertencias.
- D5 (portada de arranque y presupuesto): al abrir se ve al instante una ventana oscura con los paneles en su sitio y la ventana real aparece encima, sin parpadeo blanco. Evidencia (`docs/experimentos.md` §8, RTX 3050): armazón a los 41 ms, primer cuadro 0,73 s en caliente y 1,24 s en frío, exe 14,2 MB, `dist\` 71,3 MB de 80; `Unicomp.bat -Medir` anota los hitos en `dist\medir.txt`.
- D3 (vértices de cable en 3D): el cable seleccionado enseña tiradores que se arrastran para doblarlo (arco con dos puntos, poligonal con más); los dobleces se guardan en el `.unicomp` y «Enderezar» los quita, todo con deshacer. Evidencia: `WireVertexTests` (guardar y abrir, arco ↔ poligonal, Enderezar, extremos que siguen a las piezas).
- D4 (exportar y diálogos con memoria): Archivo › Exportar da PNG (tamaño y fondo transparente a elegir), SVG sin fondo, Materiales CSV, Medidas CSV y el CSV del osciloscopio; cada diálogo reabre en su última carpeta (abrir, guardar, guías, exportaciones, informes). Evidencia: `MeasurementsCsvTests`.
- D2 (osciloscopio): pestaña del banco con dos canales tomados de las puntas del multímetro, base de tiempo y V/div en pasos 1-2-5, autoescala, pausa, cursor con lectura, frecuencia estimada y CSV. Evidencia: `ScopeTraceTests` (frecuencia, rango, V/div, CSV).
- D1 (informe HTML): `Ctrl+I` abre el informe con formulario (alumno y asignatura recordados), casillas de secciones y vista previa; «Guardar HTML…» escribe un archivo autocontenido que se imprime a PDF desde el navegador. Evidencia: `ReportWriterTests`; la autoprueba deja `dist\autoprueba-informe.html` con todas las secciones en 56 KB.

### Biblioteca, motor y auditoría (5 y 6-nov)

- Biblioteca y motor: 19 piezas nuevas (150 en total, 59 con modelo eléctrico); los módulos con comportamiento se simulan de verdad (LED RGB, 7 segmentos, LDO, buck, lógica HC, optoacoplador, puentes H, 555 y op-amp: `docs/modelos.md`), siete piezas dejan de ser inertes y las placas de reparto unen sus líneas por dentro. Evidencia: el motor coincide con ngspice en los 16 circuitos comparables y en los 10 casos de behaviors (`docs/validacion-ngspice.md`).
- D-009 y legal: las preguntas abiertas se cierran con la opción recomendada; `LICENSE` GPL-3.0-only, `LICENCIAS.md` con cada dependencia verificada, biblioteca y guías bajo CC BY 4.0. Preferencias gana los temas Crema y Medianoche.
- C6 (ayuda, recorrido, versión, accesibilidad): menú Ayuda completo (guía de usuario, hoja de atajos imprimible, informar de un fallo, Acerca de), recorrido inicial de 6 pasos y pistas de una sola vez, aviso de versión nueva (sin fuente hasta publicar) y nombre accesible en todos los botones de solo icono. Evidencia: pruebas de `OnboardingGuide` y `UpdateChecker` y la prueba que recorre los XAML buscando botones sin nombre.
- Auditoría A1-A8 y M1-M20, cada punto con su prueba:
  - **A1:** una pieza o un cable con el hueco fuera de la protoboard avisa `PIN_A_MEDIAS` en vez de tumbar la app; cambiar de protoboard avisa y no toca nada si algo quedaría fuera.
  - **A2:** al abrir, las piezas que el catálogo no reconoce se quitan con aviso («Se quitaron N piezas…»).
  - **A3:** un GLB malformado da un error con mensaje útil, no un fallo de rango.
  - **A4:** una guía ilegible no impide abrir el montaje: avisa y abre sin ella.
  - **A5:** dos fuentes a distinta tensión en la misma red avisan `FUENTES_ENFRENTADAS` en vez de dar `NaN`; la barra de estado dice «no converge» cuando el simulador no converge.
  - **A6:** los transistores PNP y los MOSFET de canal P se simulan con su polaridad (`Transistor_PNP_BC557`).
  - **A7:** en las placas GVS los pines `.V` reciben la alimentación; solo `5V.x`, `3V3.x` e `I2C.VCC` la dan.
  - **A8+M20:** una fuente da tensión en cada salida respecto de su masa; sin masa avisa `FUENTE_SIN_GND`.
  - **M1:** el relé `Rele_1CH` conmuta de verdad (bobina en `IN`, contacto `COM` → `NO`).
  - **M2:** las cadenas de alimentación (buck → ESP32) funcionan en cualquier orden.
  - **M5:** dos patas de la misma pieza en la misma red avisan `PIEZA_PUENTEADA`.
  - **M9:** el zener recorta en inversa (`Diodo_Zener_1N4733`).
  - **M10:** el LED RGB cae en los avisos de LED sin resistencia e invertido, como cualquier LED.
  - **M12:** la descripción del pulsador 6x6 dice los pares 1-3 y 2-4 (D-004).
  - **M16:** una edición que falla a medias se revierte entera y no entra a deshacer.
  - **M17:** si el cálculo de avisos falla, la lista dice «Avisos sin calcular» en vez de quedarse vacía.
  - **M18:** un valor ≤ 0 avisa `VALOR_NO_VALIDO` y se simula con el mínimo: ni corto ni `NaN`.
- Build: `Microsoft.DotNet.ILCompiler` fijado a 10.0.14 por la CVE-2026-111497 del que trae el SDK 10.0.401 (la auditoría NU1903 tumbaba el build); quitar el pin cuando el SDK traiga 10.0.14 o más.

### Ronda C: el lab guiado (1 a 6-nov)

- C3 (simulación interactiva, D-008): F5 o Espacio simulan, Mayús+F5 pausa, F6 da un paso y Ctrl+F5 reinicia, con el tiempo y la velocidad en la barra de estado; el pulsador mantenido, el interruptor y el potenciómetro con la rueda actúan sin reiniciar la simulación; el LED sin resistencia se quema con humo y un aviso con cifras, la resistencia sobrecargada se tiñe al rojo y el zumbador late y, con Sonido, pita. Evidencia: pruebas de interacción en caliente sin rearme y de quemado persistente; la autoprueba recorre el ciclo y deja `dist\autoprueba-humo.png`.
- C2 (guía paso a paso): panel Guía con contador, explicación de cada paso, «Colocar» que deja el fantasma en su hueco, color de cable exigido, «Mostrar dónde», Anterior, Reiniciar y «Lab completado»; Guías instaladas en el menú, guía y paso guardados en el montaje y **Validar guía…** con los fallos por línea. Evidencia: las cuatro guías de serie se completan haciendo solo lo que el panel ofrece y el validador señala los 5 fallos sembrados; 484 pruebas.
- C4 (banco y multímetro): multímetro con selector V/A/Ω, puntas rotuladas y lectura grande; «Anotar medida» guarda la lectura con etiqueta y hora en el montaje; Materiales con «Copiar como tabla» (pega como tabla en Word y Excel) y CSV; simulando, pasar el ratón por un cable o una pata muestra «3,28 V · 12,40 mA». Evidencia: pruebas de la medida que sigue a la pieza al renombrarla y se va al borrarla, del TSV de tres columnas y de la sonda; `dist\autoprueba-sonda.png` y `autoprueba-materiales.tsv`.
- C5 (esquema): referencia y valor arrastrables; Capas para ocultar cables, etiquetas, avisos y marcadores de guía; una conexión sin paso limpio sale como recta discontinua; clic en un cable resalta su red en las dos vistas; copiar, cortar, pegar y duplicar con referencias nuevas; las flechas mueven la selección; la fuente oculta L, N y PE. Evidencia: pruebas de pegar dos veces (R3 y R4), flechas, etiqueta con deshacer, conexión pendiente y red resaltada desde cada vista.
- C1 (avisos con explicación): pestaña Avisos agrupada por gravedad con qué pasa, por qué y cómo arreglarlo, filtro «Solo errores», clic que lleva a la pieza y «Arreglar» para el LED sin resistencia y la pata fuera de hueco; el cálculo ya no frena la edición. Evidencia: prueba de cobertura (ninguna regla sin sus tres textos), avisos de 1,7 a 0,9 ms, `dist\autoprueba-avisos.png`; 454 pruebas.
- Miniaturas: un fallo al pintar o guardar una miniatura (disco lleno, carpeta sin permiso) ya no cuelga las siguientes, y una biblioteca regenerada con la app abierta repinta la pieza con el modelo nuevo. Evidencia: dos pruebas en `ThumbnailCacheTests`.
- C0-doc (revisión de las rondas 0 y A): Guardar no pisa el archivo viejo si Nuevo o Abrir terminaron entre medias («No se guardó»); el InfoBar encola en vez de pisar un error o un aviso con botón; «Animar corriente» se recuerda; orbitar y volver al origen no deselecciona; un montaje nuevo no hereda la selección del esquema anterior. Evidencia: 7 pruebas nuevas (451) y la cola del InfoBar en la autoprueba.

### Rondas B y B′: el primer minuto (1-nov)

- Autoprueba: las capturas usan `WindowCapture` de Rodaje enlazado, así que no dependen de qué ventana esté encima; el lote de miniaturas en frío no deja huecos de más de 40 ms (18 ms medidos, 55 fps) y se comprueba «sin sitio» con tres ESP32 en la Protoboard 400.
- Edición 3D tras la revisión: cablear y colocar no recalculan el esquema hasta que se mira o se guarda. Evidencia: 3,29/3,73 → 1,81/1,70 ms por edición al montar 20 piezas y 30 cables en Debug (`docs/experimentos.md` §5).
- Verificación de los arreglos de la revisión B/B′: 437 pruebas, 0 advertencias; con los doce arreglos revertidos fallan exactamente los 19 casos nuevos. `-Medir`: 2,30-2,33 ms por edición (tope 2 ms, por la rejilla a medio paso), 7.200 fps orbitando y 170 con animación, primer cuadro 640 ms; exe 13,3 MB, `dist\Unicomp` 70,4 MB.
- Revisión del núcleo B/B′: cambiar de modelo conserva los cables y se rechaza si las patas quedan fuera o en huecos ocupados; los cables pin a pin salen de la superficie; las patas dobladas se arrastran también con la cámara inclinada; recolorear un cable no reinicia la simulación. Evidencia: regresiones en `ReplaceDefinitionTests`, `WireRouteTests`, `LegSpanTests` y `EditCommandsTests`.
- Ventana tras la revisión B/B′: la copia de autoguardado ofrecida al abrir se aparta hasta Recuperar o Descartar (editar mientras tanto no la pisa); los minutos de autoguardado valen al guardar Preferencias; Nuevo y Cerrar usan la protoboard de Preferencias; el contraste alto de Windows se sigue en caliente; el campo Valor con varias piezas solo sale si comparten magnitud; el inspector lista las piezas sin sitio con «Colocar». Evidencia: +5 pruebas (423).
- Esquema tras la revisión B/B′: los cables de los pines laterales de la fuente salen en horizontal, sin tramos en diagonal, y el cable a −V1 ya no cuelga sobre su rótulo. Evidencia: pruebas con la `Fuente_12V_5A` real.
- Verificación de las rondas B y B′: 418 pruebas, 0 advertencias; exe 13,3 MB y `dist\Unicomp` 70,4 MB; autoprueba con las doce capturas; `-Medir`: 1,48 ms por edición, 4.503 fps orbitando y 143 con animación, primer cuadro 706 ms.
- B13 (banco que se quita): Ctrl+B, la × de su cabecera, el doble clic en el separador o arrastrarlo hasta abajo cierran el banco del todo; Medir lo reabre si «Abrir el banco al medir» está marcada. Evidencia: `LayoutTests` (+2, 411) y `dist\autoprueba-sin-banco.png`.
- B9 (separación de patas): resistencias, diodos, LED, condensadores e inductores admiten otra separación entre patas, arrastrando la pata en 3D o con «Separación: N huecos» en el inspector; la pata se pinta doblada hasta su hueco y los cables la siguen. Evidencia: `LegSpanTests` y `dist\autoprueba-patas.png` (3 y 7 huecos).
- B6 (inspector): pestaña Inspector con el montaje (nombre, alumno, protoboard, rieles partidos), la pieza (referencia, valor con prefijos, bandas, modelo, colocación, lectura en vivo, notas), varias piezas a la vez y el cable (color, forma, largo); teclear un dígito con una pieza seleccionada edita su valor y las bandas de una resistencia sin modelo se tiñen en 3D. Evidencia: +9 pruebas (390) y `dist\autoprueba-inspector.png`.
- B8 (cables): los cables nunca bajan de la placa y pasan por encima de las piezas; tres formas (Arco, Puente, Recto) y 12 colores desde el botón Cable, el menú contextual y el inspector. Evidencia: `WireRouteTests` (un ESP32 entre dos huecos sin ningún punto del cable dentro de su caja; 389 pruebas) y `dist\autoprueba-cables.png`.
- B10 (esquema → montaje): pasar de Esquema a Montaje ya no duplica piezas ni cables; lo que no tiene sitio se coloca en espiral desde el centro y, si no cabe, queda «sin sitio» con aviso y botón «Colocar». Evidencia: 9 pruebas, entre ellas la secuencia de Daniel (7 piezas, 0 solapes, 0 cables repetidos) y la protoboard llena.
- Revisión de las rondas 0 y A: los informes de fallo no se pisan entre sí y la ventana se restaura en el monitor correcto (o en el principal si ya no está). Evidencia: 8 pruebas nuevas (361); exe 12,0 MB.
- B0 (`NearestHole` en O(1)): una edición 3D con 20 piezas baja de 7,59 a 0,65 ms y alternar el pulsador de 17,2 a 1,9 ms (`docs/experimentos.md` §5), con el mismo hueco y la misma distancia que la búsqueda vieja en 1000 puntos por protoboard.
- B3 (inicio, recientes y autoguardado): página Inicio con Nuevo, Abrir, Recientes con miniatura y Guías; autoguardado cada 2 minutos con «Recuperable» al reabrir; «¿Guardar los cambios?» al cerrar. Evidencia: `AutosaveStoreTests`; la autoprueba recupera 3 piezas y deja `dist\autoprueba-inicio.png`.
- B7 (temas y Preferencias): Grafito, Claro, Seguir a Windows y Alto contraste se aplican sin reiniciar; acento a elegir con contraste garantizado, escala 90-125 %, modo Presentación y Preferencias con cinco pestañas y vista previa que Cancelar deshace. Evidencia: +8 pruebas (361), `dist\autoprueba-claro.png` y `autoprueba-preferencias.png`.
- B11 (esquema sin solapes): ningún símbolo pisa a otro ni a un cable, los cables rodean los símbolos y «Ordenar» (Ctrl+L) recoloca solo lo solapado. Evidencia: 10 piezas al azar con 0 solapes (383 pruebas), capturas de antes y después, 1,08 ms por edición.
- B12 (cualquier valor y cambio de modelo): el valor admite cualquier cifra de su magnitud (470, 4k7, 2,2 µF…); si el catálogo modela ese valor, la pieza cambia de modelo conservando sitio, giro y cables. Evidencia: 5 pruebas (`Resistencia_330` → «1k», «470» sin modelo, deshacer).
- Miniaturas (al unir B1): PNG propio, porque el codificador de WinRT mataba la app bajo Native AOT (0xC000027B). Evidencia: `dist\autoprueba-catalogo.png`.
- B5 (Core de edición): deshacer con etiqueta («Deshacer «colocar R1»»), valores con prefijos (4.7k, 100n, 2M2), multiselección y `montaje.json` v2 con alumno, asignatura, notas, medidas, guía y rieles partidos. Evidencia: un montaje v1 de `tests/Datos` carga con los campos nuevos por defecto.
- B4 (protoboard legible y aviso en pieza): rótulos a–j, números y «+/−» sobre la placa, tira bajo el ratón en verde o rojo, fila y columna en la barra de estado, rejilla conmutable, rueda que acerca al cursor e icono de aviso por gravedad sobre la pieza. Evidencia: `dist\autoprueba-cenital.png` y `autoprueba-fc51.png`.
- B2 (miniaturas): cada pieza del catálogo se pinta en 3D y se guarda en caché. Evidencia (`docs/experimentos.md` §7): 131 miniaturas en 0,65-0,74 s en frío sin bajar de 56 fps y 40 ms en caliente.
- B1 (catálogo): búsqueda sin tildes, con sinónimos y por valor («led», «resistor», «10k»), secciones plegables, cuadrícula o lista, favoritos, recientes, arrastrar al lienzo y Ficha de cada pieza. Evidencia: prueba de 10 consultas; la autoprueba suelta una resistencia sobre c30.

### Rondas 0 y A: medir y armazón (1-nov)

- Verificación de las rondas 0 y A: 282 pruebas, 0 advertencias, exe 11,4 MB, carpeta 68,5 MB y autoprueba correcta.
- A6 (barra de herramientas y vistas): barra solo con glifos y pista «Acción (tecla)», segmentado Montaje · Esquema · Dividido, Simular e Informe en la barra de título y menú contextual; en Esquema el 3D se para. Evidencia: `ToolbarTests` y `dist\autoprueba-dividido.png`.
- A4 (notificaciones): un único InfoBar para los avisos de la app, con barra de avance en las acciones largas; un fallo inesperado deja informe en `fallos\` y la app sigue. Evidencia: la autoprueba lo fuerza.
- A5 (atajos): todas las acciones con id y tecla en un solo catálogo; menú, botón y teclado hacen lo mismo; página Atajos (F1) con búsqueda y `docs/guia/atajos.md` generado. Evidencia: prueba que falla si el markdown difiere del catálogo.
- A3 (armazón): barra de título propia con menús, paneles con separadores que recuerdan ancho y plegado (el lienzo conserva 480 px), capa modal, lienzo enfocable y barra de estado con el plural correcto.
- A7 (render fuera de pantalla): Exportar PNG y Ctrl+C dan la vista 3D con fondo transparente. Evidencia: `dist\autoprueba-alfa.png`; 2 ms a 64×64 y 8 ms a 1080p (`docs/experimentos.md` §6).
- A2 (servicios de la App): ajustes en `%LOCALAPPDATA%\Unicomp\ajustes.json` (un archivo dañado se aparta), la ventana reabre donde se cerró e informes de fallo en `fallos\`. Evidencia: 39 pruebas de la App.
- A1 (tema): paleta propia con acento verde protoboard `#3DAA6B`; ningún color ni tamaño fuera de `Theme/`. Evidencia: `NoLooseColorsTest` y pruebas de contraste AA.
- 0.2 (cifras de partida): `Unicomp.bat -Medir` y la tabla con presupuestos de `docs/experimentos.md` §5 (≥ 60 fps, `dist\` ≤ 80 MB, primer cuadro ≤ 1 s).
- A0: Rodaje como submódulo `externo/rodaje` (`git submodule update --init --depth 1` tras clonar); qué se enlaza y qué se escribe propio, en `docs/diseno.md` §3.10.
- 0.1 (fallos 1 y 2 del repaso con ratón): las piezas se asientan a 2 mm de la protoboard en vez de quedar en lo alto de las patas, y los módulos con header lateral (FC-51) se apoyan por su base.

### Fases 0 a 3 (31-oct)

- Catálogo único: `catalogo.json` v2 con el modelo eléctrico de `build/electrico.json` (valor, límites, papel de cada pin, huella).
- Editor 3D sobre la Protoboard 830: colocar con fantasma imantado, girar, mover, seleccionar, borrar, cablear, red resaltada, nombres de pines, cenital y encuadre, deshacer y rehacer, guardar y abrir `.unicomp`.
- Esquema 2D sobre el mismo montaje (D-001): añadir, arrastrar, girar, voltear, cablear pin a pin, mover vértices, editar el valor y exportar SVG; lo hecho en una vista aparece en la otra.
- Simulación en vivo con motor propio: LED que se ilumina con su corriente, animación de corriente por los cables, multímetro de dos puntas, pulsadores e interruptores, avisos en vivo.
- Modo guiado: guías JSON con pasos colocar, conectar y comprobar que comparan redes, no posiciones; cuatro guías de serie. Lista de materiales a CSV.
- Revisión independiente del 31-oct (Codex y agy), hallazgo por hallazgo en `docs/revision-fases-0-3.md`: picking en cenital, huellas contra la protoboard real, la simulación reanuda donde iba y un clic sin arrastre conserva su acción. D-003 (un módulo solo alimenta si su entrada cuelga de una fuente) y D-004 (pares del pulsador).
- Evidencia al 31-oct: 95 pruebas, 0 advertencias, exe AOT 9,8 MB y carpeta 66,8 MB; autoprueba con el LED a 10,23 mA, 12,00 V entre rieles, guía 7/7 y lista de materiales 3+3.
