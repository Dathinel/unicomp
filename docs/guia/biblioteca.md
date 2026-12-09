# La biblioteca de componentes y su licencia

La biblioteca de Unicomp reúne los modelos 3D, las fichas eléctricas, los comportamientos de simulación y las propiedades mecánicas de cada pieza que puedes colocar en la protoboard o en el ensamblaje mecánico. Son componentes exactos a escala real, pensados para diseñar y validar montajes antes de pasar al taller o al laboratorio.

## Qué trae la biblioteca

La biblioteca exportada el 23 de noviembre contiene **246 piezas** (178 componentes de electrónica y 68 elementos y subconjuntos de mecánica), organizadas en ocho paquetes.

## Complementos y piezas propias

En **Archivo › Complementos** puedes instalar un `.paquete`, consultar el catálogo firmado, actualizar y desinstalar paquetes descargados. Los incluidos con la aplicación son de solo lectura. Si la misma categoría está incluida e instalada, se usa la versión mayor; a igualdad de versión, la instalada. Un archivo recibido de otra persona muestra «Origen desconocido» antes de instalarlo. Se admiten paquetes de hasta 64 MB de contenido; no ejecutables.

El catálogo oficial aún necesita que Daniel decida su publicación y su clave pública. Mientras tanto, instalar desde archivo funciona sin red. No hay ninguna clave de prueba habilitada en la aplicación.

Al guardar, el montaje incluye los paquetes requeridos y una definición de respaldo de cada componente usado. Si falta un paquete, abre con sus pines y sus modelos eléctricos y muestra la pieza como una caja cuando falta el GLB. El aviso permite abrir Complementos. Instalar una actualización conserva las definiciones que usa el montaje abierto. En la ficha de una pieza seleccionada aparece **Actualizar a la definición nueva** si hay una versión posterior; cambia solo esa instancia y se puede deshacer. Si la versión nueva elimina pines conectados, hay que desconectarlos primero.

Para reutilizar una pieza CAD, ábrela en el contexto Pieza y elige **Archivo › Guardar en mi biblioteca**. Escribe un identificador propio, el autor opcional (vacío inicialmente) y la licencia (CC BY 4.0 inicialmente). Se guardan el árbol, el cuerpo BREP, el GLB y una miniatura de la pieza. Aparece en **Mis piezas** sin reiniciar. Desde su fila en Complementos, **Exportar como paquete** crea el archivo que puede instalar otra persona.

Los puertos, fijaciones y zonas reservadas se conservan en el catálogo v3. Las posiciones se obtienen de pines y anclas del modelo; las dimensiones deducidas llevan `inferred: true` y requieren comprobación antes de fabricar una caja.

## Preparar la distribución sin conexión

`build\empaquetar.ps1` toma `dist\biblioteca`, revisa rutas personales y marcas y produce ocho archivos reproducibles en `dist\paquetes`. Su subcarpeta `biblioteca` contiene los mismos paquetes extraídos; la publicación local de la app los copia a `app\biblioteca\<id>` (la carpeta concreta del ejecutable se llama `Unicomp`). Las tablas de materiales, comerciales y agujeros acompañan al paquete mecánico. `catalogo.anterior.json` queda fuera.

El exportador acepta `UNICOMP_MODELADO` o `--origen` apuntando directamente a la carpeta con `INDICE.json`, o a su carpeta padre. `build\puertos-biblioteca.py --indice <ruta>` añade metadatos después de crear `INDICE.json.bak-p0`. El exportador genera los empties de interfaces en memoria y los incluye en el GLB; no guarda cambios en los `.blend` originales.

### 1. Modelos tridimensionales (`*.glb`)
- Archivos en formato binario glTF (GLB), optimizados para renderizado en tiempo real.
- Incluyen los puntos de anclaje de inserción (`ancla_*`), el punto de asiento para protoboard a cota normalizada y los pivotes móviles que giran o se desplazan durante la simulación (`eje`, `cuerno`, `rotor`, `aspas`).
- Cada pin del componente lleva definida su posición tridimensional exacta, su tipo físico (patas pasantes `Leg`, conectores macho `Male`, conectores hembra `Female`, terminales de tornillo `Terminal`, hilos `Wire`) y sus tolerancias de inserción en los taladros de paso de 2,54 mm de la protoboard.

