using System.Globalization;
using System.Text.RegularExpressions;
using NeuroDocs.Models;

namespace NeuroDocs.Services;

/// <summary>Orden de cobro de la EPS (SURA).</summary>
public sealed class OrdenCobroParser
{
    // "944301: 10 SESIONES X MES X 3 MESES - RENOVAR EN JULIO 2026..." (en Observaciones; no siempre está)
    private static readonly Regex SesionesMesesRegex = new(
        @"(\d+)\s*sesiones\s*x\s*mes\s*x\s*(\d+)\s*mes",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "CC 1234569 NOMBRE APELLIDO ..." (también TI, CE, RC, PA)
    private static readonly Regex DocumentoRegex = new(
        @"^(CC|TI|CE|RC|PA)\s+(\d{5,})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "944301 944301 944301 TERAPIA DE REHABILITACION COGNITIVA (SESION) F067 10"
    //  → código diagnóstico y cantidad autorizada (las dos últimas columnas)
    private static readonly Regex ProcedimientoRegex = new(
        @"^\d{6}\s+\d{6}\s+\d{6}\s+.+\s([A-Z]\d{2,3}[A-Z0-9]*)\s+(\d+)$",
        RegexOptions.Compiled);

    // "Orden No.: 2696-000000001": el número que la EPS paga una sola vez.
    // El prefijo no siempre tiene 4 dígitos: en el Excel del profesional hay 54-187418602 y 141388-13992302.
    private static readonly Regex NumeroOrdenRegex = new(
        @"Orden\s*N[oº°]\.?\s*:?\s*(\d{1,6}\s*-\s*\d{5,10})(?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Formas vistas: prefijo de 1 a 6 dígitos, guion, 6 a 10 dígitos (2696-443667602, 141388-13992302).</summary>
    public static readonly Regex FormatoNumeroOrden = new(@"^\d{1,6}-\d{6,10}$", RegexOptions.Compiled);

    // Texto bajo el código de barras, campo (91) de ancho fijo: prefijo en 6 dígitos + número en 10 + 5 dígitos.
    // "(91)002698038331330200008" = 002698 + 0383313302 + 00008 → 2698-383313302 (comprobado en dos órdenes reales).
    // A veces el portal imprime el nombre del paciente encima del número; el código de barras no se tapa.
    private static readonly Regex NumeroCodigoBarrasRegex = new(
        @"\(91\)(\d{6})(\d{10})\d{5}(?!\d)", RegexOptions.Compiled);

    public const string MensajeNumeroIlegible =
        "No se pudo leer el número de la orden de cobro. Escríbelo tal como aparece en la página de SURA: " +
        "es lo que permite detectar una orden repetida.";

    // "Fecha de Expedición: 2026/05/09   Hora: 09:39:14" (también se ha visto "26/11/23", AA/MM/DD)
    private static readonly Regex FechaExpedicionRegex = new(
        @"Fecha\s+de\s+(?:Expedici[oó]n|Emisi[oó]n)\s*:?\s*(\d{2,4}/\d{1,2}/\d{1,2})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "ESTE DOCUMENTO ES VÁLIDO HASTA 2027/01/04."
    private static readonly Regex ValidaHastaRegex = new(
        @"V[AÁ]LIDO\s+HASTA\s+(\d{2,4}/\d{1,2}/\d{1,2})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "Tipo de Cobro: EXENTO" / "Porcentaje de Copago: 11,5 %"
    private static readonly Regex TipoCobroRegex = new(
        @"Tipo\s+de\s+Cobro\s*:\s*([A-ZÁÉÍÓÚÑ]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PorcentajeCopagoRegex = new(
        @"Porcentaje\s+de\s+Copago\s*:\s*(\d{1,2}(?:[.,]\d+)?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Porcentajes de copago vigentes (ver la tabla del Excel de seguimiento).</summary>
    private static readonly string[] PorcentajesCopago = ["11.5", "17.3", "23"];

    /// <summary>EXENTO o uno de los porcentajes vigentes (los únicos que acepta la ficha del paciente).</summary>
    public static bool CopagoConocido(string copago) => copago == "EXENTO" || PorcentajesCopago.Contains(copago);

    public DatosOrden Parse(IReadOnlyList<PdfLine> lines)
    {
        var textos = lines.Select(l => l.Text.Trim()).ToList();
        string todo = string.Join(" ", textos);

        var documentoMatch = textos
            .Select(t => DocumentoRegex.Match(t))
            .FirstOrDefault(m => m.Success);
        string? documento = documentoMatch?.Groups[2].Value;

        var procedimiento = textos
            .Select(t => ProcedimientoRegex.Match(t))
            .FirstOrDefault(m => m.Success);

        var sesionesMeses = SesionesMesesRegex.Match(todo);
        string? cie10 = procedimiento?.Groups[1].Value;
        var (numeroOrden, avisoNumero) = LeerNumeroOrden(textos);

        return new DatosOrden(
            TipoOrden.OrdenCobro,
            documento,
            sesionesMeses.Success ? int.Parse(sesionesMeses.Groups[1].Value) : null,
            sesionesMeses.Success ? int.Parse(sesionesMeses.Groups[2].Value) : null,
            cie10,
            // La orden de cobro solo trae el código: la descripción sale de la tabla oficial.
            Cie10Descripcion: Cie10.Descripcion(cie10),
            CantidadAutorizada: procedimiento is null ? null : int.Parse(procedimiento.Groups[2].Value),
            NumeroOrden: numeroOrden,
            FechaOrden: LeerFecha(Primero(FechaExpedicionRegex, textos)),
            ValidaHasta: LeerFecha(ValidaHastaRegex.Match(todo) is { Success: true } v ? v.Groups[1].Value : null),
            TipoCopago: LeerCopago(textos),
            TipoDocumento: documentoMatch?.Groups[1].Value.ToUpperInvariant(),
            AvisoNumeroOrden: avisoNumero);
    }

    /// <summary>
    /// El número impreso junto a «Orden No.» y, de respaldo, el del texto del código de barras.
    /// Si no hay ninguno con forma de número de orden (ver <see cref="FormatoNumeroOrden"/>), o los dos no coinciden, devuelve un aviso para revisarlo a mano.
    /// </summary>
    internal static (string? Numero, string? Aviso) LeerNumeroOrden(IReadOnlyList<string> textos)
    {
        string? impreso = Primero(NumeroOrdenRegex, textos) is { } n ? Regex.Replace(n, @"\s", "") : null;
        if (impreso is not null && !FormatoNumeroOrden.IsMatch(impreso)) impreso = null;

        string? barras = textos.Select(t => NumeroCodigoBarrasRegex.Match(Regex.Replace(t, @"\s", "")))
            .FirstOrDefault(m => m.Success) is { } b ? $"{SinCeros(b.Groups[1].Value)}-{SinCeros(b.Groups[2].Value)}" : null;

        return (impreso, barras) switch
        {
            (null, null) => (null, MensajeNumeroIlegible),
            (null, _) => (barras, null), // el número impreso quedó tapado: el código de barras basta
            (_, null) => (impreso, null), // órdenes sin código de barras legible: como hasta ahora
            _ when impreso == barras => (impreso, null),
            _ => (barras, $"El número de la orden no coincide con el del código de barras ({impreso} y {barras}). " +
                          "Revísalo en la página de SURA."),
        };
    }

    private static string SinCeros(string digitos) => digitos.TrimStart('0') is { Length: > 0 } s ? s : "0";

    private static string? Primero(Regex regex, IEnumerable<string> textos) =>
        textos.Select(t => regex.Match(t)).FirstOrDefault(m => m.Success)?.Groups[1].Value;

    /// <summary>"2026/05/09" (AAAA/MM/DD) o "26/11/23" (AA/MM/DD, como imprime el portal en algunas órdenes).</summary>
    internal static DateOnly? LeerFecha(string? texto)
    {
        if (texto is null) return null;
        var partes = texto.Split('/');
        if (partes.Length != 3) return null;
        int anio = int.Parse(partes[0], CultureInfo.InvariantCulture);
        if (partes[0].Length == 2) anio += 2000;
        else if (partes[0].Length != 4) return null;

        return DateOnly.TryParseExact($"{anio:0000}-{int.Parse(partes[1]):00}-{int.Parse(partes[2]):00}",
                                      "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha)
            ? fecha : null;
    }

    private static string? LeerCopago(IReadOnlyList<string> textos)
    {
        string? tipo = Primero(TipoCobroRegex, textos);
        if (tipo is not null && tipo.StartsWith("EXENT", StringComparison.OrdinalIgnoreCase))
            return "EXENTO";

        string? porcentaje = Primero(PorcentajeCopagoRegex, textos);
        if (porcentaje is null) return null;
        decimal valor = decimal.Parse(porcentaje.Replace(',', '.'), CultureInfo.InvariantCulture);
        if (valor == 0) return "EXENTO";
        // El portal puede escribir 11.50 o 17.30: se toma el porcentaje vigente si está cerca;
        // uno nuevo de la EPS se guarda tal cual, sin forzarlo a la tabla.
        string cercano = PorcentajesCopago.MinBy(p => Math.Abs(decimal.Parse(p, CultureInfo.InvariantCulture) - valor))!;
        return Math.Abs(decimal.Parse(cercano, CultureInfo.InvariantCulture) - valor) <= 0.3m
            ? cercano
            : valor.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
