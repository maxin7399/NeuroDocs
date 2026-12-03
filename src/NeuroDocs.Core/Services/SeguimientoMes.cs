using NeuroDocs.Datos;

namespace NeuroDocs.Services;

/// <summary>Una cita para el cálculo del mes.</summary>
/// <param name="Manual">La asistencia la marcó el profesional: «asistió» vale aunque la hora aún no haya pasado.</param>
public sealed record CitaSeguimiento(DateTime Inicio, int Minutos, EstadoCita Estado, long Id = 0, bool Manual = false)
{
    /// <summary>La sesión del plan del primer mes: la cita de 30 minutos.</summary>
    public bool EsPlan => Minutos <= 30;
    /// <summary>Sesiones de 30 min que ocupa (1 h = 2).</summary>
    public int Sesiones => Math.Max(1, (int)Math.Round(Minutos / 30.0));
}

public enum EstadoSesion { Asistio, NoAsistio, Agendada, Cancelada }

/// <summary>Una casilla S1–S5: la fecha de la cita y qué pasó (las canceladas se muestran, pero no cuentan).</summary>
public sealed record CasillaSesion(DateTime Fecha, EstadoSesion Estado, bool EsPlan, long CitaId = 0, bool Manual = false);

/// <param name="Citas">Las citas del mes (las canceladas se ignoran).</param>
/// <param name="Paquete">Sesiones mensuales de la orden (10 por defecto, a veces 8).</param>
/// <param name="Congelado">El profesional congeló la orden este mes: no se cobra; sus citas pasan al siguiente.</param>
/// <param name="Arrastradas">Citas del mes anterior congelado, que se cobran con las de este.</param>
/// <param name="TieneOrden">Si no hay orden de cobro del mes, no se cobra.</param>
/// <param name="PrimerMes">Nulo: es primer mes si hay una cita de 30 minutos (la del plan).</param>
/// <param name="Abandono">El paciente dejó de venir este mes: no se cobra (aunque el calendario muestre citas).</param>
public sealed record EntradaSeguimiento(
    IReadOnlyList<CitaSeguimiento> Citas,
    int Paquete = 10,
    bool Congelado = false,
    IReadOnlyList<CitaSeguimiento>? Arrastradas = null,
    bool TieneOrden = true,
    bool? PrimerMes = null,
    bool Abandono = false);

/// <param name="Casillas">S1, S2… en orden de fecha.</param>
/// <param name="PaqueteDelMes">Sesiones que se pueden cobrar: el paquete, una menos en el primer mes.</param>
/// <param name="Unidades">Sesiones de 30 min que se cobran (cada una vale el valor de la sesión).</param>
/// <param name="UnidadesPorDia">Para la relación de la cuenta de cobro: día del mes → unidades.</param>
/// <param name="UnidadesArrastradas">Las que vienen de las citas del mes congelado anterior.</param>
/// <param name="Cerrado">Todas las citas del mes ya pasaron: el resultado es definitivo.</param>
public sealed record ResultadoSeguimiento(
    IReadOnlyList<CasillaSesion> Casillas,
    int Asistencias, int Inasistencias, int Agendadas,
    bool PrimerMes, int PaqueteDelMes,
    bool SeCobra, int Unidades,
    IReadOnlyDictionary<int, int> UnidadesPorDia, int UnidadesArrastradas,
    bool Cerrado, string Estado, IReadOnlyList<string> Avisos)
{
    public decimal Valor(decimal valorSesion) => Unidades * valorSesion;
}

