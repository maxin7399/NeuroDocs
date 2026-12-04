using NeuroDocs.Models;

namespace NeuroDocs.Datos;

/// <summary>Una columna de <c>pacientes</c> que se puede ver y editar, con su nombre en pantalla y su campo del ECC.</summary>
public sealed record CampoPaciente(string Columna, string Etiqueta, string? CampoEcc = null);

public static class ColumnasPaciente
{
    public const string TipoDocumento = "tipo_documento";
    public const string Documento = "documento";
    public const string Nombre = "nombre";
    public const string Edad = "edad";
    public const string Telefonos = "telefonos";
    public const string Diagnostico = "diagnostico";
    public const string Cie10 = "cie10";
    public const string Modalidad = "modalidad";
    public const string TipoCopago = "tipo_copago";
    public const string FechaInicio = "fecha_inicio";
    public const string FranjaHoraria = "franja_horaria";

    /// <summary>
    /// Lista blanca: solo estas columnas se leen y escriben desde los servicios (y en este orden se muestran).
    /// Los nombres de columna nunca vienen del usuario, así que se pueden poner en el SQL.
    /// </summary>
    public static readonly IReadOnlyList<CampoPaciente> Todas =
    [
        new(Nombre, "Nombre", CamposPaciente.Nombre),
        new(TipoDocumento, "Tipo de documento"),
        new(Documento, "Documento"),
        new("lugar_fecha_nacimiento", "Lugar y fecha de nacimiento", CamposPaciente.LugarFechaNacimiento),
        new(Edad, "Edad", CamposPaciente.Edad),
        new("genero", "Género", CamposPaciente.Genero),
        new("escolaridad", "Escolaridad", CamposPaciente.Escolaridad),
        new("lateralidad", "Lateralidad", CamposPaciente.Lateralidad),
        new("problemas_colegio", "Problemas en el colegio", CamposPaciente.ProblemasColegio),
        new("ocupacion", "Ocupación", CamposPaciente.Ocupacion),
        new("estado_civil", "Estado civil", CamposPaciente.EstadoCivil),
        new("direccion", "Dirección", CamposPaciente.Direccion),
        new(Telefonos, "Teléfonos", CamposPaciente.Telefonos),
        new("email", "Email", CamposPaciente.Email),
        new("remitido_por", "Remitido por", CamposPaciente.RemitidoPor),
        new("entidad", "Entidad", CamposPaciente.Entidad),
        new("tipo_vinculacion", "Tipo de vinculación", CamposPaciente.TipoVinculacion),
        new("acompanante", "Acompañante", CamposPaciente.Acompanante),
        new(Diagnostico, "Diagnóstico"),
        new(Cie10, "CIE-10"),
        new(Modalidad, "Modalidad"),
        new(TipoCopago, "Tipo de copago"),
        new(FechaInicio, "Fecha de inicio"),
        new(FranjaHoraria, "Franja horaria"),
    ];

    private static readonly Dictionary<string, CampoPaciente> PorColumna = Todas.ToDictionary(c => c.Columna);

    public static CampoPaciente? Buscar(string columna) => PorColumna.GetValueOrDefault(columna);
}

/// <summary>Un paciente guardado en la base.</summary>
public sealed class Paciente
{
    public required long Id { get; init; }
    public required IReadOnlyDictionary<string, string?> Valores { get; init; }
    /// <summary>Columnas que el profesional (o Claude) corrigió a mano: un PDF nunca las cambia sin preguntar.</summary>
    public required IReadOnlySet<string> CamposEditados { get; init; }
    /// <summary>De dónde salió el nombre guardado; null en los registrados antes de saberlo.</summary>
    public OrigenDato? NombreOrigen { get; init; }
    /// <summary>De dónde salió el diagnóstico guardado; null en los de antes de saberlo.</summary>
    public FuenteClinica? DiagnosticoOrigen { get; init; }
    public FuenteClinica? Cie10Origen { get; init; }
    /// <summary>Casilla «CI» del Excel de seguimiento: consentimiento informado firmado (null: el Excel no lo dice).</summary>
    public bool? ConsentimientoExcel { get; init; }

    public FuenteClinica? Fuente(string columna) => columna switch
    {
        ColumnasPaciente.Diagnostico => DiagnosticoOrigen,
        ColumnasPaciente.Cie10 => Cie10Origen,
        _ => null,
    };
    public required string CreadoEn { get; init; }
    public required string ActualizadoEn { get; init; }

    public string? this[string columna] => Valores.GetValueOrDefault(columna);

    public string Nombre => this[ColumnasPaciente.Nombre] ?? "";
    public string TipoDocumento => this[ColumnasPaciente.TipoDocumento] ?? "";
    public string Documento => this[ColumnasPaciente.Documento] ?? "";

    public override string ToString() => $"{Nombre} ({TipoDocumento} {Documento})";
}

/// <summary>
/// De dónde viene un dato, de menos a más confiable para el nombre: si dos fuentes lo escriben con una letra distinta,
/// manda la historia clínica, luego el correo de asignación (decisión del profesional, 4 de diciembre de 2026).
/// </summary>
public enum OrigenDato { Otro, Asignacion, Historia }

/// <summary>
/// De dónde viene el diagnóstico o el CIE-10, de menos a más confiable: historia clínica (ECC) > solicitud CUPS >
/// orden de cobro > otro (Excel). Decisión del profesional, 4 de diciembre de 2026.
/// </summary>
public enum FuenteClinica { Otro, OrdenCobro, Cups, Historia }

/// <summary>Un dato del PDF o del correo que no coincide con el guardado: no se aplica, se avisa.</summary>
public sealed record Diferencia(string Columna, string Etiqueta, string? ValorGuardado, string ValorNuevo, bool EditadoAMano);

/// <summary>Resultado de registrar o completar un paciente. Los errores previsibles van en <see cref="Error"/>.</summary>
public sealed record ResultadoRegistro(
    Paciente? Paciente,
    bool Nuevo,
    IReadOnlyList<string> Completados,
    IReadOnlyList<Diferencia> Diferencias,
    string? Error = null)
{
    public bool Exito => Error is null;

    public static ResultadoRegistro Fallo(string error) => new(null, false, [], [], error);
}
