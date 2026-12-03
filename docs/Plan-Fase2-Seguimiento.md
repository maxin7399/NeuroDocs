# Fase 2 — Seguimiento mensual

Objetivo: reemplazar el Excel mensual del profesional. Las citas salen de su Google Calendar (exportado, sin conexión), la asistencia de lo que él ya escribe en el título de cada cita, y la app calcula el resto: quién es nuevo, cuánto se cobra por paciente, qué evoluciones faltan por subir, qué copagos faltan y quién termina su ciclo. Es la base de la cuenta de cobro (fase 3) y de las alertas (fase 4).

Al terminar la fase 2, el profesional podrá:

- importar el calendario (el zip que exporta Google) y ver las citas de cada paciente, con asistencias e inasistencias;
- traer de una vez los datos de su Excel actual (teléfono, modalidad, copago, orden, meses autorizados, diagnóstico);
- ver cada mes, por paciente: S1–S5, asistencias, primer mes, sesiones que se cobran, copago, solicitud de la orden y evoluciones pendientes;
- marcar evoluciones como subidas y recibir cada mañana el aviso de las que faltan;
- registrar el pago del copago, congelar una orden y dar de alta;
- sacar los listados que pide el centro (egresos e ingresos del mes, menores, afectación severa, por diagnóstico) en Excel, Word, PDF o texto;
- abrir WhatsApp con el paciente desde la app.

Fuera de esta fase: cuenta de cobro, relaciones y PILA (fase 3, usa el cálculo del paso 4); avisos de órdenes por pedir o por vencer (fase 4); MCP (fase 5). El correo a la Dra. lo sigue enviando él.

