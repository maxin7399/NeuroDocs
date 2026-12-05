using Dapper;
using Microsoft.Data.Sqlite;

namespace NeuroDocs.Datos;

/// <summary>Lo que hay en la base antes de vaciarla, para mostrarlo al pedir la confirmación.</summary>
public sealed record ResumenVaciado(int Pacientes, int Citas, int Ordenes, int Documentos)
{
    public bool Vacia => Pacientes + Citas + Ordenes + Documentos == 0;

    public string Texto() =>
        $"{Pacientes} paciente(s), {Citas} cita(s), {Ordenes} orden(es) y {Documentos} documento(s) registrados.";
}

/// <summary>
/// Deja la base como recién instalada para volver a importar desde cero: borra pacientes, citas, órdenes, documentos
/// registrados, meses, altas, importaciones y el historial de cambios. Conserva la tabla <c>parametros</c> (valor de la
/// sesión, copagos, sesiones por defecto, grupos severos, estándares de nombre y las marcas de lo que se corrige una
/// sola vez). No guarda copia aparte: es para empezar de nuevo cuando la base todavía no tiene trabajo real. Los
/// archivos de la carpeta de documentos no se tocan aquí (la ventana los manda a la Papelera antes).
/// </summary>
public sealed class VaciadoBase(BaseDatos baseDatos)
{
    public ResumenVaciado Contar()
    {
        using var c = baseDatos.Abrir();
        return new ResumenVaciado(
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM pacientes;"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM citas;"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM ordenes;"),
            c.ExecuteScalar<int>("SELECT COUNT(*) FROM documentos;"));
    }

    public void Vaciar()
    {
        // Una base nueva con las migraciones al día y los parámetros actuales se copia encima de la abierta (igual que
        // al restaurar una copia): funciona aunque haya otras conexiones abiertas a la base.
        string carpeta = Path.Combine(Path.GetTempPath(), "NeuroDocs-vacia-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(carpeta);
        string rutaVacia = Path.Combine(carpeta, BaseDatos.NombreArchivo);
        try
        {
            new BaseDatos(rutaVacia).Inicializar();

            using var actual = baseDatos.Abrir();
            var parametros = actual.Query<(string Clave, string? Valor)>("SELECT clave, valor FROM parametros;").ToList();

            using (var vacia = new SqliteConnection(new SqliteConnectionStringBuilder
                   { DataSource = rutaVacia, Pooling = false }.ToString()))
            {
                vacia.Open();
                using (var tx = vacia.BeginTransaction())
                {
                    vacia.Execute("DELETE FROM parametros;", transaction: tx);
                    foreach (var (clave, valor) in parametros)
                        vacia.Execute("INSERT INTO parametros (clave, valor) VALUES (@clave, @valor);", new { clave, valor }, tx);
                    tx.Commit();
                }
                vacia.BackupDatabase(actual);
            }
            baseDatos.Inicializar();
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // suelta el archivo temporal (lo abrió Inicializar con pool)
            try { Directory.Delete(carpeta, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* queda en Temp */ }
        }
    }
}
