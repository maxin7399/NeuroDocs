namespace NeuroDocs.Services;

/// <summary>Una orden con sus meses autorizados, para el ciclo: <paramref name="Mes"/> es el mes al que corresponde.</summary>
public sealed record OrdenCiclo(DateOnly Mes, int Meses);

/// <param name="Ingreso">Primer mes de un ciclo nuevo tras un alta (el primer ingreso lo marca la sesión del plan).</param>
/// <summary>
/// Dónde está un paciente dentro de su tratamiento en un mes: desde cuándo viene, qué mes del ciclo es (sin contar
/// los congelados), cuántos meses autorizó la EPS y si ese mes es de ingreso o de egreso.
/// </summary>
public sealed record EstadoCiclo(
    DateOnly Inicio, DateOnly? Fin, int MesDelCiclo, int? MesesAutorizados, bool Ingreso, bool Egreso, DateOnly? Alta)
{
    /// <summary>«Mes 2 de 3», «Mes 4» (sin meses autorizados conocidos).</summary>
    public string Texto => MesesAutorizados is int n ? $"Mes {MesDelCiclo} de {n}" : $"Mes {MesDelCiclo}";

    public string? MotivoEgreso => !Egreso ? null : Alta is not null ? "Alta" : "Cumplió los meses autorizados";
}

/// <summary>
/// Ciclos de tratamiento calculados desde las citas (sin guardarlos): un ciclo empieza con la primera cita y termina
/// con el alta; si el paciente vuelve después del alta, sus citas nuevas son otro ciclo. Los meses del ciclo son los
/// meses con citas, sin los congelados; al llegar a los autorizados, ese mes es de egreso.
/// </summary>
public static class CicloTratamiento
{
    private sealed record Tramo(List<DateTime> Citas, DateOnly? Alta)
    {
        public DateOnly PrimerMes => Mes(Citas[0]);
    }

    /// <param name="citas">Citas que no se cancelaron (asistidas, agendadas o con inasistencia).</param>
    /// <param name="altas">Fechas de alta del paciente.</param>
    /// <param name="inicioConocido">
    /// Fecha de inicio de la ficha (la del Excel del profesional): si es anterior a la primera cita importada, el
    /// primer ciclo empieza ahí y los meses entre esa fecha y la primera cita cuentan como meses del ciclo.
    /// </param>
    /// <returns>Nulo si en ese mes el paciente no está en ningún ciclo.</returns>
    public static EstadoCiclo? Calcular(DateOnly mes, IEnumerable<DateTime> citas, IEnumerable<DateOnly> congelados,
                                        IEnumerable<DateOnly> altas, IEnumerable<OrdenCiclo> ordenes, DateOnly? inicioConocido = null)
    {
        mes = Primero(mes);
        var tramos = Tramos(citas, altas);
        var tramo = tramos.LastOrDefault(t => t.PrimerMes <= mes && (t.Alta is not { } alta || Primero(alta) >= mes));
        if (tramo is null) return null;
        bool primero = ReferenceEquals(tramo, tramos[0]);

        var mesesCongelados = congelados.Select(Primero).ToHashSet();
        var mesesConCitas = tramo.Citas.Select(Mes).Distinct().Where(m => m <= mes && !mesesCongelados.Contains(m)).ToList();
        int mesDelCiclo = mesesConCitas.Count;
        bool cuentaEsteMes = mesesConCitas.Contains(mes);
        var inicio = DateOnly.FromDateTime(tramo.Citas[0]);

        // Venía de antes de lo importado: se suman los meses previos (sin los congelados).
        if (primero && inicioConocido is { } conocido && Primero(conocido) < tramo.PrimerMes)
        {
            for (var m = Primero(conocido); m < tramo.PrimerMes; m = m.AddMonths(1))
                if (!mesesCongelados.Contains(m)) mesDelCiclo++;
            inicio = conocido;
        }

        var desde = primero ? DateOnly.MinValue : tramo.PrimerMes;
        int? autorizados = ordenes.Where(o => Primero(o.Mes) >= desde && Primero(o.Mes) <= mes && o.Meses > 0)
                                  .OrderBy(o => o.Mes).LastOrDefault()?.Meses;

        bool porAlta = tramo.Alta is { } a && Primero(a) == mes;
        bool porMeses = autorizados is int n && cuentaEsteMes && mesDelCiclo == n;
        bool egreso = porAlta || porMeses;
        DateOnly? fin = porAlta ? tramo.Alta
                      : porMeses ? DateOnly.FromDateTime(tramo.Citas.Where(c => Mes(c) == mes).Max())
                      : null;

        // El ingreso del primer ciclo lo marca la sesión del plan (primer mes del seguimiento); el de un ciclo
        // nuevo tras un alta, su primer mes.
        return new EstadoCiclo(inicio, fin, mesDelCiclo, autorizados,
                               Ingreso: !primero && tramo.PrimerMes == mes, egreso, porAlta ? tramo.Alta : null);
    }

    /// <summary>Observación para la relación administrativa de un mes congelado (o del siguiente, que cobra sus citas).</summary>
    public static string ObservacionCongelado(DateOnly mesCongelado, int citasCongelado, int citasSiguiente)
    {
        string uno = FormatoFecha.NombreMes(mesCongelado.Month).ToLowerInvariant();
        string otro = FormatoFecha.NombreMes(mesCongelado.AddMonths(1).Month).ToLowerInvariant();
        return $"Orden congelada en {uno}: {Citas(citasCongelado)} en {uno} y {citasSiguiente} en {otro}.";
    }

    private static string Citas(int n) => n == 1 ? "1 cita" : $"{n} citas";

    private static List<Tramo> Tramos(IEnumerable<DateTime> citas, IEnumerable<DateOnly> altas)
    {
        var fechas = citas.Order().ToList();
        var cortes = altas.Order().ToList();
        var tramos = new List<Tramo>();
        var actual = new List<DateTime>();
        int i = 0;
        foreach (var f in fechas)
        {
            // Una cita después de un alta empieza otro ciclo.
            while (i < cortes.Count && DateOnly.FromDateTime(f) > cortes[i])
            {
                if (actual.Count > 0) tramos.Add(new Tramo(actual, cortes[i]));
                actual = [];
                i++;
            }
            actual.Add(f);
        }
        if (actual.Count > 0) tramos.Add(new Tramo(actual, i < cortes.Count ? cortes[i] : null));
        return tramos;
    }

    private static DateOnly Mes(DateTime fecha) => new(fecha.Year, fecha.Month, 1);
    private static DateOnly Primero(DateOnly fecha) => new(fecha.Year, fecha.Month, 1);
}
