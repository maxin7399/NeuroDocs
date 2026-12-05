# Pendientes de NeuroDocs

Estado al 3 de diciembre de 2026: **versión 1.7.1 publicada** (importador de carpetas; la 1.7.1 avisa en palabras cuando Windows no deja escribir en la carpeta de documentos, p. ej. el acceso controlado a carpetas sobre Documentos en OneDrive; guía pública actualizada con las zonas señaladas en cada captura). Antes, 1.6.1 (fase 2 completa más la firma del plan junto al nombre y el diagnóstico sin el cuadro de la viñeta Symbol: seguimiento del mes desde el calendario, asistencia y evoluciones, copago, congelar y abandono, alta y ciclos, listados en Excel, borrar un mes). Siguiente: que el profesional la pruebe con diciembre y la fase 3 (cuenta de cobro). Planes: [fase 2](Plan-Fase2-Seguimiento.md), [fase 1](Plan-Fase1-BaseDeDatos.md).

## 1. Entrega de la 1.6.1

- [ ] Entregar `publish/NeuroDocs-1.6.1.zip` (reemplaza la carpeta de la 1.5.x; la base se actualiza sola al abrir y antes guarda una copia).
- [ ] Que importe el calendario y el Excel de diciembre y compare el cobro con el suyo.
- [ ] Revisar con él el listado de egresos e ingresos y la lista de afectación severa (Configuración).
- [ ] Confirmar el criterio de egreso: al cumplir los meses autorizados o con el alta; el abandono también sale como egreso.

## 1a. Importador de carpetas (1.7.0)

- [ ] Entregar `publish/NeuroDocs-1.8.1.zip` (reemplaza la carpeta anterior; la 1.8.1 suma lo de abajo; la base se actualiza sola con las migraciones 004 a 007 y antes guarda una copia; al abrirla la primera vez, los archivos guardados se renombran una vez con los estándares de nombre).
- [ ] **1.8.1:** «Empezar con la base vacía…» (Configuración › Copias de seguridad, con contraseña; `VaciadoBase`): borra pacientes, citas, órdenes, documentos registrados, meses, altas, importaciones y el historial; conserva `parametros` (cobro, nombres de archivo) y `configuracion.json`; manda la carpeta de documentos a la Papelera (nunca la raíz de un disco ni Escritorio/Documentos) y reinicia. Sin copia aparte: es para que el profesional vuelva a importar desde cero mientras la base todavía no tiene trabajo real. También «Ver ficha» completo en Listados y Shift + rueda hacia los lados.
- [ ] **1.8.1:** carpeta `0DocumentosGenerales` en la de cada paciente para lo que no es de un mes (historia clínica ECC/AD4/AD5, CUPS, consentimiento, informes de pruebas; `CarpetaDocumentos.Subcarpeta`). Planes, evoluciones y órdenes de cobro siguen en la carpeta del mes. Lo ya guardado se mueve una sola vez al abrir (`MoverAGeneralesUnaVez`, marca `documentos_generales_movidos_0`); `documentos.mes` no cambia y las carpetas de mes que quedan vacías se borran.

«Importar» en Pacientes: el profesional elige una carpeta (con subcarpetas, en cualquier orden) y la app lee cada PDF y Word por su contenido (`ClasificadorDocumentos`): historia clínica (fecha de la entrevista), CUPS y orden de cobro (fecha de expedición; desde migración 006 manda el contenido y el nombre del archivo, como «OrdRehaDiciembre2026», solo si no hay fecha legible), plan (emisión), informe de evolución (elaboración; «final» si el nombre lo dice) e informe de pruebas (sin documento: por el nombre completo del paciente). Agrupa por número de documento (`ImportadorCarpeta`), muestra la vista previa por paciente (nuevo o registrado, documentos nuevos, órdenes, datos distintos) y la lista de lo que no se importa con el motivo (otro tipo de archivo, sin texto, sin documento, repetido, solo CUPS sin tipo de documento). Al importar: copia de la base en `copias-importacion`, registra pacientes y órdenes (sin duplicar por número), copia cada archivo con el nombre de la app (PDF y Word del mismo documento juntos) y guarda el nombre original y la fecha del documento (migración 004). Nunca mueve ni borra la carpeta original; los datos distintos no se cambian solos («Revisar»). Importar dos veces no duplica.

