# Fase 1 — Base de datos de pacientes y documentos

Objetivo: que cada paciente, orden y documento que pasa por NeuroDocs quede guardado solo, en una base local, sin copiar Excel. Es la base sobre la que se construirán el seguimiento mensual (fase 2), la cuenta de cobro (fase 3), las alertas (fase 4) y el MCP para Claude (fase 5).

Al terminar la fase 1, el profesional podrá:

- cargar los PDF como hoy y que el paciente, su orden y los documentos generados queden registrados;
- ver la lista de pacientes, buscar, abrir la ficha de cada uno y editar cualquier dato;
- crear un paciente nuevo pegando el correo de asignación;
- saber al instante si una orden de cobro ya se usó (orden repetida = atención que no se paga);
- tener el diagnóstico aunque la orden de cobro solo traiga el código CIE-10;
- elegir la carpeta donde se guardan los documentos y moverla cuando quiera;
- tener copias de seguridad automáticas y restaurarlas;
- usar un modo de prueba que no guarda nada, para probar o mostrar la app.

Fuera de esta fase: citas y asistencia, pausas, tiempo de tratamiento, importación del Excel y del .ics (fase 2); cuenta de cobro y PILA (fase 3); alertas (fase 4); MCP (fase 5); Mac (fase 6).

---

## Principios de diseño

1. **Biblioteca sin WPF.** Todo lo nuevo va en `NeuroDocs.Core` (`net10.0`, sin `-windows`). La app WPF, el futuro MCP y una futura versión para Mac usan la misma biblioteca.
2. **Cada acción es un servicio.** Registrar un paciente, cargar una orden, guardar un documento, mover la carpeta, hacer una copia: métodos de servicios en `Core`. La pantalla solo los llama. El MCP llamará a los mismos (de ahí que Claude podrá hacer «casi todo»).
3. **Todo cambio queda registrado** con su autor (`Usuario`, `Importacion`, `Claude`) en la tabla `cambios`.
4. **Nada se pisa en silencio.** Si un PDF nuevo trae un dato distinto al guardado, se avisa en amarillo y el profesional decide. Los datos editados a mano tienen prioridad.
5. **Rutas relativas.** La base guarda las rutas relativas a la carpeta de documentos; cambiar la carpeta no toca la base.
6. **Los errores previsibles no son excepciones** (mismo patrón TryParse que ya usa la app): orden repetida, paciente distinto, carpeta no encontrada.

---

## Paso 0 — Separar la biblioteca `NeuroDocs.Core`

> **Hecho** (2026-12-01). `InfoAplicacion` también se quedó en la app (lee la versión del ensamblado del ejecutable). `ClasificadorFuncionesGemini` recibe el lector de informes por parámetro, y `AjustesUsuario.CargarGemini()` reemplaza a `ConfiguracionGemini.Cargar()`.

Mover sin cambiar comportamiento (se conservan los namespaces `NeuroDocs.Models` y `NeuroDocs.Services` para no tocar el resto del código):

| Va a `Core` (multiplataforma) | Se queda en la app WPF (solo Windows) |
|---|---|
| `Models/*` | `AjustesUsuario` (DPAPI) |
| `PdfTextExtractor`, `HistoriaClinicaParser`, `OrdenServicioParser`, `OrdenCobroParser`, `LectorOrden`, `ValidadorDocumentos`, `CombinadorExamenes` | `ConvertidorPdfWord` (COM de Word) |
| `GeneradorPlanWord`, `GeneradorInformeWord`, `WordUtil` (OpenXml) | `LectorEvaluacion` (lee RTF con WPF) |
| `ClienteGemini`, `ClasificadorFuncionesGemini`, `RedactorInformeGemini`, `ConfiguracionGemini`* | `FirmaExtractor` + `RecorteFirma` (imágenes con WPF) |
| `FormatoFecha`, `TextoUtil`, `ListaTexto`, `ResolverDiagnostico`, `ContrasenaAcceso` | Ventanas, controles, animaciones |

\* `ConfiguracionGemini.Cargar()` lee `AjustesUsuario`: se separa la lectura (queda en la app) del objeto de configuración (va a `Core`).

- `NeuroDocs.slnx` incluye el proyecto nuevo; la app y los tests lo referencian.
- Criterio de listo: `dotnet build` y `dotnet test` en verde, la app hace exactamente lo mismo que antes.

## Paso 1 — Base SQLite, migraciones y registro de cambios

