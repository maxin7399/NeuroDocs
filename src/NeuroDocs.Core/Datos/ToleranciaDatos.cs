using System.Text;
using System.Text.RegularExpressions;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>
/// Diferencias pequeñas que no vale la pena preguntar: mayúsculas, tildes, espacios, guiones y puntos
/// («300-1234» es «3001234»), el orden de los teléfonos y una letra distinta en el nombre.
/// </summary>
public static partial class ToleranciaDatos
{
    private static readonly HashSet<string> Particulas = ["de", "del", "la", "las", "los", "y", "e"];

    /// <summary>
    /// «LAURA MARCELA PEREZ DE LA HOZ» → «Laura Marcela Perez de la Hoz»: la primera letra de cada palabra en mayúscula
    /// y el resto en minúscula; «de», «del», «la», «los», «y» en minúscula salvo al principio. Respeta las tildes.
    /// </summary>
    public static string NombrePropio(string nombre)
    {
        var palabras = Espacios().Split(nombre.Trim());
        for (int i = 0; i < palabras.Length; i++)
        {
            string p = palabras[i].ToLower(Cultura);
            palabras[i] = i > 0 && Particulas.Contains(p) ? p : Capitalizar(p);
        }
        return string.Join(' ', palabras);
    }

    private static readonly System.Globalization.CultureInfo Cultura = new("es-CO");

    /// <summary>Mayúscula al inicio y después de guion o apóstrofo («María-josé» → «María-José»).</summary>
    private static string Capitalizar(string palabra)
    {
        var sb = new StringBuilder(palabra.Length);
        bool siguienteMayuscula = true;
        foreach (char c in palabra)
        {
            sb.Append(siguienteMayuscula ? char.ToUpper(c, Cultura) : c);
            siguienteMayuscula = c is '-' or '\'';
        }
        return sb.ToString();
    }

    /// <summary>Solo letras y dígitos, en minúscula y sin tildes: «Calle 10 # 20-30» y «calle 10 #20 - 30» dan lo mismo.</summary>
    public static string Clave(string texto) =>
        new(TextoUtil.Normalizar(texto).Where(char.IsLetterOrDigit).ToArray());

    // ───────────── Teléfonos ─────────────

    /// <summary>
    /// Los números de un texto, solo dígitos: «300 123 4567 / 301-555-6677» → [3001234567, 3015556677].
    /// Quita el 57 del país y separa dos celulares pegados.
    /// </summary>
    public static IReadOnlyList<string> Telefonos(string? texto)
    {
        var numeros = new List<string>();
        if (string.IsNullOrWhiteSpace(texto)) return numeros;
        foreach (Match m in NumeroTelefono().Matches(texto))
        {
            string d = new(m.Value.Where(char.IsAsciiDigit).ToArray());
            if (d.Length == 12 && d.StartsWith("57")) d = d[2..];
            if (d.Length > 10 && d.Length % 10 == 0 && d[0] == '3')
                for (int i = 0; i < d.Length; i += 10) numeros.Add(d.Substring(i, 10));
            else if (d.Length >= 7)
                numeros.Add(d);
        }
        return numeros.Distinct().ToList();
    }

    public enum ComparacionTelefonos { Iguales, NuevoAgregaNumeros, Distintos }

    /// <summary>Iguales si el documento no trae ningún número que no esté guardado (en cualquier orden y formato).</summary>
    public static ComparacionTelefonos CompararTelefonos(string guardado, string nuevo)
    {
        var g = Telefonos(guardado);
        var n = Telefonos(nuevo);
        if (g.Count == 0 || n.Count == 0) return ComparacionTelefonos.Distintos;
        if (n.All(g.Contains)) return ComparacionTelefonos.Iguales;
        if (g.All(n.Contains)) return ComparacionTelefonos.NuevoAgregaNumeros;
        return ComparacionTelefonos.Distintos;
    }

    /// <summary>Lo guardado más los números nuevos del documento, separados por « / ».</summary>
    public static string UnirTelefonos(string guardado, string nuevo)
    {
        var extra = Telefonos(nuevo).Except(Telefonos(guardado)).ToList();
        return extra.Count == 0 ? guardado : guardado.TrimEnd() + " / " + string.Join(" / ", extra);
    }

    // ───────────── Edad y fecha de nacimiento ─────────────

    /// <summary>Los años de una edad escrita de cualquier forma: «48 años», «48A», «48». Null si no trae número.</summary>
    public static int? Anios(string? edad) =>
        edad is not null && PrimerNumero().Match(edad) is { Success: true } m ? int.Parse(m.Value) : null;

