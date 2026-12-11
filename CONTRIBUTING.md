# Cómo aportar a Unicomp

Gracias por querer mejorar Unicomp. Antes de enviar un cambio:

- **Licencia de los aportes.** Todo lo que envíes (código, pruebas, documentación, piezas de la biblioteca) entra bajo la **GNU GPL versión 3 únicamente** (`GPL-3.0-only`, archivo `LICENSE`) **con el mismo permiso adicional de la sección 7** para los componentes de Microsoft que describe `LICENSE-EXCEPTION`. Al enviar un cambio declaras que tienes derecho a aportarlo bajo esos términos y aceptas que se distribuya así, también junto a esos componentes de Microsoft.
- **Código ajeno.** No copies código de otros proyectos. Si un aporte necesita código de terceros, dilo en la descripción con su origen y su licencia: solo entra si es compatible con lo anterior y con el permiso adicional (MIT, BSD, Apache-2.0, LGPL cargada dinámicamente o similar); nunca código GPL-2.0-only ni AGPL.
- **Cabecera.** Cada archivo fuente nuevo lleva la cabecera SPDX que ya tienen los demás (`build\poner-cabeceras.ps1` la pone y la comprueba).
- **Calidad.** Compila sin advertencias (`-warnaserror`) y pasa las pruebas (`Probar.bat`); cada arreglo de lógica trae una prueba que antes fallaba. Identificadores en inglés y textos de la interfaz en español.
