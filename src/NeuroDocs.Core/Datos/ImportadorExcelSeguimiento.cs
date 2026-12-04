using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Una fila del Excel de seguimiento del profesional, ya interpretada.</summary>
/// <param name="Valores">Columnas de <c>pacientes</c> (nombre, edad, teléfonos, fecha de inicio, modalidad, copago, CIE-10, diagnóstico).</param>
/// <param name="CopagoPagado">Casilla «PAGO COPAGO»: ✓ / ✗ / vacía.</param>
/// <param name="SolicitudOrden">SIN_SOLICITAR / EN_TRAMITE / DESCARGADA, o nulo si la casilla está vacía.</param>
/// <param name="Sesiones">Casillas S1–S5: ✓ asistió, ✗ no asistió, nulo vacía.</param>
/// <param name="Consentimiento">Casilla «CI» (consentimiento informado): ✓ / ✗ / vacía.</param>
public sealed record FilaExcelSeguimiento(
    int Fila, string Nombre, DocumentoIdentidad? Documento,
    IReadOnlyDictionary<string, string?> Valores,
    bool OrdenPendiente, string? NumeroOrden, int? Meses,
    bool? CopagoPagado, string? SolicitudOrden,
    IReadOnlyList<bool?>? Sesiones = null, bool? Consentimiento = null);

public sealed record ResumenExcel(
    int Filas, int Actualizados,
    IReadOnlyList<string> PacientesNuevos,
    IReadOnlyList<(long PacienteId, string Paciente, IReadOnlyList<Diferencia> Diferencias)> Diferencias,
    int Completados, int OrdenesNuevas, IReadOnlyList<string> Avisos,
    int AsistenciasMarcadas = 0, int AsistenciasPorRevisar = 0)
{
    public string Texto()
    {
        var partes = new List<string> { $"{Filas} fila(s) leída(s)", $"{AsistenciasMarcadas} asistencia(s) marcada(s)",
                                         $"{Completados} dato(s) completado(s)", $"{OrdenesNuevas} orden(es) nueva(s)" };
        if (AsistenciasPorRevisar > 0) partes.Add($"{AsistenciasPorRevisar} asistencia(s) que no coinciden con el calendario o la app, por revisar");
        if (PacientesNuevos.Count > 0) partes.Add($"{PacientesNuevos.Count} paciente(s) nuevo(s)");
        if (Diferencias.Count > 0) partes.Add($"{Diferencias.Count} paciente(s) con datos distintos por revisar");
        if (Avisos.Count > 0) partes.Add($"{Avisos.Count} aviso(s)");
        return string.Join(", ", partes) + ".";
    }
}

/// <summary>
/// Trae una sola vez los datos del Excel mensual que el profesional llevaba a mano, para no empezar en blanco:
/// por documento (columnas CC/TI) completa la ficha (teléfono, edad, fecha de inicio, modalidad, copago, CIE-10,
/// diagnóstico), registra la orden del mes (número y meses autorizados) y el estado del mes (copago pagado,
/// solicitud de la orden). Lo que ya está en la base no se pisa: las diferencias se devuelven para revisarlas.
/// Las casillas S1–S5 marcan la asistencia de las citas del mes, en orden (también la de 30 min del plan): el Excel y
/// la app mandan, no el calendario. Si el Excel contradice lo marcado en la app o el «no asistió» o «cancelada» del
/// calendario, la cita queda por revisar sin cambiar nada. Se puede importar cada mes, las veces que haga falta.
/// </summary>
public sealed class ImportadorExcelSeguimiento(BaseDatos baseDatos)
{
    private static readonly string[] Meses =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    // ───────────── Lectura ─────────────

    /// <summary>Una hoja del libro y el mes que dice su nombre («NOVIEMBRE», «Diciembre 2026»), si lo dice.</summary>
    public sealed record Hoja(string Nombre, DateOnly? Mes);

    /// <summary>
    /// Las hojas del libro con su mes. El mes sale del nombre de la hoja (contenido del archivo, no su nombre); si la
    /// hoja no trae el año, se toma el más cercano a <paramref name="cerca"/> (el mes que se está viendo).
    /// </summary>
    public static IReadOnlyList<Hoja> Hojas(string ruta, DateOnly cerca)
    {
        using var libro = new XLWorkbook(ruta);
        return libro.Worksheets.Select(h => new Hoja(h.Name, MesDeHoja(h.Name, cerca))).ToList();
    }