/// <summary>
/// Reglas de cobro de un paciente en un mes (respuestas del profesional, diciembre de 2026):
/// con 2 o más asistencias se cobra el paquete (las sesiones de las citas del mes, también las de los días en que
/// faltó, hasta el paquete); con 1 sola asistencia no se cobra nada; en el primer mes se cobra una sesión menos
/// (la del plan, la cita de 30 min, vale 1); el mes congelado no se cobra y sus citas se cobran con las del siguiente.
/// </summary>
public static class SeguimientoMes
{
    public static ResultadoSeguimiento Calcular(EntradaSeguimiento entrada, DateTime ahora)
    {
        var citas = entrada.Citas.Where(c => c.Estado != EstadoCita.Cancelada).OrderBy(c => c.Inicio).ToList();
        var arrastradas = (entrada.Arrastradas ?? []).Where(c => c.Estado != EstadoCita.Cancelada).OrderBy(c => c.Inicio).ToList();

        EstadoSesion Estado(CitaSeguimiento c) => c.Estado switch
        {
            EstadoCita.NoAsistio => EstadoSesion.NoAsistio,
            EstadoCita.Cancelada => EstadoSesion.Cancelada,
            _ => c.Manual || c.Inicio < ahora ? EstadoSesion.Asistio : EstadoSesion.Agendada,
        };

        var casillas = entrada.Citas.OrderBy(c => c.Inicio).Select(c => new CasillaSesion(c.Inicio, Estado(c), c.EsPlan, c.Id, c.Manual)).ToList();
        var todas = arrastradas.Concat(citas).ToList();
        int asistencias = todas.Count(c => Estado(c) == EstadoSesion.Asistio);
        int inasistencias = todas.Count(c => Estado(c) == EstadoSesion.NoAsistio);
        int agendadas = todas.Count(c => Estado(c) == EstadoSesion.Agendada);
        bool cerrado = agendadas == 0;

        bool primerMes = entrada.PrimerMes ?? citas.Any(c => c.EsPlan);
        int paquete = Math.Max(0, entrada.Paquete - (primerMes ? 1 : 0));
        var avisos = new List<string>();

        int sesionesAgendadas = citas.Sum(c => c.Sesiones);
        if (sesionesAgendadas > paquete)
            avisos.Add($"Hay {sesionesAgendadas} sesiones agendadas este mes y el paquete es de {paquete}: sobran {sesionesAgendadas - paquete}.");
        if (TresSeguidas(todas, Estado))
            avisos.Add("Tres inasistencias seguidas: según las reglas del programa, el paciente sale.");

        ResultadoSeguimiento Sin(string estado) => new(casillas, asistencias, inasistencias, agendadas, primerMes, paquete,
            false, 0, new Dictionary<int, int>(), 0, cerrado, estado, avisos);

        if (citas.Count == 0 && arrastradas.Count == 0) return Sin("Sin citas este mes.");
        if (entrada.Abandono) return Sin("Abandonó: este mes no se cobra.");
        if (entrada.Congelado) return Sin("Orden congelada: este mes no se cobra; sus citas se cobran con las del mes siguiente.");
        if (!entrada.TieneOrden)
        {
            avisos.Add("No hay orden de cobro de este mes: sin orden no se cobra.");
            return Sin("Sin orden del mes.");
        }

        // Se cobra con 2 asistencias. Mientras el mes no termina, cuentan también las citas agendadas.
        bool seCobra = asistencias >= 2 || (!cerrado && asistencias + agendadas >= 2);
        if (!seCobra)
        {
            if (cerrado && asistencias == 1) avisos.Add("Asistió a una sola cita: no se cobra y el paciente sale del programa.");
            return Sin(cerrado ? $"No se cobra: {asistencias} asistencia(s)." : "En curso.");
        }

        // Reparto de las sesiones en los días: primero la del plan (1), luego las asistidas o agendadas en orden,
        // por último los días en que faltó; nunca más que el paquete.
        int restante = paquete;
        var porDia = new Dictionary<int, int>();
        int deArrastre = 0;
        var orden = todas.Where(c => c.EsPlan && citas.Contains(c))
            .Concat(todas.Where(c => !c.EsPlan && Estado(c) != EstadoSesion.NoAsistio))
            .Concat(todas.Where(c => !c.EsPlan && Estado(c) == EstadoSesion.NoAsistio));
        foreach (var c in orden)
        {
            int u = Math.Min(restante, c.Sesiones);
            if (u <= 0) break;
            restante -= u;
            if (citas.Contains(c)) porDia[c.Inicio.Day] = porDia.GetValueOrDefault(c.Inicio.Day) + u;
            else deArrastre += u;
        }

        int unidades = paquete - restante;
        string estado = (cerrado ? "Se cobra" : "Se cobrará") + $": {unidades} sesión(es)" +
                        (deArrastre > 0 ? $", {deArrastre} del mes congelado anterior" : "") + ".";
        return new ResultadoSeguimiento(casillas, asistencias, inasistencias, agendadas, primerMes, paquete,
            true, unidades, porDia, deArrastre, cerrado, estado, avisos);
    }

    private static bool TresSeguidas(List<CitaSeguimiento> citas, Func<CitaSeguimiento, EstadoSesion> estado)
    {
        int seguidas = 0;
        foreach (var c in citas)
        {
            var e = estado(c);
            if (e == EstadoSesion.Agendada) break;
            seguidas = e == EstadoSesion.NoAsistio ? seguidas + 1 : 0;
            if (seguidas >= 3) return true;
        }
        return false;
    }
}
