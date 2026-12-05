using Dapper;

namespace NeuroDocs.Datos;

/// <summary>Clase de documento del expediente (columna <c>documentos.tipo</c>).</summary>
public enum ClaseDocumento { Ecc, Cups, OrdenCobro, Examen, Plan, Evolucion, Final, Consentimiento }

/// <summary>Quién redactó el texto de un documento generado.</summary>
public enum OrigenTexto { Gemini, Claude, Manual }

public sealed record DocumentoGuardado(
    long Id, long PacienteId, long? CicloId, string Tipo, string? Mes, string? RutaPdf, string? RutaDocx,
    string? Contenido, string? OrigenTexto, string? Sha256, string CreadoEn,
    string? FechaDocumento = null, string? NombreOriginal = null, string? Subtipo = null);

/// <summary>Documentos del expediente: los de origen copiados y los generados (plan, evolución, final).</summary>
public sealed class RegistroDocumentos(BaseDatos baseDatos)
{
    public static string Codigo(ClaseDocumento clase) => clase switch
    {
        ClaseDocumento.OrdenCobro => "ORDEN_COBRO",
        _ => clase.ToString().ToUpperInvariant(),
    };

    /// <summary>
    /// Registra un documento, o lo actualiza si ya había uno del mismo paciente con la misma ruta
    /// (regenerar el plan del mes reemplaza el archivo y su registro: un solo documento).
    /// </summary>
    /// <param name="contenido">JSON con el texto (conservadas/alteradas, condición y plan actual).</param>
    /// <param name="fechaDocumento">Fecha propia del documento ("AAAA-MM-DD", o "AAAA-MM" si solo se sabe el mes).</param>
    /// <param name="nombreOriginal">Nombre del archivo antes de copiarlo al expediente (importación de carpetas).</param>
    /// <param name="subtipo">Tipo de historia clínica (ECC, AD5…), que va en el nombre del archivo.</param>
    public long Registrar(long pacienteId, ClaseDocumento clase, string? mes, string? rutaPdf, string? rutaDocx,
                          string? sha256, AutorCambio autor, string? contenido = null, OrigenTexto? origen = null,
                          string? fechaDocumento = null, string? nombreOriginal = null, string? subtipo = null)
    {
        string tipo = Codigo(clase);
        string? origenTexto = origen?.ToString().ToUpperInvariant();

        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();

        long? existente = c.QueryFirstOrDefault<long?>("""
            SELECT id FROM documentos
            WHERE paciente_id = @pacienteId AND tipo = @tipo
              AND (ruta_pdf IS NOT NULL AND ruta_pdf = @rutaPdf OR ruta_docx IS NOT NULL AND ruta_docx = @rutaDocx
                   OR sha256 IS NOT NULL AND sha256 = @sha256);
            """, new { pacienteId, tipo, rutaPdf, rutaDocx, sha256 }, tx);

        long id;
        if (existente is { } previo)
        {
            c.Execute("""
                UPDATE documentos
                SET mes = @mes, ruta_pdf = @rutaPdf, ruta_docx = @rutaDocx, contenido = @contenido,
                    origen_texto = @origenTexto, sha256 = @sha256,
                    fecha_documento = COALESCE(@fechaDocumento, fecha_documento),
                    nombre_original = COALESCE(@nombreOriginal, nombre_original),
                    subtipo = COALESCE(@subtipo, subtipo)
                WHERE id = @previo;
                """, new { mes, rutaPdf, rutaDocx, contenido, origenTexto, sha256, fechaDocumento, nombreOriginal, subtipo, previo }, tx);
            id = previo;
            RegistroCambios.Registrar(c, tx, autor, "documentos", id, null, null, $"{tipo} actualizado: {rutaPdf ?? rutaDocx}");
        }
        else
        {
            id = c.ExecuteScalar<long>("""
                INSERT INTO documentos (paciente_id, tipo, mes, ruta_pdf, ruta_docx, contenido, origen_texto, sha256,
                                        fecha_documento, nombre_original, subtipo)
                VALUES (@pacienteId, @tipo, @mes, @rutaPdf, @rutaDocx, @contenido, @origenTexto, @sha256,
                        @fechaDocumento, @nombreOriginal, @subtipo)
                RETURNING id;
                """, new { pacienteId, tipo, mes, rutaPdf, rutaDocx, contenido, origenTexto, sha256, fechaDocumento, nombreOriginal, subtipo }, tx);
            RegistroCambios.Registrar(c, tx, autor, "documentos", id, null, null, $"{tipo} guardado: {rutaPdf ?? rutaDocx}");
        }

        tx.Commit();
        return id;
    }