    /// <summary>«NOVIEMBRE» → noviembre del año más cercano a <paramref name="cerca"/>; «Diciembre 2026» → ese mes.</summary>
    public static DateOnly? MesDeHoja(string nombreHoja, DateOnly cerca)
    {
        string n = TextoUtil.Normalizar(nombreHoja).Replace("setiembre", "septiembre");
        int indice = Array.FindIndex(Meses, m => Regex.IsMatch(n, $@"(^|[^a-z]){m}($|[^a-z])"));
        if (indice < 0) return null;
        int mes = indice + 1;
        if (Regex.Match(n, @"\b(20\d\d)\b") is { Success: true } anio) return new DateOnly(int.Parse(anio.Value), mes, 1);
        return new[] { cerca.Year - 1, cerca.Year, cerca.Year + 1 }
            .Select(a => new DateOnly(a, mes, 1))
            .MinBy(d => Math.Abs((d.Year - cerca.Year) * 12 + d.Month - cerca.Month));
    }

    /// <summary>Lee una hoja por su nombre.</summary>
    public static IReadOnlyList<FilaExcelSeguimiento> Leer(string ruta, string hoja, List<string> avisos)
    {
        using var libro = new XLWorkbook(ruta);
        return Leer(libro.Worksheet(hoja), avisos);
    }

    /// <summary>Lee la hoja del mes (por su nombre, «NOVIEMBRE»; si no está, la primera).</summary>
    public static IReadOnlyList<FilaExcelSeguimiento> Leer(string ruta, DateOnly mes, List<string> avisos)
    {
        using var libro = new XLWorkbook(ruta);
        string nombreMes = Meses[mes.Month - 1];
        var hoja = libro.Worksheets.FirstOrDefault(h => TextoUtil.Normalizar(h.Name).Trim() == nombreMes) ?? libro.Worksheet(1);
        return Leer(hoja, avisos);
    }

    internal static IReadOnlyList<FilaExcelSeguimiento> Leer(IXLWorksheet hoja, List<string> avisos)
    {
        // El encabezado no siempre está en la primera fila: se busca la que dice «NOMBRE PACIENTE».
        var encabezado = hoja.RowsUsed().Take(20).FirstOrDefault(f => f.CellsUsed().Any(c => Clave(c.GetString()) == "nombre paciente"));
        if (encabezado is null)
        {
            avisos.Add($"La hoja «{hoja.Name}» no tiene la columna «NOMBRE PACIENTE».");
            return [];
        }

        var columnas = new Dictionary<string, int>();
        foreach (var celda in encabezado.CellsUsed())
        {
            string k = Clave(celda.GetString());
            string? campo = k switch
            {
                "nombre paciente" => "nombre",
                "cc" => "cc",
                "ti" => "ti",
                "estado orden" => "estado orden",
                "edad" => "edad",
                "copago" => "copago",
                "pago copago" => "pago copago",
                "cantidad" => "cantidad",
                "ci" => "ci",
                "s1" or "s2" or "s3" or "s4" or "s5" or "s6" => k,
                "cie 10" or "cie10" => "cie10",
                _ when k.StartsWith("fecha de inicio") => "fecha inicio",
                _ when k.StartsWith("telefono") => "telefono",
                _ when k.StartsWith("modalidad") => "modalidad",
                _ when k.StartsWith("solicitud") => "solicitud",
                _ when k.StartsWith("orden n") => "numero orden",
                _ when k.StartsWith("diagnostico") => "diagnostico",
                _ => null,
            };
            if (campo is not null) columnas.TryAdd(campo, celda.Address.ColumnNumber);
        }

        var filas = new List<FilaExcelSeguimiento>();
        foreach (var fila in hoja.RowsUsed().Where(f => f.RowNumber() > encabezado.RowNumber()))
        {
            string Texto(string campo) => columnas.TryGetValue(campo, out int n) ? fila.Cell(n).GetFormattedString().Trim() : "";
            IXLCell? Celda(string campo) => columnas.TryGetValue(campo, out int n) ? fila.Cell(n) : null;

            string nombre = Texto("nombre");
            if (nombre.Length == 0) continue;

            DocumentoIdentidad? documento = null;
            foreach (var tipo in new[] { "cc", "ti" })
            {
                string numero = DocumentoIdentidad.SoloDigitos(Texto(tipo));
                if (numero.Length >= 5) { documento = new DocumentoIdentidad(tipo.ToUpperInvariant(), numero); break; }
            }
            if (documento is null)
            {
                avisos.Add($"Fila {fila.RowNumber()} ({nombre}): sin documento en CC ni TI; no se importa.");
                continue;
            }

            var valores = new Dictionary<string, string?>
            {
                [ColumnasPaciente.Nombre] = nombre,
                [ColumnasPaciente.Edad] = int.TryParse(Texto("edad"), out int edad) ? $"{edad} años" : null,
                [ColumnasPaciente.Telefonos] = Telefonos(Texto("telefono")),
                [ColumnasPaciente.FechaInicio] = Fecha(Celda("fecha inicio")),
                [ColumnasPaciente.Modalidad] = Texto("modalidad") is { Length: > 0 } m ? m : null,
                [ColumnasPaciente.TipoCopago] = Texto("copago") is { Length: > 0 } cp ? cp : null,
                [ColumnasPaciente.Cie10] = Texto("cie10") is { Length: > 0 } cie ? cie : null,
                [ColumnasPaciente.Diagnostico] = Texto("diagnostico") is { Length: > 0 } dx ? TextoUtil.MayusculaInicial(dx) : null,
            };

            static bool? Marca(string texto) => texto switch { "✓" or "✔" => true, "✗" or "✘" or "X" or "x" => false, _ => null };
            var sesiones = Enumerable.Range(1, 6).Where(i => columnas.ContainsKey($"s{i}")).Select(i => Marca(Texto($"s{i}"))).ToList();
            while (sesiones.Count > 0 && sesiones[^1] is null) sesiones.RemoveAt(sesiones.Count - 1);

            string numeroOrden = Regex.Replace(Texto("numero orden"), @"\s", "");
            var meses = Regex.Match(Texto("cantidad"), @"\d+");
            filas.Add(new FilaExcelSeguimiento(
                fila.RowNumber(), nombre, documento, valores,
                OrdenPendiente: Clave(Texto("estado orden")) == "pendiente",
                NumeroOrden: Regex.IsMatch(numeroOrden, @"\d{3,}") ? numeroOrden : null,
                Meses: meses.Success ? int.Parse(meses.Value) : null,
                CopagoPagado: Marca(Texto("pago copago")),
                SolicitudOrden: Clave(Texto("solicitud")) switch
                {
                    "en tramite" => "EN_TRAMITE",
                    "sin solicitar" => "SIN_SOLICITAR",
                    "descargada" or "descargado" => "DESCARGADA",
                    _ => null,
                },
                Sesiones: sesiones,
                Consentimiento: Marca(Texto("ci"))));
        }
        return filas;
    }

