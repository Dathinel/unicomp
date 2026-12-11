// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Shortcuts;

/// <summary>Los grupos de acciones, en el orden de los menús, con su nombre para la guía y la página de atajos.</summary>
public static class ShortcutGroups
{
    public const string File = "file";
    public const string Edit = "edit";
    public const string Mode = "mode";
    public const string View = "view";
    public const string Sim = "sim";
    public const string Guide = "guide";
    public const string Sketch = "sketch";
    public const string Part = "part";
    public const string Assembly = "assembly";
    public const string Anim = "anim";
    public const string Debug = "debug";
    public const string Help = "help";

    public static IReadOnlyList<string> Order { get; } = [File, Edit, Mode, View, Sim, Sketch, Part, Assembly, Anim, Debug, Guide, Help];

    public static string Display(string group) => group switch
    {
        File => "Archivo",
        Edit => "Edición",
        Mode => "Herramientas",
        View => "Ver",
        Sim => "Simular",
        Guide => "Guía",
        Sketch => "Boceto",
        Part => "Pieza",
        Assembly => "Ensamblaje",
        Anim => "Animación",
        Debug => "Depurar",
        Help => "Ayuda",
        _ => group,
    };
}

/// <summary>
/// La tabla única de diseno.md §3.9: cada id de los menús, botones y la barra de herramientas con su texto y sus teclas de
/// fábrica. Es la fuente del registro, de la guía (<see cref="ShortcutGuide"/>) y de las pistas; las pruebas exigen que
/// todo <c>Tag</c> de la interfaz esté aquí.
/// </summary>
public static class ShortcutCatalog
{
    public static IReadOnlyList<ShortcutAction> All { get; } =
    [
        A("file.new", "Nuevo", "Ctrl+N"),
        A("file.open", "Abrir…", "Ctrl+O"),
        A("file.save", "Guardar", "Ctrl+S"),
        A("file.saveAs", "Guardar como…", "Ctrl+Mayús+S"),
        A("file.close", "Cerrar", "Ctrl+W"),

        A("file.exportPng", "Exportar PNG del montaje…"),
        A("file.exportSvg", "Exportar SVG del esquema…"),
        A("file.exportSchematicPng", "Exportar PNG del esquema…"),
        A("file.exportBom", "Exportar materiales CSV…"),
        A("file.copyBom", "Copiar materiales como tabla"),
        A("file.exportMeasurements", "Exportar medidas CSV…"),
        A("file.exportScopeCsv", "Exportar osciloscopio CSV…"),
        A("file.exportWord", "Informe de Word (IEEE)…"),
        A("file.importStep", "Importar STEP…"),
        A("file.importMesh", "Importar STL, 3MF, OBJ o GLB…"),
        A("file.importScad", "Importar OpenSCAD…"),
        A("file.exportStep", "Exportar STEP AP214…"),
        A("file.exportStep242", "Exportar STEP AP242…"),
        A("file.exportObj", "Exportar OBJ…"),
        A("file.report", "Informe…", "Ctrl+I"),
        A("file.preferences", "Preferencias…", "Ctrl+,"),
        A("file.library", "Complementos…"),
        A("file.saveOwnPart", "Guardar en mi biblioteca…"),
        A("file.exit", "Salir"),

        A("edit.undo", "Deshacer", "Ctrl+Z"),
        A("edit.redo", "Rehacer", "Ctrl+Y"),
        A("edit.cut", "Cortar", "Ctrl+X"),
        A("edit.copy", "Copiar", "Ctrl+C"),
        A("edit.paste", "Pegar", "Ctrl+V"),
        A("edit.duplicate", "Duplicar", "Ctrl+D"),
        A("edit.selectAll", "Seleccionar todo", "Ctrl+A"),
        A("edit.delete", "Borrar", "Supr"),
        A("edit.rotate", "Rotar", "R"),
        A("edit.flip", "Voltear", "V"),
        A("edit.arrange", "Ordenar", "Ctrl+L"),
        A("edit.relayout", "Ordenar todo el esquema", "Ctrl+Mayús+L"),
        A("edit.allPins", "Caja del módulo completa o compacta"),
        A("edit.editValue", "Cambiar valor…", "Intro"),
        A("edit.sheet", "Ficha del componente…"),
        A("edit.viewInSchematic", "Ver en esquema"),
        A("edit.viewInAssembly", "Ver en montaje"),
        A("edit.wireShapeArc", "Cable en arco"),
        A("edit.wireShapeBridge", "Cable en puente"),
        A("edit.wireShapeStraight", "Cable recto"),
        A("edit.straightenWire", "Enderezar el cable"),
        // shortcut: nudge y nudgeBig agrupan las cuatro flechas sin dirección; C5 las separa (o el router pasa el acorde) al mover con flechas.
        Repeating("edit.nudge", "Mover la selección", "←", "→", "↑", "↓"),
        Repeating("edit.nudgeBig", "Mover la selección a saltos", "Mayús+←", "Mayús+→", "Mayús+↑", "Mayús+↓"),

        A("mode.select", "Seleccionar", "S"),
        A("mode.wire", "Cable", "W"),
        A("mode.measure", "Medir", "M"),
        A("mode.hand", "Mano", "H"),
        A("mode.cancel", "Cancelar", "Esc"),

        A("view.assembly", "Montaje", "Ctrl+1"),
        A("view.schematic", "Esquema", "Ctrl+2"),
        A("view.split", "Dividido", "Ctrl+3"),
        // Ctrl+N sigue el orden de las pestañas de la barra (D-015, nota de la unión C1): Dividido es la tercera y Mecánica la cuarta.
        A("view.mechanics", "Mecánica", "Ctrl+4"),
        A("view.code", "Código", "Ctrl+5"),
        A("view.sketch", "Boceto de la mecánica"),
        A("view.part", "Pieza de la mecánica"),
        A("view.drawing", "Planos de la mecánica"),
        A("view.cycle", "Siguiente vista", "Ctrl+Tab"),
        A("view.fit", "Encuadrar", "F"),
        A("view.top", "Cenital", "7"),
        A("view.lookThrough", "Mirar por la cámara", "Ctrl+Num 0"),
        A("view.centerSelection", "Centrar selección", "Ctrl+Inicio"),
        Repeating("view.zoomIn", "Acercar", "+"),
        Repeating("view.zoomOut", "Alejar", "-"),
        A("view.zoom100", "Zoom 100 %", "Ctrl+0"),
        A("view.grid", "Rejilla", "G"),
        A("view.pinLabels", "Nombres de pines", "L"),
        A("view.layerWires", "Capa de cables"),
        A("view.layerLabels", "Capa de etiquetas"),
        A("view.layerWarnings", "Capa de avisos"),
        A("view.layerComments", "Capa de comentarios"),
        A("view.layerGuide", "Capa de marcadores de guía"),
        A("view.layerLive", "Capa de tensiones y corrientes"),
        A("view.catalog", "Catálogo", "F7"),
        A("view.rightPanel", "Panel derecho", "F8"),
        A("view.bench", "Banco", "Ctrl+B", "F9"),
        A("view.presentation", "Presentación", "Ctrl+Mayús+P"),
        A("view.timeline", "Panel de animación", "Ctrl+Mayús+T"),
        A("view.team", "Panel Equipo (comentarios e historial)", "Ctrl+Mayús+K"),
        A("view.animLookThrough", "Mirar por la cámara de la animación", "Num 0"),
        A("view.searchCatalog", "Buscar en el catálogo", "Ctrl+F"),
        A("view.scale90", "Escala 90 %"),
        A("view.scale100", "Escala 100 %"),
        A("view.scale110", "Escala 110 %"),
        A("view.scale125", "Escala 125 %"),

        A("sim.toggle", "Simular o parar", "F5", "Espacio"),
        A("sim.pause", "Pausar", "Mayús+F5"),
        Repeating("sim.step", "Paso", "F6"),
        A("sim.reset", "Reiniciar", "Ctrl+F5"),
        A("sim.retry", "Reintentar tras un corto"),
        A("sim.goToShort", "Ir al corto"),
        A("sim.speedReal", "Velocidad: tiempo real"),
        A("sim.speedSlow", "Velocidad ×0,1"),
        A("sim.speedMax", "Velocidad: lo más rápido"),
        A("sim.flow", "Animar corriente", "I"),
        A("sim.sound", "Sonido"),
        A("sim.noteMeasurement", "Anotar medida"),
        A("sim.meter", "Multímetro"),
        A("sim.scope", "Osciloscopio"),
        A("sim.generator", "Generador de señales"),
        A("sim.loadSignal", "Cargar señal de archivo…"),
        A("sim.program", "Programa del micro…"),
        A("sim.compile", "Compilar y cargar el programa del micro", "Ctrl+R"),
        A("sim.serial", "Monitor serie", "Ctrl+Mayús+M"),

        // Boceto (diseno-cad.md §8.2, teclas de Fusion): solo valen en el boceto y ahí mandan sobre las globales de la misma tecla (R, L…).
        A("sketch.new", "Boceto nuevo", "S"),
        A("sketch.select", "Seleccionar en el boceto"),
        A("sketch.line", "Línea", "L"),
        A("sketch.rectangle", "Rectángulo", "R"),
        A("sketch.circle", "Circunferencia", "C"),
        A("sketch.arc", "Arco", "A"),
        A("sketch.slot", "Ranura", "Mayús+R"),
        A("sketch.point", "Punto", "Mayús+P"),
        A("sketch.dimension", "Cota", "D"),
        A("sketch.construction", "Construcción", "X"),
        A("sketch.coincident", "Coincidente", "Mayús+C"),
        A("sketch.horizontal", "Horizontal", "H"),
        A("sketch.vertical", "Vertical", "V"),
        A("sketch.parallel", "Paralelo"),
        A("sketch.perpendicular", "Perpendicular"),
        A("sketch.tangent", "Tangente", "Mayús+T"),
        A("sketch.equal", "Igual"),
        A("sketch.symmetric", "Simétrico"),
        A("sketch.fixed", "Fijo"),
        A("sketch.midpoint", "Punto medio"),
        A("sketch.onCurve", "Punto sobre curva"),
        A("sketch.concentric", "Concéntrico"),
        A("sketch.collinear", "Colineal"),
        A("sketch.reference", "Cota conductora o de referencia"),

        // Pieza (diseno-cad.md §8.2, teclas de Fusion): solo valen en el contexto Pieza y ahí mandan sobre las globales.
        A("part.new", "Pieza nueva"),
        A("part.sketch", "Boceto en la pieza", "S"),
        A("part.extrude", "Extruir", "E"),
        A("part.cut", "Cortar extruyendo", "Mayús+E"),
        A("part.revolve", "Revolución"),
        A("part.fillet", "Redondeo", "F"),
        A("part.chamfer", "Chaflán", "Mayús+F"),
        A("part.shell", "Vaciado"),
        A("part.draft", "Ángulo de salida"),
        A("part.hole", "Agujero con asistente", "H"),
        A("part.rib", "Nervio"),
        A("part.sweep", "Barrido"),
        A("part.helix", "Barrido helicoidal"),
        A("part.loft", "Recubrimiento"),
        A("part.thread", "Rosca"),
        A("part.combine", "Combinar cuerpos"),
        A("part.split", "Partir cuerpo"),
        A("part.moveBody", "Mover o copiar cuerpo"),
        A("part.box", "Caja de láminas"),
        A("part.livingHinge", "Bisagra viva"),
        A("part.baseFlange", "Brida base (chapa)"),
        A("part.edgeFlange", "Brida de arista"),
        A("part.hem", "Dobladillo"),
        A("part.sketchBend", "Doblez sobre línea"),
        A("part.flatten", "Desplegar"),
        A("part.clearance", "Holgura de ajuste (impresión 3D)"),
        A("part.linearPattern", "Patrón lineal"),
        A("part.circularPattern", "Patrón circular"),
        A("part.mirror", "Simetría"),
        A("part.plane", "Plano de referencia"),
        A("part.moveUp", "Subir en el árbol"),
        A("part.moveDown", "Bajar en el árbol"),
        A("part.suppress", "Suprimir o activar"),
        A("part.rollback", "Mover la barra de retroceso", "Ctrl+B"),
        A("part.firstError", "Ir al primer error", "F4"),
        A("part.close", "Volver a Mecánica"),

        // Depurar (F3; teclas del Arduino IDE y de VS Code): valen en la pestaña Código y ahí mandan sobre las de Simular (F5, F6, F9).
        A("debug.start", "Iniciar o continuar la depuración", "F5"),
        A("debug.pause", "Pausar el micro", "F6"),
        A("debug.stop", "Detener la depuración", "Mayús+F5"),
        A("debug.restart", "Reiniciar la depuración", "Ctrl+Mayús+F5"),
        A("debug.stepOver", "Paso a paso por encima", "F10"),
        A("debug.stepInto", "Paso a paso por dentro", "F11"),
        A("debug.stepOut", "Salir de la función", "Mayús+F11"),
        A("debug.runToCursor", "Ejecutar hasta el cursor", "Ctrl+F10"),
        A("debug.toggleBreakpoint", "Poner o quitar un punto de parada", "F9"),

        // Ensamblaje (diseno-cad.md §8.2, C4): en la pestaña Mecánica fuera de la pieza y del boceto.
        A("assembly.mate", "Relación de ensamblaje", "J"),
        A("assembly.propose", "Proponer relaciones de las uniones"),
        A("assembly.motion", "Calcular el estudio de movimiento"),
        A("assembly.interference", "Interferencias", "I"),
        A("assembly.autoExplode", "Explosionado automático"),
        A("assembly.explode", "Explosionar o reunir", "Ctrl+Mayús+E"),
        A("assembly.femPick", "Cara del estudio de esfuerzos", "K"),
        A("assembly.femRun", "Calcular el estudio de esfuerzos"),

        // Animación (diseno-equipo-animacion-plataformas.md §3, teclas de Blender): valen con el foco en el panel de animación y ahí mandan sobre las globales (I, Espacio, Supr…).
        A("anim.play", "Reproducir o parar la animación", "Espacio"),
        Repeating("anim.stepBack", "Cuadro anterior", "←"),
        Repeating("anim.stepForward", "Cuadro siguiente", "→"),
        A("anim.prevKey", "Clave anterior", "↓"),
        A("anim.nextKey", "Clave siguiente", "↑"),
        A("anim.start", "Ir al principio", "Mayús+←"),
        A("anim.end", "Ir al final", "Mayús+→"),
        A("anim.insertKey", "Insertar clave en lo elegido", "I"),
        A("anim.deleteKeyHere", "Quitar la clave del cuadro actual", "Alt+I"),
        A("anim.deleteSelected", "Borrar las claves elegidas", "Supr"),
        A("anim.selectAll", "Elegir todas las claves", "A"),
        A("anim.marker", "Poner o quitar el marcador del cuadro", "M"),
        A("anim.bindCamera", "Ligar la cámara elegida al marcador", "Ctrl+B"),
        A("anim.interpolation", "Interpolación de las claves…", "T"),
        A("anim.handleType", "Tipo de manejador…", "V"),
        A("anim.copyKeys", "Copiar las claves", "Ctrl+C"),
        A("anim.pasteKeys", "Pegar las claves en el cuadro actual", "Ctrl+V"),
        A("anim.toggleView", "Hoja de claves o Curvas", "Ctrl+Tab"),
        A("anim.autokey", "Autoclave"),
        A("anim.addCamera", "Añadir cámara desde la vista"),
        A("anim.insertLocation", "Insertar clave de ubicación"),
        A("anim.insertRotation", "Insertar clave de giro"),
        A("anim.insertVisible", "Insertar clave: visible"),
        A("anim.insertHidden", "Insertar clave: oculta"),
        A("anim.scaleDouble", "Escalar las claves ×2 en el tiempo"),
        A("anim.scaleHalf", "Escalar las claves ×0,5 en el tiempo"),
        A("anim.loop", "Reproducir en bucle"),
        // Animaciones generadas (A2, §4): claves normales que se retocan después; cada una, un paso de deshacer.
        A("anim.render", "Exportar animación"),
        A("anim.renderQueue", "Cola de render"),
        A("anim.trails", "Mostrar las trayectorias del explosionado"),
        A("anim.generateGuide", "Generar el montaje paso a paso desde la guía"),
        A("anim.generateExplode", "Generar el explosionado desde el CAD"),
        A("anim.generateAssemble", "Generar el ensamblado desde el CAD"),
        A("anim.generateTurntable", "Generar el giro alrededor"),
        A("anim.recordTake", "Grabar o parar la toma de la simulación", "Mayús+R"),

        A("guide.open", "Abrir guía…"),
        A("guide.next", "Paso siguiente", "Ctrl+→"),
        A("guide.previous", "Paso anterior", "Ctrl+←"),
        A("guide.reset", "Reiniciar guía"),
        A("guide.showWhere", "Mostrar dónde va lo del paso"),
        A("guide.validate", "Validar guía…"),

        A("help.userGuide", "Guía de usuario"),
        A("help.shortcuts", "Atajos", "F1"),
        A("help.shortcutSheet", "Hoja de atajos"),
        A("help.tour", "Recorrido inicial"),
        A("help.hints", "Volver a mostrar las pistas"),
        A("help.updates", "Buscar actualizaciones"),
        A("help.reportBug", "Informar de un fallo"),
        A("help.about", "Acerca de Unicomp"),
    ];

    public static ShortcutRegistry CreateRegistry()
    {
        var registry = new ShortcutRegistry();
        registry.RegisterRange(All);
        return registry;
    }

    private static ShortcutAction A(string id, string label, params string[] keys) => Build(id, label, repeats: false, keys);

    private static ShortcutAction Repeating(string id, string label, params string[] keys) => Build(id, label, repeats: true, keys);

    // El grupo es el prefijo del id; en un cuadro de texto solo pasan Archivo, Ver, Simular y Ayuda (diseno.md §2).
    private static ShortcutAction Build(string id, string label, bool repeats, string[] keys)
    {
        string group = id[..id.IndexOf('.', StringComparison.Ordinal)];
        return new ShortcutAction(id, label, group, keys)
        {
            Repeats = repeats,
            Context = group is ShortcutGroups.Sketch or ShortcutGroups.Part or ShortcutGroups.Assembly or ShortcutGroups.Anim or ShortcutGroups.Debug ? group : null,
            WorksInTextInput = group is ShortcutGroups.File or ShortcutGroups.View or ShortcutGroups.Sim or ShortcutGroups.Debug or ShortcutGroups.Help,
        };
    }
}
