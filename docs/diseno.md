# Diseño de la interfaz y el acabado de Unicomp (fase 4)

Documento definitivo de la fase 4 (`plan.md`), decidido en D-006. Sintetiza tres propuestas juzgadas el 1-nov: la arquitectura copiada pieza a pieza de Rodaje, el principio de los «tres momentos» del estudiante y la precisión sobre lo que el Core ya tiene. WinUI 3 + Native AOT, identificadores en inglés, textos en español, nada ajeno (ni iconos, ni símbolos, ni textos, ni nombres de otros programas).

## 1. Qué cambia y por qué

Daniel, tras el primer repaso con ratón (1-nov): «se nota que está en la fase 0, le falta muchísimo orden y diseño; está bien que dije simple pero hace falta muchísimas cosas para que tenga un mínimo de calidad como las otras apps; **tiene potencial de ser igual de pesada que Rodaje**».

Hoy Unicomp es una ventana con un `ListView` de cadenas, una fila de botones de texto, un visor y un panel de guía; todo el code-behind en `MainWindow.xaml.cs` (1.091 líneas), colores del sistema, sin menú, sin inspector, sin tema, sin ajustes, sin atajos configurables ni ayuda. El Core, en cambio, ya tiene casi toda la lógica (95 pruebas). Lo que cambia es la App: se construye con la misma arquitectura de interfaz que `Rodaje\src\Rodaje.App` (Shell, Theme, Services sin WinUI, Views con `Logic`) y el mismo acabado (barra de título propia, paneles acoplables, un InfoBar, atajos por id, temas en caliente, preferencias, onboarding, aviso de versión, splash). Quien conozca Rodaje conoce Unicomp.

**Principio de prioridad: los tres momentos del estudiante.** Todo lo que entra en la fase 4 sirve a uno de ellos; lo que no, va a «Después».

| Momento | Qué tiene que ver | Qué tiene que poder hacer sin leer nada |
|---|---|---|
| **Primer minuto** | Pantalla de inicio (Nuevo, Abrir, Recientes con miniatura, Guías instaladas); al entrar, protoboard centrada y rotulada, catálogo con miniaturas y búsqueda, botón **Simular** siempre en el mismo sitio | Escribir «led», arrastrarlo, ver la tira resaltada, pulsar Simular y que se encienda o un aviso diga por qué no |
| **Lab guiado** | Pestaña «Guía» con el paso actual grande, el hueco pedido en magenta en 3D y esquema, «Siguiente» que se enciende solo | Equivocarse y que el aviso explique qué pasa, por qué y cómo arreglarlo, con clic que lleva a la pieza |
| **Entregar informe** | Botón **Informe** en la barra de título (homólogo de EXPORTAR en Rodaje) con vista previa: captura, esquema, materiales, medidas, notas, alumno y asignatura | Un clic y «Guardar HTML…»; imprimir a PDF lo hace el navegador |

## 2. Disposición de la ventana

`Shell/MainWindow.xaml`, `Grid Root` de 6 filas como Rodaje (D-018 de Rodaje):

```
┌ TitleBar 40 px: [logo] Unicomp | Archivo Editar Ver Simular Guía Ayuda | «montaje.unicomp •» (arrastre) | [▶ Simular] [Informe] | 138 px botones de ventana
├ InfoBar único (avisos de la app, progreso de acciones largas, versión nueva, copia recuperada)
├ Barra de herramientas 36 px: Seleccionar · Cable ▾ · Medir ▾ · Mano | Rotar · Voltear · Duplicar · Borrar | Deshacer · Rehacer | Encuadrar · Cenital · Rejilla · Pines · Capas ▾ | [Montaje | Esquema | Dividido]
├ MainArea: Catálogo 280 │ splitter 4 │ Lienzo (MinWidth 480) │ splitter 4 │ Panel derecho 320: pestañas Inspector · Guía · Avisos (N)
├ splitter horizontal 8 px con grip (doble clic pliega)
├ Banco (proporción del alto, `BenchShare` 0,25, plegado por defecto): pestañas Multímetro · Osciloscopio · Materiales
└ Barra de estado 24 px: «3 componentes · 2 cables» · pista del modo | fila c · columna 12 (o x, y en esquema) | zoom 100 % · ● Simulando 1,24 s ×1 · ⚠ 2 · «Guardado hace 2 min»
```

- **Acoplado y recordado.** `PaneSplitter` (copiado, con doble clic que restaura), `SidePanelLayout.Fit` (con ventana estrecha cede primero el catálogo y luego el panel derecho; el centro conserva 480). Ver › Catálogo / Panel derecho / Banco (F7/F8/F9) los ocultan. Anchos, `BenchShare`, plegados, pestaña activa de cada panel, tamaño/posición/maximizado de la ventana en `AppSettings`. Defecto 1440×900; mínimo útil 1100.
- **Capa modal** (`ModalLayer` + `ModalFrame` copiados): Inicio, Informe, Atajos, Ficha del componente, Acerca de; Preferencias como `ContentDialog`. Esc cierra; el router restringe los atajos al grupo Archivo mientras hay una abierta.
- **Barra de título** copiada de Rodaje: `ExtendsContentIntoTitleBar` + `Tall`, botones de ventana transparentes coloreados desde la paleta, `MenuBar` con `MenuFlyoutItem Tag="id"` y un único manejador, aceleradores mostrados desde el registro, nombre del montaje con «•» si hay cambios. Marca propia: `AppLogo.xaml` vectorial (protoboard estilizada de 3×3 puntos con un cable en diagonal, `Path` con pinceles de la paleta) y `unicomp.ico` junto al exe. Botón **▶ Simular** en `AccentButtonStyle` que pasa a **■ Parar** con el tiempo simulado al lado; **Informe** al lado. Responsivo: <1300 oculta el nombre del montaje, <1100 oculta Informe (queda en Archivo). Escala 90–125 % con `ScaleTransform` sobre `Root`: se copia `TitleBarDragRegion` + `SetDragRectangles` con sus pruebas (no `SetTitleBar`, que no respeta la escala).
- **Foco de teclado en el lienzo (hueco que ninguna propuesta cubría).** `SwapChainPanel` no es enfocable. El lienzo es un `UserControl` `CanvasHost` con `IsTabStop="True"` que toma el foco en `PointerPressed`, pinta un borde de foco de la paleta y expone `KeyFocus.Canvas` al router. Reglas: con foco en el lienzo pasan todas las teclas del catálogo de atajos y los dígitos (edición directa de valor, §3.4); con foco en un `TextBox` solo pasan Esc y las acciones marcadas `WorksInTextInput` (grupos `file`, `sim`, `help` y `view`; nunca `edit`, `mode` ni `guide`, porque Ctrl+C/V/X/A/Z y Ctrl+flechas son del propio `TextBox`); con foco en una lista pasan Supr y los acordes con Ctrl. Orden de tabulación: catálogo → barra de herramientas → lienzo → panel derecho → banco.
- **Menús.** Archivo: Nuevo · Abrir… · Recientes ▸ · Guardar · Guardar como… · Cerrar · Exportar ▸ (PNG del montaje, SVG del esquema, Materiales CSV, Medidas CSV) · Informe… · Preferencias… · Salir. Editar: Deshacer «paso» · Rehacer · Cortar · Copiar · Pegar · Duplicar · Seleccionar todo · Borrar · Rotar · Voltear · Cambiar valor…. Ver: Montaje · Esquema · Dividido · Encuadrar · Cenital · Centrar selección · Acercar · Alejar · Rejilla · Nombres de pines · Capas ▸ · Catálogo · Panel derecho · Banco · Presentación · Escala ▸. Simular: Simular/Parar · Pausar · Paso · Reiniciar · Velocidad ▸ (tiempo real, ×0,1, lo más rápido) · Animar corriente · Sonido. Guía: Guías instaladas ▸ · Abrir guía… · Paso siguiente · Paso anterior · Reiniciar guía · Validar guía…. Ayuda: Guía de usuario · Atajos · Hoja de atajos · Recorrido inicial · Volver a mostrar las pistas · Buscar actualizaciones · Informar de un fallo · Acerca de Unicomp.

