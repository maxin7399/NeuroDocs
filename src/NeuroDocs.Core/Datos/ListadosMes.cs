using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Los listados que pide el centro cada mes.</summary>
public enum TipoListado { EgresosIngresos, Activos, Menores, AfectacionSevera, PorCie10, PorModalidad }

/// <summary>Una tabla lista para mostrar, copiar (texto con tabulaciones) o guardar en Excel.</summary>
/// <param name="PacienteIds">El paciente de cada fila (mismo orden que <paramref name="Filas"/>), para ir a su ficha.</param>
/// <param name="ColumnaGrupo">Columna por la que se agrupa en pantalla (diagnóstico, modalidad, movimiento), o null.</param>
/// <param name="Resumen">Cuántos pacientes hay por grupo: va en una segunda hoja del Excel.</param>
public sealed record Listado(string Titulo, IReadOnlyList<string> Columnas, IReadOnlyList<IReadOnlyList<string>> Filas,
                             IReadOnlyList<long>? PacienteIds = null, int? ColumnaGrupo = null, Listado? Resumen = null)
{
    /// <summary>Separado por tabulaciones, con encabezados: se pega tal cual en Excel o en un correo.</summary>
    public string ComoTexto()
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join('\t', Columnas));
        foreach (var fila in Filas) sb.AppendLine(string.Join('\t', fila.Select(Limpio)));
        return sb.ToString();
    }

    public void GuardarExcel(string ruta)
    {
        using var libro = new XLWorkbook();
        AgregarHoja(libro, NombreHoja(Titulo));
        Resumen?.AgregarHoja(libro, "Resumen");
        libro.SaveAs(ruta);
    }

    private void AgregarHoja(XLWorkbook libro, string nombre)
    {
        var hoja = libro.Worksheets.Add(nombre);
        hoja.Cell(1, 1).Value = Titulo;
        hoja.Cell(1, 1).Style.Font.Bold = true;
        hoja.Cell(1, 1).Style.Font.FontSize = 13;

        for (int c = 0; c < Columnas.Count; c++) hoja.Cell(3, c + 1).Value = Columnas[c];
        var encabezado = hoja.Range(3, 1, 3, Math.Max(1, Columnas.Count));
        encabezado.Style.Font.Bold = true;
        encabezado.Style.Fill.BackgroundColor = XLColor.FromHtml("#EDE7FB");

        for (int f = 0; f < Filas.Count; f++)
            for (int c = 0; c < Filas[f].Count; c++)
                hoja.Cell(f + 4, c + 1).Value = Filas[f][c];

        if (Filas.Count > 0) hoja.Range(3, 1, Filas.Count + 3, Columnas.Count).SetAutoFilter();
        hoja.SheetView.FreezeRows(3);
        hoja.Columns().AdjustToContents(3, Filas.Count + 3);
        foreach (var col in hoja.ColumnsUsed()) if (col.Width > 60) col.Width = 60;
    }

    private static string Limpio(string texto) => texto.Replace('\t', ' ').Replace("\r", " ").Replace("\n", " ");

    private static string NombreHoja(string titulo)
    {
        string limpio = Regex.Replace(titulo, @"[\[\]\*\?/\\:]", " ");
        return limpio.Length <= 31 ? limpio : limpio[..31];
    }
}

/// <summary>
/// Arma los listados del mes desde el seguimiento (pacientes con citas en el mes, su ciclo y su copago) y los datos
/// de cada paciente. No guarda nada.
/// </summary>
public sealed class ListadosMes(BaseDatos baseDatos)
{
    private static readonly CultureInfo Colombia = new("es-CO");

    public static string Nombre(TipoListado tipo) => tipo switch
    {
        TipoListado.EgresosIngresos => "Egresos e ingresos",
        TipoListado.Activos => "Pacientes activos",
        TipoListado.Menores => "Menores de edad",
        TipoListado.AfectacionSevera => "Afectación severa",
        TipoListado.PorCie10 => "Por diagnóstico (CIE-10)",
        _ => "Por modalidad",
    };

    private sealed record DatosPaciente(long Id, string TipoDocumento, string? Edad, string? Diagnostico, string? Cie10, string? FechaInicio);

    /// <summary>Un paciente del mes con lo que piden los listados.</summary>
    private sealed record Fila(SeguimientoPaciente P, DatosPaciente D, int? Edad, AfectacionSevera.Grupo? Severo)
    {
        public bool EsMenor => Edad is int e ? e < 18 : D.TipoDocumento is "TI" or "RC";
        public bool Abandono => P.Estado?.Abandonado == true;
        public bool Activo => P.Ciclo is not null && !Abandono && P.Estado?.EstaCongelado != true;
    }

