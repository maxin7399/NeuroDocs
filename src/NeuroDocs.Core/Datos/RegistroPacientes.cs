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

        // Diagnóstico: historia clínica > CUPS > orden de cobro; CIE-10: CUPS > orden de cobro.
        var fuenteOrden = orden is null ? FuenteClinica.Otro : orden.Tipo == TipoOrden.OrdenCobro ? FuenteClinica.OrdenCobro : FuenteClinica.Cups;
        var fuentes = new Dictionary<string, FuenteClinica>
        {
            [ColumnasPaciente.Diagnostico] = paciente.Diagnosticos.Count > 0 ? FuenteClinica.Historia : fuenteOrden,
            [ColumnasPaciente.Cie10] = fuenteOrden,
        };
        return Registrar(documento, valores, autor, simular, OrigenDato.Historia, fuentes);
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
        }, autor, origen: OrigenDato.Asignacion);
    }

    /// <summary>
    /// Núcleo del registro: crea el paciente si no existe; si existe completa lo vacío, mejora el formato
    /// (mayúsculas, tildes) de lo no editado y devuelve las diferencias sin aplicarlas.
    /// </summary>
    /// <param name="simular">Hace todo dentro de una transacción que se deshace: sirve para avisar antes de guardar.
    /// Si el paciente es nuevo, el resultado trae <see cref="ResultadoRegistro.Nuevo"/> y ningún paciente.</param>
    /// <param name="origen">De dónde vienen los datos: decide qué nombre manda si difieren en una letra.</param>
    public ResultadoRegistro Registrar(DocumentoIdentidad documento, IReadOnlyDictionary<string, string?> valores,
                                       AutorCambio autor, bool simular = false, OrigenDato origen = OrigenDato.Otro,
                                       IReadOnlyDictionary<string, FuenteClinica>? fuentes = null)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        var resultado = RegistrarEn(c, tx, documento, valores, autor, origen, fuentes);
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
                                           IReadOnlyDictionary<string, string?> valores, AutorCambio autor,
                                           OrigenDato origen = OrigenDato.Otro,
                                           IReadOnlyDictionary<string, FuenteClinica>? fuentes = null)
    {
        FuenteClinica Fuente(string columna) => fuentes?.GetValueOrDefault(columna) ?? FuenteClinica.Otro;
        // Solo columnas conocidas, con valor y válidas (un dato raro de un PDF no impide registrar al paciente).
        var limpios = valores
            .Where(v => ColumnasPaciente.Buscar(v.Key) is not null && !string.IsNullOrWhiteSpace(v.Value))
            .Select(v => (v.Key, Valor: Normalizar(v.Key, v.Value)!))
            .Where(v => Validar(ColumnasPaciente.Buscar(v.Key)!, v.Valor, out _))
            .ToDictionary(v => v.Key, v => v.Valor);
        limpios[ColumnasPaciente.TipoDocumento] = documento.Tipo;
        limpios[ColumnasPaciente.Documento] = documento.Numero;

        var existente = ObtenerPorDocumento(c, tx, documento);
        var completados = new List<string>();
        if (existente is null && MismaPersonaConOtroTipo(c, tx, documento, limpios) is { } mismaPersona)
        {
            // T.I. y C.C. con el mismo número: es la misma persona. Mayor de edad, queda con C.C. (decisión del
            // profesional, 4 de diciembre de 2026); un documento viejo con T.I. no le devuelve la tarjeta.
            limpios[ColumnasPaciente.TipoDocumento] = "CC";
            if (mismaPersona.TipoDocumento != "CC")
            {
                Actualizar(c, tx, mismaPersona.Id, ColumnasPaciente.TipoDocumento, "CC");
                RegistroCambios.Registrar(c, tx, autor, "pacientes", mismaPersona.Id, ColumnasPaciente.TipoDocumento,
                                          mismaPersona.TipoDocumento, "CC");
                completados.Add("Tipo de documento (T.I. → C.C.: ya es mayor de edad)");
                mismaPersona = Obtener(c, tx, mismaPersona.Id)!;
            }
            existente = mismaPersona;
        }
        if (existente is null)
        {
            if (!limpios.TryGetValue(ColumnasPaciente.Nombre, out var nombre))
                return ResultadoRegistro.Fallo("No se encontró el nombre del paciente.");

            string columnas = string.Join(", ", limpios.Keys);
            string parametros = string.Join(", ", limpios.Keys.Select(k => "@" + k));
            var datos = new DynamicParameters(limpios.ToDictionary(v => v.Key, v => (object?)v.Value));
            datos.Add("nombre_origen", CodigoOrigen(origen));
            datos.Add("diagnostico_origen", limpios.ContainsKey(ColumnasPaciente.Diagnostico) ? CodigoFuente(Fuente(ColumnasPaciente.Diagnostico)) : null);
            datos.Add("cie10_origen", limpios.ContainsKey(ColumnasPaciente.Cie10) ? CodigoFuente(Fuente(ColumnasPaciente.Cie10)) : null);
            long id = c.ExecuteScalar<long>(
                $"INSERT INTO pacientes ({columnas}, nombre_origen, diagnostico_origen, cie10_origen) " +
                $"VALUES ({parametros}, @nombre_origen, @diagnostico_origen, @cie10_origen) RETURNING id;", datos, tx);
            RegistroCambios.Registrar(c, tx, autor, "pacientes", id, null, null, $"Paciente creado: {nombre} ({documento})");
            return new ResultadoRegistro(Obtener(c, tx, id), true, [], []);
        }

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
                if (EsClinica(columna)) ActualizarFuente(c, tx, existente.Id, columna, Fuente(columna));
            }
            else if (actual == nuevo || (EsClinica(columna) && ToleranciaDatos.Clave(actual) == ToleranciaDatos.Clave(nuevo)))
            {
                // Igual (o solo cambia el formato): si ahora viene de una fuente más confiable, se anota.
                if (EsClinica(columna) && Fuente(columna) > (existente.Fuente(columna) ?? FuenteClinica.Otro))
                    ActualizarFuente(c, tx, existente.Id, columna, Fuente(columna));
            }
            else if (EsClinica(columna) && !editado && MandaLaFuente(columna, Fuente(columna), existente.Fuente(columna)) is { } manda)
            {
                // Diagnóstico y CIE-10 distintos: decide la fuente (historia clínica > CUPS > orden de cobro), sin preguntar.
                if (manda == Prioridad.Nuevo)
                {
                    Actualizar(c, tx, existente.Id, columna, nuevo);
                    ActualizarFuente(c, tx, existente.Id, columna, Fuente(columna));
                    RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, actual, nuevo);
                    completados.Add($"{campo.Etiqueta} (según {NombreFuente(Fuente(columna))})");
                }
            }
            else if (ToleranciaDatos.Clave(Normalizar(columna, actual)!) == ToleranciaDatos.Clave(nuevo))
            {
                // Solo cambian mayúsculas, tildes, espacios o signos ("LAURA PEREZ" → "Laura Pérez", "300-1234" → "3001234"):
                // no se pregunta; se toma el mejor escrito. Un valor guardado sin normalizar ("Said Ahumada.") también se corrige.
                if (!editado && (Normalizar(columna, actual) != actual || TieneMejorFormato(nuevo, actual)))
                {
                    Actualizar(c, tx, existente.Id, columna, nuevo);
                    RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, actual, nuevo);
                }
            }
            else if (columna == ColumnasPaciente.Telefonos
                     && ToleranciaDatos.CompararTelefonos(actual, nuevo) is var tel && tel != ToleranciaDatos.ComparacionTelefonos.Distintos)
            {
                // Los mismos números en otro orden o formato: nada. Números nuevos además de los guardados: se agregan
                // (no se pierde ninguno), salvo que el dato se haya corregido a mano.
                if (tel == ToleranciaDatos.ComparacionTelefonos.NuevoAgregaNumeros)
                {
                    if (editado)
                    {
                        diferencias.Add(new Diferencia(columna, campo.Etiqueta, actual, nuevo, editado));
                    }
                    else
                    {
                        string unidos = ToleranciaDatos.UnirTelefonos(actual, nuevo);
                        Actualizar(c, tx, existente.Id, columna, unidos);
                        RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, actual, unidos);
                        completados.Add($"{campo.Etiqueta} (número nuevo)");
                    }
                }
            }
            else if (columna == ColumnasPaciente.Edad && ToleranciaDatos.Anios(actual) is int guardada
                     && ToleranciaDatos.Anios(nuevo) is int leida)
            {
                // La edad se decide con la fecha de nacimiento: se queda la que coincide con la calculada hoy.
                int? calculada = EdadCalculada(limpios, existente);
                if (guardada == leida || guardada == calculada)
                {
                    // Misma edad escrita distinto («48A» y «48 años») o lo guardado ya es lo correcto.
                    if (!editado && guardada == leida && nuevo.Length > actual.Length)
                    {
                        Actualizar(c, tx, existente.Id, columna, nuevo);
                        RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, actual, nuevo);
                    }
                }
                else if (leida == calculada && !editado)
                {
                    Actualizar(c, tx, existente.Id, columna, nuevo);
                    RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, actual, nuevo);
                    completados.Add($"{campo.Etiqueta} (según la fecha de nacimiento)");
                }
                else
                {
                    diferencias.Add(new Diferencia(columna, campo.Etiqueta, actual, nuevo, editado));
                }
            }
            else if (columna == ColumnasPaciente.Nombre && !editado && ToleranciaDatos.NombresParecidos(actual, nuevo))
            {
                // El mismo nombre con una letra distinta o sin un apellido: manda la fuente más confiable, sin preguntar.
                switch (QuienManda(origen, existente.NombreOrigen))
                {
                    case Prioridad.Nuevo:
                        Actualizar(c, tx, existente.Id, columna, nuevo);
                        ActualizarOrigenNombre(c, tx, existente.Id, origen);
                        RegistroCambios.Registrar(c, tx, autor, "pacientes", existente.Id, columna, actual, nuevo);
                        completados.Add(origen == OrigenDato.Historia
                            ? $"{campo.Etiqueta} (según la historia clínica)"
                            : $"{campo.Etiqueta} (según el correo de asignación)");
                        break;
                    case Prioridad.Guardado:
                        break;
                    default:
                        diferencias.Add(new Diferencia(columna, campo.Etiqueta, actual, nuevo, editado));
                        break;
                }
            }
            else
            {
                diferencias.Add(new Diferencia(columna, campo.Etiqueta, actual, nuevo, editado));
            }
        }

        // Mismo nombre, pero ahora de una fuente más confiable: se anota para las próximas comparaciones.
        if (limpios.TryGetValue(ColumnasPaciente.Nombre, out var nombreNuevo)
            && ToleranciaDatos.Clave(existente.Nombre) == ToleranciaDatos.Clave(nombreNuevo)
            && origen > (existente.NombreOrigen ?? OrigenDato.Otro) && origen != OrigenDato.Otro)
            ActualizarOrigenNombre(c, tx, existente.Id, origen);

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

    private enum Prioridad { Nuevo, Guardado, Preguntar }

    private static bool EsClinica(string columna) => columna is ColumnasPaciente.Diagnostico or ColumnasPaciente.Cie10;

    /// <summary>
    /// Entre dos diagnósticos (o CIE-10) distintos: el de la fuente más confiable. Si no se sabe de dónde salió el
    /// guardado (pacientes de antes), solo la mejor fuente posible lo reemplaza: la historia clínica para el
    /// diagnóstico y la CUPS para el CIE-10. Null: se pregunta (dos fuentes del mismo nivel, o no se sabe).
    /// </summary>
    private static Prioridad? MandaLaFuente(string columna, FuenteClinica nueva, FuenteClinica? guardada)
    {
        var mejor = columna == ColumnasPaciente.Diagnostico ? FuenteClinica.Historia : FuenteClinica.Cups;
        if (guardada is null) return nueva == mejor ? Prioridad.Nuevo : null;
        if (nueva > guardada) return Prioridad.Nuevo;
        if (nueva < guardada) return Prioridad.Guardado;
        return null;
    }

    private static string NombreFuente(FuenteClinica f) => f switch
    {
        FuenteClinica.Historia => "la historia clínica",
        FuenteClinica.Cups => "la solicitud CUPS",
        FuenteClinica.OrdenCobro => "la orden de cobro",
        _ => "otra fuente",
    };

    private static void ActualizarFuente(IDbConnection c, IDbTransaction tx, long id, string columna, FuenteClinica fuente)
    {
        string col = columna == ColumnasPaciente.Diagnostico ? "diagnostico_origen" : "cie10_origen";
        c.Execute($"UPDATE pacientes SET {col} = @f WHERE id = @id;", new { f = CodigoFuente(fuente), id }, tx);
    }

    internal static string CodigoFuente(FuenteClinica f) => f switch
    {
        FuenteClinica.Historia => "HISTORIA",
        FuenteClinica.Cups => "CUPS",
        FuenteClinica.OrdenCobro => "COBRO",
        _ => "OTRO",
    };

    internal static FuenteClinica? LeerFuente(string? codigo) => codigo switch
    {
        "HISTORIA" => FuenteClinica.Historia,
        "CUPS" => FuenteClinica.Cups,
        "COBRO" => FuenteClinica.OrdenCobro,
        "OTRO" => FuenteClinica.Otro,
        _ => null,
    };

    /// <summary>
    /// Entre dos nombres parecidos: la historia clínica manda sobre todo; el correo de asignación sobre el Excel y el
    /// calendario. Si no se sabe de dónde salió el guardado (pacientes de antes), solo la historia clínica lo reemplaza.
    /// Dos fuentes del mismo nivel que no coinciden se preguntan.
    /// </summary>
    /// <summary>Años cumplidos hoy según la fecha de nacimiento (la del documento o la guardada); null si no hay.</summary>
    private static int? EdadCalculada(IReadOnlyDictionary<string, string> limpios, Paciente? existente)
    {
        var nacimiento = ToleranciaDatos.FechaNacimiento(limpios.GetValueOrDefault(ColumnaNacimiento))
                         ?? ToleranciaDatos.FechaNacimiento(existente?[ColumnaNacimiento]);
        return nacimiento is { } n ? ToleranciaDatos.EdadEn(n, DateOnly.FromDateTime(DateTime.Today)) : null;
    }

    private const string ColumnaNacimiento = "lugar_fecha_nacimiento";

    /// <summary>
    /// El paciente guardado con el mismo número y la otra de T.I. / C.C., si es mayor de edad (por la fecha de
    /// nacimiento o, si no la hay, por alguna de las edades conocidas). Si es menor o no se sabe, null: se pregunta.
    /// </summary>
    private Paciente? MismaPersonaConOtroTipo(IDbConnection c, IDbTransaction tx, DocumentoIdentidad documento,
                                              IReadOnlyDictionary<string, string> limpios)
    {
        string? otro = documento.Tipo switch { "CC" => "TI", "TI" => "CC", _ => null };
        if (otro is null || ObtenerPorDocumento(c, tx, new DocumentoIdentidad(otro, documento.Numero)) is not { } guardado)
            return null;
        return EsMayorDeEdad(limpios, guardado) ? guardado : null;
    }

    /// <summary>Mayor de edad hoy: por la fecha de nacimiento; sin ella, si el documento o lo guardado dicen 18 o más.</summary>
    private static bool EsMayorDeEdad(IReadOnlyDictionary<string, string> limpios, Paciente? guardado)
    {
        if (EdadCalculada(limpios, guardado) is int calculada) return calculada >= 18;
        return new[] { limpios.GetValueOrDefault(ColumnasPaciente.Edad), guardado?[ColumnasPaciente.Edad] }
            .Any(e => ToleranciaDatos.Anios(e) >= 18);
    }

    private static Prioridad QuienManda(OrigenDato nuevo, OrigenDato? guardado) => (nuevo, guardado) switch
    {
        (OrigenDato.Historia, not OrigenDato.Historia) => Prioridad.Nuevo,
        (OrigenDato.Asignacion, OrigenDato.Otro) => Prioridad.Nuevo,
        (_, { } g) when g > nuevo => Prioridad.Guardado,
        _ => Prioridad.Preguntar,
    };

    private static void ActualizarOrigenNombre(IDbConnection c, IDbTransaction tx, long id, OrigenDato origen) =>
        c.Execute("UPDATE pacientes SET nombre_origen = @origen WHERE id = @id;", new { origen = CodigoOrigen(origen), id }, tx);

    private static string CodigoOrigen(OrigenDato origen) => origen switch
    {
        OrigenDato.Historia => "HISTORIA",
        OrigenDato.Asignacion => "ASIGNACION",
        _ => "OTRO",
    };

    private static OrigenDato? LeerOrigen(string? codigo) => codigo switch
    {
        "HISTORIA" => OrigenDato.Historia,
        "ASIGNACION" => OrigenDato.Asignacion,
        "OTRO" => OrigenDato.Otro,
        _ => null,
    };

    /// <summary>
    /// Deja todos los nombres guardados con el mismo formato («Laura Marcela Pérez Ríos»). Solo cambia mayúsculas y
    /// espacios: nunca letras, y nunca toca los archivos. Devuelve cuántos cambió.
    /// </summary>
    public int UnificarFormatoNombres()
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        int cambiados = 0;
        foreach (var (id, nombre) in c.Query<(long Id, string Nombre)>("SELECT id, nombre FROM pacientes;", transaction: tx).ToList())
        {
            string formato = Normalizar(ColumnasPaciente.Nombre, nombre)!;
            if (formato == nombre) continue;
            Actualizar(c, tx, id, ColumnasPaciente.Nombre, formato);
            RegistroCambios.Registrar(c, tx, AutorCambio.Importacion, "pacientes", id, ColumnasPaciente.Nombre, nombre, formato);
            cambiados++;
        }
        tx.Commit();
        return cambiados;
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
            NombreOrigen = columnas.TryGetValue("nombre_origen", out var origen) ? LeerOrigen(origen as string) : null,
            DiagnosticoOrigen = columnas.TryGetValue("diagnostico_origen", out var dx) ? LeerFuente(dx as string) : null,
            Cie10Origen = columnas.TryGetValue("cie10_origen", out var cie) ? LeerFuente(cie as string) : null,
            ConsentimientoExcel = columnas.TryGetValue("consentimiento_excel", out var ci) && ci is long n ? n == 1 : null,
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
            // El ECC cierra cada campo con punto («Nombre: Said Ahumada.»); en la base, un solo formato: «Said Ahumada».
            ColumnasPaciente.Nombre => ToleranciaDatos.NombrePropio(v.TrimEnd('.', ',', ';', ' ')),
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
