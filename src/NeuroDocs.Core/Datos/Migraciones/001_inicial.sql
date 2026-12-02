-- Fase 1: pacientes, ciclos de tratamiento, órdenes, documentos, CIE-10 y registro de cambios.
-- Fechas en texto ISO 8601 (AAAA-MM-DD o AAAA-MM-DDTHH:MM:SS) y meses como AAAA-MM.
-- Las rutas de documentos son relativas a la carpeta de documentos configurada.

CREATE TABLE pacientes (
    id                      INTEGER PRIMARY KEY,
    tipo_documento          TEXT NOT NULL CHECK (tipo_documento IN ('CC', 'TI', 'CE', 'RC', 'PA', 'PT', 'MS', 'AS')),
    documento               TEXT NOT NULL,
    nombre                  TEXT NOT NULL,
    lugar_fecha_nacimiento  TEXT,
    edad                    TEXT,
    genero                  TEXT,
    escolaridad             TEXT,
    lateralidad             TEXT,
    problemas_colegio       TEXT,
    ocupacion               TEXT,
    estado_civil            TEXT,
    direccion               TEXT,
    telefonos               TEXT,
    email                   TEXT,
    remitido_por            TEXT,
    entidad                 TEXT,
    tipo_vinculacion        TEXT,
    acompanante             TEXT,
    diagnostico             TEXT,
    cie10                   TEXT,
    modalidad               TEXT CHECK (modalidad IN ('PRESENCIAL', 'VIRTUAL')),
    tipo_copago             TEXT CHECK (tipo_copago IN ('EXENTO', '11.5', '17.3', '23')),
    fecha_inicio            TEXT,
    franja_horaria          TEXT,
    campos_editados         TEXT NOT NULL DEFAULT '[]',   -- JSON: campos corregidos a mano, que un PDF no pisa
    creado_en               TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')),
    actualizado_en          TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')),
    UNIQUE (tipo_documento, documento)
);

CREATE INDEX ix_pacientes_nombre ON pacientes (nombre);

-- Un tratamiento: de la CUPS al alta. Un paciente puede volver con un ciclo nuevo.
CREATE TABLE ciclos (
    id                  INTEGER PRIMARY KEY,
    paciente_id         INTEGER NOT NULL REFERENCES pacientes (id),
    fecha_inicio        TEXT,
    meses_autorizados   INTEGER,
    sesiones_mensuales  INTEGER,
    estado              TEXT NOT NULL DEFAULT 'ACTIVO' CHECK (estado IN ('ACTIVO', 'ALTA')),
    fecha_alta          TEXT,
    creado_en           TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime'))
);

CREATE INDEX ix_ciclos_paciente ON ciclos (paciente_id);

CREATE TABLE documentos (
    id              INTEGER PRIMARY KEY,
    paciente_id     INTEGER NOT NULL REFERENCES pacientes (id),
    ciclo_id        INTEGER REFERENCES ciclos (id),
    tipo            TEXT NOT NULL CHECK (tipo IN ('ECC', 'CUPS', 'ORDEN_COBRO', 'EXAMEN', 'PLAN', 'EVOLUCION', 'FINAL')),
    mes             TEXT,                       -- AAAA-MM
    ruta_pdf        TEXT,
    ruta_docx       TEXT,
    contenido       TEXT,                       -- JSON: conservadas/alteradas, condición y plan actual
    origen_texto    TEXT CHECK (origen_texto IN ('GEMINI', 'CLAUDE', 'MANUAL')),
    sha256          TEXT,
    creado_en       TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime'))
);

CREATE INDEX ix_documentos_paciente ON documentos (paciente_id, tipo, mes);
CREATE INDEX ix_documentos_sha256 ON documentos (sha256);

CREATE TABLE ordenes (
    id                  INTEGER PRIMARY KEY,
    paciente_id         INTEGER NOT NULL REFERENCES pacientes (id),
    ciclo_id            INTEGER REFERENCES ciclos (id),
    tipo                TEXT NOT NULL CHECK (tipo IN ('CUPS', 'COBRO')),
    numero              TEXT UNIQUE,            -- "2696-000000001"; varias órdenes sin número son válidas
    fecha_orden         TEXT,
    mes                 TEXT,                   -- AAAA-MM al que corresponde
    sesiones_mes        INTEGER,
    meses               INTEGER,
    cantidad_autorizada INTEGER,
    cie10               TEXT,
    documento_id        INTEGER REFERENCES documentos (id),
    creado_en           TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime'))
);

CREATE INDEX ix_ordenes_paciente ON ordenes (paciente_id, mes);

CREATE TABLE cie10 (
    codigo      TEXT PRIMARY KEY,               -- sin punto y en mayúsculas: F067
    descripcion TEXT NOT NULL
);

CREATE TABLE cambios (
    id              INTEGER PRIMARY KEY,
    fecha           TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')),
    autor           TEXT NOT NULL CHECK (autor IN ('USUARIO', 'IMPORTACION', 'CLAUDE')),
    entidad         TEXT NOT NULL,              -- 'pacientes', 'ordenes'…
    entidad_id      INTEGER NOT NULL,
    campo           TEXT,                       -- nulo cuando el cambio es crear o borrar el registro
    valor_anterior  TEXT,
    valor_nuevo     TEXT
);

CREATE INDEX ix_cambios_entidad ON cambios (entidad, entidad_id);
