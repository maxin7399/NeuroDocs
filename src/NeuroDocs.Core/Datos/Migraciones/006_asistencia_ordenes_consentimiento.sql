-- Asistencia: la deciden el Excel de seguimiento y la app, ya no el calendario (decisión del profesional,
-- 4 de diciembre de 2026). «estado» queda como lo que dice el calendario; «asistencia» es lo marcado.
ALTER TABLE citas ADD COLUMN asistencia TEXT CHECK (asistencia IN ('ASISTIO', 'NO_ASISTIO', 'CANCELADA'));
ALTER TABLE citas ADD COLUMN asistencia_origen TEXT CHECK (asistencia_origen IN ('APP', 'EXCEL'));
-- JSON: dos fuentes no coinciden (Excel, calendario, app) y el profesional dejó la decisión para después.
ALTER TABLE citas ADD COLUMN asistencia_revisar TEXT;

-- Lo marcado a mano antes de esta versión se conserva como marcado en la app.
UPDATE citas SET asistencia = CASE estado WHEN 'NORMAL' THEN 'ASISTIO' ELSE estado END, asistencia_origen = 'APP'
WHERE campos_editados LIKE '%"estado"%';
UPDATE citas SET campos_editados = (SELECT json_group_array(value) FROM json_each(citas.campos_editados) WHERE value <> 'estado')
WHERE campos_editados LIKE '%"estado"%';

-- Órdenes de cobro: una orden sin usar sirve para otro mes. «mes» es el mes en que se usa; «mes_original», el que se
-- le asignó al registrarla. «historial» = 1: otra orden la reemplazó en su mes y ya no se usa para cobrar.
ALTER TABLE ordenes ADD COLUMN mes_original TEXT;
ALTER TABLE ordenes ADD COLUMN historial INTEGER NOT NULL DEFAULT 0;

-- Diagnóstico y CIE-10: de dónde salió lo guardado ('HISTORIA' > 'CUPS' > 'COBRO' > 'OTRO').
ALTER TABLE pacientes ADD COLUMN diagnostico_origen TEXT;
ALTER TABLE pacientes ADD COLUMN cie10_origen TEXT;
-- Consentimiento informado según el Excel de seguimiento (columna CI): 1 firmado, 0 no. El documento va en «documentos».
ALTER TABLE pacientes ADD COLUMN consentimiento_excel INTEGER;

-- Documentos: el consentimiento informado deja de pasar por informe de pruebas. SQLite no cambia un CHECK: se rehace
-- la tabla. Las órdenes apuntan a documentos: se guardan sus enlaces, se rehace y se devuelven.
CREATE TEMP TABLE enlaces_orden AS SELECT id, documento_id FROM ordenes WHERE documento_id IS NOT NULL;
UPDATE ordenes SET documento_id = NULL WHERE documento_id IS NOT NULL;

CREATE TABLE documentos_nueva (
    id              INTEGER PRIMARY KEY,
    paciente_id     INTEGER NOT NULL REFERENCES pacientes (id),
    ciclo_id        INTEGER REFERENCES ciclos (id),
    tipo            TEXT NOT NULL CHECK (tipo IN ('ECC', 'CUPS', 'ORDEN_COBRO', 'EXAMEN', 'PLAN', 'EVOLUCION', 'FINAL', 'CONSENTIMIENTO')),
    mes             TEXT,
    ruta_pdf        TEXT,
    ruta_docx       TEXT,
    contenido       TEXT,
    origen_texto    TEXT CHECK (origen_texto IN ('GEMINI', 'CLAUDE', 'MANUAL')),
    sha256          TEXT,
    creado_en       TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')),
    fecha_documento TEXT,
    nombre_original TEXT
);
INSERT INTO documentos_nueva (id, paciente_id, ciclo_id, tipo, mes, ruta_pdf, ruta_docx, contenido, origen_texto, sha256,
                              creado_en, fecha_documento, nombre_original)
SELECT id, paciente_id, ciclo_id, tipo, mes, ruta_pdf, ruta_docx, contenido, origen_texto, sha256,
       creado_en, fecha_documento, nombre_original FROM documentos;
DROP TABLE documentos;
ALTER TABLE documentos_nueva RENAME TO documentos;
CREATE INDEX ix_documentos_paciente ON documentos (paciente_id, tipo, mes);
CREATE INDEX ix_documentos_sha256 ON documentos (sha256);

UPDATE ordenes SET documento_id = (SELECT e.documento_id FROM enlaces_orden e WHERE e.id = ordenes.id)
WHERE id IN (SELECT id FROM enlaces_orden);
DROP TABLE enlaces_orden;