    public Listado Generar(TipoListado tipo, DateOnly mes, DateTime ahora)
    {
        var resumen = new ServicioSeguimiento(baseDatos).Calcular(mes, ahora);
        var grupos = new Parametros(baseDatos).GruposSeveros();
        var ids = resumen.Pacientes.Select(p => p.PacienteId).ToList();
        using var c = baseDatos.Abrir();
        var datos = c.Query<DatosPaciente>(
            "SELECT id, tipo_documento, edad, diagnostico, cie10, fecha_inicio FROM pacientes WHERE id IN @ids;", new { ids })
            .ToDictionary(d => d.Id);

        var filas = resumen.Pacientes
            .Where(p => datos.ContainsKey(p.PacienteId))
            .Select(p =>
            {
                var d = datos[p.PacienteId];
                string? cie = p.Orden?.Cie10 ?? d.Cie10;
                return new Fila(p, d with { Cie10 = Cie10.Normalizar(cie) ?? cie }, EdadEnAnios(d.Edad), AfectacionSevera.Clasificar(cie, grupos));
            })
            .ToList();

        string titulo = $"{Nombre(tipo)} — {FormatoFecha.MesAnio(mes)}";
        return tipo switch
        {
            TipoListado.EgresosIngresos => EgresosIngresos(titulo, filas),
            TipoListado.Activos => Activos(titulo, filas),
            TipoListado.Menores => Pacientes(titulo, filas.Where(f => f.EsMenor)),
            TipoListado.AfectacionSevera => Severos(titulo, filas.Where(f => f.Severo is not null)),
            TipoListado.PorCie10 => Agrupado(titulo, "CIE-10", filas.Where(f => !f.Abandono),
                                             f => f.D.Cie10 ?? "Sin CIE-10", k => Cie10.Descripcion(k) ?? ""),
            _ => Agrupado(titulo, "Modalidad", filas.Where(f => !f.Abandono),
                          f => f.P.Modalidad is { } m ? TextoUtil.MayusculaInicial(m) : "Sin modalidad", _ => null),
        };
    }

    // ───────────── Cada listado ─────────────

    private static readonly string[] ColumnasMovimiento =
    [
        "Movimiento", "Nombre", "Documento", "Edad", "Teléfono", "Modalidad", "Fecha de inicio", "Fecha de finalización",
        "Meses autorizados", "CIE-10", "Diagnóstico", "Afectación severa", "Copago", "Observación",
    ];

    private static Listado EgresosIngresos(string titulo, List<Fila> filas)
    {
        var lista = new List<(int Orden, Fila F, string Movimiento, string? Fin)>();
        foreach (var f in filas)
        {
            var ciclo = f.P.Ciclo;
            if (f.P.Ingreso) lista.Add((0, f, "Ingreso", null));
            if (ciclo is { Egreso: true }) lista.Add((1, f, ciclo.Alta is null ? "Egreso (meses cumplidos)" : "Egreso (alta)", Fecha(ciclo.Fin)));
            else if (f.Abandono) lista.Add((1, f, "Egreso (abandono)", Fecha(UltimaCita(f.P))));
        }
        var orden = lista.OrderBy(x => x.Orden).ThenBy(x => x.F.P.Nombre, StringComparer.CurrentCultureIgnoreCase).ToList();
        var filasTabla = orden
            .Select(x => R(
                x.Movimiento, x.F.P.Nombre, x.F.P.Documento, x.F.D.Edad ?? "", x.F.P.Telefonos ?? "", Modalidad(x.F),
                FechaInicio(x.F), x.Fin ?? "", (x.F.P.Ciclo?.MesesAutorizados ?? (int?)x.F.P.Orden?.Meses)?.ToString() ?? "",
                x.F.D.Cie10 ?? "", x.F.D.Diagnostico ?? "", x.F.Severo is null ? "No" : "Sí", Copago(x.F.P), x.F.P.Observacion ?? "")).ToList();
        return new Listado(titulo, ColumnasMovimiento, filasTabla, Ids(orden.Select(x => x.F)), ColumnaGrupo: 0);
    }

    private static Listado Activos(string titulo, List<Fila> filas)
    {
        var activos = Ordenados(filas.Where(f => f.Activo));
        return new(titulo,
            ["Nombre", "Documento", "Edad", "Teléfono", "Modalidad", "Mes del tratamiento", "Fecha de inicio", "CIE-10", "Diagnóstico",
             "Copago", "Sesiones a cobrar"],
            activos.Select(f => R(
                f.P.Nombre, f.P.Documento, f.D.Edad ?? "", f.P.Telefonos ?? "", Modalidad(f), f.P.Ciclo!.Texto, FechaInicio(f),
                f.D.Cie10 ?? "", f.D.Diagnostico ?? "", Copago(f.P), f.P.Resultado.SeCobra ? f.P.Resultado.Unidades.ToString() : "0")).ToList(),
            Ids(activos));
    }