- [ ] Que el profesional lo pruebe primero en modo de prueba con su carpeta real y diga qué no se reconoció.
- [ ] Los PDF escaneados (sin texto) no se pueden leer: quedan en la lista de no importados.

**Sin publicar (en `master`, para la próxima versión; migración 005):** tolerancia en los datos (`ToleranciaDatos`, decisión del profesional del 4 de diciembre de 2026). No se pregunta por diferencias pequeñas: mayúsculas, tildes, espacios, guiones y puntos («300-1234» = «3001234»), teléfonos en otro orden o formato (si el documento trae uno más, se agrega con « / »), y un nombre con una letra distinta o sin un segundo nombre: manda la historia clínica, luego el correo de asignación (`pacientes.nombre_origen`; los registrados antes no tienen origen y el correo pregunta). Los nombres se guardan como nombre propio («Laura Marcela Pérez de la Hoz»), también los ya guardados al abrir la app (`UnificarFormatoNombres`); los archivos no cambian. El número de documento nunca se tolera: un paciente nuevo con el mismo nombre y otro número, o el mismo número con otro tipo (TI → CC), sale en rojo en la vista previa y se deja para revisar salvo que se marque «Importar igual, como paciente aparte». Tras importar, con varios pacientes con datos distintos: «Revisar todos, uno por uno» («Paciente 3 de 28», Omitir, Terminar) y «Decidir por tipo de dato» (un renglón por dato para todos los pacientes, que se abre para desmarcar casos; el nombre y lo corregido a mano empiezan sin marcar).

Edad: se decide con la fecha de nacimiento (de «Lugar y fecha de nacimiento», del documento o guardada): se queda la que coincide con la edad calculada hoy; «48A» y «48 años» son la misma; si ninguna coincide o no hay fecha, se pregunta. T.I. y C.C. con el mismo número: si es mayor de edad (por la fecha de nacimiento o, sin ella, por la edad), es la misma persona y queda con C.C. sin preguntar; un documento viejo con T.I. no le devuelve la tarjeta. Menor de edad o sin datos: se deja para revisar.

- [x] ~~Citas de hoy: una cita se tomaba como asistida apenas pasaba su hora~~. Resuelto con la regla de asistencia de abajo: una cita pasada sin marcar queda «sin marcar» (?) y no cuenta.

**Sin publicar (en `master`, migración 006; decisiones del profesional del 4 de diciembre de 2026):**

- **La asistencia la marcan el Excel de seguimiento y la app, ya no el calendario.** `citas.estado` queda como lo que dice el calendario (pista); `citas.asistencia` (+ `asistencia_origen` APP/EXCEL) es lo que cuenta para el cobro y las evoluciones. Las columnas S1…S5 del Excel se asignan en orden a las citas no canceladas del mes (✓ asistió, ✗ no asistió; marcas sin cita se avisan). Si el Excel, la app y el calendario no coinciden (el Excel dice ✓ y el calendario «NO ASISTIO», o el Excel contradice lo marcado en la app), no se pisa nada: queda «por revisar» (`asistencia_revisar`, JSON con las opciones) y se elige en «Revisar asistencias…» o tocando la cita; también se puede dejar para después. Que el Excel diga ✗ y el calendario no diga nada no es conflicto: el calendario casi nunca anota las inasistencias (en noviembre faltaban 44). Una cita pasada sin marcar sale con «?», no cuenta y el mes no se cierra. Lo marcado a mano antes de esta versión pasa a «marcado en la app». Se puede quitar una marca (vuelve a «sin marcar») con confirmación; todo cambio trae «Deshacer».
  - [ ] Volver a importar el Excel de noviembre (y diciembre cuando lo tenga) para que queden marcadas las asistencias de esos meses.
