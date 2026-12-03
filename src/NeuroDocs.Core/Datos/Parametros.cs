using System.Globalization;
using Dapper;

namespace NeuroDocs.Datos;

/// <summary>
/// Valores que el profesional puede cambiar en Configuración (tabla <c>parametros</c>): valor de la sesión,
/// sesiones del paquete por defecto, valor de cada copago, calendario de trabajo. Cada cambio queda en <c>cambios</c>.
/// </summary>
public sealed class Parametros(BaseDatos baseDatos)
{
    public const string ValorSesion = "valor_sesion";
    public const string SesionesPorDefecto = "sesiones_por_defecto";
    public const string CalendarioTrabajo = "calendario_trabajo";
    public const string AfectacionSevera = "afectacion_severa";

    /// <summary>Clave del valor en pesos de un copago: «copago_11.5».</summary>
    public static string Copago(string porcentaje) => $"copago_{porcentaje}";

    public string? Obtener(string clave)
    {
        using var c = baseDatos.Abrir();
        return c.ExecuteScalar<string?>("SELECT valor FROM parametros WHERE clave = @clave;", new { clave });
    }

    public decimal ObtenerNumero(string clave, decimal porDefecto) =>
        decimal.TryParse(Obtener(clave), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : porDefecto;

    public void Guardar(string clave, string? valor, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        string? anterior = c.ExecuteScalar<string?>("SELECT valor FROM parametros WHERE clave = @clave;", new { clave }, tx);
        if (anterior == valor) return;

        if (valor is null) c.Execute("DELETE FROM parametros WHERE clave = @clave;", new { clave }, tx);
        else c.Execute("INSERT INTO parametros (clave, valor) VALUES (@clave, @valor) ON CONFLICT (clave) DO UPDATE SET valor = excluded.valor;",
                       new { clave, valor }, tx);
        RegistroCambios.Registrar(c, tx, autor, "parametros", 0, clave, anterior, valor);
        tx.Commit();
    }

    /// <summary>Diagnósticos de afectación severa: los de Configuración o, si no hay, los de por defecto.</summary>
    public IReadOnlyList<Services.AfectacionSevera.Grupo> GruposSeveros() => Services.AfectacionSevera.Leer(Obtener(AfectacionSevera));

    /// <summary>Valor en pesos del copago de un mes («11.5» → 53.300); 0 si es exento o no se conoce.</summary>
    public decimal ValorCopago(string? tipoCopago) =>
        tipoCopago is null or "EXENTO" ? 0 : ObtenerNumero(Copago(tipoCopago), 0);
}
