# Pendientes de NeuroDocs

Estado al 1 de diciembre de 2026: **versión 1.5.0 publicada** (fase 1 completa: base de pacientes, órdenes, expediente de documentos, copias de seguridad, modo de prueba y módulo Pacientes). Detalle de la fase 1 en [Plan-Fase1-BaseDeDatos.md](Plan-Fase1-BaseDeDatos.md).

## 1. Entrega de la 1.5.0

- [ ] Entregar `publish/NeuroDocs-1.5.0.zip` al profesional y que la use unos días con pacientes reales antes de empezar la fase 2.
- [ ] Pedirle que elija una carpeta de copias de seguridad en Configuración (idealmente en Google Drive).
- [ ] Recoger lo que no le sirva del registro de pacientes y órdenes (es la base de todo lo que sigue).
- [ ] Probar en su equipo lo que no se pudo probar aquí: generar un plan y un informe con pacientes reales, «Guardar en la base», «Nuevo plan» desde la ficha, mover la carpeta de documentos y restaurar una copia.

## 2. Preguntas para el profesional

Necesarias para la fase 2 (seguimiento mensual):

1. **Mes de la orden de cobro.** ¿Las órdenes que pide el día 20 corresponden al mes siguiente? En la orden de muestra la fecha de expedición era mayo y se usó en octubre: ¿la primera orden de un ciclo se expide antes de empezar? (Hoy la app toma el mes de «Emisión del plan».)
2. **Copago.** ¿Se paga una vez por mes o una vez por ciclo de tratamiento?
3. **Colores del Excel.** ¿Qué significa realmente cada color? (Las respuestas del cuestionario parecían redactadas a partir del Excel; confirmar de viva voz.)
4. **Calendario.** Un archivo `.ics` exportado de su Google Calendar, para la importación de citas.
5. **Excel de diciembre**, cuando lo tenga, para probar la importación con dos meses.

Necesarias para la fase 3 (cobro):

6. ¿Qué va en la fila **OTROS** de la relación?
7. ¿Por qué las columnas **COPAGO** y **A FACTURAR** de la relación administrativa están vacías? ¿Se llenan después o no se usan?
8. ¿El número de la **cuenta de cobro** es un consecutivo mensual? ¿Desde qué número sigue?
9. ¿La cuenta de cobro en PDF **va firmada**? ¿Con qué firma?
10. El **correo que le envía a la Dra.** con la cuenta de cobro (un ejemplo, para generarlo igual).

## 3. Próximas fases

- **Fase 2, seguimiento mensual:** citas y asistencia (S1–S5), reposiciones, evoluciones subidas a SURA, pausas, tiempo de tratamiento automático, importación del Excel y del `.ics` (la línea del paciente ya se lee con `LineaPaciente`).
- **Fase 3, cobro:** relación de cuenta de cobro (días 1–31), cuenta de cobro, relación administrativa, PILA (IBC 40 %, pensión 16 %, salud 12,5 %, ARL III 2,436 %, redondeo al 100 superior), informes finales en lote.
- **Fase 4, alertas:** órdenes por pedir (día 20), órdenes por vencer («válido hasta»), evoluciones sin subir, pacientes sin citas.
- **Fase 5, MCP para Claude:** que Claude haga casi todo lo que se hace a mano (incluida la redacción de planes e informes, con Gemini de respaldo) y correos vía Gmail al paciente con copia oculta a gerencia.
- **Fase 6, Mac** (Avalonia), cuando el profesional cambie de equipo.
- **Al final:** búsqueda global y dashboard profesional.

## 4. Pendientes técnicos (sin urgencia)

- Log de errores en `%AppData%\NeuroDocs`.
- Botón «Usar la historia clínica» como informe para la IA.
- Calcular la edad desde la fecha de nacimiento (hoy un ECC con otra edad aparece como «dato distinto»).
- `FirmaExtractor` usa `IPdfImage.Bounds`, obsoleto en PdfPig: pasar a `BoundingBox`.
- Quitar la referencia a `System.Security.Cryptography.ProtectedData` (advertencia NU1510: ya viene con .NET).
- El informe final se guarda con «EVM» en el nombre del archivo, como la evolución mensual; decidir con el profesional si quiere otro nombre.
- MVVM y modelos de respaldo para Gemini.