- **Órdenes de cobro de otro mes** (`UsoOrdenes`, `ordenes.mes_original`, `ordenes.historial`): el mes de una orden sale de su fecha de expedición (desde el 20, el mes siguiente), no del nombre del archivo. Una orden de un mes en que el paciente no tuvo citas sigue disponible: si un mes con citas no tiene orden, al abrir Seguimiento se usa la disponible más reciente, se avisa, y la tarjeta dice de qué mes es (amarillo: de un mes anterior; rojo: de más de 2 meses atrás). Su archivo pasa a llamarse con el mes en que se usa («…OrdRehaDiciembre2026»). En la tarjeta se puede elegir otra orden disponible (con confirmación y «Deshacer»). Una orden nueva para un mes que ya tenía otra deja la anterior como historial (se ve en la ficha del paciente). «Adjuntar orden de cobro…» en la tarjeta: lee el PDF, avisa si el documento no es el del paciente y pregunta el mes en que se usa.
- **Consentimiento informado**: tipo de documento propio (`CONSENTIMIENTO`), reconocido por su título o el nombre del archivo; los que se importaron como informe de pruebas se corrigen y renombran una vez al abrir (`CorregirConsentimientos`). La columna CI del Excel queda en `pacientes.consentimiento_excel`. Se ve en la ficha («Consentimiento ✓» / «Sin consentimiento») y en la lista de documentos de la tarjeta de Seguimiento.
- **Diagnóstico y CIE-10 según la fuente**: historia clínica > CUPS > orden de cobro (`diagnostico_origen`, `cie10_origen`). Una fuente mayor reemplaza sin preguntar, una menor no cambia nada; dos de la misma fuente distintas se preguntan.
- Seguimiento: botones para copiar nombre y número de documento; lista de documentos del mes (consentimiento, historia, plan, orden, evolución); confirmación antes de dar una evolución por subida.
- Listados: una fila por paciente, agrupados por diagnóstico, modalidad, movimiento o grupo de severidad (el conteo va en el encabezado del grupo y en la hoja «Resumen» del Excel), buscador, filtros de modalidad y copago, y «Ver ficha» (o doble clic) para abrir al paciente en Pacientes. Copiar y Excel llevan lo filtrado.

**Sin publicar (en `master`, migración 007; decisiones del profesional del 4 de diciembre de 2026, segunda tanda):**

- **Estándares de nombre de los archivos** (`EstandaresNombre`, `PlantillaNombre`): una plantilla por tipo con datos entre llaves y texto libre. Predeterminados: historia `{Nombre}{Historia}` («…ECC», «…AD5»), CUPS `{Nombre}CUPS`, orden de cobro `{Nombre}OrdReha{Mes:MMMMyyyy}`, consentimiento `{Nombre}Consentimiento`, plan `{Nombre}PlanReha{Mes:MMMMyyyy}`, evolución y final `{Nombre}EVM{Mes:MMMMyyyy}`, informe de pruebas `{Nombre}InformePruebas`. Se guardan en `parametros` (`nombre_archivo_…`). Configuración → «Personalizar los nombres…» pide la contraseña siempre; al guardar, los archivos ya guardados de ese tipo se renombran (se quedan en su carpeta de mes; los abiertos quedan como estaban y se avisa). Al abrir la app por primera vez con esta versión, todos los archivos guardados pasan al estándar una sola vez (`AplicarUnaVez`).
- **Tipo de historia** (`documentos.subtipo`, `TipoHistoria`, decidido por el profesional el 4 de diciembre de 2026): por el título. «EVALUACIÓN DEL COMPONENTE COGNITIVO» = ECC; «ADMINISTRACIÓN / APLICACIÓN DE PRUEBAS NEUROPSICOLÓGICAS» = AD5; «PRUEBA COGNITIVA – AYUDA DIAGNÓSTICA» = AD4; cualquier otro título con «AYUDA DIAGNÓSTICA» es una AD (el número, del nombre del archivo; si no, «AD»). Si el título no dice nada: la sigla del nombre original o ECC. Siempre que el título no lo diga se avisa (importador, al guardar desde la ventana principal y al renombrar). Las historias ya guardadas se corrigieron por el título una sola vez (`RevisarTiposHistoriaUnaVez`).
- **Reprogramar o mover una sesión** (menú de la cita en Seguimiento, `ReprogramarCitaWindow`): día, hora y minuto libres, duración 30 min / 1 hora / otra; la agenda del día en vivo (todos los pacientes) con los cruces en rojo, y las sesiones cruzadas se pueden mover desde ahí. La cita queda como editada a mano (`campos_editados`): el calendario no la devuelve. «Deshacer» devuelve también las otras sesiones movidas. 30 min o menos cuenta como sesión del plan.
- **Excel de seguimiento: el mes sale de la hoja**, no del mes en pantalla ni del nombre del archivo. Si no hay hoja del mes que se ve, se pregunta entre las hojas que dicen su mes («DICIEMBRE» → diciembre del año más cercano); si ninguna lo dice, se pregunta el mes. Antes leía la primera hoja como si fuera del mes en pantalla. El calendario siempre usó la fecha de cada cita.
- Avisos: el importador de carpetas dice cuándo una orden nueva reemplaza a la de su mes (vista previa en amarillo y aviso al terminar); el resumen del mes de Seguimiento muestra «N sin consentimiento» (sin documento ni casilla CI), con los nombres al pasar el mouse.
- Seguridad y confirmaciones: guardar cambios en «Seguimiento y cobro» (Configuración) pide la contraseña; guardar cambios en la ficha de un paciente pide confirmación con «antes → después»; el ojo de la etiqueta del cobro en Seguimiento oculta el dinero («$ •••», se recuerda en `AjustesUsuario.OcultarDinero`). Confirmar la contraseña con Enter ya no activa el botón predeterminado de la ventana de atrás (cerraba Configuración y la app se caía al personalizar los nombres). Los avisos dicen el nombre del paciente en lugar de «este paciente».
- El consentimiento del centro (impreso desde el navegador: título «Consentimiento», datos como «1234567 Documento del paciente.») se reconoce por esos datos aunque el archivo no se llame «Consentimiento»; nunca toma el documento de la persona responsable.
- Simulación de punta a punta del 4 de diciembre de 2026 (app completa fuera de pantalla, base temporal): 22 pasos sin fallos, incluidos importador de carpetas, estándares de nombre, personalizar nombres con contraseña, cobro con contraseña, ficha, Excel por hoja, ocultar el dinero, reprogramar con «Deshacer» y listados.
- Copiar el número de orden en la tarjeta de Seguimiento y en cada orden de la ficha. Listados: desplazamiento suave y más lento con la rueda (`DesplazamientoSuave`), la fila elegida en lila (sin el azul de Windows) y clic derecho para copiar la celda, el nombre, el documento o la fila.

