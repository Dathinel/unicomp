# Pruebas a mano (Daniel, con el ratón)

La app nunca se ha abierto con nadie delante: todo lo de abajo está sin confirmar. Si algo falla, queda `unicomp-error.txt` junto al exe.

## Abrir

1. Doble clic en `Unicomp.bat` (publica si cambió `src\` y abre `dist\Unicomp\Unicomp.exe`).
2. Debe verse: barra de título propia con «Unicomp», panel «Catálogo» a la izquierda con 131 componentes (nombre · categoría), un cubo naranja iluminado en el centro y la barra de estado abajo con el nombre de la GPU.
3. El tema (claro/oscuro) tiene que seguir al del sistema; cámbialo en Windows con la app abierta.

## Orbitar

- Arrastrar con el botón izquierdo gira alrededor del cubo; no debe pasar por el cenit ni dar la vuelta.
- La rueda acerca y aleja (cada tic un 10 %).
- Arrastrar con el derecho o el central desplaza la vista.
- Quieto, la app no debe gastar GPU (Administrador de tareas).

## Elegir un componente

1. Clic en `FC-51 · sensores`: el cubo se cambia por el sensor, encajado al tamaño de la vista, con sus colores (placa azul, LED, potenciómetro). La barra de estado dice triángulos, medidas en mm y KB.
2. Clic en `Protoboard 830 · basicos`: tiene que cargar en menos de un segundo y verse con sus 830 huecos y rótulos.
3. Clic en `Resistencia 330 · basicos`: las bandas de color tienen que distinguirse.
4. Prueba un par más de cada categoría. Lo que se ve mal (caras que faltan, colores raros, piezas giradas) apúntalo con el nombre: lo arreglo en el exportador o en el lector.

Qué no hay todavía: texturas (las serigrafías salen en color plano), etiquetas de pines, colocar en la protoboard ni cables.
