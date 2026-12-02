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

    // "Orden No.: 2696-000000001": el número que la EPS paga una sola vez
    private static readonly Regex NumeroOrdenRegex = new(
        @"Orden\s*N[oº°]\.?\s*:?\s*(\d{3,5}\s*-\s*\d{5,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

        return new DatosOrden(
            TipoOrden.OrdenCobro,
            documento,
            sesionesMeses.Success ? int.Parse(sesionesMeses.Groups[1].Value) : null,
            sesionesMeses.Success ? int.Parse(sesionesMeses.Groups[2].Value) : null,
            cie10,
            // La orden de cobro solo trae el código: la descripción sale de la tabla oficial.
            Cie10Descripcion: Cie10.Descripcion(cie10),
            CantidadAutorizada: procedimiento is null ? null : int.Parse(procedimiento.Groups[2].Value),
            NumeroOrden: Primero(NumeroOrdenRegex, textos) is { } numero ? Regex.Replace(numero, @"\s", "") : null,
            FechaOrden: LeerFecha(Primero(FechaExpedicionRegex, textos)),
            ValidaHasta: LeerFecha(ValidaHastaRegex.Match(todo) is { Success: true } v ? v.Groups[1].Value : null),
            TipoCopago: LeerCopago(textos),
            TipoDocumento: documentoMatch?.Groups[1].Value.ToUpperInvariant());
    }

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
        // El portal puede escribir 11.50 o 17.30: se toma el porcentaje vigente más cercano.
        return PorcentajesCopago.MinBy(p => Math.Abs(decimal.Parse(p, CultureInfo.InvariantCulture) - valor));
    }
}