## 1b. Entrega de la 1.5.2 (anterior)

- [ ] Entregar `publish/NeuroDocs-1.5.2.zip` al profesional (aún no había probado la 1.5.0) y que la use unos días con pacientes reales antes de empezar la fase 2.
- [ ] Pedirle que elija una carpeta de copias de seguridad en Configuración (idealmente en Google Drive).
- [ ] Recoger lo que no le sirva del registro de pacientes y órdenes (es la base de todo lo que sigue).
- [ ] Probar en su equipo lo que no se pudo probar aquí: generar un plan y un informe con pacientes reales, «Guardar en la base», «Nuevo plan» desde la ficha, mover la carpeta de documentos y restaurar una copia.

## 2. Lo que sabemos del seguimiento y el cobro

Respuestas del profesional del 1 y 2 de diciembre de 2026 (dos cuestionarios en `base de seguimiento/`, que no se versiona) y lo que se sacó de su calendario y de los documentos de cobro de noviembre. Esta sección es la referencia para diseñar las fases 2 y 3.

### Reglas confirmadas

**Sesiones y cobro**
- Paquete mensual = 10 sesiones de 30 min (a veces 8). Cada cita = 1 h = 2 sesiones, así que 5 citas al mes (S1–S5).
- Primer mes: una sesión se usa para el plan y no se cobra (10 → 9, 8 → 7). En el calendario es la última cita del mes, de **30 min**. Del segundo mes en adelante se cobra el paquete completo.
- **Cobro por paciente y mes: con 2 o más asistencias (4 sesiones) se cobra el paquete completo; con 1 sola asistencia no se cobra nada** (y el paciente sale). 3 inasistencias seguidas → sale del programa. Valor por sesión $13.902: 10 sesiones = $139.020; 9 = $125.118.
- La relación de cuenta de cobro (cuadrícula de días 1–31) lleva las unidades en los días de las citas del calendario, también los de las citas a las que faltó (así está la de noviembre). Las diferencias de fechas entre el Excel y el calendario eran errores de copia: **manda el calendario**.
- Cuenta de cobro: número consecutivo (noviembre = 4, diciembre = 5), sin firma, «OTROS» = préstamos del centro (él: 0; editable). En la relación administrativa, COPAGO y A FACTURAR quedan en blanco (los llena administración).
- **El correo a la Dra. con la cuenta de cobro lo sigue enviando él a mano**: la app solo genera los documentos.