- Paquetes: `Microsoft.Data.Sqlite` y `Dapper` (SQL simple y legible).
- Archivo: `%AppData%\NeuroDocs\neurodocs.db`, junto a `configuracion.json`. Modo WAL (permite que la app y el futuro MCP la usen a la vez) y claves foráneas activadas.
- **Migraciones numeradas** (`Migraciones/001_inicial.sql`, `002_...`) incrustadas en `Core`. Al abrir la base se aplican las que falten, dentro de una transacción, y **antes se hace una copia** de la base. La tabla `version_esquema` guarda cuál se aplicó.
- Clase `BaseDatos` (abre la conexión, aplica migraciones) y `RegistroCambios` (escribe en `cambios`).

### Esquema de la fase 1

```
pacientes
  id, tipo_documento (CC/TI/CE/RC/PA), documento  -- UNIQUE(tipo_documento, documento)
  nombre, lugar_fecha_nacimiento, edad, genero, escolaridad, lateralidad,
  problemas_colegio, ocupacion, estado_civil, direccion, telefonos, email,
  remitido_por, entidad, tipo_vinculacion, acompanante,
  diagnostico, cie10,                     -- el diagnóstico vigente
  modalidad (PRESENCIAL/VIRTUAL), tipo_copago (EXENTO/11.5/17.3/23),
  fecha_inicio, franja_horaria,           -- del correo de asignación
  campos_editados (JSON)                  -- campos que el profesional corrigió a mano
  creado_en, actualizado_en

ciclos                                    -- un tratamiento: de la CUPS al alta
  id, paciente_id, fecha_inicio, meses_autorizados, sesiones_mensuales,
  estado (ACTIVO/ALTA), fecha_alta

ordenes
  id, paciente_id, ciclo_id, tipo (CUPS/COBRO),
  numero                                  -- "2696-000000001"; UNIQUE cuando no es nulo
  fecha_orden, mes (AAAA-MM al que corresponde),
  sesiones_mes, meses, cantidad_autorizada, cie10,
  documento_id (el PDF guardado), creado_en

documentos
  id, paciente_id, ciclo_id,
  tipo (ECC/CUPS/ORDEN_COBRO/EXAMEN/PLAN/EVOLUCION/FINAL),
  mes (AAAA-MM), ruta_pdf, ruta_docx      -- relativas a la carpeta de documentos
  contenido (JSON)                        -- conservadas/alteradas, condición/plan actual
  origen_texto (GEMINI/CLAUDE/MANUAL), sha256, creado_en

cie10
  codigo (sin punto, mayúsculas: F067), descripcion

cambios
  id, fecha, autor (USUARIO/IMPORTACION/CLAUDE), entidad, entidad_id,
  campo, valor_anterior, valor_nuevo
```

Las tablas de citas, seguimiento mensual, pendientes y cobro llegan en sus fases, como migraciones nuevas.

## Paso 2 — Diccionario CIE-10

> **Hecho** (2026-12-01). Tabla oficial de SISPRO completa (12.634 códigos, actualizada el 22/10/2026) en `Datos/cie10-sispro.tsv`. Se carga en la base al inicializarla y se vuelve a cargar solo si cambia `Cie10.VersionTabla`. La orden de cobro ya trae la descripción desde la tabla.

- Datos: tabla oficial de MinSalud (SISPRO, «Tabla de referencia CIE10», pública), convertida a CSV e incrustada en `Core`; se carga en `cie10` en la primera migración. Mientras no la tengamos, sirven los 246 códigos del Excel del profesional.
- `Cie10.Normalizar("F06.7") == "F067"` (el Excel tenía ambas formas, y por eso salía «Código no registrado»).
- `ResolverDiagnostico`: si el ECC no trae Impresión Diagnóstica y la orden es de cobro (solo trae el código), se usa la descripción del diccionario. Hoy ese caso deja el diagnóstico vacío.
- Tests: normalización, búsqueda y el caso de la orden de cobro sin descripción.

## Paso 3 — Número y fecha de la orden de cobro

> **Lectura hecha** (2026-12-01): número, fecha de expedición (AAAA/MM/DD o AA/MM/DD), vigencia («válido hasta») y tipo de copago («Tipo de Cobro» / «Porcentaje de Copago»), probados con una orden real de `muestras/`. La detección de órdenes repetidas va con el registro de pacientes (paso 4). **Para el profesional:** en esa orden la fecha de expedición (mayo) no coincide con el mes de uso (octubre); posiblemente la primera orden de un ciclo se expide antes. La regla del día 20 queda como propuesta editable hasta que lo confirme.