### 2. El catálogo estructurado (`catalogo.json`)
El archivo `catalogo.json` (formato versión 3) centraliza las propiedades técnicas de cada componente:
- **Dimensiones:** envolvente espacial milimétrica (`sizeMm`, `minMm`) y peso en bytes del modelo.
- **Ficha eléctrica (`electrical`):** tipo de componente para el análisis nodal (resistencia, condensador, inductor, diodo, LED, transistor BJT, MOSFET, fuente, interruptor, relé o módulo), tensiones y corrientes nominales y máximas, símbolo esquemático para el visor de esquemas, y parámetros numéricos del modelo (`params`: resistencia en conducción `ron`, tensión umbral, etc.).
- **Comportamiento digital (`behavior` y `device`):** modelos integrados en C# o descriptores de nivel 2 y WebAssembly para simular periféricos y buses (I²C, SPI, 1-Wire, UART).
- **Ficha mecánica (`mechanical`):** clasificación de fabricación (piezas compradas comerciales `Bought` o fabricadas `Fabricated`), proceso (`Fdm`, `Laser`, `Milling`), material asignado y densidad.

### 3. Piezas incorporadas recientemente
- **Termómetros DS18B20:** en cápsula clásica TO-92 (`DS18B20`) y en sonda sumergible de acero inoxidable (`DS18B20_sonda`), ambas con modelo 1-Wire por llamadas síncronas.
- **Sensor Hall lineal SS49E (`SS49E`):** en encapsulado TO-92S con comportamiento `hall-linear` ratiométrico, utilizable como componente suelto o integrado en el acoplamiento magnético de la física.
- **Servos con tres hilos:** `Servo_SG90` y `Servo_MG996R`, con conector hembra JR (`S`, `+`, `-`), compatibles con pulsos PWM y acoplados a la física con par de bloqueo y consumo real.
- **Motores con cableado por hilos:** motor paso a paso NEMA 17 (`NEMA17_17HS4401`) con sus 4 hilos de bobinas (`A+`, `A-`, `B+`, `B-`), motor reductor `28BYJ-48` con zócalo de 5 hilos en el driver `ULN2003`, y motor DC de continua.
- **Carcasas impresas para sensores:** seis modelos fabricados en PLA (`Carcasa_HC-SR04`, `Carcasa_VL53L0X`, `Carcasa_FC-51`, `Carcasa_TCRT5000`, `Carcasa_H206` y `Carcasa_GY-521`, en `mecanica\sensores\`), con el origen en el punto de medida y el eje de visión en +Y para integrarse directamente en la física mecánica.
- **Equipo de control:** modelo de portátil de laboratorio (`Portatil_15`).

### 4. Tablas mecánicas auxiliares
- **`materiales.json`:** catálogo de materiales (PLA, ABS, PETG, MDF, acrílico, acero, aluminio, cobre, goma) con densidad, módulo de elasticidad (Young), límite de fluencia, reflectancia óptica infrarroja y la matriz de pares de fricción y restitución (rebote) para el motor de física.
- **`comerciales.json`:** catálogo normalizado de tornillos métricos (M2 a M8), tuercas, arandelas, insertos roscados y rodamientos estándar (como el 608).

---

## Cómo se regenera la biblioteca

La carpeta `dist\biblioteca\` es el producto final exportado que consume la aplicación Unicomp. Para no sobrecargar el repositorio de Git con binarios grandes, esta carpeta **no se versiona en Git**: se genera a partir de los archivos fuente de Blender y las tablas de configuración.

Los modelos 3D son **generadores procedurales escritos a mano** en Python para Blender y archivos `.blend` individuales (uno por componente), modelados a partir de las cotas reales de las hojas de datos oficiales.

### Pasos para regenerar `dist\biblioteca`

1. Asegúrate de disponer de Blender 4 o superior (por ejemplo, Blender 5.1 instalado en el sistema).
2. Abre una terminal de PowerShell en la raíz del repositorio de Unicomp.
3. Ejecuta el script de exportación en modo lote (`-b`), indicando la ruta donde se encuentra la carpeta de trabajo de los modelos de Blender:

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe" --factory-startup -b --python-exit-code 1 --python build\exportar-biblioteca.py -- --origen "ruta\a\componentes"
```

Alternativamente, si tienes definida la variable de entorno `UNICOMP_MODELADO` apuntando a la carpeta de los modelos:

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe" --factory-startup -b --python-exit-code 1 --python build\exportar-biblioteca.py
```

### Opciones del exportador
- `--solo <id1> <id2>...`: exporta únicamente las piezas indicadas (útil para pruebas puntuales sin esperar la exportación completa de los 246 componentes).
- `--salida <carpeta>`: genera los archivos en una carpeta de destino alternativa a `dist\biblioteca`.

### Qué hace el proceso de exportación
1. Recorre cada colección de los archivos `.blend`, calcula las cajas envolventes y comprueba los pivotes y anclas.
2. Exporta cada modelo a su correspondiente archivo binario `.glb` optimizado.
3. Lee `build\electrico.json` y `build\mecanica-biblioteca.json` y fusiona las propiedades eléctricas, símbolos, pines y procesos mecánicos en `dist\biblioteca\catalogo.json`.
4. Copia las tablas `materiales.json` y `comerciales.json` a la carpeta de salida.
5. Copia el archivo de licencia `build\licencias\LICENCIA-biblioteca.md` como `dist\biblioteca\LICENCIA.md`.
6. Ejecuta automáticamente `build\revisar-biblioteca.py` para verificar que ningún archivo contenga rutas absolutas personales ni marcas comerciales no autorizadas.

---

## La licencia en lenguaje llano

La biblioteca se publica bajo la licencia **Creative Commons Atribución 4.0 Internacional (CC BY 4.0)** con un **permiso añadido explícito** (recogido en `LICENCIA-biblioteca.md` y en `dist\biblioteca\LICENCIA.md`).

### Permiso añadido: lo que haces con la biblioteca es 100 % tuyo

El objetivo de Unicomp es que estudiantes, profesores e ingenieros puedan diseñar, documentar y construir proyectos sin ataduras legales:

- **Tus proyectos te pertenecen:** los montajes de circuitos (`.unicomp`), esquemas eléctricos, capturas de pantalla, renders tridimensionales, animaciones, memorias de prácticas, artículos, informes de laboratorio en HTML/PDF, planos técnicos normalizados en PDF o DXF, archivos exportados para fabricación (STL, 3MF, STEP, OBJ, SVG) y las piezas físicas que imprimas en 3D, cortes con láser o mecanices son **exclusivamente tuyos**.
- **Sin restricciones de licencia en tus obras:** puedes publicar tus proyectos con la licencia que elijas (abierta, privativa o comercial) o venderlos sin tener que pedir autorización ni pagar regalías.
- **Sin obligación de atribución en tus creaciones:** no tienes obligación de citar la biblioteca de Unicomp en tus informes, planos, fotos o diseños fabricados.

### Cuándo hace falta la atribución de CC BY 4.0

La obligación de dar crédito al autor (*«Biblioteca de componentes de Unicomp, Dathinel, CC BY 4.0»*) y decir si se modificaron los archivos se aplica **únicamente cuando redistribuyes los modelos 3D mismos** (los archivos `.glb` o el catálogo original), ya sea de forma aislada o integrados dentro de otra biblioteca de componentes 3D descargable.

Se descartó la licencia CC0 porque no garantiza que se reconozca la autoría frente a quien clone la biblioteca completa de modelos, y se descartó la cláusula «Compartir Igual» (CC BY-SA) porque obligaría a licenciar bajo las mismas condiciones los planos e informes de los alumnos, que es exactamente lo que la herramienta busca evitar.

### Nombres técnicos frente a marcas comerciales

Los nombres y referencias que aparecen en las piezas (como ESP32, DS18B20, SG90, A4988, SS49E, NE555 o LM358) son **designaciones técnicas estándar del sector** empleadas con fines puramente descriptivos para identificar el componente físico real y sus características de patillaje y funcionamiento. Las marcas comerciales registradas corresponden a sus respectivos propietarios y su mención descriptiva no implica afiliación ni respaldo comercial. Los modelos 3D son creaciones propias limpias de logotipos de empresas comerciales.

---

## Guías relacionadas

- [El primer montaje e índice general](README.md): primeros pasos con la protoboard y la simulación.
- [Escribir un dispositivo](dispositivos.md): cómo añadir comportamientos digitales en JSON o WebAssembly a las piezas de la biblioteca.
- [La pestaña Mecánica](mecanica.md): diseño de piezas paramétricas y ensamblajes con los componentes.
- [La física al simular](fisica.md): interacción física con Jolt, actuadores, sensores y carcasas.