**Asistencia y calendario**
- El calendario de trabajo es «Yilmar Alfaro CNDC»; Familia, Cumpleaños y los eventos personales se ignoran. Una cita es un evento con CC o TI y número en el título; «BLOQUEADO» = día sin citas.
- **«NO ASISTIO»** en el título = inasistencia (con errores de tipeo: «ASITIO», «ASISITO», «ASISTÍO»). Desde la migración 006 solo es una pista: la asistencia la marcan el Excel y la app.
- **«R-» no significa nada**: viene copiado del correo de asignación. No hay marca de reposición; una cita movida con aviso simplemente cambia de fecha.
- Aviso con 24–48 h → se mueve la cita. Sin aviso → la cita se pierde.
- **Congelar la orden** lo decide él, a pedido del paciente, sin trámite ni documento: las sesiones que faltan pasan al mes siguiente (caso real: 2 citas en noviembre y 3 en diciembre; otra paciente tuvo citas en octubre, ninguna en noviembre y vuelve en diciembre). **El mes congelado no se cobra; el mes siguiente se cobran las 5 citas** (las del mes congelado más las que faltaban). Él no sabe si hace falta una nota: la app pondrá una observación en la relación administrativa («Orden congelada en noviembre: 2 citas en noviembre y 3 en diciembre»).
- Modalidad: presencial martes, jueves y viernes; virtual lunes, miércoles y sábado. Puede atender virtual un día presencial, pero no al revés. No quiere aviso de esto.

**Órdenes**
- La orden de cobro se pide el día 20 para el mes siguiente y se descarga cuando esté lista. Se pueden pedir **hasta 2 en un mes** si administración lo requiere (dos órdenes en el mismo mes no es error; un número repetido sí). La primera orden de un tratamiento puede expedirse mucho antes de empezar.
- Solicitud de la orden (sin solicitar / en trámite / descargada): a veces la olvida y la pide de urgencia → aviso desde el día 20.
- Número de orden ilegible (el nombre impreso encima). **Hecho (1.5.2):** el número también viene bajo el código de barras: campo `(91)` = prefijo en 6 dígitos + número en 10 + 5 dígitos, con ceros a la izquierda (comprobado en dos órdenes reales). Los números no tienen largo fijo: en el Excel hay prefijos de 2, 4 y 6 dígitos (`54-187418602`, `2696-443667602`, `141388-13992302`). `OrdenCobroParser` usa el código de barras si el impreso está tapado; si no hay ninguno con forma de número de orden, o no coinciden, avisa en amarillo y deja escribirlo en el aviso (se comprueba al instante si está repetido).

**Copago**
- Una vez al mes, si el paciente tiene copago; el porcentaje lo fija la EPS en la orden de ese mes (puede variar). Porcentajes: 11,5 %, 17,3 % y **23 %** (no 21 %).
- **La orden no trae el valor en pesos** (orden real con copago: «Porcentaje de Copago: 11.5%», «Valor:» vacío, «Tope Maximo: 373,715»). El valor sale de la tabla que dio el profesional: 11,5 % = $53.300; 17,3 % = $80.200; 23 % = $106.600 (≈ porcentaje × $463.478). Tabla editable en Configuración. `OrdenCobroParser` ya guarda tal cual un porcentaje que no esté en la tabla.
- **Plazo: antes de la primera sesión del mes** (si empieza el 7, puede pagar hasta el 6). Exento = en orden; con porcentaje = pendiente (rojo) desde el inicio del mes hasta registrar el pago.

**Datos del paciente**
- Del correo de asignación: fecha de inicio (la que acordó el neuropsicólogo) y teléfono; casi siempre trae lo mismo, a veces falta el teléfono. Los demás datos salen de la CUPS, el plan y las pruebas.
- WhatsApp: hoy lo abre desde el Excel → botón en la ficha.
- Colores del Excel: rojo = falta o está mal, verde = en orden, naranja = aviso ocasional. La app usa estados, no colores.

