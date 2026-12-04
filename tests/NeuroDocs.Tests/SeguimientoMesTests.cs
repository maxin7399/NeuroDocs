using ClosedXML.Excel;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Reglas de cobro de un paciente en un mes.</summary>
public class SeguimientoMesTests
{
    private static readonly DateTime FinDeMes = new(2026, 12, 1);

    /// <summary>Una cita con la asistencia marcada (como si viniera del Excel): las reglas de cobro parten de ahí.</summary>
    private static CitaSeguimiento C(int dia, EstadoCita estado = EstadoCita.Normal, int minutos = 60, int mes = 11) =>
        new(new DateTime(2026, mes, dia, 9, 0, 0), minutos, Marcada: estado, Origen: OrigenAsistencia.Excel);

    /// <summary>Una cita sin marcar: solo lo que dice el calendario.</summary>
    private static CitaSeguimiento SinMarca(int dia, EstadoCita calendario = EstadoCita.Normal) =>
        new(new DateTime(2026, 11, dia, 9, 0, 0), 60, calendario);

    [Fact]
    public void AsistioMarcadoAMano_CuentaAunqueLaHoraNoHayaPasado()
    {
        var mitad = new DateTime(2026, 11, 15);
        var hoy = new CitaSeguimiento(new DateTime(2026, 11, 15, 16, 0, 0), 60, Id: 7, Marcada: EstadoCita.Normal, Origen: OrigenAsistencia.App);
        var r = SeguimientoMes.Calcular(new([C(3), hoy, SinMarca(22)]), mitad);

        Assert.Equal([EstadoSesion.Asistio, EstadoSesion.Asistio, EstadoSesion.Agendada], r.Casillas.Select(c => c.Estado));
        Assert.Equal(7, r.Casillas[1].CitaId);
        Assert.Equal(OrigenAsistencia.App, r.Casillas[1].Origen);
    }

    [Fact]
    public void CitaPasadaSinMarcar_NoCuentaComoAsistida_YElMesNoSeCierra()
    {
        // Antes: pasada la hora, contaba como asistida (el caso de la primera cita de una paciente nueva).
        var r = SeguimientoMes.Calcular(new([SinMarca(3), SinMarca(10)]), FinDeMes);

        Assert.Equal([EstadoSesion.SinMarcar, EstadoSesion.SinMarcar], r.Casillas.Select(c => c.Estado));
        Assert.Equal(0, r.Asistencias);
        Assert.Equal(2, r.SinMarcar);
        Assert.False(r.Cerrado);
        Assert.Contains(r.Avisos, a => a.Contains("sin marcar") || a.Contains("no tienen la asistencia marcada"));
    }

    [Fact]
    public void ElNoAsistioDelCalendario_NoMarca_PeroSuCanceladaSiNoCuenta()
    {
        var r = SeguimientoMes.Calcular(new([SinMarca(3, EstadoCita.NoAsistio), SinMarca(10, EstadoCita.Cancelada)]), FinDeMes);

        Assert.Equal([EstadoSesion.SinMarcar, EstadoSesion.Cancelada], r.Casillas.Select(c => c.Estado));
        Assert.Equal(0, r.Inasistencias);
    }

