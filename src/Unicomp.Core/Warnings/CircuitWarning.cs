namespace Unicomp.Core.Warnings;

public enum Severity { Info, Warning, Error }

/// <summary>Aviso sobre un error típico de montaje: código, componente, texto de una línea en español y severidad.</summary>
public sealed record CircuitWarning(string Code, string ComponentId, string Message, Severity Severity, string? PinId = null);