    private static string Clave(string texto) => Regex.Replace(TextoUtil.Normalizar(texto), @"[^a-z0-9 ]", "").Trim();

    /// <summary>
    /// «300 111 2233 - 3014445566» → «3001112233 / 3014445566». Los grupos de dígitos se juntan hasta formar un
    /// número (10 dígitos como mucho); un número de 7 a 10 dígitos que ya no cabe empieza otro.
    /// </summary>
    internal static string? Telefonos(string texto)
    {
        var numeros = new List<string>();
        string actual = "";
        foreach (Match m in Regex.Matches(texto, @"\d+"))
        {
            if (actual.Length >= 7 && actual.Length + m.Value.Length > 10)
            {
                numeros.Add(actual);
                actual = "";
            }
            actual += m.Value;
        }
        if (actual.Length >= 7) numeros.Add(actual);
        return numeros.Count == 0 ? null : string.Join(" / ", numeros.Distinct());
    }

    /// <summary>La fecha puede venir como fecha de Excel o como texto dd/MM/aaaa.</summary>
    private static string? Fecha(IXLCell? celda)
    {
        if (celda is null || celda.IsEmpty()) return null;
        if (celda.DataType == XLDataType.DateTime) return celda.GetDateTime().ToString("yyyy-MM-dd");
        string[] formatos = ["d/M/yyyy", "d/M/yy", "d-M-yyyy", "yyyy-MM-dd"];
        return DateTime.TryParseExact(celda.GetString().Trim(), formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)
            ? f.ToString("yyyy-MM-dd") : null;
    }

    // ───────────── Importación ─────────────