    [Fact]
    public void Cancelada_SeMuestraPeroNoCuenta()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10, EstadoCita.Cancelada), C(17)]), FinDeMes);

        Assert.Equal(3, r.Casillas.Count);
        Assert.Equal(EstadoSesion.Cancelada, r.Casillas[1].Estado);
        Assert.Equal(2, r.Asistencias);
        Assert.Equal(new Dictionary<int, int> { [3] = 2, [17] = 2 }, r.UnidadesPorDia);
    }

    [Fact]
    public void CincoCitas_SeCobraElPaquete()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10), C(17), C(24), C(28)]), FinDeMes);

        Assert.True(r.SeCobra);
        Assert.Equal(10, r.Unidades);
        Assert.Equal(139020m, r.Valor(13902));
        Assert.Equal(new Dictionary<int, int> { [3] = 2, [10] = 2, [17] = 2, [24] = 2, [28] = 2 }, r.UnidadesPorDia);
        Assert.True(r.Cerrado);
        Assert.Empty(r.Avisos);
    }

    [Fact]
    public void PrimerMes_LaCitaDe30MinVale1_YSeCobra9()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10), C(17), C(24), C(28, minutos: 30)]), FinDeMes);

        Assert.True(r.PrimerMes);
        Assert.Equal(9, r.Unidades);
        Assert.Equal(125118m, r.Valor(13902));
        Assert.Equal(1, r.UnidadesPorDia[28]);
    }

    [Fact]
    public void PaqueteDe8_PrimerMes_Se_Cobran7_YLaDelPlanNoSePierde()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10), C(17), C(24), C(28, minutos: 30)], Paquete: 8), FinDeMes);

        Assert.Equal(7, r.Unidades);
        Assert.Equal(1, r.UnidadesPorDia[28]);
        Assert.Contains(r.Avisos, a => a.Contains("sobran"));
    }

    [Fact]
    public void LasInasistenciasTambienSeCobran_SiHayDosAsistencias()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10, EstadoCita.NoAsistio), C(17), C(24, EstadoCita.NoAsistio), C(28)]), FinDeMes);

        Assert.True(r.SeCobra);
        Assert.Equal(10, r.Unidades);
        Assert.Equal(2, r.UnidadesPorDia[10]); // el día en que faltó también va en la relación
        Assert.Equal(3, r.Asistencias);
        Assert.Equal(2, r.Inasistencias);
    }

    [Fact]
    public void UnaSolaAsistencia_NoSeCobra()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10, EstadoCita.NoAsistio), C(17, EstadoCita.NoAsistio)]), FinDeMes);

        Assert.False(r.SeCobra);
        Assert.Equal(0, r.Unidades);
        Assert.Contains(r.Avisos, a => a.Contains("una sola cita"));
    }

    [Fact]
    public void TresInasistenciasSeguidas_Avisa()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(5), C(10, EstadoCita.NoAsistio), C(17, EstadoCita.NoAsistio), C(24, EstadoCita.NoAsistio)]), FinDeMes);

        Assert.Contains(r.Avisos, a => a.Contains("Tres inasistencias"));
    }

    [Fact]
    public void CuatroCitas_SeCobranSusSesiones_NoMas()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10), C(17), C(24)]), FinDeMes);

        Assert.Equal(8, r.Unidades);
    }

    [Fact]
    public void Cancelada_NoCuenta()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10, EstadoCita.Cancelada), C(17)]), FinDeMes);

        Assert.Equal(2, r.Casillas.Count(c => c.Estado != EstadoSesion.Cancelada)); // se muestra, pero no cuenta
        Assert.Equal(4, r.Unidades);
    }

    [Fact]
    public void MesEnCurso_LasAgendadasCuentanParaProyectar()
    {
        var hoy = new DateTime(2026, 11, 12);
        var r = SeguimientoMes.Calcular(new([C(3), C(10), SinMarca(17), SinMarca(24), SinMarca(28)]), hoy);

        Assert.False(r.Cerrado);
        Assert.True(r.SeCobra);
        Assert.Equal(10, r.Unidades);
        Assert.Equal([EstadoSesion.Asistio, EstadoSesion.Asistio, EstadoSesion.Agendada, EstadoSesion.Agendada, EstadoSesion.Agendada],
                     r.Casillas.Select(c => c.Estado));
        Assert.StartsWith("Se cobrará", r.Estado);
    }

    [Fact]
    public void Congelado_NoSeCobra_YElSiguienteCobraLasCinco()
    {
        // Caso real: 2 citas en noviembre (congelado) y 3 en diciembre.
        var noviembre = new[] { C(3), C(10) };
        var diciembre = new[] { C(1, mes: 12), C(8, mes: 12), C(15, mes: 12) };

        var nov = SeguimientoMes.Calcular(new(noviembre, Congelado: true), FinDeMes);
        var dic = SeguimientoMes.Calcular(new(diciembre, Arrastradas: noviembre), new DateTime(2027, 1, 1));

        Assert.False(nov.SeCobra);
        Assert.Equal(10, dic.Unidades);
        Assert.Equal(4, dic.UnidadesArrastradas);
        Assert.Equal(6, dic.UnidadesPorDia.Values.Sum());
    }

    [Fact]
    public void Abandono_NoSeCobra_AunqueAsistiera()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10), C(17), C(24)], Abandono: true), FinDeMes);

        Assert.False(r.SeCobra);
        Assert.StartsWith("Abandonó", r.Estado);
    }

    [Fact]
    public void SinOrden_NoSeCobra()
    {
        var r = SeguimientoMes.Calcular(new([C(3), C(10), C(17)], TieneOrden: false), FinDeMes);

        Assert.False(r.SeCobra);
        Assert.Contains(r.Avisos, a => a.Contains("orden"));
    }

    // ───────────── Noviembre real: calendario contra la relación de la cuenta de cobro ─────────────

    private const string Relacion = "../base de seguimiento/3. RELACION CUENTA DE COBRO DE NOVIEMBRE 2026 - YILMAR DE JESUS ALFARO DE MOYA.xlsx";

    /// <summary>
    /// Criterio de aceptación del paso 4 (solo totales; sin nombres en el repositorio). Cada paciente de la relación
    /// se calcula desde el calendario y debe dar las mismas sesiones. El paquete de 8 sesiones sale de la orden de
    /// cada paciente, que este test no tiene: se toma de la relación (7 u 8 sesiones = paquete de 8).
    /// Tres pacientes con citas en noviembre no están en la relación: dos abandonaron y una congeló el mes (respuesta del profesional).
    /// </summary>
    [FactConMuestra(Relacion)]
    public void Noviembre_448Sesiones_6228096()
    {
        if (!File.Exists(Muestras.Ruta(LectorCalendarioTests.CalendarioReal))) return;
        var calendario = LectorCalendario.Leer(Muestras.Ruta(LectorCalendarioTests.CalendarioReal));
        var porPaciente = calendario.Citas
            .Where(c => c.Inicio.Year == 2026 && c.Inicio.Month == 11)
            .GroupBy(c => c.Paciente.Documento)
            .ToList();

        using var libro = new XLWorkbook(Muestras.Ruta(Relacion));
        var hoja = libro.Worksheet(1);
        int total = 0, totalRelacion = 0, mismosDias = 0, filas = 0;
        foreach (var fila in hoja.RowsUsed().Where(f => f.Cell(1).TryGetValue(out int _) && !f.Cell(2).IsEmpty()))
        {
            string nombre = TextoUtil.Normalizar(fila.Cell(2).GetString());
            var dias = Enumerable.Range(1, 31)
                .Select(d => (Dia: d, Celda: fila.Cell(3 + d)))
                .Where(x => x.Celda.TryGetValue(out int u) && u > 0)
                .ToDictionary(x => x.Dia, x => x.Celda.GetValue<int>());
            int sesiones = dias.Values.Sum();

            var citas = porPaciente.SingleOrDefault(g => TextoUtil.Normalizar(g.First().Paciente.Nombre).Contains(nombre[..Math.Min(15, nombre.Length)]));
            Assert.True(citas is not null, $"Fila {filas + 1} de la relación sin citas en el calendario");

            var r = SeguimientoMes.Calcular(
                new(citas.Select(c => new CitaSeguimiento(c.Inicio, c.Minutos, c.Marca == MarcaCita.NoAsistio ? EstadoCita.NoAsistio : EstadoCita.Normal)).ToList(),
                    Paquete: sesiones <= 8 ? 8 : 10),
                FinDeMes);

            Assert.True(sesiones == r.Unidades, $"Fila {filas + 1}: relación {sesiones}, calculado {r.Unidades}");
            if (dias.OrderBy(x => x.Key).SequenceEqual(r.UnidadesPorDia.OrderBy(x => x.Key))) mismosDias++;
            total += r.Unidades;
            totalRelacion += sesiones;
            filas++;
        }

        Assert.Equal(448, totalRelacion);
        Assert.Equal(448, total);
        Assert.Equal(6228096m, total * 13902m);
        // Las demás filas solo cambian de día: fechas mal copiadas al Excel (manda el calendario).
        Assert.True(mismosDias >= filas - 3, $"Coinciden día a día {mismosDias} de {filas}");
    }
}