## 3. Paneles y modos

### 3.1 Catálogo (izquierda)

**Qué hace.** Caja de búsqueda arriba (Ctrl+F) que filtra al escribir sobre nombre, id, categoría, alias y valor, sin tildes ni mayúsculas. Debajo, secciones plegables (`InspectorSection` reutilizado, plegado en ajustes): **Favoritos** (estrella al pasar el ratón), **Recientes** (últimos 8 colocados) y las categorías en orden fijo. Las 7 claves reales de `catalogo.json` (basicos 69, sensores 19, alimentacion 12, actuadores 10, drivers 10, modulos 7, micros 4) se muestran así: «Básicos» se parte en la App por `referencePrefix` en **Pasivos** (R, C, L), **Semiconductores** (D, LED, Q), **Entrada** (pulsador, potenciómetro, interruptor) y **Protoboard y cables**; el resto 1:1: Sensores, Alimentación, Actuadores, Drivers, Módulos, Microcontroladores. Cuadrícula (miniatura 64 px + nombre corto + valor en `CaptionTextStyle`) o lista compacta (miniatura 24 px), botón en la cabecera. Clic = `BeginPlace` (fantasma, `R` gira, Esc cancela); arrastrar al lienzo también coloca. Tooltip: `ComponentDefinition.Description` (ya existe) y patillaje resumido. Clic derecho: Colocar · Favorito · Ficha…. Doble clic abre la **Ficha** (página modal montada solo con datos existentes: miniatura grande, pines con `PinDefinition.Role`, límites de `ElectricalSpec`, símbolo, guías que lo usan).

**Cómo se ve.** Cabecera `PanelHeaderStyle` «Catálogo» con botones cuadrícula/lista y plegar; celda con miniatura, `BodyTextStyle` y `CaptionTextStyle` muted; sección activa con barra de acento.

**Búsqueda.** `CatalogSearch.Match(definition, query)` en `Core/Catalog` (probable): tabla corta de sinónimos propia (`resistencia|resistor|r`, `condensador|capacitor|c`, `led|diodo luminoso`, `pulsador|botón|switch`) más `aliases` por componente en `catalogo.json` (hoy `Aliases` solo existe en pines; el exportador lo añade desde el `ajustes.json` del `.blend`); un número con sufijo (`10k`, `100n`) filtra por valor por defecto.

**Miniaturas.** Las genera la App con `SceneRenderer.RenderToTexture` (§3.7) en el hilo de la UI, por lotes de 10 entre cuadros, 64×64, cámara isométrica fija, fondo transparente, caché PNG en `%LOCALAPPDATA%\Unicomp\miniaturas\<id>-<hashGlb>.png`; mientras no existe se pinta un rectángulo con las iniciales. Criterio: 131 miniaturas en < 2 s en frío sin bajar de 30 fps, < 50 ms en caliente. Nada de hilos de fondo con D3D11 (el dispositivo es del hilo UI).

### 3.2 Lienzo: Montaje, Esquema, Dividido

- **Vistas.** Segmentado en la barra de herramientas y Ctrl+1/2/3; Ctrl+Tab cicla. Al pasar a Esquema el `SwapChainPanel` pasa a `Collapsed`, `_dirty=false` y `CompositionTarget.Rendering` se desengancha (fallo 3 del repaso: hoy sigue presentando); el esquema se centra al abrir (`AutoLayoutSchematic` + encuadre). Dividido: 3D izquierda, esquema derecha, `PaneSplitter` vertical, mínimo 320 cada mitad; selección y resalte de red compartidos (`CircuitViews` ya es bilateral).
- **Protoboard legible.** Letras a–j, números 1–30/63 y «+/−» con línea roja/azul en los rieles, pintados con el `LabelAtlas` existente. Al pasar el ratón por un hueco se resalta la tira completa en todos los modos: verde si la conexión es válida, rojo si la tira ya pertenece a la red de origen o a otra ocupada (`Breadboard` lo sabe). La barra de estado dice «Fila c · columna 12». Rejilla sutil (4 % de contraste) conmutable (G).
- **Cableado.** Clic-clic (existe) y arrastre desde pin; Esc cancela, clic derecho termina. Color por defecto: `WireColorPolicy.Suggest(fromNet)` en Core (rojo desde una red con `PinRole.Positive`/riel +, negro desde tierra, rotativo el resto; prueba). Vértices arrastrables en 3D (`WireRoute` gana puntos intermedios, «Enderezar» los borra) en la ronda D.
- **Avisos en la pieza.** Sustituye el rótulo «AVISO» del atlas por un billboard con triángulo e icono «!» en `WarningError/Warning/Info` de la paleta (daltónicos: forma distinta por severidad, no solo color), a 6 mm sobre la pieza; `ToolTip` con la causa al pasar el ratón; clic selecciona y abre la pestaña Avisos.
- **Navegación.** Rueda centrada en el cursor (3D: hacia el punto bajo el rayo; hoy acerca al centro), botón central (o Mayús+arrastrar) desplaza (Espacio queda para Simular), F encuadra, 7 cenital (con una pieza seleccionada, 7 es un dígito de la edición directa de §3.4; cenital sigue en Ver y en la barra), Ctrl+Inicio centra la selección, +/− y Ctrl+0 en esquema.
- **Esquema.** Etiquetas de referencia y valor arrastrables y ocultables (Capas), «Ordenar» que recoloca solo lo solapado sin perder vértices (hoy se pierden: Core guarda los vértices relativos al pin), ratsnest discontinuo para conexiones del montaje sin cable dibujado en esquema, clic en un cable resalta su red en ambas vistas (`NetHighlight`).
- **Menú contextual** (clic derecho): pieza: Rotar · Voltear · Cambiar valor… · Color del LED/valor según catálogo · Duplicar · Ver en esquema / Ver en montaje · Ficha · Borrar; cable: Color ▸ · Enderezar · Borrar; vacío: Pegar · Encuadrar · Cenital. Mismos ids que el teclado.
- **Modo Presentación** (Ver › Presentación): trazos del esquema ×2, cables 3D más gruesos, texto +2 pt; lo leen `SchematicView` y `SceneRenderer` desde ajustes.

### 3.3 Barra de herramientas

Fila de 36 px, `ToolButtonStyle`/`ToolToggleButtonStyle` 28×28 con glifo Segoe Fluent Icons y sin texto; tooltip «Nombre (atajo)» leído del registro; `AutomationProperties.Name` en cada botón. Grupos con `ToolbarSeparatorStyle`:

1. **Modos** (`EditorMode` ya existe): Seleccionar (S/Esc) · Cable (W) con `Flyout` de color y el color actual pintado en el icono · Medir (M) con `Flyout` V/A/Ω · Mano (H).
2. **Edición**: Rotar (R) · Voltear (V, solo esquema) · Duplicar (Ctrl+D) · Borrar (Supr).
3. **Historia**: Deshacer · Rehacer, con «Deshacer «colocar R1»» en el tooltip (`EditHistory.Execute(apply, revert)` hoy no tiene etiqueta: se añade `label`).
4. **Cámara/capas**: Encuadrar (F) · Cenital (7) · Rejilla (G) · Nombres de pines (L) · Capas ▾ (cables, etiquetas, avisos, marcadores de guía).
5. **Vista** a la derecha: segmentado Montaje · Esquema · Dividido.

