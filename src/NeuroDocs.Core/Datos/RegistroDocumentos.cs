using Dapper;

namespace NeuroDocs.Datos;

/// <summary>Clase de documento del expediente (columna <c>documentos.tipo</c>).</summary>
public enum ClaseDocumento { Ecc, Cups, OrdenCobro, Examen, Plan, Evolucion, Final }

/// <summary>Quién redactó el texto de un documento generado.</summary>
public enum OrigenTexto { Gemini, Claude, Manual }

public sealed record DocumentoGuardado(
    long Id, long PacienteId, long? CicloId, string Tipo, string? Mes, string? RutaPdf, string? RutaDocx,
    string? Contenido, string? OrigenTexto, string? Sha256, string CreadoEn,
    string? FechaDocumento = null, string? NombreOriginal = null);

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
    public long Registrar(long pacienteId, ClaseDocumento clase, string? mes, string? rutaPdf, string? rutaDocx,
                          string? sha256, AutorCambio autor, string? contenido = null, OrigenTexto? origen = null,
                          string? fechaDocumento = null, string? nombreOriginal = null)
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
                    nombre_original = COALESCE(@nombreOriginal, nombre_original)
                WHERE id = @previo;
                """, new { mes, rutaPdf, rutaDocx, contenido, origenTexto, sha256, fechaDocumento, nombreOriginal, previo }, tx);
            id = previo;
            RegistroCambios.Registrar(c, tx, autor, "documentos", id, null, null, $"{tipo} actualizado: {rutaPdf ?? rutaDocx}");
        }
        else
        {
            id = c.ExecuteScalar<long>("""
                INSERT INTO documentos (paciente_id, tipo, mes, ruta_pdf, ruta_docx, contenido, origen_texto, sha256,
                                        fecha_documento, nombre_original)
                VALUES (@pacienteId, @tipo, @mes, @rutaPdf, @rutaDocx, @contenido, @origenTexto, @sha256,
                        @fechaDocumento, @nombreOriginal)
                RETURNING id;
                """, new { pacienteId, tipo, mes, rutaPdf, rutaDocx, contenido, origenTexto, sha256, fechaDocumento, nombreOriginal }, tx);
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
                   fecha_documento, nombre_original
            FROM documentos WHERE paciente_id = @pacienteId
            ORDER BY mes DESC, id DESC;
            """, new { pacienteId }).ToList();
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
