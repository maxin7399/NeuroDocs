namespace NeuroDocs.Services;

/// <summary>
/// A qué mes corresponde una orden de cobro. Las órdenes se piden el día 20 para el mes siguiente,
/// así que una expedida desde el 20 se propone para el mes siguiente y una anterior para el mismo mes.
/// Es solo una propuesta: el profesional la cambia si no corresponde (p. ej. la primera orden de un ciclo,
/// que puede expedirse meses antes de empezar). Pendiente de confirmar la regla con el profesional.
/// </summary>
public static class MesDeOrden
{
    public const int DiaDeSolicitud = 20;

    /// <summary>Primer día del mes propuesto.</summary>
    public static DateOnly Proponer(DateOnly fechaExpedicion)
    {
        var mes = new DateOnly(fechaExpedicion.Year, fechaExpedicion.Month, 1);
        return fechaExpedicion.Day >= DiaDeSolicitud ? mes.AddMonths(1) : mes;
    }

    /// <summary>"2026-12": como se guarda el mes en la base.</summary>
    public static string Clave(DateOnly mes) => $"{mes.Year:0000}-{mes.Month:00}";

    /// <summary>De «AAAA-MM» al primer día del mes.</summary>
    public static DateOnly DesdeClave(string clave) =>
        DateOnly.ParseExact(clave + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