    /// <param name="mes">El mes de la hoja: a él se asocian la orden, el copago y la solicitud.</param>
    /// <param name="simular">Vista previa: todo en una transacción que se deshace.</param>
    public ResumenExcel Importar(IReadOnlyList<FilaExcelSeguimiento> filas, DateOnly mes, AutorCambio autor,
                                 IReadOnlyList<string>? avisosLectura = null, bool simular = false)
    {
        var pacientes = new RegistroPacientes(baseDatos);
        var avisos = new List<string>(avisosLectura ?? []);
        var nuevos = new List<string>();
        var diferencias = new List<(long, string, IReadOnlyList<Diferencia>)>();
        int completados = 0, actualizados = 0, ordenesNuevas = 0, marcadas = 0, porRevisar = 0;
        string claveMes = MesDeOrden.Clave(mes);

        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();

        foreach (var fila in filas.Where(f => f.Documento is not null))
        {
            var r = pacientes.RegistrarEn(c, tx, fila.Documento!, fila.Valores, autor);
            if (!r.Exito || r.Paciente is null)
            {
                avisos.Add($"Fila {fila.Fila} ({fila.Nombre}): {r.Error}");
                continue;
            }
            string quien = $"{r.Paciente.Nombre} ({fila.Documento})";
            if (r.Nuevo) nuevos.Add(quien);
            completados += r.Completados.Count;
            if (r.Completados.Count > 0) actualizados++;
            if (r.Diferencias.Count > 0) diferencias.Add((r.Paciente.Id, quien, r.Diferencias));

            long? ordenId = fila.OrdenPendiente ? null : RegistrarOrden(c, tx, r.Paciente.Id, fila, claveMes, autor, avisos, ref ordenesNuevas);
            RegistrarMes(c, tx, r.Paciente.Id, claveMes, ordenId, fila, autor);
            if (fila.Sesiones is { Count: > 0 })
                MarcarAsistencias(c, tx, r.Paciente.Id, fila, claveMes, autor, avisos, ref marcadas, ref porRevisar);
            if (fila.Consentimiento is bool ci)
                c.Execute("UPDATE pacientes SET consentimiento_excel = @v WHERE id = @id AND consentimiento_excel IS NOT @v;",
                          new { v = ci ? 1 : 0, id = r.Paciente.Id }, tx);
        }

        if (simular) tx.Rollback(); else tx.Commit();
        return new ResumenExcel(filas.Count, actualizados, nuevos, diferencias, completados, ordenesNuevas, avisos, marcadas, porRevisar);
    }

    /// <summary>S1, S2… a las citas del mes en orden (sin las canceladas en el calendario).</summary>
    private static void MarcarAsistencias(IDbConnection c, IDbTransaction tx, long pacienteId, FilaExcelSeguimiento fila, string claveMes,
                                          AutorCambio autor, List<string> avisos, ref int marcadas, ref int porRevisar)
    {
        var sesiones = fila.Sesiones!;
        var citas = c.Query<Cita>($"""
            SELECT {RegistroCitas.Columnas} FROM citas
            WHERE paciente_id = @pacienteId AND eliminada = 0 AND estado <> 'CANCELADA' AND substr(inicio, 1, 7) = @claveMes
            ORDER BY inicio;
            """, new { pacienteId, claveMes }, tx).ToList();
        int sobran = sesiones.Skip(citas.Count).Count(s => s is not null);
        if (sobran > 0)
            avisos.Add($"Fila {fila.Fila} ({fila.Nombre}): el Excel marca {sesiones.Count(s => s is not null)} sesión(es) y el calendario " +
                       $"tiene {citas.Count} cita(s) este mes; {sobran} marca(s) no tienen cita y no se importan.");

        for (int i = 0; i < Math.Min(sesiones.Count, citas.Count); i++)
        {
            if (sesiones[i] is not bool asistio) continue;
            var cita = citas[i];
            var excel = asistio ? EstadoCita.Normal : EstadoCita.NoAsistio;
            string casilla = $"S{i + 1} ({cita.FechaInicio:dd/MM})";

            RevisionAsistencia? revision = null;
            if (cita.Marcada is { } marcada && cita.Origen == OrigenAsistencia.App)
            {
                if (marcada == excel) continue;
                revision = new($"{casilla}: en la app está marcada «{RegistroCitas.Texto(marcada)}» y el Excel dice «{RegistroCitas.Texto(excel)}».",
                               [new(RevisionAsistencia.App, marcada), new(RevisionAsistencia.Excel, excel)]);
            }
            else if (RegistroCitas.ConflictoCalendario(excel, cita.EstadoCita) is not null)
            {
                revision = new($"{casilla}: el Excel dice «{RegistroCitas.Texto(excel)}» y el calendario dice «{RegistroCitas.Texto(cita.EstadoCita)}».",
                               [new(RevisionAsistencia.Excel, excel), new(RevisionAsistencia.Calendario, cita.EstadoCita)]);
            }

            if (revision is not null)
            {
                string json = revision.Json();
                if (cita.AsistenciaRevisar == json) continue;
                c.Execute("UPDATE citas SET asistencia_revisar = @json WHERE id = @Id;", new { json, cita.Id }, tx);
                porRevisar++;
                continue;
            }
            if (cita.Marcada == excel && cita.Origen == OrigenAsistencia.Excel && cita.AsistenciaRevisar is null) continue;

            c.Execute("""
                UPDATE citas SET asistencia = @a, asistencia_origen = 'EXCEL', asistencia_revisar = NULL,
                                 actualizado_en = strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')
                WHERE id = @Id;
                """, new { a = RegistroCitas.CodigoAsistencia(excel), cita.Id }, tx);
            RegistroCambios.Registrar(c, tx, autor, "citas", cita.Id, "asistencia", cita.Asistencia, $"{RegistroCitas.CodigoAsistencia(excel)} (Excel)");
            marcadas++;
        }
    }