Reglas de dominio: [Pendientes.md, sección 2](Pendientes.md#2-lo-que-sabemos-del-seguimiento-y-el-cobro). Datos reales para probar (no versionados): `base de seguimiento/` (calendario desde agosto de 2026, Excel y documentos de cobro de noviembre, una orden con copago).

---

## Principios (los de la fase 1, más dos)

1. Todo en `NeuroDocs.Core`, cada acción es un servicio, todo cambio queda en `cambios`, nada se pisa en silencio, errores previsibles sin excepciones.
2. **El calendario manda en las fechas.** Las citas no se escriben a mano en la app: se importan. Reimportar actualiza, no duplica. (Corregir a mano queda posible y se respeta, como los campos editados de la ficha.)
3. **Lo que se calcula no se guarda dos veces.** Asistencias, primer mes y unidades a cobrar se calculan desde las citas; solo se guarda lo que decide el profesional (congelar, alta, pago del copago, evolución subida, observaciones).

---

## Paso 1 — Migración 002: citas, meses y parámetros

```
citas
  id, paciente_id, ciclo_id
  inicio, fin                 -- hora local de Colombia, ISO 8601
  minutos                     -- 60 normal, 30 = sesión del plan
  no_asistio                  -- 0/1, de «NO ASISTIO» en el título (o marcado a mano)
  evolucion                   -- PENDIENTE / SUBIDA / NO_APLICA (inasistencia, citas anteriores a la primera importación)
  evolucion_subida_en
  uid, ocurrencia             -- del .ics; UNIQUE (uid, ocurrencia). Citas manuales: uid nulo
  titulo                      -- tal como estaba en el calendario
  eliminada                   -- 1 si desapareció del calendario en una importación posterior
  campos_editados, creado_en, actualizado_en

meses_paciente                -- lo que el profesional decide o registra cada mes
  id, paciente_id, mes (AAAA-MM), ciclo_id, orden_id
  congelado                   -- 0/1: ese mes no se cobra; las citas pendientes pasan al siguiente
  copago_pagado_en, copago_comprobante
  solicitud_orden             -- SIN_SOLICITAR / EN_TRAMITE / DESCARGADA (la orden del mes siguiente)
  observacion
  UNIQUE (paciente_id, mes)

parametros                    -- clave/valor, editables en Configuración (también los usará el MCP)
  valor_sesion = 13902
  copago_11.5 = 53300, copago_17.3 = 80200, copago_23 = 106600
  afectacion_severa = (JSON con los grupos de AfectacionSevera.PorDefecto)
  calendario_trabajo = "Yilmar Alfaro CNDC"

importaciones
  id, tipo (CALENDARIO / EXCEL), archivo, sha256, desde, hasta, resumen (JSON), creado_en
```

- `ciclos` ya existe: se usa para fecha de inicio, meses autorizados y alta.
- `pacientes.tipo_copago` tiene un CHECK con los tres porcentajes conocidos. Quitarlo exige recrear la tabla en SQLite: se deja así mientras la EPS no cambie de porcentajes (la app ya avisa si llega otro).
- Criterio de listo: migración sobre base vacía y sobre una de la 1.5.2 (con copia previa automática, como en la fase 1).

## Paso 2 — Lector del calendario (`LectorCalendario`)

Entrada: el zip de Google Calendar o un `.ics` suelto. Salida: lista de `CitaCalendario` (línea del paciente, inicio, fin, inasistencia, uid, ocurrencia, título) y lista de eventos no reconocidos.

- Del zip, solo el calendario de trabajo (parámetro `calendario_trabajo`; si no está, el que tenga más eventos con documento). Cumpleaños y Familia se ignoran.
- `.ics`: desplegar líneas partidas, quitar escapes (`\,`), horas UTC (`Z`) a Colombia (UTC−5, sin horario de verano), eventos de día completo fuera.
- Recurrentes: `RRULE` semanal con `COUNT`/`UNTIL`/`BYDAY`, `EXDATE` y excepciones con `RECURRENCE-ID` (hay 3 en septiembre).
- Título: quitar «NO ASISTIO» y sus variantes («ASITIO», «ASISITO», «ASISTÍO»…) → inasistencia; quitar «R-»; el resto va a `LineaPaciente` (ya tolera comas, guiones, «CC:», «TI», varios teléfonos o ninguno).
- Cita = evento con documento. Sin documento: «BLOQUEADO…» y eventos personales se descartan; los que parecen paciente (nombre + edad o teléfono) van a «no reconocidos».
- Pruebas sintéticas (`Lineas`/texto `.ics` inventado) para cada caso; `[FactConMuestra]` con el zip real si está en `muestras/`: 945 eventos, 911 con documento, 62 inasistencias, 21 citas de 30 min en diciembre.

## Paso 3 — Importar calendario y Excel

**Calendario** (`ImportadorCalendario`), con vista previa antes de guardar (como «Guardar en la base»):

- Paciente por documento. Si no existe, se ofrece crearlo con lo que trae el título (nombre, edad, teléfono). Si el nombre o teléfono difieren, aviso de diferencias como en la fase 1.
- Alta o actualización por `uid` + `ocurrencia`; lo que estaba en el rango importado y ya no viene → `eliminada`. Una cita editada a mano no se pisa.
- Evoluciones: las citas anteriores a la primera importación quedan `NO_APLICA` (no aparecen 600 pendientes el primer día); desde ahí, cada cita asistida y pasada nace `PENDIENTE`.
- Resumen: N citas nuevas, actualizadas, eliminadas, pacientes nuevos, no reconocidos.

**Excel de seguimiento** (una sola vez, para no empezar en blanco; `ImportadorExcelSeguimiento`): de la hoja del mes, por documento (columnas CC/TI): teléfono, edad, fecha de inicio, modalidad, copago y si lo pagó, solicitud de la orden, número de orden, cantidad de meses autorizados, CIE-10. Mismo criterio de diferencias. No importa S1–S5 (salen del calendario).

## Paso 4 — Cálculo del mes (`SeguimientoMes`)

Por paciente y mes, desde las citas (sin guardar nada):

- S1–S5: citas del mes en orden; asistencias e inasistencias.
- **Primer mes**: el mes de la cita de 30 min (o el primero del ciclo). Paquete = sesiones de la orden del mes (por defecto 10); en el primer mes, una menos (10 → 9, 8 → 7).
- **Se cobra**: ≥ 2 asistencias → el paquete completo; 1 asistencia → nada (y el paciente sale); 3 inasistencias seguidas → sale del programa.
- **Mes congelado**: no se cobra; el mes siguiente se cobran sus citas más las que quedaron (las 5).
- **Unidades por día** (para la relación de cuenta de cobro de la fase 3): 2 por cita de 1 h, 1 por la de 30 min, también en los días de inasistencia si el mes se cobra; nunca más que el paquete.
- Avisos: más citas agendadas que el paquete; paciente sin orden del mes; meses autorizados cumplidos.
- **Criterio de listo**: con el calendario real y la relación de noviembre (`[FactConMuestra]`, solo totales, sin nombres en el repositorio): 448 unidades = $6.228.096, y la diferencia por paciente explicada (las fechas mal copiadas del Excel).

## Paso 5 — Evoluciones pendientes

- Marcar una cita como evolución subida, o todas las de un día, desde la pantalla de seguimiento y desde la ficha.
- Al abrir la app y cada mañana (si quedó abierta): aviso en la barra «Tienes N evoluciones sin subir (la más antigua del día X)», con botón para ver la lista. Sin notificación de Windows por ahora (él aceptó probar así).

## Paso 6 — Copago, solicitud de orden, congelar y alta

- Copago del mes: exento / pendiente / pagado (fecha y comprobante: nombre del pagador y últimos 4 dígitos). Valor según `parametros`. Pendiente en rojo desde el inicio del mes; vence antes de la primera cita del mes.
- Solicitud de la orden del mes siguiente: sin solicitar / en trámite / descargada. Cargar la orden de cobro del mes siguiente la marca descargada. (El aviso desde el día 20 es de la fase 4.)
- Congelar el mes: acción en la ficha, con observación automática para la relación administrativa («Orden congelada en noviembre: 2 citas en noviembre y 3 en diciembre»).
- Alta: cierra el ciclo (fecha de la última cita); al volver con orden nueva se abre otro ciclo.
- Meses del ciclo: se cuentan los meses con citas, sin los congelados; al llegar a los autorizados, el paciente aparece en «egresos» de ese mes.

## Paso 7 — Listados y exportación

- Listados: egresos e ingresos del mes, menores de edad, afectación severa (`AfectacionSevera` con la lista de `parametros`), por CIE-10, por modalidad, activos.
- Columnas del de egresos e ingresos: Movimiento, Nombre, Documento, Edad, Teléfono, Modalidad, Fecha de inicio, Fecha de finalización, Meses autorizados, CIE-10, Diagnóstico, Afectación severa, Copago, Observación.
- Exportar: Excel (paquete nuevo `ClosedXML`), Word (OpenXml, como los planes), texto (separado por tabulaciones, para pegar en Excel o en un correo) y PDF (Word por COM, solo en la app de Windows). Botón «Copiar» para pegar directo.
- Configuración: editar la lista de diagnósticos severos, los valores del copago y el valor de la sesión.

## Paso 8 — Pantalla de seguimiento

- Módulo «Seguimiento» en el menú lateral, entre Pacientes y Plan.
- Arriba: mes (anterior / siguiente), «Importar calendario…», resumen (activos, nuevos, egresos, sesiones a cobrar y total del mes, evoluciones pendientes, copagos pendientes).
- Tabla de pacientes del mes: nombre, S1–S5 (asistió / no asistió / agendada / plan), estado del mes, se cobra, copago, solicitud de orden, evoluciones pendientes, modalidad, botón WhatsApp (`https://wa.me/57…`, elige si hay varios teléfonos). Filtro por texto y por estado.
- Ficha del paciente: pestaña nueva «Citas» (por mes) y acciones congelar / alta / pago de copago.
- Diseño «Lavanda neón» existente; revisar en 1920×1080, 1536×864 y 1366×768 con el programa desechable de render (ver `CLAUDE.md`).

## Paso 9 — Versión 1.6.0

- `publicar.ps1`, probar el zip con una base de la 1.5.2 (migración) y con el calendario real en modo de prueba.
- Actualizar `CLAUDE.md` (módulo de seguimiento) y `Pendientes.md`.

---

## Orden de trabajo

| Paso | Contenido | Depende de |
|---|---|---|
| 1 | Migración 002 | — |
| 2 | Lector del calendario | — |
| 3 | Importar calendario y Excel | 1, 2 |
| 4 | Cálculo del mes | 3 |
| 5 | Evoluciones pendientes | 3 |
| 6 | Copago, solicitud, congelar, alta | 1, 4 |
| 7 | Listados y exportación | 4, 6 |
| 8 | Pantalla de seguimiento | 4–7 |
| 9 | Versión 1.6.0 | 8 |

Los pasos 1 y 2 no dependen entre sí. El 4 se puede validar con noviembre antes de tener pantalla.

### Avance (2 de diciembre de 2026)

Hechos en Core, con pruebas, sin pantalla todavía:

- **Paso 1**: `002_seguimiento.sql` (`citas`, `meses_paciente`, `parametros`, `importaciones`) y `Parametros`.
- **Paso 2**: `LectorIcs` (UTC, TZID, líneas partidas, día completo, RRULE semanal/diaria con COUNT/UNTIL/BYDAY/INTERVAL, EXDATE, RECURRENCE-ID movidas y canceladas), `LectorCalendario` (zip o .ics, elige el calendario con más citas), `TituloCita` y `MarcaTitulo` (marcas mal escritas por distancia de edición; las irreconocibles no se marcan y dan aviso). Calendario real: 914 citas, 62 inasistencias, 85 pacientes, ningún aviso.
- **Paso 3**: `RegistroCitas.Importar` (vista previa, UID + ocurrencia, eliminadas y restauradas, primera importación sin evoluciones pendientes del pasado) e `ImportadorExcelSeguimiento` (ficha, orden del mes, copago pagado, solicitud). Excel real sobre el calendario: 53 filas, 262 datos completados, 50 órdenes, 6 pacientes con diferencias (teléfono, nombre, edad) para revisar.
- **Paso 4**: `SeguimientoMes.Calcular`. Noviembre real: 448 sesiones = $6.228.096, igual que la relación (las diferencias de día son fechas mal copiadas al Excel).

Después (mismo día), con las respuestas del profesional:

- Migración `003_abandono.sql`: `meses_paciente.abandono` (el mes no se cobra aunque el calendario muestre citas).
- `RegistroMeses` (congelar, abandono, pago del copago, solicitud, observación), `RegistroOrdenes.CambiarSesionesMes` y `ServicioSeguimiento` (arma el mes desde la base). Noviembre por la base, con las decisiones del profesional: 448 sesiones = $6.228.096.
- **Pantalla** `Vistas/SeguimientoVista` (módulo «Seguimiento» del menú lateral): mes anterior/siguiente, resumen, importar calendario y Excel con vista previa y revisión de diferencias, tabla con S1–S5, detalle con congelar/abandono, sesiones de la orden, solicitud, copago, evoluciones por subir y WhatsApp, y «Copiar relación» (sesiones por día para pegar en Excel).
- **Asistencia marcada en la app**: tocar una cita (círculo de la lista o fila del panel) abre un menú: asistió, no asistió, cancelada o «como diga el calendario». `RegistroCitas.MarcarAsistencia` guarda el estado y agrega `estado` a `citas.campos_editados`, así que reimportar no lo pisa; si el calendario cambia su marca y contradice lo marcado, la importación lo avisa y lo deja. «Asistió» marcado cuenta aunque la hora no haya pasado; las canceladas se ven («–») pero no cuentan.
- **Confirmaciones**: confirmación en lo que no tiene vuelta atrás y «Deshacer» en los cambios rápidos del seguimiento. «Borrar mes…» (`BorradoMes`) y abrir WhatsApp piden la contraseña de acceso (`ConfirmacionContrasena`); borrar avisa si hay copia de seguridad y ofrece hacer una antes.

Completado el 3 de diciembre de 2026 (versión 1.6.0):

- **Aviso de evoluciones** (paso 5): al abrir, al desbloquear y cada día nuevo con la app abierta, la barra dice cuántas evoluciones faltan y desde cuándo; «Ver» abre Seguimiento en el mes de la más antigua con «Por atender».
- **Ciclos y alta** (paso 6): `CicloTratamiento` calcula el ciclo desde las citas (sin guardarlo): mes del ciclo sin congelados (sumando los meses desde la fecha de inicio de la ficha si es anterior al calendario importado), meses autorizados de la orden más reciente, egreso al cumplirlos o por alta. Ingreso = mes de la sesión del plan, o el primero de un ciclo nuevo tras un alta. `RegistroCiclos` guarda solo las altas (tabla `ciclos`); el detalle del mes tiene «Tratamiento» con «Dar de alta…» (fecha de la última cita, con deshacer) y «Quitar el alta». Observación automática del congelado en el mes congelado y en el siguiente. Borrar un mes también borra sus altas.
- **Ficha**: pestaña «Citas» por mes (ciclo, asistencia, días) con «Ver en Seguimiento».
- **Listados** (paso 7): `ListadosMes` (egresos e ingresos con las columnas del centro, activos, menores, afectación severa, por CIE-10, por modalidad); ventana «Listados…» con vista previa, «Copiar» (tabulaciones) y «Guardar en Excel» (ClosedXML). Word y PDF quedan para la fase 3 si los pide.
- **Configuración**: valor de la sesión, sesiones por defecto, valores del copago y lista de diagnósticos severos (`parametros`).

## Pendiente de confirmar (no bloquea)

- Que una cita pasada sin «NO ASISTIO» cuenta como asistida (así lleva hoy su calendario).
- Desde qué fecha empiezan a contar las evoluciones pendientes (propuesta: la primera importación).
- La lista de afectación severa y las columnas del listado de egresos e ingresos (cuando las vea en la app).
- Fin de diciembre: Excel, relación de cuenta de cobro, cuenta de cobro, relación administrativa y nueva exportación del calendario, para validar el paso 4 con dos meses.
