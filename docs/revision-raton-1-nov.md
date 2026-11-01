# Repaso con ratón (1-nov-2026, Claude por computer use)

Primera vez que alguien abre `dist\Unicomp\Unicomp.exe`. Lo probado y lo que falló; los puntos no listados de `pruebas-a-mano.md` quedaron sin probar.

## Funciona

- Arranque, barra, catálogo, protoboard, GPU en la barra de estado; maximizar.
- Orbitar con el izquierdo, rueda, `7` cenital, `F` encuadre, vuelta a perspectiva al arrastrar.
- Colocar desde el catálogo con fantasma imantado, `R` gira el fantasma, clic clava; `Supr`, `Ctrl+Z`; contador «N componentes, M cables» y «Seleccionado R1».
- Resalte cian de la tira al pasar el ratón; modo Cable con color y marca naranja, cable hueco-hueco con arco; salir del modo.
- Etiquetas de pines al acercar (1/2, A/K, VCC/GND/OUT) de cara a la cámara.
- Arrastrar una pieza clavada la mueve (el cable hueco-hueco se queda, como debe).
- Esquema: aparecen R1, D1 y U1 con sus símbolos y valores.

## Fallos

**Estado tras la ronda A (1-nov):** 1 y 2 arreglados en la tarea 0.1 (regla provisional «asiento a 2 mm» y módulo apoyado en `Bounds.Min.Y`, pregunta 4 de `diseno.md` §6); 3 en A6 (el 3D se para y se oculta en Esquema, esquema centrado); 4 y 5 en A3 (`EditorSession.Status`). Quedan por confirmar con ratón.

1. **Módulos con header lateral se hunden en la protoboard.** El FC-51 tiene huella (3 pines en columna) y `AutoPlace3D.PlacementAt` lo clava como si sus pines fueran patas hacia abajo: el origen queda 2,87 + 4 mm bajo la superficie y solo asoman el potenciómetro y los LED; la placa no se ve. Sus pines apuntan a +X (`dir` 1,0,0). Hay que decidir cómo va un módulo de header recto en la protoboard (de pie con el header clavado, o fuera de la protoboard unido por Dupont) y, mientras, apoyarlo sobre `Bounds.Min.Y` cuando el pin de anclaje no apunta hacia abajo.
2. **Patas enteras fuera del hueco.** `PlugDepth` = 4 mm y la pata del LED mide 27 mm: el LED queda a 23 mm de la placa como una piruleta, y la resistencia flota a 4 mm con las patas a la vista. Lo real es meter la pata hasta que el cuerpo casi toque (o un tope por tipo: LED ~3 mm libres, resistencia ~2 mm). Pregunta para Daniel: ¿profundidad por pieza en el catálogo o regla «cuerpo a 2 mm de la placa»?
3. **El esquema se dibuja encima del 3D sin ocultarlo.** Al pulsar «Esquema», la protoboard 3D sigue visible en el centro y los símbolos salen en la esquina superior izquierda. Hay que ocultar el `SwapChainPanel` (o parar su presentación) mientras el esquema está activo, y centrar el esquema en el visor.
4. **Barra de estado al abrir** dice la pista de uso y no «0 componentes, 0 cables» hasta la primera acción; menor.
5. **Plural fijo**: «1 componentes, 1 cables»; menor.

## Lo que pidió Daniel al verlo

«Como se nota que está en la fase 0, le falta muchísimo orden y diseño; está bien que dije simple pero hacen falta muchísimas cosas para que tenga un mínimo de calidad como las otras apps; esta tiene potencial de ser igual de pesada que Rodaje.» Es decir: Unicomp deja de ser «ligera y simple» y pasa a tener el acabado de Rodaje (paneles, iconos, catálogo con búsqueda y miniaturas, inspector, temas, atajos, guía de usuario). Plan en `docs/plan.md` (fase 4: diseño).