**Listados e informes (nuevo, importante)**
- **Cada mes necesita un listado de los pacientes que salen de ciclo (cumplen su tiempo de rehabilitación) y de los nuevos ingresos**, en Excel con todos los datos relevantes.
- El centro pide a veces listados concretos: menores de edad, pacientes con afectación severa, por diagnóstico. Exportar a Excel, Word, PDF y texto.
- «Afectación severa» se define por el código CIE-10 (él lo anota en el Excel). **Hecho:** `AfectacionSevera` (Core) con una lista por defecto tomada de la tabla oficial: demencias (F00–F03, G30, G31.0, G31.1, G31.8), síndrome amnésico orgánico (F04), retraso mental grave y profundo (F72, F73), Huntington (G10), lesión cerebral anóxica (G93.1), traumatismo cerebral difuso (S06.2) y con coma prolongado (S06.7). No cuentan: trastorno cognoscitivo leve (F06.7, el más frecuente), retraso mental leve o moderado, TDAH, ánimo, ansiedad. Acepta otra lista: en la fase 2 se podrá ajustar en Configuración.

**Evoluciones**
- Acepta probar la propuesta: cada cita asistida queda como evolución pendiente hasta marcarla como subida, con aviso cada mañana.

### Conclusiones del calendario real (`alfaroyilmar@gmail.com.ical.zip`)

- Exportación de Google Calendar con tres calendarios; el de trabajo tiene 945 eventos desde agosto de 2026. (El `calendario_diciembre_2026_cndc.ics` que llegó antes no es una exportación de Google: no usarlo para probar.)
- Horas en UTC (`Z`, Colombia = UTC−5), eventos de día completo, 3 citas recurrentes (`RRULE` semanal, septiembre) con excepciones (`RECURRENCE-ID`): el lector debe expandirlas.
- Títulos muy irregulares (comas o guiones, «CC 123» / «CC:123», «TI» para menores, varios teléfonos o ninguno, notas sueltas): identificar al paciente por el número de documento.
- Cruce con la relación de cuenta de cobro de noviembre: 37 de 48 pacientes coinciden día a día; en el resto, la relación incluye citas «NO ASISTIO» (regla del paquete completo) o tiene fechas mal copiadas.
- En diciembre, los 21 pacientes nuevos tienen exactamente una cita de 30 min.

### Preguntas pendientes

Ninguna bloquea la fase 2. Solo confirmar con el profesional, cuando vea la app:

1. La lista de diagnósticos de «afectación severa» (arriba).
2. Las columnas del listado de egresos e ingresos (abajo). Dijo que le sirve un Excel para copiar y pegar con nombre, fechas de inicio y fin, diagnóstico, etc.
3. ~~Tres pacientes con citas en noviembre fuera de la relación~~ **Respondido (2 de diciembre)**: dos abandonaron y una congeló el mes (retoma en diciembre); ninguno se cobra. El calendario no lo muestra (sus citas no tienen «NO ASISTIO»): se marca a mano en Seguimiento («Abandonó» / «Orden congelada»).
4. ~~Paquete de 8 sesiones~~ **Confirmado**: esas órdenes dicen 8 sesiones mensuales. Las órdenes que vienen del Excel no traen las sesiones: se corrigen en Seguimiento («Sesiones de la orden») o al cargar el PDF.
5. Citas canceladas: el calendario real no tiene ninguna. Supuesto actual: una cita con «CANCELADA» (o «REPROGRAMADA», «APLAZADA») en el título no cuenta ni como asistencia ni como inasistencia. Preguntar si es así o si prefiere borrarlas del calendario.
6. La marca de inasistencia se reconoce aunque esté mal escrita («NO ASITIO», «NOASISTIO», «INASISTENCIA», «NO VINO», «NO SE CONECTÓ»…). Si está tan mal escrita que no se puede adivinar («NO ASSSTTTIIO»), la app no la marca y avisa al importar con la fecha y el título. Recomendarle escribir siempre «NO ASISTIO» al inicio del título.

### Lo que va a enviar

- [x] Una orden de cobro con copago (PDF): `base de seguimiento/`, diciembre de 2026.
- [x] Correo de asignación: el formato ya está en `LectorCorreoAsignacion` (también lee el correo sin teléfono y avisa al registrar).
- ~~Orden con el número tapado~~: no tiene ninguna; se resolvió con el código de barras.
- [ ] A fin de diciembre: Excel de seguimiento, relación de cuenta de cobro, cuenta de cobro y relación administrativa.
- [ ] A fin de diciembre: nueva exportación del calendario (zip de Google Calendar).
- [ ] Comentarios de la 1.5.0 (al 2 de diciembre aún no la había probado).

