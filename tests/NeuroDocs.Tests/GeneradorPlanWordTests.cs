using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>El plan generado con la plantilla real del repositorio.</summary>
public class GeneradorPlanWordTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();

    public void Dispose() => _carpeta.Dispose();

    private static string Plantilla()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NeuroDocs.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "NeuroDocs", "Plantillas", "PlantillaPlanRehabilitacion.docx");
    }

    // PNG de 1×1 píxel: basta para la firma.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    [Fact]
    public void FirmaYNombre_QuedanJuntosAunqueLaListaSeaLarga()
    {
        var paciente = new DatosPaciente(new Dictionary<string, string> { [CamposPaciente.Nombre] = "Paciente Uno" },
                                         ["F 067 Trastorno cognoscitivo leve"]);
        var orden = new DatosOrden(default, "123", 10, 8, "F067", "Trastorno cognoscitivo leve");
        var firma = new Firma(Png, FormatoImagen.Png, 100, 40, ["M.Sc. Profesional Ficticia", "M.Sc. Neuropsicología", "TP 000000"]);
        var plan = new DatosPlan(paciente, orden, new DateOnly(2026, 12, 1),
            new FuncionesEvaluadas(["Orientación persona."], Enumerable.Range(1, 40).Select(i => $"Función {i}.").ToList()), firma);
        string ruta = _carpeta.Archivo("plan.docx");

        new GeneradorPlanWord().Generar(Plantilla(), ruta, plan);

        using var doc = WordprocessingDocument.Open(ruta, false);
        var parrafos = doc.MainDocumentPart!.Document.Body!.Descendants<Paragraph>().ToList();
        int imagen = parrafos.FindIndex(p => p.Descendants<Drawing>().Any(d => d.InnerXml.Contains("Firma")));
        Assert.True(imagen >= 0);
        var bloque = parrafos.Skip(imagen).Take(4).ToList();
        Assert.Equal("TP 000000", bloque[3].InnerText);
        // La imagen y las dos primeras líneas se conservan con la siguiente; la última no hace falta.
        Assert.All(bloque.Take(3), p => Assert.NotNull(p.ParagraphProperties?.KeepNext));
        Assert.Null(bloque[3].ParagraphProperties?.KeepNext);
    }
}
