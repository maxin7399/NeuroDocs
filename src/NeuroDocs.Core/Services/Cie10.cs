using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>
/// Diccionario CIE-10 oficial de MinSalud (SISPRO, «Tabla de referencia CIE10», actualizada el 22/10/2026),
/// incrustado como <c>Datos/cie10-sispro.tsv</c>. Los códigos se guardan sin punto y en mayúsculas: F067.
/// </summary>
public static class Cie10
{
    /// <summary>Versión de la tabla incrustada (AAAAMMDD de la actualización en SISPRO).</summary>
    public const int VersionTabla = 20261022;

    private static readonly Lazy<IReadOnlyDictionary<string, string>> _tabla = new(Cargar);

    private static readonly Regex CodigoValido = new(@"^[A-Z]\d{2}[0-9X]?$", RegexOptions.Compiled);

    /// <summary>Código → descripción (en mayúsculas, como la publica SISPRO).</summary>
    public static IReadOnlyDictionary<string, string> Todos => _tabla.Value;

    /// <summary>"f06.7 " → "F067". Devuelve null si no tiene forma de código CIE-10.</summary>
    public static string? Normalizar(string? codigo)
    {
        if (string.IsNullOrWhiteSpace(codigo)) return null;
        string c = new string(codigo.Where(ch => !char.IsWhiteSpace(ch) && ch is not ('.' or '-')).ToArray())
            .ToUpperInvariant();
        return CodigoValido.IsMatch(c) ? c : null;
    }

    /// <summary>
    /// Descripción oficial del código, o null si no existe. Acepta la categoría de tres caracteres
    /// cuando SISPRO la registra con X ("Y95" → "Y95X").
    /// </summary>
    public static string? Descripcion(string? codigo)
    {
        string? c = Normalizar(codigo);
        if (c is null) return null;
        if (Todos.TryGetValue(c, out var descripcion)) return descripcion;
        return c.Length == 3 && Todos.TryGetValue(c + "X", out descripcion) ? descripcion : null;
    }

    /// <summary>Códigos cuyo código empieza por el texto o cuya descripción lo contiene (sin importar tildes).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Buscar(string texto, int maximo = 50)
    {
        if (string.IsNullOrWhiteSpace(texto)) return [];
        string codigo = Normalizar(texto) ?? texto.Trim().ToUpperInvariant().Replace(".", "");
        string palabras = TextoUtil.Normalizar(texto);

        return Todos
            .Where(par => par.Key.StartsWith(codigo, StringComparison.Ordinal)
                          || TextoUtil.Normalizar(par.Value).Contains(palabras, StringComparison.Ordinal))
            .OrderBy(par => par.Key.StartsWith(codigo, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(par => par.Key, StringComparer.Ordinal)
            .Take(maximo)
            .ToList();
    }

    private static IReadOnlyDictionary<string, string> Cargar()
    {
        using var flujo = typeof(Cie10).Assembly.GetManifestResourceStream("Cie10.tsv")
            ?? throw new InvalidOperationException("Falta el recurso Cie10.tsv en NeuroDocs.Core.");
        using var lector = new StreamReader(flujo);

        var tabla = new Dictionary<string, string>(StringComparer.Ordinal);
        lector.ReadLine(); // encabezado
        while (lector.ReadLine() is { } linea)
        {
            int tab = linea.IndexOf('\t');
            if (tab > 0) tabla[linea[..tab]] = linea[(tab + 1)..].Trim();
        }
        return tabla;
    }
}