Simular e Informe no van aquí: viven en la barra de título. Lo que no tenga glifo decente (cable, protoboard, multímetro, osciloscopio) se dibuja como `PathIcon` propio de un trazo a 16 px en `Theme/Icons.xaml`.

### 3.4 Inspector (panel derecho, pestaña por defecto)

Secciones `InspectorSection` (copiado, plegado persistido):

- **Sin selección: Montaje.** Nombre, alumno, asignatura, notas, protoboard (aquí se elige `SplitRails`, D-005), resumen «N componentes · M cables».
- **Pieza. Identidad:** referencia editable (valida unicidad), tipo, botón Ficha. **Valor:** `TextBox` con prefijos (`470`, `4.7k`, `100n`, `2M2`; `UnitValue.TryParse/Format` en Core, coma o punto), selectores según catálogo (color del LED, modelo, `Waveform` Dc/Sine/Pulse de una fuente con sus parámetros), bandas de color de la resistencia pintadas debajo (`ResistorBands.FromValue`, 4 bandas) y en el 3D si el GLB separa las bandas (pregunta 2 a Daniel; si no, rótulo). **Colocación:** fila/columna, rotación 0/90/180/270, Voltear (esquema), «Ver en esquema / Ver en montaje» (centra el mismo id en la otra vista). **Lectura en vivo** (solo simulando): V por pin, I, P con barra frente a `ElectricalSpec.MaxCurrent`, `LedStatus`. **Notas** del alumno.
- **Cable:** color (paleta de `WireColors`), largo estimado, red y lista de lo que une, Enderezar.
- **Varios:** solo lo común («—» cuando difieren); cambiar una propiedad cambia todas en un solo paso de deshacer.
- **Edición directa:** con una pieza seleccionada y foco en el lienzo, teclear dígitos abre el campo Valor con lo tecleado; Intro aplica. Todo pasa por comandos con deshacer (`SetValue/SetReference/SetWireColor/SetNotes/SetWaveform` en `EditorSession`).

### 3.5 Guía (pestaña propia del panel derecho)

No va dentro del inspector: es el segundo momento del estudiante y necesita protagonismo. Cabecera con título y «Paso 3 de 9» con barra; el paso actual en `SubtitleTextStyle` con su explicación; lista de pasos con `FontIcon` (hecho, actual, pendiente); pasos `Place` con miniatura y botón «Colocar» que arranca `BeginPlace` con el hueco sugerido ya como fantasma; `Connect` muestra los dos pines y el color pedido (y lo exige si la guía lo trae); `Check` muestra los avisos activos y no deja pasar con errores. «Anterior», «Siguiente» (Ctrl+←/→; se enciende solo), «Mostrar dónde» centra la cámara en el magenta. Al terminar: «Lab completado» con botón «Hacer el informe». Guía y paso se guardan en `montaje.json`. Guías de serie en `guias\` del repo (ya hay 4 JSON: led-basico, led-con-pulsador, divisor-con-potenciometro, esp32-fc51), copiadas a `dist\guias\` al publicar; **`GuideValidator`** en Core con mensajes por línea («paso 3: el hueco f40 no existe en la 830») y Guía › Validar guía… para que un profesor escriba la suya. Modo reto y «grabar guía desde un montaje»: Después.

### 3.6 Avisos (pestaña del panel derecho, contador en la pestaña y en la barra de estado)

Lista agrupada por `Severity` (ya existe en `CircuitWarning`) con icono distinto por nivel, componente, título corto y, desplegado, tres líneas: **qué pasa**, **por qué**, **cómo arreglarlo**, con botón «Arreglar» cuando es trivial (resistencia en serie de 220 Ω, separar patas). Textos en `WarningTexts` del Core indexados por `CircuitWarning.Code` con prueba de cobertura (ninguna regla sin las tres frases). Clic selecciona y centra la pieza en la vista activa; filtro «Solo errores». El cálculo de avisos y de `GuideProgress` sale del hilo de UI a un `Task` cancelable al siguiente cambio. El InfoBar de arriba es solo para avisos de la app.

### 3.7 Simulación, banco e instrumentos

- **Control.** Simular/Parar (F5; Espacio con foco en el lienzo), Pausar (Mayús+F5), Paso (F6), Reiniciar (Ctrl+F5). Barra de estado: «● Simulando 1,24 s ×1» o «×0,1 (lento)» en color de aviso cuando el paso tarda > 16 ms (`Stopwatch` por cuadro). Preferencias › Simulación: paso, velocidad.
- **Interacción en vivo.** Pulsador mantenido mientras dura el clic, interruptor alterna, potenciómetro con rueda sobre la pieza (gira la perilla si el GLB tiene nodo `perilla`); cursor de mano sobre piezas interactivas. Hoy alternar reconstruye el simulador: se mide primero (ronda 0) y, si cuesta, se cambia solo el sello en `Stamper` sin rearmar.
- **Efectos.** LED con brillo por corriente (existe); quemado persistente hasta Reiniciar con un billboard de humo (sin partículas) y aviso con cifras «LED1: 45 mA, máximo 20 mA; pon una resistencia de al menos 220 Ω» (la resistencia se calcula); resistencia sobrecargada con tinte rojizo; zumbador con anillos animados y pitido opcional (ajuste Sonido, apagado); motor gira el nodo `rotor` si existe.
- **Sondas.** Simulando, pasar el ratón por cable o pata muestra un globo «3,28 V · 12,4 mA» sin clics (generaliza `Measurement`).
- **Banco** (fila inferior, se abre solo al pulsar Medir o abrir un instrumento): **Multímetro** (selector V/A/Ω, dos puntas rotuladas «+»/«−», lectura grande en `TimecodeTextStyle` 28 px, «Anotar medida» guarda hora, punto, valor y etiqueta en `Measurements` del `montaje.json`; `Ammeter` ya existe en `Sources.cs`), **Osciloscopio** (2 canales por sonda, base de tiempo, V/div, autoescala, pausa, cursor, CSV; `Canvas` con `Polyline` de 1.000 puntos desde `ScopeBuffer`/`Waveform`), **Materiales** (tabla de `Bom`, «Copiar como tabla» en TSV, Exportar CSV). Los instrumentos **no** son piezas del catálogo (exigirían modelos 3D que no existen).
- **Render fuera de pantalla (hueco que nadie cubría).** `SceneRenderer.RenderToTexture(width, height, camera, transparent)` sobre una textura `RENDER_TARGET` propia + `CopyResource` a staging + `Map`; PNG con `BitmapEncoder` de WinRT (AOT limpio con CsWinRT) generalizando la volcada de cuadro que ya hace «Exportar PNG…». Lo usan las miniaturas, Ctrl+C, Exportar PNG con fondo transparente y la captura del informe.

### 3.8 Inicio, archivo, autoguardado, informe

- **Inicio** (`ModalLayer` al arrancar sin archivo y con Archivo › Cerrar): «Empezar» (Nuevo montaje con elección de protoboard, Abrir…), «Recientes» (10, miniatura PNG del `.unicomp`, atenuado si el archivo ya no existe y se quita al clic, etiqueta «Recuperable» si hay autoguardado), «Guías» (las de `dist\guias\`, cada una abre un montaje nuevo con esa guía). Casilla «No mostrar al inicio».
- **Autoguardado** cada 2 min a `%LOCALAPPDATA%\Unicomp\autoguardado\<nombre>.unicomp` con escritura atómica (`AutosaveStore` sin WinUI, probable); al abrir un archivo con copia más nueva: InfoBar «Hay una copia recuperada de las 18:42» con Recuperar / Descartar; Guardar la borra; al cerrar con cambios, `AskSaveChangesAsync`. Prioridad real por los apagones.
- **Portapapeles:** Ctrl+C/X/V/D de piezas y cables como JSON propio (pegar dos veces crea referencias nuevas); Ctrl+C sin selección copia PNG de la vista.
- **Informe** (página modal, Ctrl+I): izquierda formulario (alumno y asignatura recordados en ajustes; título, fecha, notas en el `montaje.json`) y casillas (montaje cenital, montaje en perspectiva, esquema, materiales, medidas anotadas, capturas del osciloscopio, avisos restantes, guía completada, notas); derecha vista previa en `ScrollViewer` XAML con las mismas secciones. «Guardar HTML…» escribe un HTML autocontenido (imágenes en `data:`, CSS propio) con `ReportWriter.ToHtml(ReportModel)` en Core (probable contra un HTML de referencia); «Abrir» en el navegador e imprimir a PDF desde él. Sin WebView2 (D-002), sin librería de PDF.

### 3.9 Tema, ajustes, atajos, ayuda, onboarding, versión, fallos

- **Tema.** `Theme/Palette.xaml → Typography.xaml → Controls.xaml` + `ControlColors.xaml` como ThemeDictionaries Default/Light/Dark, unidos desde `App.xaml`; `CornerRadius` 2; rejilla de 4 px; tamaños Micro 10 / Caption 11 / Body 12 / Title 13 / Header 14 / Subtitle 20; solo pesos normal y SemiBold. Regla dura: ninguna vista usa color ni tamaño que no sea clave de la paleta (`NoLooseColorsTest` grepea los XAML de la App). Colores de dominio en la paleta: `WireRed/WireBlack/…`, `NetHighlight` (cian), `GuideMarker` (magenta), `Selection` (amarillo), `Ghost` (verde), `WarningError/Warning/Info`, `ProbePlus/ProbeMinus`. Temas Grafito, Claro, Seguir a Windows y Alto contraste, recolorando `SolidColorBrush` en caliente (D-056 de Rodaje), `ControlTint` con tabla de grises verificada por prueba, `WindowsThemeFollower`; el 3D y el esquema leen fondo, rejilla y colores de dominio en `ThemeChanged`. Sin editor de temas propios. Acento propio **verde protoboard `#3DAA6B`** pasado por `FitAccent` a 3:1 (pregunta 1).
- **Ajustes.** `AppSettings` partial + `Normalize()` versionado y acotado + `SettingsStore` (`%LOCALAPPDATA%\Unicomp\ajustes.json`, JSON source-generated, escritura atómica, `.dañado` si está corrupto, timer de 2 s `SaveIfChanged`). Contenido: ventana, anchos, `BenchShare`, plegados y pestañas, vista por defecto, catálogo (vista, plegados, favoritos, recientes), recientes de archivos (10), última carpeta por diálogo (abrir, guardar, guía, exportar, informe), tema/acento/escala/seguir a Windows/presentación, rejilla, pines, capas, animar corriente, sonido, velocidad y paso, autoguardado, `CheckForUpdates`, `DismissedUpdateVersion`, onboarding, alumno y asignatura, protoboard por defecto. **Preferencias:** `ContentDialog` con `TabView` General (autoguardado, recientes, actualizaciones, alumno/asignatura, protoboard, sonido) · Lienzo (rejilla, pines, calidad 3D, animación, presentación) · Simulación (paso, velocidad) · Teclado (lista con rebind) · Apariencia (tema, acento, escala); trabaja sobre `Clone()` hasta Guardar.
- **Atajos.** `ShortcutAction` (id estable, etiqueta, grupo, tecla de fábrica, `Repeats`, `WorksInTextInput`) → `ShortcutRegistry` → `ShortcutRouter` (`KeyFocus` Canvas/TextInput/List/Other, `Restrict`, `Invoked`) → `KeyboardShortcutHost` en túnel sobre `Root`; `ShortcutStore` (`atajos.json`, solo diferencias); un solo estilo con `preset` en la firma. Menú, botón, menú contextual y teclado invocan el mismo id (prueba: cada `MenuFlyoutItem Tag` está en el registro). `ShortcutGuide.ToMarkdown()` genera `docs/guia/atajos.md` con prueba que falla si difiere; `ToHtml()` para la hoja imprimible. Página Atajos modal (F1): búsqueda, teclado dibujado, hoja rápida. **Tabla única aprobada** (la fuente es el registro; esta es la de fábrica):

