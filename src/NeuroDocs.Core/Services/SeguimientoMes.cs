using NeuroDocs.Datos;

namespace NeuroDocs.Services;

/// <summary>De dónde salió la asistencia marcada de una cita.</summary>
public enum OrigenAsistencia { App, Excel }

/// <summary>Una cita para el cálculo del mes.</summary>
/// <param name="Calendario">Lo que dice el calendario: solo cuenta su «cancelada» (la cita no existe); su «no asistió»
/// es una pista, no marca la asistencia.</param>
/// <param name="Marcada">La asistencia marcada en la app o traída del Excel; nula si nadie la marcó.</param>
/// <param name="PorRevisar">Dos fuentes no coinciden (Excel, calendario, app) y falta decidir.</param>
public sealed record CitaSeguimiento(DateTime Inicio, int Minutos, EstadoCita Calendario = EstadoCita.Normal, long Id = 0,
                                     EstadoCita? Marcada = null, OrigenAsistencia? Origen = null, bool PorRevisar = false)
{
    /// <summary>La sesión del plan del primer mes: la cita de 30 minutos.</summary>
    public bool EsPlan => Minutos <= 30;
    /// <summary>Sesiones de 30 min que ocupa (1 h = 2).</summary>
    public int Sesiones => Math.Max(1, (int)Math.Round(Minutos / 30.0));
}

/// <summary>SinMarcar: la cita ya pasó y nadie marcó la asistencia (ni la app ni el Excel).</summary>
public enum EstadoSesion { Asistio, NoAsistio, Agendada, Cancelada, SinMarcar }

/// <summary>Una casilla S1–S5: la fecha de la cita y qué pasó (las canceladas se muestran, pero no cuentan).</summary>
public sealed record CasillaSesion(DateTime Fecha, EstadoSesion Estado, bool EsPlan, long CitaId = 0,
                                   OrigenAsistencia? Origen = null, bool PorRevisar = false, EstadoCita Calendario = EstadoCita.Normal);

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
    bool Cerrado, string Estado, IReadOnlyList<string> Avisos, int SinMarcar = 0, int PorRevisar = 0)
{
    public decimal Valor(decimal valorSesion) => Unidades * valorSesion;
}

/// <summary>
/// Reglas de cobro de un paciente en un mes (respuestas del profesional, diciembre de 2026):
/// con 2 o más asistencias se cobra el paquete (las sesiones de las citas del mes, también las de los días en que
/// faltó, hasta el paquete); con 1 sola asistencia no se cobra nada; en el primer mes se cobra una sesión menos
/// (la del plan, la cita de 30 min, vale 1); el mes congelado no se cobra y sus citas se cobran con las del siguiente.
/// La asistencia es la marcada en la app o en el Excel; una cita pasada sin marcar queda pendiente, como una agendada.
/// </summary>
public static class SeguimientoMes
{
    public static ResultadoSeguimiento Calcular(EntradaSeguimiento entrada, DateTime ahora)
    {
        EstadoSesion Estado(CitaSeguimiento c) => EstadoDe(c, ahora);

        var citas = entrada.Citas.Where(c => Estado(c) != EstadoSesion.Cancelada).OrderBy(c => c.Inicio).ToList();
        var arrastradas = (entrada.Arrastradas ?? []).Where(c => Estado(c) != EstadoSesion.Cancelada).OrderBy(c => c.Inicio).ToList();

        var casillas = entrada.Citas.OrderBy(c => c.Inicio)
            .Select(c => new CasillaSesion(c.Inicio, Estado(c), c.EsPlan, c.Id, c.Marcada is null ? null : c.Origen, c.PorRevisar, c.Calendario))
            .ToList();
        var todas = arrastradas.Concat(citas).ToList();
        int asistencias = todas.Count(c => Estado(c) == EstadoSesion.Asistio);
        int inasistencias = todas.Count(c => Estado(c) == EstadoSesion.NoAsistio);
        int sinMarcar = todas.Count(c => Estado(c) == EstadoSesion.SinMarcar);
        // Pendientes: las que vienen y las que ya pasaron sin marcar (pueden ser asistencias o no).
        int agendadas = todas.Count(c => Estado(c) == EstadoSesion.Agendada) + sinMarcar;
        int porRevisar = entrada.Citas.Count(c => c.PorRevisar);
        bool cerrado = agendadas == 0;

        bool primerMes = entrada.PrimerMes ?? citas.Any(c => c.EsPlan);
        int paquete = Math.Max(0, entrada.Paquete - (primerMes ? 1 : 0));
        var avisos = new List<string>();
        if (sinMarcar > 0)
            avisos.Add(sinMarcar == 1 ? "Una cita ya pasó y no tiene la asistencia marcada: márcala aquí o importa el Excel."
                                      : $"{sinMarcar} citas ya pasaron y no tienen la asistencia marcada: márcalas aquí o importa el Excel.");
        if (porRevisar > 0)
            avisos.Add(porRevisar == 1 ? "Una asistencia por revisar: el Excel, el calendario o la app no coinciden."
                                       : $"{porRevisar} asistencias por revisar: el Excel, el calendario o la app no coinciden.");

        int sesionesAgendadas = citas.Sum(c => c.Sesiones);
        if (sesionesAgendadas > paquete)
            avisos.Add($"Hay {sesionesAgendadas} sesiones agendadas este mes y el paquete es de {paquete}: sobran {sesionesAgendadas - paquete}.");
        if (TresSeguidas(todas, Estado))
            avisos.Add("Tres inasistencias seguidas: según las reglas del programa, el paciente sale.");

        ResultadoSeguimiento Sin(string estado) => new(casillas, asistencias, inasistencias, agendadas, primerMes, paquete,
            false, 0, new Dictionary<int, int>(), 0, cerrado, estado, avisos, sinMarcar, porRevisar);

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
            true, unidades, porDia, deArrastre, cerrado, estado, avisos, sinMarcar, porRevisar);
    }

    /// <summary>
    /// Lo marcado manda; sin marca, una cita cancelada en el calendario no cuenta, una que viene está agendada y una que
    /// ya pasó queda sin marcar. El «no asistió» del calendario no marca nada.
    /// </summary>
    public static EstadoSesion EstadoDe(CitaSeguimiento c, DateTime ahora) => c.Marcada switch
    {
        EstadoCita.Normal => EstadoSesion.Asistio,
        EstadoCita.NoAsistio => EstadoSesion.NoAsistio,
        EstadoCita.Cancelada => EstadoSesion.Cancelada,
        _ when c.Calendario == EstadoCita.Cancelada => EstadoSesion.Cancelada,
        _ => c.Inicio < ahora ? EstadoSesion.SinMarcar : EstadoSesion.Agendada,
    };

    private static bool TresSeguidas(List<CitaSeguimiento> citas, Func<CitaSeguimiento, EstadoSesion> estado)
    {
        int seguidas = 0;
        foreach (var c in citas)
        {
            var e = estado(c);
            if (e is EstadoSesion.Agendada or EstadoSesion.SinMarcar) break;
            seguidas = e == EstadoSesion.NoAsistio ? seguidas + 1 : 0;
            if (seguidas >= 3) return true;
        }
        return false;
    }
}
