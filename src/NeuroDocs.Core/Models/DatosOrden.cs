namespace NeuroDocs.Models;

public enum TipoOrden { SolicitudServicio, OrdenCobro }

public sealed record DatosOrden(
    TipoOrden Tipo,
    string? NumeroDocumento,
    int? SesionesMensuales,
    int? Meses,
    string? Cie10Codigo,
    string? Cie10Descripcion,
    int? CantidadAutorizada = null,
    bool TiempoPorDefecto = false,
    string? NumeroOrden = null,          // orden de cobro: "2696-000000001"
    DateOnly? FechaOrden = null,         // orden de cobro: fecha de expedición
    DateOnly? ValidaHasta = null,        // orden de cobro: "ESTE DOCUMENTO ES VÁLIDO HASTA …"
    string? TipoCopago = null,           // orden de cobro: EXENTO, 11.5, 17.3 o 23
    string? TipoDocumento = null,        // orden de cobro: CC, TI…
    string? AvisoNumeroOrden = null);    // orden de cobro: el número no se leyó con seguridad (hay que revisarlo a mano)