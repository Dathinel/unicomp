# Agentes: controlar Unicomp desde una IA o un script

Unicomp acepta órdenes en JSON de tres maneras. Las tres ejecutan las mismas órdenes que los menús (añadir una pieza, cablear, simular, medir, exportar), con deshacer, y ninguna corre programas ni toca los ajustes. La lista completa y el formato están en [api-agentes.md](../api-agentes.md).

## Sin ventana

```powershell
Unicomp.exe --cli project.info | Out-String
```

```powershell
Unicomp.exe --cli --lote pasos.jsonl --carpeta C:\trabajo --salida C:\trabajo\respuestas.jsonl
```

- `--cli <orden> [--args '{…}']` corre una orden y sale; `--lote <archivo>` corre una por línea sobre el mismo montaje.
- `--mcp` es un servidor MCP por la entrada y la salida estándar, para Claude u otro cliente MCP: una herramienta `unicomp_…` por orden.
- `--carpeta` (repetible) es lo único que el agente puede leer o escribir; sin ella no hay archivos. `--proyecto` abre un montaje al empezar.
- `--confirmar` permite sobrescribir y descartar; `--simular` no cambia nada y dice qué haría.
- Deshacer solo llega hasta lo que hizo el agente: para deshacer un paso tuyo hace falta `--confirmar` y, con la app abierta, tu permiso en pantalla.
- En PowerShell la salida solo llega con una tubería (`| Out-String`) o con `--salida`.

## Con Unicomp abierto

1. Preferencias › Agentes › «Permitir que un agente de IA controle Unicomp mientras está abierto». Viene apagado.
2. Copia el token que aparece (solo se muestra esa vez) a la variable `UNICOMP_AGENTE_TOKEN` del agente. Si lo pierdes, «Generar un token nuevo»; el anterior deja de valer.
3. Añade las carpetas donde el agente puede abrir y guardar archivos, una por línea. Vacío: ninguna.

```powershell
Unicomp.exe --cli --conectar component.add --args '{"definition":"LED_5mm_Rojo","hole":"e10"}' | Out-String
```

Lo que hace el agente se ve en la ventana y se deshace con Ctrl+Z. Para sobrescribir un archivo o descartar cambios sin guardar, Unicomp te pregunta en un diálogo; sin respuesta, es que no.

## Qué protege y qué no

- La tubería es solo para tu usuario de Windows y pide el token antes de cualquier orden; tres intentos fallidos la cierran 30 segundos. Unicomp abierto como administrador no la abre.
- Cada llamada queda en `agente\registro-AAAAMMDD.jsonl` de la carpeta de datos (Preferencias › Avanzado), 30 días. El token nunca se escribe.
- No protege de un programa malicioso que ya corre con tu usuario: ese puede leer la memoria de Unicomp o mover el ratón. Si no usas agentes, deja la casilla apagada.
