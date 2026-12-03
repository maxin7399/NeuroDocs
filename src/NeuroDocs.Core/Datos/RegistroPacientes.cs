using System.Data;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>
/// Pacientes de la base: buscar, registrar desde los PDF o el correo de asignación y editar.
/// Regla: nada se pisa en silencio. Un dato vacío se completa; uno distinto vuelve como <see cref="Diferencia"/>
/// para que el profesional decida; los campos editados a mano no los cambia ningún PDF.
/// </summary>
public sealed class RegistroPacientes(BaseDatos baseDatos)
{
    private const string Ahora = "strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')";

    private static readonly HashSet<string> TiposDocumento = ["CC", "TI", "CE", "RC", "PA", "PT", "MS", "AS"];
    private static readonly HashSet<string> Copagos = ["EXENTO", "11.5", "17.3", "23"];

    // ───────────── Consultas ─────────────

    public Paciente? Obtener(long id)
    {
        using var c = baseDatos.Abrir();
        return Obtener(c, null, id);
    }

    public Paciente? ObtenerPorDocumento(DocumentoIdentidad documento)
    {
        using var c = baseDatos.Abrir();
        return ObtenerPorDocumento(c, null, documento);
    }

    /// <summary>Todos, por nombre.</summary>
    public IReadOnlyList<Paciente> Todos()
    {
        using var c = baseDatos.Abrir();
        return c.Query("SELECT * FROM pacientes ORDER BY nombre COLLATE NOCASE;").Select(Leer).ToList();
    }

    /// <summary>Por nombre (sin importar tildes ni mayúsculas, cualquier orden de palabras) o por número de documento.</summary>
    public IReadOnlyList<Paciente> Buscar(string texto, int maximo = 50)
    {
        if (string.IsNullOrWhiteSpace(texto)) return Todos().Take(maximo).ToList();

        string digitos = DocumentoIdentidad.SoloDigitos(texto);
        var palabras = TextoUtil.Normalizar(texto).Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // Son cientos de pacientes, no millones: filtrar en memoria permite ignorar tildes.
        return Todos()
            .Where(p => (digitos.Length >= 4 && p.Documento.Contains(digitos, StringComparison.Ordinal))
                        || palabras.All(TextoUtil.Normalizar(p.Nombre).Contains))
            .Take(maximo)
            .ToList();
    }

    // ───────────── Registro desde documentos ─────────────

    /// <summary>Registra o completa el paciente con lo leído del ECC y, si la hay, la orden.</summary>
    /// <param name="simular">Solo calcula qué pasaría (paciente nuevo, datos a completar, diferencias) sin guardar nada.</param>
    public ResultadoRegistro Sincronizar(DatosPaciente paciente, DatosOrden? orden, AutorCambio autor, bool simular = false)
    {
        DocumentoIdentidad? documento = null;
        if (paciente.Campos.TryGetValue(CamposPaciente.Identificacion, out var identificacion))
            DocumentoIdentidad.TryLeer(identificacion, out documento);
        if (documento is null && orden is { NumeroDocumento: { } numero, TipoDocumento: { } tipo })
            documento = new DocumentoIdentidad(tipo, numero);
        if (documento is null)
            return ResultadoRegistro.Fallo("No se encontró el tipo y número de documento del paciente.");

        var valores = new Dictionary<string, string?>();
        foreach (var campo in ColumnasPaciente.Todas.Where(c => c.CampoEcc is not null))
            valores[campo.Columna] = paciente.Campos.GetValueOrDefault(campo.CampoEcc!);

        string diagnostico = orden is null
            ? string.Join("; ", paciente.Diagnosticos.Select(d => d.TrimEnd().TrimEnd('.')))
            : ResolverDiagnostico.Texto(paciente, orden);
        valores[ColumnasPaciente.Diagnostico] = diagnostico;
        valores[ColumnasPaciente.Cie10] = Cie10.Normalizar(orden?.Cie10Codigo);
        valores[ColumnasPaciente.TipoCopago] = orden?.TipoCopago;

        return Registrar(documento, valores, autor, simular);
    }

