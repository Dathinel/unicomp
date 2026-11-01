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

## Armar

Al abrir se ve la Protoboard 830 en el centro (en vez del cubo) y la barra de estado dice «0 componentes, 0 cables».

1. **Colocar:** clic en `Resistencia 330 · basicos`. Al mover el ratón sobre la protoboard aparece la resistencia en verde siguiendo al hueco más cercano (sus dos patas a cuatro columnas). `R` la gira 90° (las patas pasan a dos filas de la misma columna). Clic la clava y queda resaltada en amarillo; `Esc` antes del clic cancela. Repite con `LED 5mm Rojo` y con `FC-51 · sensores` (el FC-51 no tiene patas hacia abajo: se apoya sobre el hueco).
2. **Seleccionar y borrar:** clic sobre una pieza la resalta (la barra dice «Seleccionado R1»); clic en el vacío la suelta. `Supr` borra la seleccionada. `Ctrl+Z` deshace y `Ctrl+Y` rehace cada colocación, giro, borrado o cable.
3. **Cablear:** botón «Cable» (o volver a pulsarlo para salir). Elige un color de la paleta (rojo, negro, amarillo, verde, azul, blanco). Clic en un hueco (queda una marca naranja) y clic en otro hueco o en un pin: aparece un tubo del color elegido con forma de arco. El contador de cables sube. Clic en un pin del FC-51 y en un hueco: el cable sale por el lado del header.
4. **Red resaltada:** sin botones pulsados, al pasar el ratón por un hueco se marcan en cian los 5 huecos de su tira (o todo el riel) y las tiras unidas por cables hueco-hueco.
5. **Etiquetas:** acerca con la rueda hasta estar a menos de 12 cm: sobre cada pin de cada pieza aparece su nombre (GND, OUT, VCC, 1, 2, A, K) de cara a la cámara. Al alejar desaparecen.
6. **Guardar y abrir:** «Guardar…» (o `Ctrl+S`) pide un `.unicomp`; es un zip con `montaje.json` y `miniatura.png` (ábrelo con 7-Zip para verlo). «Abrir…» (o `Ctrl+O`) lo carga y los contadores vuelven.
7. Orbitar sigue igual: arrastrar con el izquierdo gira (no cuenta como clic si te mueves más de 4 px), la rueda acerca, el derecho desplaza.

Qué no hay todavía: texturas (las serigrafías salen en color plano), seleccionar o borrar un cable ya tendido, aviso de colisión entre piezas, cable que siga al ratón antes del segundo clic.