### Propuestas para la fase 2

- **Importar el calendario:** cargar el zip o el `.ics` exportado (sin conexión con Google). Cada cita se asocia al paciente por documento; «NO ASISTIO» → inasistencia; 30 min → sesión del plan; el prefijo «R-» se ignora. Reimportar no duplica (clave: `UID` + fecha de la ocurrencia) y actualiza lo que cambió. Lo que no se reconozca (documento desconocido, título sin documento pero con aspecto de paciente) se lista para revisar.
- **Cobro calculado:** por paciente y mes, asistencias → paquete completo / nada; la relación de cuenta de cobro sale del calendario.
- **Congelar orden:** acción en la ficha que mueve las sesiones pendientes al mes siguiente, sin documento.
- **Evoluciones pendientes:** cada cita asistida nace pendiente y se marca «subida» con un clic (o en lote). Aviso cada mañana: «Tienes N evoluciones sin subir (la más antigua del día X)».
- **Copago:** estado por paciente y mes (exento / pendiente / pagado, con fecha y comprobante); pendiente en rojo y aviso antes de la primera cita del mes; valor según la tabla de Configuración.
- **Listados:** egresos e ingresos del mes, menores, afectación severa, por CIE-10, modalidad o estado; exportar a Excel, Word, PDF y texto. Columnas propuestas del listado de egresos e ingresos: Movimiento (ingreso / egreso), Nombre, Documento, Edad, Teléfono, Modalidad, Fecha de inicio, Fecha de finalización, Meses autorizados, CIE-10, Diagnóstico, Afectación severa (sí / no), Copago, Observación.
- **WhatsApp:** botón en la ficha y en las listas (`https://wa.me/57<teléfono>`, elegir si hay varios).

## 3. Próximas fases

- **Fase 2, seguimiento mensual** ([plan](Plan-Fase2-Seguimiento.md)): citas y asistencia (S1–S5), evoluciones subidas a SURA, órdenes congeladas, listados de egresos e ingresos, tiempo de tratamiento automático, importación del Excel y del `.ics` (la línea del paciente ya se lee con `LineaPaciente`).
- **Fase 3, cobro:** relación de cuenta de cobro (días 1–31), cuenta de cobro, relación administrativa (el correo a la Dra. lo sigue enviando él), PILA (IBC 40 %, pensión 16 %, salud 12,5 %, ARL III 2,436 %, redondeo al 100 superior), informes finales en lote.
- **Fase 4, alertas:** órdenes por pedir (día 20), órdenes por vencer («válido hasta»), copagos sin pagar antes de la primera cita del mes, evoluciones sin subir, pacientes sin citas.
- **Fase 5, MCP para Claude:** que Claude haga casi todo lo que se hace a mano (incluida la redacción de planes e informes, con Gemini de respaldo) y correos vía Gmail al paciente con copia oculta a gerencia.
- **Fase 6, Mac** (Avalonia), cuando el profesional cambie de equipo.
  - Elegir carpeta (importador y demás): usar el selector nativo (`StorageProvider.OpenFolderPickerAsync`). En Mac muestra los archivos en gris y solo deja elegir carpetas, como pidió el profesional el 4 de diciembre de 2026. En Windows se dejó el selector de carpetas de siempre: el de Windows no puede mostrar archivos y una ventana propia no serviría en la versión de Mac.
- **Al final:** búsqueda global y dashboard profesional.

## 4. Pendientes técnicos (sin urgencia)

- Log de errores en `%AppData%\NeuroDocs`.
- Botón «Usar la historia clínica» como informe para la IA.
- Calcular la edad desde la fecha de nacimiento (hoy un ECC con otra edad aparece como «dato distinto»).
- `FirmaExtractor` usa `IPdfImage.Bounds`, obsoleto en PdfPig: pasar a `BoundingBox`.
- Quitar la referencia a `System.Security.Cryptography.ProtectedData` (advertencia NU1510: ya viene con .NET).
- El informe final se guarda con «EVM» en el nombre, como la evolución mensual (decidido el 3 de diciembre de 2026). Al importar, se reconoce como final solo si el nombre del archivo dice «final»; si no, entra como evolución.
- MVVM y modelos de respaldo para Gemini.