| Grupo | Acción | Tecla |
|---|---|---|
| file | new / open / save / saveAs / close / report / preferences | Ctrl+N / Ctrl+O / Ctrl+S / Ctrl+Mayús+S / Ctrl+W / Ctrl+I / Ctrl+, |
| edit | undo / redo / cut / copy / paste / duplicate / selectAll / delete | Ctrl+Z / Ctrl+Y / Ctrl+X / Ctrl+C / Ctrl+V / Ctrl+D / Ctrl+A / Supr |
| edit | rotate / flip (esquema) / editValue / nudge / nudgeBig | R / V / Intro / flechas / Mayús+flechas |
| mode | select / wire / measure / hand / cancel | S / W / M / H / Esc |
| view | assembly / schematic / split / cycle | Ctrl+1 / Ctrl+2 / Ctrl+3 / Ctrl+Tab |
| view | fit / top / centerSelection / zoomIn / zoomOut / zoom100 | F / 7 / Ctrl+Inicio / + / − / Ctrl+0 |
| view | grid / pinLabels / catalog / rightPanel / bench / presentation / searchCatalog | G / L / F7 / F8 / F9 / Ctrl+Mayús+P / Ctrl+F |
| sim | toggle / pause / step / reset / flow | F5 (y Espacio en el lienzo) / Mayús+F5 / F6 / Ctrl+F5 / I |
| guide | next / previous | Ctrl+→ / Ctrl+← |
| help | shortcuts / tour / hints / updates / about | F1 / — / — / — / — |

F no entra en conflicto porque voltear sigue en V (como hoy). Ctrl+1/2/3 son vistas (no paneles) porque es lo que hoy hacen dos de las tres propuestas y Rodaje.

