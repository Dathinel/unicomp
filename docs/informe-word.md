# Informe de Word IEEE

Archivo → Exportar → **Informe de Word (IEEE)…** abre las opciones del informe. **Guardar Word (IEEE)…** también está junto a Guardar HTML en el formulario habitual. Ambos formatos respetan las secciones seleccionadas.

El Word usa página carta, márgenes 1138/1008/936/936 twips, Times New Roman, portada y resumen a una columna y cuerpo a dos columnas separadas por 288 twips. Incluye los datos disponibles del montaje, materiales, conexiones, medidas, capturas, avisos, guía y notas. Introducción, marco teórico, conclusiones y referencias quedan para completar. Las tablas llevan títulos IEEE, bordes horizontales y encabezados repetidos; sus filas pueden continuar en otra columna o página.

Autores, correos, docente, código de estudiante, asignatura y fecha quedan vacíos. El escritor no exporta Student, Subject ni Date del modelo, ni agrega autor en los metadatos o logos. El título y las notas son contenido del montaje: conviene revisar cualquier texto libre que el alumno haya escrito allí.

La tabla de medidas conserva etiqueta, puntas, esperado y lectura anotada. El error es el valor absoluto de la diferencia dividido por el valor absoluto del esperado, multiplicado por cien. Usa los valores mostrados, convierte prefijos SI y compara solo unidades iguales. Si no hay referencia, hay sobrecarga, las unidades difieren o el esperado es cero, muestra una raya. La fórmula se escribe en OMML editable.

Las imágenes se incrustan como PNG. La App usa su captura del esquema y restaura la vista anterior. Core recibe `ReportModel.SchematicPng`; si solo recibe `SchematicSvg`, explica en el documento que no puede rasterizarlo. No se añadieron dependencias para convertir SVG en Core. Un esquema grande puede requerir ampliar la figura en Word para leer sus etiquetas.

## Validación

`DocxReportWriterTests` abre el ZIP, analiza el XML, comprueba partes, relaciones, secciones, fuentes, contenido, ausencia de datos personales de la portada y errores de medidas. También rejuega `guias/estacion-meteorologica.json`, recoge las lecturas en cada paso y verifica que se exportan todas las conexiones y medidas.

Para dejar el ejemplo dentro del worktree al ejecutar las pruebas:

```powershell
$env:UNICOMP_ENTORNO = 'D:\Programas de uso libre\Unicomp\.entorno'
$env:UNICOMP_DOCX_EXAMPLE = Join-Path $PWD 'TestResults\informe-ieee'
powershell -NoProfile -ExecutionPolicy Bypass -File build\probar.ps1
```

La prueba escribe `estacion-ieee.docx`, el montaje JSON, el esquema SVG y la traza CSV. Si en esa carpeta existen `cenital.png`, `perspectiva.png`, `esquema.png` u `osciloscopio.png`, los incrusta en el ejemplo. Son entradas de validación; el producto obtiene sus capturas del lienzo.

Con Word instalado, este comando abre el ejemplo sin interfaz, cuenta páginas, guarda el PDF y cierra Word en `finally`:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\validar-informe-word.ps1
```

La validación visual realizada usa capturas 3D fuera de pantalla con el renderizador existente y modelos de la biblioteca; PyMuPDF rasteriza el SVG para el ejemplo. La App obtiene el PNG del esquema con su función de captura existente.