    public IReadOnlyList<DocumentoGuardado> DePaciente(long pacienteId)
    {
        using var c = baseDatos.Abrir();
        return c.Query<DocumentoGuardado>("""
            SELECT id, paciente_id, ciclo_id, tipo, mes, ruta_pdf, ruta_docx, contenido, origen_texto, sha256, creado_en,
                   fecha_documento, nombre_original, subtipo
            FROM documentos WHERE paciente_id = @pacienteId
            ORDER BY mes DESC, id DESC;
            """, new { pacienteId }).ToList();
    }

    /// <summary>
    /// Consentimientos informados que se importaron como informe de pruebas (antes de la versión que los reconoce): por
    /// el nombre original o porque su texto dice «consentimiento informado». Se reclasifican y su archivo pasa a
    /// llamarse según su estándar («…Consentimiento»). Se hace una sola vez. Devuelve cuántos se corrigieron.
    /// </summary>
    public int CorregirConsentimientos(CarpetaDocumentos carpeta, RegistroPacientes pacientes)
    {
        var parametros = new Parametros(baseDatos);
        const string Hecho = "consentimientos_revisados";
        if (parametros.Obtener(Hecho) == "1") return 0;

        List<DocumentoGuardado> examenes;
        using (var c = baseDatos.Abrir())
            examenes = c.Query<DocumentoGuardado>("""
                SELECT id, paciente_id, ciclo_id, tipo, mes, ruta_pdf, ruta_docx, contenido, origen_texto, sha256, creado_en,
                       fecha_documento, nombre_original, subtipo
                FROM documentos WHERE tipo = 'EXAMEN';
                """).ToList();

        int corregidos = 0;
        foreach (var d in examenes)
        {
            bool esConsentimiento = Services.TextoUtil.Normalizar(d.NombreOriginal ?? "").Contains("consentimiento");
            if (!esConsentimiento && d.RutaPdf is { } pdf && carpeta.Existe(pdf))
            {
                try
                {
                    var lineas = new Services.PdfTextExtractor().ExtractLines(carpeta.Absoluta(pdf));
                    esConsentimiento = Services.ClasificadorDocumentos.EsConsentimiento(lineas.Select(l => Services.TextoUtil.Normalizar(l.Text)).ToList());
                }
                catch (Exception) { /* un PDF dañado se queda como estaba */ }
            }
            if (!esConsentimiento || pacientes.Obtener(d.PacienteId) is not { } paciente) continue;

            string? rutaPdf = d.RutaPdf, rutaDocx = d.RutaDocx;
            var actuales = new[] { d.RutaPdf, d.RutaDocx }.Where(r => r is not null && carpeta.Existe(r)).Cast<string>().ToList();
            if (actuales.Count > 0 && d.Mes is { } mes)
            {
                try
                {
                    var nuevas = carpeta.Renombrar(actuales, paciente, CarpetaDocumentos.Subcarpeta(ClaseDocumento.Consentimiento, mes),
                        new EstandaresNombre(baseDatos).Nombre(ClaseDocumento.Consentimiento, paciente, mes, d.FechaDocumento));
                    rutaPdf = nuevas.FirstOrDefault(r => r.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) ?? rutaPdf;
                    rutaDocx = nuevas.FirstOrDefault(r => r.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) ?? rutaDocx;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* queda el nombre anterior */ }
            }
            using var c = baseDatos.Abrir();
            c.Execute("UPDATE documentos SET tipo = 'CONSENTIMIENTO', ruta_pdf = @rutaPdf, ruta_docx = @rutaDocx WHERE id = @Id;",
                      new { rutaPdf, rutaDocx, d.Id });
            RegistroCambios.Registrar(c, null, AutorCambio.Importacion, "documentos", d.Id, "tipo", "EXAMEN", "CONSENTIMIENTO");
            corregidos++;
        }
        parametros.Guardar(Hecho, "1", AutorCambio.Importacion);
        return corregidos;
    }

    /// <summary>Todas las rutas relativas registradas: sirven para reconocer la carpeta si la movieron por fuera.</summary>
    public IReadOnlyList<string> TodasLasRutas()
    {
        using var c = baseDatos.Abrir();
        return c.Query<string>("""
            SELECT ruta_pdf FROM documentos WHERE ruta_pdf IS NOT NULL
            UNION SELECT ruta_docx FROM documentos WHERE ruta_docx IS NOT NULL;
            """).ToList();
    }
}
