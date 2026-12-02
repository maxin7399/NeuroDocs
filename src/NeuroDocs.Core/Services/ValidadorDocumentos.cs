using System.Text.RegularExpressions;
using NeuroDocs.Models;

namespace NeuroDocs.Services;

public static class ValidadorDocumentos
{
    public static IReadOnlyList<string> Validar(DatosPaciente paciente, DatosOrden orden)
    {
        var advertencias = new List<string>();

        if (paciente.Campos.TryGetValue(CamposPaciente.Identificacion, out var identificacion)
            && orden.NumeroDocumento is { } documentoOrden)
        {
            // "C.C. 1234567, Ciudad Ejemplo – Atlántico." → "1234567" (tolera puntos: 1.234.567)
            string documentoHistoria = Regex.Replace(
                Regex.Match(identificacion, @"\d[\d.]{4,}").Value, @"\D", "");

            if (documentoHistoria.Length > 0 && documentoHistoria != documentoOrden)
            {
                advertencias.Add(
                    $"El número de documento no coincide: historia clínica {documentoHistoria}, orden {documentoOrden}.");
            }
        }

        if (paciente.Diagnosticos.Count == 0 && orden.Cie10Descripcion is null)
        {
            advertencias.Add(orden.Tipo == TipoOrden.OrdenCobro
                ? $"La historia clínica no trae Impresión Diagnóstica y el código CIE-10 de la orden de cobro ({orden.Cie10Codigo ?? "no encontrado"}) no está en la tabla oficial. El campo Diagnóstico quedará vacío."
                : "No se encontró diagnóstico ni en la historia clínica ni en la orden de servicio.");
        }

        if (orden.TiempoPorDefecto)
            advertencias.Add(MensajeTiempoPorDefecto);
        if (orden.AvisoNumeroOrden is { } avisoNumero)
            advertencias.Add(avisoNumero);
        if (orden.TipoCopago is { } copago && !OrdenCobroParser.CopagoConocido(copago))
            advertencias.Add($"La orden trae un copago de {copago} %, que no está entre los conocidos (11,5, 17,3 y 23 %). " +
                             "No se guardará en la ficha del paciente: revísalo.");
        return advertencias;
    }

    /// <summary>La ventana principal busca esta línea en el aviso para reemplazarla si el usuario cambia el tiempo.</summary>
    public static string MensajeTiempoPorDefecto =>
        $"La orden no indica el tiempo de terapia. Se usó el valor por defecto: " +
        $"{LectorOrden.SesionesPorDefecto} sesiones mensuales por {LectorOrden.MesesPorDefecto} {(LectorOrden.MesesPorDefecto == 1 ? "mes" : "meses")}. " +
        "Si el paciente viene por otro tiempo, cámbialo aquí abajo.";
}