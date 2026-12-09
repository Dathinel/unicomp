using System.Text;

namespace Unicomp.App;

/// <summary>Modos sin ventana para agentes (<c>--cli</c> y <c>--mcp</c>, docs\api-agentes.md): no cargan WinUI ni leen los ajustes.</summary>
internal static class AgentMain
{
    public const string SchemaVersion = "1.0";

    public static bool Handles(string[] args) =>
        args.Contains("--cli", StringComparer.OrdinalIgnoreCase) || args.Contains("--mcp", StringComparer.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        // El exe es WinExe: stdout solo existe si viene redirigido; --salida lo cambia por un archivo.
        int output = Array.FindIndex(args, a => a.Equals("--salida", StringComparison.OrdinalIgnoreCase));
        using Stream stream = output >= 0 && output + 1 < args.Length
            ? File.Create(args[output + 1])
            : Console.OpenStandardOutput();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
        int cli = Array.FindIndex(args, a => a.Equals("--cli", StringComparison.OrdinalIgnoreCase));
        string order = cli >= 0 && cli + 1 < args.Length ? args[cli + 1] : "";
        if (order != "schema")
        {
            writer.WriteLine("""{"v":1,"ok":false,"error":{"code":"unknown_order","message":"Orden desconocida."}}""");
            return 2;
        }

        writer.WriteLine("""{"v":1,"ok":true,"result":{"version":"VERSION","orders":[{"name":"schema","since":"1.0"}]}}""".Replace("VERSION", SchemaVersion, StringComparison.Ordinal));
        return 0;
    }
}