    /// <summary>Crea el paciente con el correo de asignación pegado, o completa uno existente (mismo documento).</summary>
    public ResultadoRegistro RegistrarDesdeCorreo(string texto, AutorCambio autor)
    {
        if (!LectorCorreoAsignacion.TryLeer(texto, out var correo, out var error))
            return ResultadoRegistro.Fallo(error);

        return Registrar(correo.Paciente.Documento, new Dictionary<string, string?>
        {
            [ColumnasPaciente.Nombre] = correo.Paciente.Nombre,
            [ColumnasPaciente.Edad] = correo.Paciente.Edad,
            [ColumnasPaciente.Telefonos] = correo.Paciente.Telefonos,
            [ColumnasPaciente.Modalidad] = correo.Modalidad,
            [ColumnasPaciente.FechaInicio] = correo.FechaPrimeraCita?.ToString("yyyy-MM-dd"),
            [ColumnasPaciente.FranjaHoraria] = correo.FranjaHoraria,
        }, autor);
    }

    /// <summary>
    /// Núcleo del registro: crea el paciente si no existe; si existe completa lo vacío, mejora el formato
    /// (mayúsculas, tildes) de lo no editado y devuelve las diferencias sin aplicarlas.
    /// </summary>
    /// <param name="simular">Hace todo dentro de una transacción que se deshace: sirve para avisar antes de guardar.
    /// Si el paciente es nuevo, el resultado trae <see cref="ResultadoRegistro.Nuevo"/> y ningún paciente.</param>
    public ResultadoRegistro Registrar(DocumentoIdentidad documento, IReadOnlyDictionary<string, string?> valores,
                                       AutorCambio autor, bool simular = false)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        var resultado = RegistrarEn(c, tx, documento, valores, autor);
        if (simular || !resultado.Exito)
        {
            tx.Rollback();
            return resultado.Nuevo ? resultado with { Paciente = null } : resultado;
        }
        tx.Commit();
        return resultado;
    }

    /// <summary>
    /// <see cref="Registrar"/> dentro de una transacción ajena (la importación del calendario registra pacientes y
    /// citas juntos, y en la vista previa deshace todo). No confirma ni deshace la transacción.
    /// </summary>
    internal ResultadoRegistro RegistrarEn(IDbConnection c, IDbTransaction tx, DocumentoIdentidad documento,
                                           IReadOnlyDictionary<string, string?> valores, AutorCambio autor)
    {
        // Solo columnas conocidas, con valor y válidas (un dato raro de un PDF no impide registrar al paciente).
        var limpios = valores
            .Where(v => ColumnasPaciente.Buscar(v.Key) is not null && !string.IsNullOrWhiteSpace(v.Value))
            .Select(v => (v.Key, Valor: Normalizar(v.Key, v.Value)!))
            .Where(v => Validar(ColumnasPaciente.Buscar(v.Key)!, v.Valor, out _))
            .ToDictionary(v => v.Key, v => v.Valor);
        limpios[ColumnasPaciente.TipoDocumento] = documento.Tipo;
        limpios[ColumnasPaciente.Documento] = documento.Numero;

        var existente = ObtenerPorDocumento(c, tx, documento);
        if (existente is null)
        {
            if (!limpios.TryGetValue(ColumnasPaciente.Nombre, out var nombre))
                return ResultadoRegistro.Fallo("No se encontró el nombre del paciente.");

            string columnas = string.Join(", ", limpios.Keys);
            string parametros = string.Join(", ", limpios.Keys.Select(k => "@" + k));
            long id = c.ExecuteScalar<long>(
                $"INSERT INTO pacientes ({columnas}) VALUES ({parametros}) RETURNING id;",
                new DynamicParameters(limpios.ToDictionary(v => v.Key, v => (object?)v.Value)), tx);
            RegistroCambios.Registrar(c, tx, autor, "pacientes", id, null, null, $"Paciente creado: {nombre} ({documento})");
            return new ResultadoRegistro(Obtener(c, tx, id), true, [], []);
        }

        var completados = new List<string>();
        var diferencias = new List<Diferencia>();
        foreach (var (columna, nuevo) in limpios)
        {
            string? actual = existente[columna];
            bool editado = existente.CamposEditados.Contains(columna);
            var campo = ColumnasPaciente.Buscar(columna)!;

            if (string.IsNullOrWhiteSpace(actual))
            {
                Actualizar(c, tx, existente.Id, columna, nuevo);
                RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, null, nuevo);
                completados.Add(campo.Etiqueta);
            }
            else if (actual == nuevo)
            {
                // igual: nada que hacer
            }
            else if (TextoUtil.Normalizar(Normalizar(columna, actual)!) == TextoUtil.Normalizar(nuevo))
            {
                // Solo cambian mayúsculas o tildes ("LAURA PEREZ" → "Laura Pérez"): se toma el mejor escrito.
                // Un valor guardado antes de normalizarlo así ("Said Ahumada.") también se corrige.
                if (!editado && (Normalizar(columna, actual) != actual || TieneMejorFormato(nuevo, actual)))
                {
                    Actualizar(c, tx, existente.Id, columna, nuevo);
                    RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, actual, nuevo);
                }
            }
            else
            {
                diferencias.Add(new Diferencia(columna, campo.Etiqueta, actual, nuevo, editado));
            }
        }

        return new ResultadoRegistro(Obtener(c, tx, existente.Id), false, completados, diferencias);
    }

    /// <summary>El profesional aceptó los datos nuevos de un PDF o correo: se aplican y quedan en el historial.</summary>
    public int AplicarDiferencias(long pacienteId, IEnumerable<Diferencia> diferencias, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        int aplicadas = 0;
        foreach (var d in diferencias.Where(d => ColumnasPaciente.Buscar(d.Columna) is not null))
        {
            Actualizar(c, tx, pacienteId, d.Columna, d.ValorNuevo);
            RegistroCambios.Registrar(c, tx, autor, "pacientes", pacienteId, d.Columna, d.ValorGuardado, d.ValorNuevo);
            aplicadas++;
        }
        tx.Commit();
        return aplicadas;
    }

    // ───────────── Edición a mano ─────────────

    /// <summary>
    /// Cambia un dato y lo marca como editado a mano (salvo que lo haga una importación).
    /// Falso, con el motivo, si la columna no existe, el valor no es válido o el documento ya es de otro paciente.
    /// </summary>
    public bool TryEditar(long pacienteId, string columna, string? valor, AutorCambio autor, out string error)
    {
        error = "";
        var campo = ColumnasPaciente.Buscar(columna);
        if (campo is null)
        {
            error = $"El campo «{columna}» no existe.";
            return false;
        }

        string? nuevo = string.IsNullOrWhiteSpace(valor) ? null : Normalizar(columna, valor);
        if (!Validar(campo, nuevo, out error)) return false;

        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        var paciente = Obtener(c, tx, pacienteId);
        if (paciente is null)
        {
            error = "El paciente no existe.";
            return false;
        }

        string? anterior = paciente[columna];
        if (anterior == nuevo) return true;

        try
        {
            Actualizar(c, tx, pacienteId, columna, nuevo);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19) // restricción: documento repetido
        {
            error = "Ya hay otro paciente con ese tipo y número de documento.";
            return false;
        }

        if (autor != AutorCambio.Importacion && !paciente.CamposEditados.Contains(columna))
        {
            var editados = paciente.CamposEditados.Append(columna).Order(StringComparer.Ordinal).ToList();
            c.Execute("UPDATE pacientes SET campos_editados = @json WHERE id = @pacienteId;",
                      new { json = JsonSerializer.Serialize(editados), pacienteId }, tx);
        }
        RegistroCambios.Registrar(c, tx, autor, "pacientes", pacienteId, columna, anterior, nuevo);
        tx.Commit();
        return true;
    }

    // ───────────── Apoyo ─────────────

    private static Paciente? Obtener(IDbConnection c, IDbTransaction? tx, long id) =>
        c.Query("SELECT * FROM pacientes WHERE id = @id;", new { id }, tx).Select(Leer).FirstOrDefault();

    internal static Paciente? ObtenerPorDocumento(IDbConnection c, IDbTransaction? tx, DocumentoIdentidad d) =>
        c.Query("SELECT * FROM pacientes WHERE tipo_documento = @Tipo AND documento = @Numero;", d, tx)
         .Select(Leer).FirstOrDefault();

    private static Paciente Leer(dynamic fila)
    {
        var columnas = (IDictionary<string, object?>)fila;
        var valores = ColumnasPaciente.Todas.ToDictionary(
            c => c.Columna, c => columnas.TryGetValue(c.Columna, out var v) ? v?.ToString() : null);
        var editados = JsonSerializer.Deserialize<List<string>>((string?)columnas["campos_editados"] ?? "[]") ?? [];

        return new Paciente
        {
            Id = (long)columnas["id"]!,
            Valores = valores,
            CamposEditados = editados.ToHashSet(),
            CreadoEn = (string)columnas["creado_en"]!,
            ActualizadoEn = (string)columnas["actualizado_en"]!,
        };
    }

    private static void Actualizar(IDbConnection c, IDbTransaction tx, long id, string columna, string? valor)
    {
        // columna viene de la lista blanca de ColumnasPaciente, nunca del usuario.
        if (ColumnasPaciente.Buscar(columna) is null) throw new ArgumentException($"Columna no permitida: {columna}");
        c.Execute($"UPDATE pacientes SET {columna} = @valor, actualizado_en = {Ahora} WHERE id = @id;",
                  new { valor, id }, tx);
    }

    /// <summary>Formas estándar: CC, VIRTUAL, 11.5, F067, documento sin puntos, nombre sin el punto final del ECC, espacios recortados.</summary>
    private static string? Normalizar(string columna, string? valor)
    {
        if (valor is null) return null;
        string v = valor.Trim();
        return columna switch
        {
            ColumnasPaciente.TipoDocumento or ColumnasPaciente.Modalidad => v.ToUpperInvariant(),
            ColumnasPaciente.Documento => DocumentoIdentidad.SoloDigitos(v),
            ColumnasPaciente.Nombre => v.TrimEnd('.', ',', ';', ' '), // el ECC cierra cada campo con punto: «Nombre: Said Ahumada.»
            ColumnasPaciente.Cie10 => Services.Cie10.Normalizar(v) ?? v.ToUpperInvariant(),
            ColumnasPaciente.TipoCopago => TextoUtil.Normalizar(v).StartsWith("exent") ? "EXENTO" : v.Replace(',', '.').Replace("%", "").Trim(),
            _ => v,
        };
    }

    private static bool Validar(CampoPaciente campo, string? valor, out string error)
    {
        error = campo.Columna switch
        {
            ColumnasPaciente.Nombre or ColumnasPaciente.Documento or ColumnasPaciente.TipoDocumento when valor is null
                => $"«{campo.Etiqueta}» no puede quedar vacío.",
            ColumnasPaciente.TipoDocumento when !TiposDocumento.Contains(valor!)
                => $"Tipo de documento no válido: {valor}. Usa {string.Join(", ", TiposDocumento)}.",
            ColumnasPaciente.Modalidad when valor is not null and not ("PRESENCIAL" or "VIRTUAL")
                => "La modalidad debe ser PRESENCIAL o VIRTUAL.",
            ColumnasPaciente.TipoCopago when valor is not null && !Copagos.Contains(valor)
                => "El copago debe ser EXENTO, 11.5, 17.3 o 23.",
            ColumnasPaciente.FechaInicio when valor is not null && !DateOnly.TryParseExact(valor, "yyyy-MM-dd", out _)
                => "La fecha de inicio debe tener la forma AAAA-MM-DD.",
            _ => "",
        };
        return error.Length == 0;
    }

    /// <summary>Prefiere el texto con minúsculas y tildes ("Laura Pérez") sobre "LAURA PEREZ".</summary>
    private static bool TieneMejorFormato(string nuevo, string actual)
    {
        static int Puntos(string s) => s.Count(char.IsLower) + s.Count(ch => "áéíóúñÁÉÍÓÚÑ".Contains(ch)) * 3;
        return Puntos(nuevo) > Puntos(actual);
    }
}
