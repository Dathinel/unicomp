namespace Unicomp.Core.Serialization;

/// <summary>Versión de montaje.json (catalogo.json lleva la suya). JSON solo con generador de fuente. v2: alumno, asignatura, notas, medidas, guía y rieles partidos; todo opcional, así que un v1 carga con los valores por defecto. v3: el esquema lleva un símbolo por canal (unit), cajas compactas (compact) y cables partidos en etiquetas de red (gap); también opcional: un v2 carga igual y el esquema rellena los canales que falten.</summary>
public static class FormatVersion
{
    public const int Current = 3;
}