    private static readonly string[] NombresMes =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    /// <summary>
    /// La fecha dentro de «Lugar y fecha de nacimiento»: «Barranquilla, 12 de marzo de 1985», «12/03/1985» (día primero)
    /// o «1985-03-12». Null si no hay una fecha válida.
    /// </summary>
    public static DateOnly? FechaNacimiento(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        string t = TextoUtil.Normalizar(texto);
        if (FechaEnLetras().Match(t) is { Success: true } l)
        {
            int mes = Array.FindIndex(NombresMes, m => l.Groups[2].Value.StartsWith(m[..3]) && m.StartsWith(l.Groups[2].Value)) + 1;
            if (mes > 0) return Crear(int.Parse(l.Groups[3].Value), mes, int.Parse(l.Groups[1].Value));
        }
        if (FechaIso().Match(t) is { Success: true } i)
            return Crear(int.Parse(i.Groups[1].Value), int.Parse(i.Groups[2].Value), int.Parse(i.Groups[3].Value));
        if (FechaNumerica().Match(t) is { Success: true } n)
            return Crear(int.Parse(n.Groups[3].Value), int.Parse(n.Groups[2].Value), int.Parse(n.Groups[1].Value));
        return null;

        static DateOnly? Crear(int anio, int mes, int dia) =>
            anio is > 1900 and < 2200 && mes is >= 1 and <= 12 && dia >= 1 && dia <= DateTime.DaysInMonth(anio, mes)
                ? new DateOnly(anio, mes, dia) : null;
    }

    /// <summary>Años cumplidos en <paramref name="dia"/>.</summary>
    public static int EdadEn(DateOnly nacimiento, DateOnly dia) =>
        dia.Year - nacimiento.Year - (dia < nacimiento.AddYears(dia.Year - nacimiento.Year) ? 1 : 0);

    // ───────────── Nombres ─────────────

    /// <summary>
    /// El mismo nombre escrito un poco distinto: una o dos letras cambiadas, o le falta o sobra un nombre o apellido.
    /// Un nombre de otra persona no se parece: sigue preguntándose.
    /// </summary>
    public static bool NombresParecidos(string a, string b)
    {
        var pa = TextoUtil.Normalizar(a).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pb = TextoUtil.Normalizar(b).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (pa.Length == 0 || pb.Length == 0) return false;

        // Le falta un segundo nombre o apellido (al menos dos palabras en común y ninguna distinta en el más corto).
        var (corto, largo) = pa.Length <= pb.Length ? (pa, pb) : (pb, pa);
        if (corto.Length >= 2 && corto.All(largo.Contains)) return true;

        // Misma cantidad de palabras y, en total, pocas letras distintas.
        if (pa.Length != pb.Length) return false;
        int distancia = Distancia(string.Join(' ', pa), string.Join(' ', pb));
        return distancia <= Math.Max(2, Math.Min(pa.Sum(p => p.Length), pb.Sum(p => p.Length)) / 10);
    }

    /// <summary>Distancia de edición (Levenshtein): cuántas letras hay que cambiar, quitar o poner.</summary>
    private static int Distancia(string a, string b)
    {
        var previa = new int[b.Length + 1];
        var actual = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) previa[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            actual[0] = i;
            for (int j = 1; j <= b.Length; j++)
                actual[j] = Math.Min(Math.Min(actual[j - 1] + 1, previa[j] + 1), previa[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previa, actual) = (actual, previa);
        }
        return previa[b.Length];
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacios();

    [GeneratedRegex(@"\d{1,3}")]
    private static partial Regex PrimerNumero();

    // Sobre el texto normalizado (minúsculas, sin tildes): «12 de marzo de 1985», «12 de marzo del 1985», «12 marzo 1985».
    [GeneratedRegex(@"\b(\d{1,2})\s*(?:de\s+)?([a-z]{3,10})\.?\s*(?:de\s+|del\s+)?(\d{4})\b")]
    private static partial Regex FechaEnLetras();

    [GeneratedRegex(@"\b(\d{4})-(\d{1,2})-(\d{1,2})\b")]
    private static partial Regex FechaIso();

    [GeneratedRegex(@"\b(\d{1,2})[/\-\.](\d{1,2})[/\-\.](\d{4})\b")]
    private static partial Regex FechaNumerica();

    // Un número: dígitos con espacios, guiones, puntos o paréntesis en medio («(300) 123-4567», «+57 300 123 4567»).
    [GeneratedRegex(@"\+?\d[\d \-\.\(\)]*\d")]
    private static partial Regex NumeroTelefono();
}
