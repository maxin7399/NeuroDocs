using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Los consentimientos informados que se importaron como informe de pruebas se corrigen una vez al abrir.</summary>
public class ConsentimientoTests : IDisposable
{
    private readonly CarpetaTemporal _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private Entorno Abrir() => Entorno.Real(_tmp.Archivo("neurodocs.db"), _tmp.Archivo("Pacientes"));

    [Fact]
    public void ImportadoComoExamen_PasaAConsentimiento_YSeRenombra()
    {
        long pacienteId, documentoId, examenId;
        using (var antes = Abrir())
        {
            var paciente = antes.Pacientes.Registrar(new DocumentoIdentidad("CC", "1234567890"),
                new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = "Laura Pérez Ríos" }, AutorCambio.Importacion).Paciente!;
            pacienteId = paciente.Id;
            string original = _tmp.Archivo("ci.pdf");
            File.WriteAllText(original, "%PDF ficticio");
            string ruta = antes.Documentos.CopiarAlExpediente([original], paciente, "2026-11", "LauraPerezRiosInformePruebas").Single();

            using var c = antes.BaseDatos.Abrir();
            documentoId = c.ExecuteScalar<long>("""
                INSERT INTO documentos (paciente_id, tipo, mes, ruta_pdf, nombre_original)
                VALUES (@pacienteId, 'EXAMEN', '2026-11', @ruta, 'Consentimiento informado Laura.pdf') RETURNING id;
                """, new { pacienteId, ruta });
            examenId = c.ExecuteScalar<long>("""
                INSERT INTO documentos (paciente_id, tipo, mes, nombre_original)
                VALUES (@pacienteId, 'EXAMEN', '2026-11', 'MoCA Laura.pdf') RETURNING id;
                """, new { pacienteId });
            // Como una base de antes de esta versión: la corrección aún no se hizo.
            c.Execute("DELETE FROM parametros WHERE clave = 'consentimientos_revisados';");
        }

        using var despues = Abrir();
        var documentos = despues.RegistroDocumentos.DePaciente(pacienteId);
        var ci = documentos.Single(d => d.Id == documentoId);
        Assert.Equal("CONSENTIMIENTO", ci.Tipo);
        Assert.EndsWith("LauraPérezRíosConsentimientoInformado.pdf", ci.RutaPdf);
        Assert.True(despues.Documentos.Existe(ci.RutaPdf));
        Assert.Equal("EXAMEN", documentos.Single(d => d.Id == examenId).Tipo);
    }
}
