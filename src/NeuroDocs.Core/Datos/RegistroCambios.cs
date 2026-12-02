using System.Data;
using Dapper;

namespace NeuroDocs.Datos;

/// <summary>Quién hizo un cambio: el profesional desde la app, una importación (Excel, .ics) o Claude vía MCP.</summary>
public enum AutorCambio { Usuario, Importacion, Claude }

public sealed record Cambio(
    long Id, string Fecha, string Autor, string Entidad, long EntidadId,
    string? Campo, string? ValorAnterior, string? ValorNuevo);

/// <summary>Historial en la tabla <c>cambios</c>: todo dato que se crea, corrige o borra queda anotado con su autor.</summary>
public static class RegistroCambios
{
    /// <param name="campo">Nulo cuando se crea o se borra el registro completo.</param>
    public static void Registrar(IDbConnection conexion, IDbTransaction? transaccion, AutorCambio autor,
                                 string entidad, long entidadId, string? campo,
                                 string? valorAnterior, string? valorNuevo)
    {
        conexion.Execute("""
            INSERT INTO cambios (autor, entidad, entidad_id, campo, valor_anterior, valor_nuevo)
            VALUES (@Autor, @Entidad, @EntidadId, @Campo, @ValorAnterior, @ValorNuevo);
            """,
            new
            {
                Autor = Codigo(autor),
                Entidad = entidad,
                EntidadId = entidadId,
                Campo = campo,
                ValorAnterior = valorAnterior,
                ValorNuevo = valorNuevo,
            },
            transaccion);
    }

    /// <summary>Cambios de un registro, del más antiguo al más reciente.</summary>
    public static IReadOnlyList<Cambio> Historial(IDbConnection conexion, string entidad, long entidadId) =>
        conexion.Query<Cambio>("""
            SELECT id, fecha, autor, entidad, entidad_id, campo, valor_anterior, valor_nuevo
            FROM cambios
            WHERE entidad = @entidad AND entidad_id = @entidadId
            ORDER BY id;
            """, new { entidad, entidadId }).ToList();

    /// <summary>Texto guardado en la columna <c>autor</c>: USUARIO, IMPORTACION, CLAUDE.</summary>
    public static string Codigo(AutorCambio autor) => autor.ToString().ToUpperInvariant();
}