- **Ayuda.** Guía de usuario (`docs/guia/README.md` propio, abierto en el navegador), Atajos, Hoja de atajos, Recorrido inicial, Volver a mostrar las pistas, Buscar actualizaciones, Informar de un fallo (abre `fallos\`), Acerca de (logo, versión, GPLv3, GPU detectada, enlace a licencias).
- **Onboarding.** `OnboardingGuide` sin WinUI: tour de 6 `TeachingTip` (Catálogo → Lienzo → Cable → Simular → Guía → Informe) y pistas de una vez («Teclea un valor con la pieza seleccionada», «Arrastra en el vacío para orbitar», «Clic derecho termina el cable», «Espacio simula»), flags en ajustes, a los 800 ms del primer arranque, nunca con `--autoprueba`.
- **Versión nueva.** `UpdateChecker` + `IReleaseSource` copiados de `Rodaje\src\Rodaje.App\Services\Updates` apuntando a `Dathinel/unicomp`; mientras no hay remoto, `IReleaseSource` que devuelve `Unavailable`. InfoBar con «Ver novedades» / «Más tarde».
- **Notificaciones y fallos.** Un `InfoBar` + `Notify(severity, título, mensaje, acción?)` con record sin WinUI; `LongActionStatus` para miniaturas e informe; `UiTask.Run`; `DialogGate`; `Services/Crashes` con informes en `%LOCALAPPDATA%\Unicomp\fallos` y «Algo falló» con ruta (sustituye a `unicomp-error.txt`).
- **Accesibilidad.** `AutomationProperties.Name` en todo botón de icono; InfoBar anunciado al lector; lista de avisos y de pasos de la guía como `ListView` con texto completo; severidad y color de cable nunca solo por color; `ApplyHighContrast` real; orden de tabulación de §2.

### 3.10 Organización del código

```
src/Unicomp.App/
  App.xaml (une Theme/Controls.xaml)
  Theme/    Palette ControlColors Typography Controls Icons .xaml, ThemeResources.cs
  Shell/    MainWindow.xaml(.cs) + .Pages .Files .Simulation .Onboarding .Updates .Autosave .cs,
            TitleBar, TitleBarDragRegion, PaneSplitter, SidePanelLayout, ModalLayer, DialogGate, UiTask,
            ShellDialogs, FileDialogs, EditorServices, KeyboardShortcutHost, CanvasHost, StartupSplash, AppLogo
  Services/ (sin WinUI, compilados por las pruebas) Settings/ Shortcuts/ Onboarding/ Updates/ Notifications/ Crashes/ Autosave/ AppDataPaths.cs
  Views/    Start/ Catalog/(Logic: Thumbnails) Canvas/(Assembly3DView, SchematicView, Logic: PointerGestures) Inspector/
            Guide/ Warnings/ Bench/(Multimeter, Oscilloscope, Bom) Report/ Shortcuts/ Preferences/ About/ Shared/
  Gpu/ Shaders/ (como hoy)
src/Unicomp.Core/  + Catalog/CatalogSearch, Editor/UnitValue, Editor/ResistorBands, Editor/WireColorPolicy,
                   Warnings/WarningTexts, Guides/GuideValidator, Report/ReportWriter, Serialization (FormatVersion +1)
tests/Unicomp.App.Tests  (nuevo: compila Services/ y Views/*/Logic/ tal cual, regla de Rodaje)
```

`MainWindow.xaml.cs` se reparte: pintado y mallas a `Views/Canvas/Assembly3DView`, punteros y picking a `Logic/PointerGestures` (probable: umbral de 4 px, orbit/pan), cada panel es un `UserControl` con `Attach(EditorServices)`. Donde este documento dice «copiado de Rodaje» se entiende **enlazado desde el submódulo `externo/rodaje`** con `Compile/Page Include … Link` (con sus pruebas, sin tocar su lógica: ya son AOT limpios), o, si el archivo no es autónomo, **reescrito propio con el mismo patrón**; nunca pegado (regla de la raíz y pregunta 3). El submódulo se fija a un commit de Rodaje y se sube a mano.

**Enlazables** (A0: comprobado archivo por archivo en el commit `91096d7` del submódulo; rutas bajo `externo/rodaje/src/Rodaje.App/`; «tal cual» = solo depende de WinUI, BCL, TerraFX o de otro de esta tabla):

| Archivo | Veredicto | Qué arrastra / nota |
|---|---|---|
| `Shell/TitleBarDragRegion.cs` | tal cual | BCL puro. |
| `Shell/SidePanelLayout.cs` | tal cual, con reserva | BCL puro, pero con las cifras de Rodaje fijas (centro mín. 320, paneles 220/240); A3 pide centro 480: parametrizarlo en Rodaje (y subir el submódulo) o propio. |
| `Shell/PaneSplitter.cs` | tal cual | WinUI + `TerraFX.Interop.Windows.GetDoubleClickTime` (Unicomp ya trae TerraFX, misma versión) y lee por nombre `StrokeBrush`, `TextMutedBrush` y `AccentBrush` de `Application.Current.Resources`: la paleta de A1 debe definir esas claves. |
| `Services/Crashes/UiTask.cs` | tal cual | BCL puro. |
| `Services/Updates/IReleaseSource.cs` | tal cual | BCL puro; su `<see cref="GitHubReleaseSource"/>` solo avisaría en un proyecto con `GenerateDocumentationFile` (`Unicomp.App` no lo activa). |
| `Services/Shortcuts/KeyChord.cs`, `ModifierKeys.cs` | tal cual | `KeyChord`, `KeyModifiers`, `ModifierKeys`: BCL puro. No estaban en la lista, pero todo lo de atajos las necesita. |
| `Services/Shortcuts/KeyNames.cs`, `KeyCapture.cs` | `KeyNames` tal cual (A5); `KeyCapture` pendiente (B7) | BCL, pero `KeyNames` recibe `IKeyboardLayout` (`KeyboardLayout.cs`, el teclado dibujado → `ShortcutAction`, `ShortcutRegistry`): como `KeyChord.cs` enlazado no compila sin un `KeyNames` en su espacio de nombres, A5 enlaza `KeyNames.cs` y escribe propia solo la interfaz `IKeyboardLayout` (dos miembros) en `Rodaje.App.Services.Shortcuts`. `KeyCapture` formatea con `KeyNames`: enlazable igual cuando B7 lo necesite (sus textos dicen «Rodaje»). |
| `Services/Shortcuts/ShortcutRouter.cs` | propio | Sin Rodaje.Core, pero depende de `ShortcutRegistry` (abajo) y su `KeyFocus` no tiene `Canvas` (§3.9). |
| `Services/Shortcuts/ShortcutRegistry.cs` | propio | `MouseMap` (→ `MouseGestures.cs`, `MouseChord.cs`, `BindingSlots.cs`: contextos Timeline/Viewer/Library y gestos de la línea de tiempo) y `ShortcutPreset` (estilos Rodaje/Classic/Agile con convertidor JSON) vía `ShortcutAction.cs`. |
| `Services/Shortcuts/ShortcutStore.cs` | propio | Registry, `AppDataPaths` (carpeta de Rodaje), `ReservedKeys`, `MouseChord`/`MouseNames`, `ShortcutPresetNames`; su `atajos.json` guarda tres estilos y el mapa del ratón. |
| `Services/Shortcuts/ShortcutGuide.cs` | propio | `ShortcutCatalog` (`ViewShortcuts.cs` → `AppSettings`), `ShortcutGroups` (`EditorShortcuts.cs` → `Services.Crashes`), `MouseDefaults`, `CheatSheet`: el contenido es el de Rodaje. |
| `Shell/KeyboardShortcutHost.cs` | propio | WinUI puro salvo `ShortcutRouter`/`KeyFocus`; define `IFocusedShortcutTarget`. Enlazable solo con el Router de Rodaje; con Router propio (`KeyFocus.Canvas`), propio con el mismo patrón. |
| `Shell/DialogGate.cs` | propio | `Rodaje.App.Theme.ThemeResources.RequestedTheme` (40 líneas). |
| `Shell/MainWindow.xaml` l. 105-106 (`ModalLayer`, `ModalFrame`) y `MainWindow.xaml.cs` (`OpenPage`/`ClosePage`) | propio | No es un archivo: son elementos de la ventana de Rodaje. |
| `Services/Onboarding/OnboardingGuide.cs` | propio | `AppSettings` de Rodaje (`HintsEnabled`, `HintsShown`) y el tour de Rodaje. |
| `Services/Updates/UpdateChecker.cs` | propio | `Rodaje.Packages.PackageVersion`, `AppSettings` (`CheckForUpdates`, `LastUpdateCheck`, `DismissedUpdateVersion`) y la URL de `Dathinel/rodaje`. |
| `Services/Settings/SettingsStore.cs` | propio | `AppSettings` de Rodaje, `SettingsJsonContext` con `Rodaje.Core.Serialization.RationalJsonConverter`/`TimeJsonConverter`, `AppDataPaths`. |
| `Services/AppDataPaths.cs` | propio | `Rodaje.Media.EnvironmentVariables` y la carpeta `%LOCALAPPDATA%\Rodaje`; `WriteAllTextAtomic` y `SetAside` son BCL: mismo patrón. |
| `Services/Settings/ControlTint.cs` | propio | `ThemeDefinition` (`Themes.cs` → `Rodaje.Core.Model`, `Rodaje.Packages`) y `Personalization` (→ `Services.Format`, `Rodaje.Core.Timing`); la tabla de grises es el dato a reproducir. |
| `Services/Settings/WindowsThemeFollower.cs` | propio | Solo `Personalization.FollowWindowsTheme` (19 líneas). |
| `Services/Settings/Themes.cs` (`ContrastPairs` l. 68, `FitAccent` l. 163) | propio | `ThemeDefinition`, `Rodaje.Core.Model`, `Rodaje.Packages`. |
| `Services/LongActions/LongActionService.cs` (`LongActionStatus`, record de una línea, l. 8) | propio | El archivo arrastra `EditorSession`, `EditorNotification`, `SpanishNumbers`, `Modules.ModuleActivity`. |
| `Services/Crashes/UnexpectedErrorNotice.cs` | propio | BCL puro, pero los textos dicen «Rodaje» y `%LOCALAPPDATA%\Rodaje\fallos` (18 líneas). |
| `Shell/StartupSplash.cs` | propio | `AppSettings`, `Views.Player.TimelineProportion`, `Program.Metrics`, `AppIcon`, clase de ventana «Rodaje.Armazon» y los colores de `Palette.xaml` de Rodaje. |

Resumen: 5 archivos se enlazan tal cual (más `KeyChord.cs` y `ModifierKeys.cs`); los otros 18 se escriben propios con el mismo patrón. Un enlace va en el `.csproj` de la App como `<Compile Include="..\..\externo\rodaje\src\Rodaje.App\Shell\TitleBarDragRegion.cs" Link="Shell\TitleBarDragRegion.cs" />`; `Rodaje.App.Tests` ya compila así `SidePanelLayout` y `TitleBarDragRegion`, y sus pruebas (`tests/Rodaje.App.Tests/Shell/TitleBarDragRegionTests.cs`, `Shell/NarrowWindowTests.cs`, `Crashes/UiTaskTests.cs`) se enlazan igual desde A2.

Reglas que heredan todas las tareas (`CLAUDE.md`): `TreatWarningsAsErrors` en `Directory.Build.props`, sin reflexión; **todo JSON nuevo** (`ajustes.json`, `atajos.json`, autoguardado, portapapeles, caché de miniaturas, `ReportModel` si se serializa) lleva su `JsonSerializerContext` como `AssemblyJsonContext`. `Services/` y `Views/*/Logic/` no pueden referenciar WinUI ni `Gpu/`: el proyecto de pruebas los compila con `<Compile Include="..\..\src\Unicomp.App\Services\**\*.cs">` (patrón de `Rodaje.App.Tests.csproj`), así que `Thumbnails` (Logic) es solo la cola por lotes y la caché por hash, y la vista le inyecta el `Func` que renderiza. El proyecto nuevo se añade a `Unicomp.slnx` para que `Probar.bat` lo corra.

## 4. Qué del Core existe y qué falta

| Área | Ya existe | Falta |
|---|---|---|
| Catálogo | `ComponentCatalog`, `ComponentDefinition` (id, name, category, referencePrefix, pins, `Description`, `ElectricalSpec`, `PinDefinition.Role`, `Aliases` en pines) | `aliases` por componente en `catalogo.json` + exportador, `CatalogSearch` |
| Edición | `EditorSession` (modos, picking, `BeginPlace`, una selección), `EditHistory.Execute(apply, revert)`, `CircuitViews` bilateral, `SchematicSession` (valor por doble clic) | etiqueta de paso en `EditHistory`, comandos `SetValue/SetReference/SetWireColor/SetNotes/SetWaveform`, multiselección, copiar/pegar/duplicar, `UnitValue`, `ResistorBands`, `WireColorPolicy`, vértices de `WireRoute` en 3D y relativos al pin en esquema, estado «sin ruta» (ratsnest) |
| Avisos | `CircuitWarning(Code, ComponentId, Message, Severity)`, `WarningRules` | `WarningTexts` (qué/por qué/cómo) por `Code`, «Arreglar» para 2 reglas, cálculo cancelable fuera del hilo |
| Simulación | `LiveSimulation`, MNA, `Probes` (`Voltmeter`, `Ammeter`, `Ohmmeter`), `ScopeBuffer`, `Waveform` Dc/Sine/Pulse, `Measurement`, `LedStatus`, `ElectricalModel` Switch/Potentiometer/Relay/Motor | interruptor y potenciómetro sin rearmar (si la medida lo exige), quemado como estado, velocidad/paso, `Measurements` anotadas |
| Guías | `Guide`, `GuideStep` Place/Connect/Check (hueco sugerido, color), `GuideRunner`, `GuideProgress`, 4 guías en `guias\` | color exigible, `GuideProgress` incremental, guía y paso en `montaje.json`, `GuideValidator`, explicación por paso |
| Archivo | `UnicompFile` (zip + miniatura), `Assembly` (`Version`, `Circuit`, `Layout3D`, `Schematic`), `FormatVersion` (solo gobierna `montaje.json`; `catalogo.json` lleva su `version` propia, hoy 2), `Bom`, `SvgWriter` | `FormatVersion.Current` = 2: alumno, asignatura, notas, medidas, guía/paso, tipo de protoboard y `SplitRails` (hoy `Breadboard.SplitRails` es `init` y no se guarda). Los campos nuevos son opcionales con valor por defecto, así que la «migración» es una prueba que carga un `montaje.json` v1 de `tests/Datos` y comprueba los defectos; `AssemblyJson.Read` ya rechaza versiones mayores. `ReportWriter`; autoguardado |
| Render | `SceneRenderer.Draw(mesh, world, tint)`, `DrawLabels`, `LabelAtlas` 256 celdas, volcado de cuadro a PNG | `RenderToTexture`, fondo transparente, billboard de aviso y humo, rótulos de protoboard, tinte por submalla (bandas) |

## 5. Rondas de tareas

Cada tarea cabe en un día de un agente en su worktree y tiene un «Terminado» comprobable. Dependencias: la ronda 0 va antes de todo (0.1 y 0.2 en paralelo). Ronda A: A1, A2 y A7 arrancan a la vez; A3 necesita A1 (estilos) y A2 (`AppSettings` para persistir anchos); A4 y A5 necesitan A3; A6 necesita A5 (tooltips e ids del registro). Ronda B: B1, B3, B4, B5 y B7 arrancan a la vez; B2 necesita A7 y B1; B6 necesita B5. Ronda C: C1, C3, C5 y C6 libres; C2 y C4 necesitan B5 (guía/paso y `Measurements` en el archivo). Ronda D: D2 necesita C4 (banco); D1 necesita C2 y C4; D3, D4 y D5 libres; D6 al final. Al cerrar cada ronda: verificación por otro agente, revisión independiente de bloque (otro modelo) y una entrada en `docs/pruebas-a-mano.md` con lo que solo Daniel puede juzgar.

### Ronda 0: decidir y medir antes de dibujar (2 tareas)

- **0.1 Fallos 1 y 2 del repaso con ratón.** Módulos con header lateral apoyados en `Bounds.Min.Y` y profundidad de pata por regla «cuerpo a 2 mm» (provisional hasta que Daniel responda). Toca `Core/Layout3D/AutoPlace3D.cs`, pruebas. *Terminado:* captura cenital y en perspectiva con LED, resistencia y FC-51 apoyados; prueba por cada regla. Sin esto toda captura y miniatura de la fase sale mal.
- **0.2 Cifras de partida.** fps con 20 piezas y 30 cables, coste de reconstruir el MNA al alternar un pulsador, tiempo de `GuideProgress` y de `NearestHole` por edición, tiempo hasta primer cuadro y peso de `dist\`. Toca `docs/experimentos.md`, `--autoprueba` (montaje grande). *Terminado:* tabla en `experimentos.md`; decide si C3 necesita re-stamping y fija los presupuestos: ≥ 60 fps en la RTX 3050, `dist\` ≤ 80 MB, primer cuadro ≤ 1 s.

### Ronda A: armazón (7 tareas)

- **A1 Tema.** `Theme/` completo con la paleta de §3.9 y `CornerRadius` 2, `App.xaml` los une, XAML actuales migrados. Toca `src/Unicomp.App/Theme/*`, `App.xaml`, `MainWindow.xaml`, `SchematicView.xaml`. *Terminado:* `NoLooseColorsTest` no encuentra `ThemeResource` del sistema ni `#RRGGBB` fuera de `Theme/`; prueba de contraste AA sobre `ContrastPairs`; captura en Grafito y Claro.
- **A2 Services y pruebas de App.** `tests/Unicomp.App.Tests` (añadido a `Unicomp.slnx`) compilando `Services/` y `Views/*/Logic/` por `Compile Include` como `Rodaje.App.Tests`; `AppSettings` + `Normalize()` + `SettingsStore` con el contenido de §3.9; `AppDataPaths`; `Services/Crashes`. *Terminado:* ventana reabre donde se cerró; `ajustes.json` corrupto se aparta como `.dañado`; ≥ 8 pruebas (round-trip, migración, clamps, atómico).
- **A3 Shell.** `TitleBar` con menús por id, `AppLogo` + `unicomp.ico`, 6 filas, `PaneSplitter`, `SidePanelLayout`, `BenchShare`, `ModalLayer`, `DialogGate`, `UiTask`, `CanvasHost` enfocable, barra de estado nueva (plural correcto en `EditorSession.Status` del Core, con prueba, y «0 componentes · 0 cables» al abrir: fallos 4 y 5), `MainWindow` en parciales y paneles como `UserControl` con `Attach(EditorServices)`; pintado a `Assembly3DView`, gestos a `Logic/PointerGestures`. *Terminado:* anchos, proporción y plegados sobreviven a reiniciar; a 1000 px el centro conserva 480; `MainWindow.xaml.cs` < 300 líneas; prueba del umbral de 4 px y de `SidePanelLayout`; `--autoprueba` pasa con las mismas comprobaciones y escribe `dist\autoprueba.png`; 0 advertencias AOT.
- **A4 Notificaciones.** `InfoBar` único + `Notify` + record sin WinUI + `LongActionStatus`; `UnexpectedErrorNotice`. *Terminado:* error de IO al abrir sale en el InfoBar y se cierra a los 6 s; excepción forzada escribe informe en `fallos\` y la app sigue.
- **A5 Atajos.** `Services/Shortcuts` completo con la tabla de §3.9, `KeyFocus.Canvas`, tooltips con atajo, `ShortcutGuide.ToMarkdown` → `docs/guia/atajos.md`, página Atajos modal. *Terminado:* prueba del markdown pasa; prueba de que cada `MenuFlyoutItem Tag` está registrado; todos los `KeyboardAccelerator` viejos eliminados; teclear en un `TextBox` no dispara atajos; Ctrl+Z desde menú, botón y teclado emite el mismo `Invoked`.
- **A6 Barra de herramientas y vistas.** Fila de §3.3 con `Icons.xaml`, segmentado Montaje/Esquema/Dividido, Simular/Parar e Informe en la barra de título, parada del render en Esquema y esquema centrado (fallo 3), menú contextual con ids. *Terminado:* ningún botón con texto, todos con tooltip y nombre accesible; en Esquema `OnRendering` no corre (contador en prueba de humo); captura de Dividido.
- **A7 Render fuera de pantalla.** `SceneRenderer.RenderToTexture` + PNG con fondo transparente; Exportar PNG y Ctrl+C lo usan. Toca `Gpu/SceneRenderer.cs`, `Views/Canvas`. *Terminado:* PNG de 64×64 y de 1920×1080 con alfa correcto; pegar en Paint da imagen; tiempo por render anotado.

### Ronda B: el primer minuto (7 tareas)

- **B1 Catálogo.** `CatalogSearch` en Core con sinónimos y `aliases` por componente (exportador y `docs/biblioteca.md`), categorías de §3.1, lista/cuadrícula, favoritos y recientes en ajustes, tooltip, clic derecho, arrastrar al lienzo, Ficha. *Terminado:* «led», «resistor», «R», «10k», «pulsador» devuelven lo esperado (prueba de 10 consultas); favoritos y plegados persisten; soltar sobre un hueco coloca.
- **B2 Miniaturas.** `Thumbnails` con `RenderToTexture` por lotes entre cuadros y caché por hash del GLB. *Terminado:* 131 PNG en < 2 s en frío sin bajar de 30 fps (medido), < 50 ms en caliente; se invalidan al cambiar el GLB.
- **B3 Inicio, recientes, autoguardado.** Página Inicio, recientes con miniatura del zip, `AutosaveStore`, InfoBar Recuperar/Descartar, pregunta al cerrar. *Terminado:* matar el proceso tras una edición y reabrir ofrece «Recuperable» y restaura; recientes atenuados si falta el archivo; pruebas de `AutosaveStore` y de la lista.
- **B4 Protoboard legible y aviso en pieza.** Rótulos a–j/1–63/+−, resalte verde/rojo en todos los modos, fila·columna en la barra de estado, rejilla conmutable, zoom al cursor, billboard de aviso con severidad y tooltip. *Terminado:* captura cenital legible en Claro y Grafito; prueba de `Breadboard` «tira ocupada por la misma red»; el rótulo «AVISO» del atlas desaparece; clic en el icono selecciona.
- **B5 Core de edición.** Etiqueta de paso en `EditHistory`, `UnitValue`, comandos `Set*` con deshacer, multiselección (Ctrl+clic, Ctrl+A, rectángulo en esquema), `ResistorBands`, `WireColorPolicy`, `Assembly` con alumno/asignatura/notas/medidas/guía/protoboard y `SplitRails` (`FormatVersion.Current` = 2, §4 Archivo). *Terminado:* 12 casos de parser ida y vuelta; cada comando se deshace en prueba; cambiar 3 resistencias es un paso; un `montaje.json` v1 guardado en `tests/Datos` carga con los campos nuevos por defecto.
- **B6 Inspector.** Control de §3.4 con `InspectorSection`, edición directa tecleando, bandas en el inspector y en el 3D (o rótulo), «Ver en la otra vista», cable desde «+» sale rojo. *Terminado:* seleccionar R, teclear 470 Intro, Ctrl+Z, Ctrl+Y; cambiar 220→4,7k cambia las bandas en captura; «Ver en esquema» centra.
- **B7 Temas en caliente y Preferencias.** Grafito/Claro/Seguir a Windows/Alto contraste, acento con `FitAccent`, `ControlTint`, `WindowsThemeFollower`, escala 90–125 %, modo Presentación, diálogo de Preferencias con cinco pestañas sobre `Clone()`. *Terminado:* cambiar tema recolorea ventana, menús abiertos y fondo 3D sin reiniciar; prueba de la tabla de grises; a 125 % la región de arrastre funciona; Cancelar deshace la vista previa.

### Ronda C: el lab guiado (6 tareas)

- **C1 Avisos con explicación.** `WarningTexts` por `Code` con prueba de cobertura, pestaña Avisos de §3.6, «Arreglar» para dos reglas, contador en barra de estado, cálculo fuera del hilo con cancelación. *Terminado:* ninguna regla sin las tres frases; clic centra la pieza; 20 piezas no bloquean el hilo (medido contra 0.2).
- **C2 Guía.** Pestaña de §3.5, guías instaladas desde `dist\guias\`, color exigible, `GuideProgress` incremental, guía/paso en el archivo, `GuideValidator` y Guía › Validar guía…. *Terminado:* las 4 guías se completan de principio a fin siguiendo solo el panel (autoprueba); el validador señala 5 errores sembrados con línea y motivo.
- **C3 Simulación interactiva.** F5/Mayús+F5/F6/Ctrl+F5, tiempo y factor en la barra de estado, Preferencias › Simulación, pulsador mantenido, interruptor, potenciómetro por rueda (sin rearmar si 0.2 lo exige), quemado persistente con humo y aviso con cifras, resistencia sobrecargada, sonido opcional. *Terminado:* prueba de que pulsar no crea un `Simulator` nuevo (o cifra que demuestra que no hace falta); girar el potenciómetro cambia el brillo a ≥ 30 fps; autoprueba con LED sin resistencia produce «quemado» y captura con humo.
- **C4 Banco y multímetro.** Fila inferior plegable con `BenchShare`, pestañas, multímetro con selector y «Anotar medida», globos de sonda al pasar el ratón, Materiales con «Copiar como tabla» y CSV. *Terminado:* medida anotada sobrevive a guardar/abrir; globo con V e I en captura; TSV de 3 columnas pega en Word como tabla.
- **C5 Esquema.** Etiquetas movibles/ocultables, Ordenar sin perder vértices, ratsnest, resaltar red en ambas vistas, Capas, copiar/pegar/duplicar, flechas mueven la selección. *Terminado:* prueba de vértices tras mover símbolo; prueba de `CircuitViews` para conexiones pendientes; pegar dos veces crea R3 y R4; clic en un cable tiñe el mismo en 3D.
- **C6 Ayuda, onboarding, versión, accesibilidad.** Menú Ayuda completo, Acerca de, `docs/guia/README.md`, tour de 6 pasos y pistas, `UpdateChecker` con fuente nula, repaso de `AutomationProperties` y orden de tabulación. *Terminado:* primer arranque ofrece el tour y `--autoprueba` no; pruebas de `OnboardingGuide` y de `UpdateChecker` (`IsDue/ParseTag/Evaluate`); Narrador lee los botones de la barra de herramientas y la lista de avisos.

### Ronda D: entregar el informe y acabado (6 tareas)

- **D1 Informe HTML.** `ReportWriter` en Core, página modal con formulario, casillas y vista previa, Ctrl+I, «Lab completado → Hacer el informe». *Terminado:* prueba contra un HTML de referencia con las secciones elegidas; abre en Edge sin red y pesa < 2 MB con el montaje de autoprueba; imprime a PDF de 2 páginas.
- **D2 Osciloscopio.** Pestaña del banco con 2 canales desde `ScopeBuffer`, base de tiempo, V/div, autoescala, pausa, cursor, CSV; captura al informe. *Terminado:* seno de 1 kHz estable en 10 divisiones; frecuencia leída ±5 % (prueba en Core); CSV de 3 columnas.
- **D3 Vista dividida y vértices 3D.** Dividido con splitter y selección compartida; puntos de doblez en `WireRoute` arrastrables, «Enderezar», se guardan. *Terminado:* seleccionar en una resalta en la otra; prueba de ruta con 2 puntos y recarga.
- **D4 Exportaciones.** Exportar ▸ con fondo transparente opcional, Medidas CSV, última carpeta por diálogo, Ctrl+C PNG sin selección. *Terminado:* SVG con fondo `none`; cada diálogo reabre donde se usó.
- **D5 Splash, legal y presupuesto.** `StartupSplash` GDI con cloak; `docs/legal.md` y `LICENCIAS.md` con icono propio, textos de guías de serie (propios, CC BY 4.0 como la biblioteca), Segoe Fluent Icons (fuente del sistema, no se redistribuye); medida de `dist\` y de arranque contra 0.2. *Terminado:* sin cuadro blanco en vídeo a 60 fps; cifras en `experimentos.md` dentro del presupuesto o tarea de recorte abierta.
- **D6 Repaso.** Revisión de bloque de otro modelo sobre las rondas A-D, `docs/pruebas-a-mano.md` reescrito por los tres momentos de §1, `plan.md` y `pendientes.md` al día, preguntas para Daniel. *Terminado:* lista de hallazgos cerrada o convertida en tareas; `pruebas-a-mano.md` entregado.

**Después (no en esta fase):** micro guionado y monitor serie, generador de señales con `Piecewise` editable, modo reto, «grabar guía» desde un montaje, modo solo lectura para el profesor, historial de medidas a CSV ya cubierto en D4 pero gráficas en clase no, símbolos ANSI/IEC conmutables, minimapa, alinear/distribuir/capas de bloqueo, vista explosionada y medir mm, PDF nativo, editor de temas propios, varios estilos de teclado, siete segmentos y motor animados.

## 6. Preguntas para Daniel (se avanza con la recomendada)

1. **Acento.** ¿Verde protoboard `#3DAA6B` propio o el naranja de Rodaje? Recomendado: propio, para distinguirlas en la barra de tareas y en las capturas de clase.
2. **Bandas de las resistencias.** ¿Existen como mallas separadas en el `.blend` de `Resistencia_axial`? Si no, ¿se reexporta la biblioteca con `banda_1..4` o se pinta un rótulo? Recomendado: reexportar (es un cambio en Blender de una pieza).
3. **Código compartido con Rodaje** (regla de la raíz: no se copia a mano; D-002 sigue abierta). Opciones: (a) copiar con el marcador `// compartido con Rodaje: no editar aquí` y extraer después (sin fricción, pero dos copias que divergen y va contra la regla); (b) proyecto `Rodaje.Shell`/`Rodaje.Gpu` referenciado por ruta desde las dos soluciones (una copia, pero acopla los builds y los XAML con WinUI entre dos apps AOT exigen cuidado); (c) **submódulo git `externo/rodaje`** como ya hacen Lanzador, Subtitular y Rastrear, con los archivos compartidos enlazados por `<Compile Include=... Link=...>` / `<Page Include=... Link=...>` desde el submódulo (una sola copia, fijada a un commit de Rodaje que se sube a mano; a cambio el build de Unicomp depende del árbol de Rodaje y cada archivo enlazado tiene que ser autónomo). **Provisional mientras Daniel no responda: (c)**, porque es la única que cumple la regla sin tocar Rodaje: lo que se pueda enlazar tal cual (`PaneSplitter`, `SidePanelLayout`, `TitleBarDragRegion`, `DialogGate`, `UiTask`, `ShortcutRouter/Registry/Store/Guide`, `UpdateChecker`…) se enlaza; lo que arrastre dependencias de Rodaje se escribe propio en Unicomp siguiendo el mismo patrón (no se pega). La lista de archivos enlazados es la candidata al paquete `Rodaje.Shell` cuando se cierre la fase.

4. **Patas y módulos (fallos 1 y 2).** ¿Profundidad por pieza en el catálogo o regla «cuerpo a 2 mm» para todas? ¿Cómo va un módulo de header recto? Recomendado: regla única y módulo apoyado en `Bounds.Min.Y`, provisional en 0.1.
5. **Informe.** ¿Basta HTML impreso a PDF desde el navegador para entregar en la uni o hace falta PDF en v1? Recomendado: HTML.
6. **Guías de serie.** ¿Los labs 1-4 de `conexiones.md` son todos los de la fase o hay que escribir más (ley de Ohm, 555)? Recomendado: los 4 existentes en C2 y el resto cuando un profesor los pida.

Omitido / no comprobado: no abrí `.blend`, `SceneRenderer`, `Stamper` ni `EditHistory` más allá de sus firmas; las cifras de 0.2 son las que decidirán C3 y B2. Riesgo: si la volcada de cuadro actual no admite un render target aparte, A7 crece a dos días y arrastra B2 y D1.