- `OrdenCobroParser` extrae `Orden No.: 2696-000000001` y la fecha (`26/11/23` = 23 de noviembre de 2026, formato AA/MM/DD). `DatosOrden` gana `NumeroOrden` y `FechaOrden`.
- **Mes de la orden:** se propone el mes siguiente si la orden se emitió desde el día 20 (se piden el 20 para el mes siguiente) y el mismo mes si no; siempre editable. *Pendiente de confirmar con el profesional.*
- **Orden repetida** (`RegistroOrdenes.Registrar` devuelve un resultado, no lanza excepción):
  - mismo número, mismo paciente y mismo archivo → «ya estaba registrada», no hace nada;
  - mismo número en otro mes u otro paciente → **aviso rojo**: «Orden repetida: ya se usó en <mes> para <paciente>. Esa atención no se paga».
- Tests sintéticos con líneas de una orden de cobro (no hay muestra ficticia en PDF).

## Paso 4 — Pacientes

> **Servicios hechos** (2026-12-01): `RegistroPacientes` (Buscar, Sincronizar, RegistrarDesdeCorreo, TryEditar, AplicarDiferencias), `RegistroOrdenes` (registro con detección de órdenes repetidas, lo pendiente del paso 3), `DocumentoIdentidad`, `LineaPaciente` y `LectorCorreoAsignacion`. Cuando un dato solo cambia en mayúsculas o tildes, se guarda la versión mejor escrita sin avisar. El botón «Guardar en la base» y los avisos en pantalla van en el paso 7.

Servicio `RegistroPacientes`:

- `Buscar(texto)`: por nombre o documento, sin importar tildes ni mayúsculas.
- `Sincronizar(DatosPaciente, DatosOrden)`: a partir de lo leído del ECC y la orden.
  - Paciente nuevo → se crea.
  - Paciente existente → compara campo por campo. Los campos vacíos se completan; los distintos se devuelven como diferencias para avisar. Los de `campos_editados` nunca se cambian sin preguntar.
- `Editar(id, campo, valor, autor)`: marca el campo como editado a mano y lo registra en `cambios`.
- `CrearDesdeCorreo(texto)`: usa `LectorCorreoAsignacion`.

`LectorCorreoAsignacion` (texto pegado del correo):

| Línea del correo | Dato |
|---|---|
| `MODALIDAD: VIRTUAL` | modalidad |
| `FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026` | fecha de inicio |
| `HORA: 9:00 aM A 10:00 AM (...)` | franja horaria (lunes 9:00–10:00) |
| `ORDENAMIENTO: 10 sesiones mensuales...` | sesiones mensuales |
| `PACIENTE LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000` | nombre, edad, tipo y número de documento, teléfono |

- El lector de la línea del paciente (`NOMBRE,EDADA,CC n,TEL:n`, con comas o guiones) va aparte: lo reutilizará la importación del .ics en la fase 2 (los títulos de las citas tienen el mismo formato).
- Si el paciente ya existe (mismo documento), el correo completa sus datos en lugar de duplicarlo.
- Tests sintéticos con variaciones reales: `aM`/`AM`, comas o guiones, `TEL:` con uno o dos números, tildes.

**¿Cuándo se guarda un paciente leído de los PDF?** Al leer los documentos, el resumen muestra «Paciente nuevo» o «Ya registrado», y un botón **Guardar en la base**. Además, al generar un plan o un informe se guarda solo. Así una lectura con un PDF equivocado no ensucia la base.

## Paso 5 — Carpeta de documentos

> **Servicios hechos** (2026-12-01): `CarpetaDocumentos` (rutas, copia de los PDF de origen sin duplicar, traspaso verificado, reconocer la carpeta movida por fuera) y `RegistroDocumentos`. La carpeta del paciente se busca por número de documento, así que corregir el nombre no rompe las rutas. El ajuste de la carpeta, el aviso con Abrir / Mostrar / Guardar copia y la conexión con la generación van en el paso 7.