    private sealed record OrdenPrevia(long Id, long PacienteId);

    private static long? RegistrarOrden(IDbConnection c, IDbTransaction tx, long pacienteId, FilaExcelSeguimiento fila,
                                        string claveMes, AutorCambio autor, List<string> avisos, ref int nuevas)
    {
        if (fila.NumeroOrden is not { } numero) return null;
        var previa = c.QueryFirstOrDefault<OrdenPrevia>(
            "SELECT id, paciente_id FROM ordenes WHERE numero = @numero;", new { numero }, tx);
        if (previa is { } p)
        {
            if (p.PacienteId != pacienteId)
                avisos.Add($"Fila {fila.Fila} ({fila.Nombre}): la orden {numero} ya está registrada para otro paciente; no se importa.");
            return p.PacienteId == pacienteId ? p.Id : null;
        }

        long id = c.ExecuteScalar<long>("""
            INSERT INTO ordenes (paciente_id, tipo, numero, mes, meses, cie10)
            VALUES (@pacienteId, 'COBRO', @numero, @claveMes, @Meses, @cie10)
            RETURNING id;
            """, new { pacienteId, numero, claveMes, fila.Meses, cie10 = Cie10.Normalizar(fila.Valores.GetValueOrDefault(ColumnasPaciente.Cie10)) }, tx);
        RegistroCambios.Registrar(c, tx, autor, "ordenes", id, null, null, $"Orden {numero} importada del Excel de seguimiento ({claveMes})");
        nuevas++;
        return id;
    }

    /// <summary>El estado del mes: solo se escribe lo que la base aún no tiene.</summary>
    private static void RegistrarMes(IDbConnection c, IDbTransaction tx, long pacienteId, string claveMes, long? ordenId,
                                     FilaExcelSeguimiento fila, AutorCambio autor)
    {
        bool conCopago = fila.Valores.GetValueOrDefault(ColumnasPaciente.TipoCopago) is { } cp && !TextoUtil.Normalizar(cp).StartsWith("exent");
        string? pagado = conCopago && fila.CopagoPagado == true ? $"{claveMes}-01" : null;
        if (ordenId is null && pagado is null && fila.SolicitudOrden is null) return;

        long id = c.ExecuteScalar<long>("""
            INSERT INTO meses_paciente (paciente_id, mes) VALUES (@pacienteId, @claveMes)
            ON CONFLICT (paciente_id, mes) DO UPDATE SET paciente_id = paciente_id
            RETURNING id;
            """, new { pacienteId, claveMes }, tx);
        int n = c.Execute("""
            UPDATE meses_paciente SET
                orden_id = COALESCE(orden_id, @ordenId),
                copago_pagado_en = COALESCE(copago_pagado_en, @pagado),
                copago_comprobante = CASE WHEN copago_pagado_en IS NULL AND @pagado IS NOT NULL THEN 'Pagado según el Excel de seguimiento' ELSE copago_comprobante END,
                solicitud_orden = CASE WHEN solicitud_orden = 'SIN_SOLICITAR' AND @solicitud IS NOT NULL THEN @solicitud ELSE solicitud_orden END
            WHERE id = @id;
            """, new { id, ordenId, pagado, solicitud = fila.SolicitudOrden }, tx);
        if (n > 0)
            RegistroCambios.Registrar(c, tx, autor, "meses_paciente", id, null, null, $"Estado de {claveMes} importado del Excel de seguimiento");
    }
}
