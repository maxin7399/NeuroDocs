using System.Text.RegularExpressions;

namespace NeuroDocs.Datos;

/// <summary>Un cambio de esquema numerado: <c>Migraciones/001_inicial.sql</c> → versión 1.</summary>
public sealed record Migracion(int Version, string Nombre, string Sql)
{
    private static readonly Regex PatronNombre = new(@"Migraciones\.(\d{3})_(\w+)\.sql$", RegexOptions.Compiled);

    /// <summary>Las migraciones incrustadas en Core, en orden. Los números deben ser consecutivos desde 1.</summary>
    public static IReadOnlyList<Migracion> Incrustadas { get; } = CargarIncrustadas();

    private static List<Migracion> CargarIncrustadas()
    {
        var ensamblado = typeof(Migracion).Assembly;
        var lista = new List<Migracion>();
        foreach (string recurso in ensamblado.GetManifestResourceNames())
        {
            var m = PatronNombre.Match(recurso);
            if (!m.Success) continue;

            using var flujo = ensamblado.GetManifestResourceStream(recurso)!;
            using var lector = new StreamReader(flujo);
            lista.Add(new Migracion(int.Parse(m.Groups[1].Value), m.Groups[2].Value, lector.ReadToEnd()));
        }

        lista.Sort((a, b) => a.Version.CompareTo(b.Version));
        for (int i = 0; i < lista.Count; i++)
        {
            if (lista[i].Version != i + 1)
                throw new InvalidOperationException(
                    $"Las migraciones deben ser consecutivas: falta la {i + 1:000} o está repetida la {lista[i].Version:000}.");
        }
        return lista;
    }
}