- Carpeta raíz configurable; por defecto `Documentos\NeuroDocs\Pacientes`.
- Estructura: `<raíz>\<documento> <Nombre>\<AAAA-MM>\<archivo>`, por ejemplo `1234567890 LauraMarcelaPerezRios\2026-11\LauraMarcelaPerezRiosPlanRehaNoviembre2026.pdf`.
- **Al generar** un plan o un informe se guarda **un solo archivo**, en la carpeta del paciente, y se registra en `documentos` con su texto (conservadas/alteradas o condición/plan) y su origen (Gemini o a mano). El cuadro «Guardar como» de hoy desaparece: el aviso final ofrece **Abrir**, **Mostrar en la carpeta** y **Guardar copia en…** (copia suelta para enviar o dejar en otro lado; la app no la sigue).
- **Al guardar en la base**: los PDF de origen (ECC, CUPS, orden de cobro) se copian una vez a la carpeta del paciente, para que su expediente quede completo. Los originales son descargas del profesional; puede borrarlos.
- **Traspaso** (`CarpetaDocumentos.Mover(nuevaRaiz)`): copia todo a la nueva carpeta con barra de progreso, verifica cada archivo (tamaño y SHA-256), y solo entonces cambia el ajuste y borra la carpeta vieja. Si algo falla, no cambia nada. Si la carpeta nueva no está vacía, no sigue.
- **Si la carpeta desaparece** (la movieron por fuera de la app): al no encontrar un archivo, la app pide la nueva ubicación de la raíz y comprueba que contiene los archivos esperados.

## Paso 6 — Copias de seguridad

