using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Una orden de cobro de un mes sin citas sirve para un mes siguiente (decisión del 4 de diciembre de 2026).</summary>
public class UsoOrdenesTests : IDisposable
{
    private readonly CarpetaTemporal _tmp = new();
    private readonly Entorno _entorno;
    private static readonly DateOnly Octubre = new(2026, 10, 1), Noviembre = new(2026, 11, 1), Diciembre = new(2026, 12, 1);

    public UsoOrdenesTests() => _entorno = Entorno.Real(_tmp.Archivo("neurodocs.db"), _tmp.Archivo("Pacientes"));

    public void Dispose()
    {
        _entorno.Dispose();
        _tmp.Dispose();
    }

    private const string Laura = @"LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000";

    private void Citas(params (int Mes, int Dia)[] fechas) =>
        _entorno.Citas.Importar(LectorCalendario.LeerTexto("BEGIN:VCALENDAR\r\n" + string.Concat(fechas.Select((f, i) =>
            $"BEGIN:VEVENT\r\nUID:c{i}\r\nDTSTART;TZID=America/Bogota:2026{f.Mes:00}{f.Dia:00}T090000\r\n" +
            $"DTEND;TZID=America/Bogota:2026{f.Mes:00}{f.Dia:00}T100000\r\nSUMMARY:{Laura}\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n"),
            null, AutorCambio.Importacion, new DateTime(2026, 12, 1));

    private Paciente Paciente() => _entorno.Pacientes.Todos().Single();

    /// <summary>Registra una orden de cobro de <paramref name="mes"/> con su PDF en el expediente.</summary>
    private long Orden(DateOnly mes, string numero, bool conArchivo = false)
    {
        long? documentoId = null;
        if (conArchivo)
        {
            string original = _tmp.Archivo("orden.pdf");
            File.WriteAllText(original, "%PDF ficticio");
            string relativa = _entorno.Documentos.CopiarAlExpediente([original], Paciente(), MesDeOrden.Clave(mes),
                "LauraPerezRiosOrdenCobro" + FormatoFecha.NombreMes(mes.Month) + mes.Year).Single();
            using var c = _entorno.BaseDatos.Abrir();
            documentoId = c.ExecuteScalar<long>(
                "INSERT INTO documentos (paciente_id, tipo, mes, ruta_pdf) VALUES (@id, 'ORDEN_COBRO', @mes, @relativa) RETURNING id;",
                new { id = Paciente().Id, mes = MesDeOrden.Clave(mes), relativa });
        }
        var r = _entorno.Ordenes.Registrar(Paciente().Id, new DatosOrden(
            TipoOrden.OrdenCobro, "1234567890", 10, 1, "F067", "TRASTORNO COGNOSCITIVO LEVE",
            CantidadAutorizada: 10, NumeroOrden: numero, FechaOrden: mes.AddDays(-5),
            TipoCopago: "EXENTO", TipoDocumento: "CC"), mes, AutorCambio.Importacion, documentoId);
        return r.OrdenId!.Value;
    }

    [Fact]
    public void OrdenSinUsar_PasaAlMesConCitas_YSuArchivoSeRenombra()
    {
        Citas((12, 3), (12, 10));
        long id = Orden(Noviembre, "2696-000000011", conArchivo: true);

        var usada = Assert.Single(_entorno.UsoOrdenes.AsignarDisponibles(Diciembre, AutorCambio.Importacion));

        Assert.Equal(id, usada.Orden.Id);
        Assert.Equal("2026-12", usada.Orden.Mes);
        Assert.Equal("2026-11", usada.Orden.MesOriginal);
        Assert.Equal(1, usada.Orden.MesesDeAtraso(Diciembre));

        var doc = _entorno.RegistroDocumentos.DePaciente(Paciente().Id).Single();
        Assert.Equal("2026-12", doc.Mes);
        Assert.EndsWith(@"2026-12\LauraPerezRiosOrdRehaDiciembre2026.pdf", doc.RutaPdf);
        Assert.True(_entorno.Documentos.Existe(doc.RutaPdf));
        Assert.False(Directory.EnumerateFiles(_entorno.Documentos.Raiz, "*Noviembre2026.pdf", SearchOption.AllDirectories).Any());

        // Deshacer: vuelve a su mes.
        _entorno.UsoOrdenes.Devolver(id, AutorCambio.Usuario);
        var devuelta = _entorno.UsoOrdenes.Obtener(id)!;
        Assert.Equal("2026-11", devuelta.Mes);
        Assert.Null(devuelta.MesOriginal);
    }

    [Fact]
    public void OrdenDeUnMesConCitas_NoSeReutiliza()
    {
        Citas((11, 5), (12, 3));
        Orden(Noviembre, "2696-000000012");

        Assert.Empty(_entorno.UsoOrdenes.Disponibles(Paciente().Id, Diciembre));
        Assert.Empty(_entorno.UsoOrdenes.AsignarDisponibles(Diciembre, AutorCambio.Importacion));
    }

    [Fact]
    public void LaMasReciente_YUsarOtraDevuelveLaPrimeraASuMes()
    {
        Citas((12, 3));
        long octubre = Orden(Octubre, "2696-000000013");
        long noviembre = Orden(Noviembre, "2696-000000014");

        Assert.Equal([noviembre, octubre], _entorno.UsoOrdenes.Disponibles(Paciente().Id, Diciembre).Select(o => o.Id));

        _entorno.UsoOrdenes.Usar(octubre, Diciembre, AutorCambio.Usuario);
        _entorno.UsoOrdenes.Usar(noviembre, Diciembre, AutorCambio.Usuario);

        Assert.Equal("2026-10", _entorno.UsoOrdenes.Obtener(octubre)!.Mes);
        Assert.Equal(0, _entorno.UsoOrdenes.Obtener(octubre)!.Historial);
        Assert.Equal("2026-12", _entorno.UsoOrdenes.Obtener(noviembre)!.Mes);
    }

    [Fact]
    public void NuevaOrdenDelMes_LaQueSeUsabaQuedaComoHistorial()
    {
        Citas((12, 3));
        long vieja = Orden(Noviembre, "2696-000000015");
        _entorno.UsoOrdenes.AsignarDisponibles(Diciembre, AutorCambio.Importacion);

        var r = _entorno.Ordenes.Registrar(Paciente().Id, new DatosOrden(
            TipoOrden.OrdenCobro, "1234567890", 10, 1, "F067", "TRASTORNO COGNOSCITIVO LEVE",
            CantidadAutorizada: 10, NumeroOrden: "2696-000000016", FechaOrden: new DateOnly(2026, 11, 25),
            TipoCopago: "EXENTO", TipoDocumento: "CC"), Diciembre, AutorCambio.Importacion);

        Assert.Equal(EstadoOrden.Registrada, r.Estado);
        Assert.Contains("historial", r.Mensaje);
        Assert.Equal(1, _entorno.UsoOrdenes.Obtener(vieja)!.Historial);
        Assert.Empty(_entorno.UsoOrdenes.Disponibles(Paciente().Id, new DateOnly(2027, 1, 1)).Where(o => o.Id == vieja));
    }
    [Fact]
    public void OrdenNuevaDelMismoMes_AvisaQueReemplazaALaAnterior()
    {
        Citas((12, 3));
        Orden(Diciembre, "2696-000000021");
        var nueva = new DatosOrden(TipoOrden.OrdenCobro, "1234567890", 10, 1, "F067", "TRASTORNO COGNOSCITIVO LEVE",
            CantidadAutorizada: 10, NumeroOrden: "2696-000000022", FechaOrden: new DateOnly(2026, 11, 28),
            TipoCopago: "EXENTO", TipoDocumento: "CC");

        var previa = _entorno.Ordenes.Verificar(Paciente().Id, nueva, Diciembre);
        Assert.Equal("2696-000000021", previa.Reemplaza);
        Assert.Contains("historial", previa.Mensaje);

        var hecha = _entorno.Ordenes.Registrar(Paciente().Id, nueva, Diciembre, AutorCambio.Importacion);
        Assert.Equal("2696-000000021", hecha.Reemplaza);
    }
}