    private static Listado Pacientes(string titulo, IEnumerable<Fila> filas)
    {
        var lista = Ordenados(filas);
        return new(titulo,
            ["Nombre", "Documento", "Edad", "Teléfono", "Modalidad", "CIE-10", "Diagnóstico", "Copago"],
            lista.Select(f => R(
                f.P.Nombre, f.P.Documento, f.D.Edad ?? "", f.P.Telefonos ?? "", Modalidad(f), f.D.Cie10 ?? "", f.D.Diagnostico ?? "", Copago(f.P))).ToList(),
            Ids(lista));
    }

    private static Listado Severos(string titulo, IEnumerable<Fila> filas)
    {
        var lista = filas.OrderBy(f => f.Severo!.Nombre, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(f => f.P.Nombre, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new(titulo,
            ["Grupo", "Nombre", "Documento", "Edad", "Teléfono", "Modalidad", "CIE-10", "Diagnóstico"],
            lista.Select(f => R(
                f.Severo!.Nombre, f.P.Nombre, f.P.Documento, f.D.Edad ?? "", f.P.Telefonos ?? "", Modalidad(f), f.D.Cie10 ?? "", f.D.Diagnostico ?? "")).ToList(),
            Ids(lista), ColumnaGrupo: 0);
    }

    /// <summary>
    /// Una fila por paciente, agrupados por clave (diagnóstico o modalidad), del grupo más numeroso al menos. El conteo
    /// por grupo va en <see cref="Listado.Resumen"/> (segunda hoja del Excel).
    /// </summary>
    private static Listado Agrupado(string titulo, string columna, IEnumerable<Fila> filas, Func<Fila, string> clave, Func<string, string?> descripcion)
    {
        bool conDescripcion = descripcion("F067") is not null;
        bool porModalidad = !conDescripcion;
        var grupos = filas.GroupBy(clave)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, Filas: Ordenados(g)))
            .ToList();

        var columnas = new List<string> { columna };
        if (conDescripcion) columnas.Add("Descripción");
        columnas.AddRange(["Nombre", "Documento", "Edad", "Teléfono"]);
        columnas.Add(porModalidad ? "CIE-10" : "Modalidad");
        columnas.AddRange(["Diagnóstico", "Copago"]);

        var tabla = new List<IReadOnlyList<string>>();
        var ids = new List<long>();
        foreach (var (key, lista) in grupos)
            foreach (var f in lista)
            {
                var fila = new List<string> { key };
                if (conDescripcion) fila.Add(descripcion(key) ?? "");
                fila.AddRange([f.P.Nombre, f.P.Documento, f.D.Edad ?? "", f.P.Telefonos ?? ""]);
                fila.Add(porModalidad ? f.D.Cie10 ?? "" : Modalidad(f));
                fila.AddRange([f.D.Diagnostico ?? "", Copago(f.P)]);
                tabla.Add(fila);
                ids.Add(f.P.PacienteId);
            }

        var columnasResumen = new List<string> { columna };
        if (conDescripcion) columnasResumen.Add("Descripción");
        columnasResumen.Add("Pacientes");
        var resumen = grupos.Select(g =>
        {
            var fila = new List<string> { g.Key };
            if (conDescripcion) fila.Add(descripcion(g.Key) ?? "");
            fila.Add(g.Filas.Count.ToString());
            return (IReadOnlyList<string>)fila;
        }).ToList();

        return new Listado(titulo, columnas, tabla, ids, ColumnaGrupo: 0, new Listado($"{titulo} (resumen)", columnasResumen, resumen));
    }

    // ───────────── Formatos ─────────────

    private static IReadOnlyList<string> R(params string[] valores) => valores;

    private static List<Fila> Ordenados(IEnumerable<Fila> filas) =>
        filas.OrderBy(f => f.P.Nombre, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static IReadOnlyList<long> Ids(IEnumerable<Fila> filas) => filas.Select(f => f.P.PacienteId).ToList();

    private static string Modalidad(Fila f) => f.P.Modalidad is { } m ? TextoUtil.MayusculaInicial(m) : "";

    private static string Copago(SeguimientoPaciente p) =>
        p.Exento ? "Exento" : $"{p.TipoCopago} % — {(p.Estado?.CopagoPagadoEn is null ? "pendiente" : "pagado")}";

    private static string FechaInicio(Fila f)
    {
        if (DateOnly.TryParseExact(f.D.FechaInicio, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return Fecha(d);
        return Fecha(f.P.Ciclo?.Inicio);
    }

    private static DateOnly? UltimaCita(SeguimientoPaciente p) =>
        p.Resultado.Casillas.Where(c => c.Estado != EstadoSesion.Cancelada).Select(c => (DateOnly?)DateOnly.FromDateTime(c.Fecha)).Max();

    private static string Fecha(DateOnly? fecha) => fecha?.ToString("dd/MM/yyyy", Colombia) ?? "";

    /// <summary>«48A», «48 años», «12» → años; nulo si no se entiende.</summary>
    public static int? EdadEnAnios(string? edad) =>
        edad is not null && Regex.Match(edad, @"^\s*(\d{1,3})") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;
}