> **Servicio hecho** (2026-12-01): `CopiasSeguridad` (hacer, listar, cuándo toca, podar, validar y restaurar). Restaurar copia el contenido sobre la base abierta y luego aplica las migraciones; la base anterior queda en `copias-restauracion\`. Ajustes y botones en el paso 7.

- Configurable: carpeta de destino (por ejemplo, una carpeta de Google Drive), frecuencia (diaria / semanal / nunca) y cuántas copias conservar (por defecto 8).
- Qué se copia: la base, con la API de copia en caliente de SQLite (segura aunque esté en uso), en `NeuroDocs-AAAA-MM-DD.db`. Opción «incluir documentos»: además, un `.zip` con la carpeta de documentos.
- Cuándo: al abrir la app, si ya toca según la frecuencia; y con el botón «Hacer copia ahora».
- **Restaurar**: se elige una copia, se valida (que abra y tenga el esquema de NeuroDocs), se hace una copia de seguridad de la base actual y se reemplaza. La app avisa que se reiniciará.

## Paso 6b — Modo de prueba

> **Núcleo hecho** (2026-12-01): `Entorno` (`Real`, `PruebaConCopia`, `PruebaFicticia`, `NombreCopia`, `LimpiarRestos`). En prueba, `CarpetaDocumentos` lee de la carpeta real y escribe solo en la temporal, y no permite mover la carpeta. Un test comprueba con SHA-256 que la base y la carpeta reales no cambian. El botón, la franja y la confirmación van en el paso 7.

Para probar, toquetear o mostrar la app a otra persona sin dejar rastro.

- Se activa con un botón en la barra y una confirmación corta («Entrar en modo de prueba: nada de lo que hagas se guardará»), sin contraseña. Mientras está activo, una franja de color en toda la ventana dice **MODO DE PRUEBA: nada se guarda**.
- Al entrar se elige con qué datos:
  - **Copia de mis pacientes**: una copia temporal de la base real (con la API de copia de SQLite), para probar con casos de verdad. Los documentos existentes se leen de la carpeta real, nunca se escriben ahí.
  - **Pacientes ficticios**: unos pacientes de demostración, para mostrar la app a otra persona sin exponer datos reales.
- `Core` recibe un `Entorno` (`Real` o `Prueba`) que decide la base, la carpeta de documentos y la carpeta de copias. Los servicios no saben en cuál están, así que no hay un «si es prueba, no guardes» repartido por el código (que es donde se cuelan los errores).
- En prueba:
  - la base es **otra**, temporal (la copia o la de demostración);
  - los documentos se generan en una carpeta temporal y se abren para verlos;
  - «Guardar copia en…» sí funciona, y el nombre sugerido empieza por `Prueba-` (por ejemplo `Prueba-LauraMarcelaPerezRiosPlanRehaNoviembre2026.pdf`);
  - copias de seguridad desactivadas; los cambios de Configuración no se guardan;
  - **la IA sigue funcionando** y gasta como siempre (se avisa al entrar);
  - al salir del modo o cerrar la app, se borra todo lo temporal.
- Tests: en modo de prueba, la base real y la carpeta real no cambian ni un byte.

## Paso 7 — Pantallas

> **Hecho** (2026-12-01), disposición B elegida por el usuario: menú lateral morado (Pacientes, Plan, Informe; Configuración abajo) que crecerá con Seguimiento y Cobro; barra con Bloquear, Modo de prueba y Limpiar. Pacientes = lista con buscador + ficha con pestañas Datos / Órdenes / Documentos, «Nuevo plan» y «Nuevo informe» que cargan los PDF del expediente, «Copiar resumen» y «Carpeta». En Plan/Informe, el resumen del paciente muestra «Paciente nuevo / Ya registrado / N datos distintos» y «Guardar en la base»; la orden repetida sale en rojo al leerla. Generar guarda en el expediente (sin «Guardar como») y el aviso ofrece Abrir / Mostrar en la carpeta / Guardar copia en… (y Revisar datos si hay diferencias). Configuración suma Documentos (mover carpeta con progreso) y Copias de seguridad (carpeta, frecuencia, conservar, zip, hacer ahora, restaurar). Modo de prueba: botón en la barra, ventana para elegir copia o ficticios y franja ámbar. Responsive: probado en 1920×1080, 1536×864 (1080 al 125 %) y 1366×768.

- **Modo «Pacientes»** en la barra superior, junto a Plan e Informe, con la misma estética (tarjetas, píldoras, paleta Lavanda):
  - lista con buscador (nombre o documento) y estado (activo / alta);
  - **ficha del paciente**: todos los datos editables (lo editado a mano se marca), sus órdenes (con aviso de repetidas), sus documentos (abrir PDF o Word, abrir carpeta) y el botón **Copiar resumen** (como el texto de la «Ficha individual» del Excel);
  - **Nuevo paciente**: formulario vacío o **Pegar correo de asignación**.
- **Plan e Informe**: el aviso final con Abrir / Mostrar en la carpeta / Guardar copia en…; en el resumen del paciente, la etiqueta «Nuevo» o «Ya registrado», el botón «Guardar en la base» y los avisos de diferencias y de orden repetida.
- **Configuración**: carpeta de documentos (con «Mover…»), copias de seguridad (carpeta, frecuencia, cantidad, incluir documentos, «Hacer copia ahora», «Restaurar…»).

## Paso 8 — Versión y entrega

- Versión **1.5.0** → `publicar.ps1` → probar el zip descomprimido (con una base vacía y con una restaurada) → commit, tag y push.
- Actualizar `CLAUDE.md` (arquitectura: `Core`, base de datos, carpeta de documentos, copias).

---

## Pruebas

Todo en `tests/NeuroDocs.Tests`, sin red ni Gemini, con bases y carpetas temporales:

- migraciones sobre una base vacía y sobre una con versión anterior;
- pacientes: crear, sincronizar sin duplicar, no pisar campos editados, diferencias;
- órdenes: número y fecha de la orden de cobro, mes propuesto, repetidas (mismo archivo, otro mes, otro paciente);
- correo de asignación y línea del paciente, con variaciones;
- CIE-10: normalización y diagnóstico desde la orden de cobro;
- carpeta: rutas relativas, traspaso correcto, traspaso que falla a mitad sin perder nada;
- copias: crear, rotar las viejas, restaurar, rechazar un archivo que no es una base de NeuroDocs.

## Orden de trabajo

Cada paso es un commit y deja la app funcionando:

| Paso | Contenido | Depende de |
|---|---|---|
| 0 | Biblioteca `Core` | — |
| 1 | SQLite, migraciones, cambios | 0 |
| 2 | CIE-10 | 1 |
| 3 | Orden de cobro: número, fecha, repetidas | 1 |
| 4 | Pacientes y correo de asignación | 1 |
| 5 | Carpeta de documentos y registro al generar | 4 |
| 6 | Copias de seguridad | 1 |
| 6b | Modo de prueba | 1, 5, 6 |
| 7 | Pantallas | 2–6 |
| 8 | Versión 1.5.0 | 7 |

## Pendiente de confirmar

Con el profesional:

1. ¿La orden de cobro emitida el 23 de noviembre es la de **diciembre**? (Regla propuesta: desde el día 20, es la del mes siguiente).
2. Las dudas abiertas de cobro (OTROS, columnas vacías de la relación administrativa, consecutivo, firma), los colores y si el copago es mensual. No bloquean esta fase.

Contigo:

1. Descargar la tabla CIE-10 oficial de MinSalud (archivo público de SISPRO) para incluirla en la app.
2. ~~Guardar los PDF de origen en la carpeta del paciente~~: decidido, sí (un solo archivo por documento).

---

## Para más adelante (anotado, no es de esta fase)

- **Búsqueda global**: un panel para buscar en pacientes, órdenes, documentos (por nombre de archivo y por su texto) y todo lo relacionado, con resultados que abren la ficha o el archivo. En la fase 1 solo hay el buscador de la lista de pacientes.
- **Dashboard profesional**: un tablero con lo importante (pacientes activos y en pausa, órdenes por pedir, sesiones del mes, lo que falta para cobrar, ingresos y PILA). Al final, cuando existan los datos de las fases 2 a 4.
