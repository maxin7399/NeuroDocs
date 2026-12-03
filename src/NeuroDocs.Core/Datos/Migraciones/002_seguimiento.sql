-- Fase 2: citas del calendario, lo que el profesional decide cada mes, parámetros e importaciones.
-- Las horas de las citas son locales de Colombia (UTC−5), en texto AAAA-MM-DDTHH:MM:SS.

-- Una cita importada del calendario (o escrita a mano). Lo que se calcula (asistencias, cobro) no se guarda.
CREATE TABLE citas (
    id                  INTEGER PRIMARY KEY,
    paciente_id         INTEGER NOT NULL REFERENCES pacientes (id),
    ciclo_id            INTEGER REFERENCES ciclos (id),
    inicio              TEXT NOT NULL,
    fin                 TEXT NOT NULL,
    minutos             INTEGER NOT NULL,           -- 60 normal; 30 = sesión del plan (primer mes)
    estado              TEXT NOT NULL DEFAULT 'NORMAL'
                        CHECK (estado IN ('NORMAL', 'NO_ASISTIO', 'CANCELADA')),
    evolucion           TEXT NOT NULL DEFAULT 'PENDIENTE'
                        CHECK (evolucion IN ('PENDIENTE', 'SUBIDA', 'NO_APLICA')),
    evolucion_subida_en TEXT,
    uid                 TEXT,                       -- del .ics; nulo en las citas escritas a mano
    ocurrencia          TEXT NOT NULL DEFAULT '',   -- inicio original de una cita repetida; '' si no se repite
    titulo              TEXT,                       -- tal como estaba en el calendario
    eliminada           INTEGER NOT NULL DEFAULT 0, -- 1: desapareció del calendario en una importación posterior
    campos_editados     TEXT NOT NULL DEFAULT '[]', -- JSON: lo corregido a mano, que una importación no pisa
    creado_en           TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')),
    actualizado_en      TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')),
    UNIQUE (uid, ocurrencia)
);

CREATE INDEX ix_citas_paciente ON citas (paciente_id, inicio);
CREATE INDEX ix_citas_inicio ON citas (inicio);

-- Lo que el profesional decide o registra de cada paciente en un mes.
CREATE TABLE meses_paciente (
    id                  INTEGER PRIMARY KEY,
    paciente_id         INTEGER NOT NULL REFERENCES pacientes (id),
    mes                 TEXT NOT NULL,              -- AAAA-MM
    ciclo_id            INTEGER REFERENCES ciclos (id),
    orden_id            INTEGER REFERENCES ordenes (id),
    congelado           INTEGER NOT NULL DEFAULT 0, -- el mes no se cobra; sus citas se cobran con las del siguiente
    copago_pagado_en    TEXT,
    copago_comprobante  TEXT,                       -- nombre de quien pagó y últimos 4 dígitos
    solicitud_orden     TEXT NOT NULL DEFAULT 'SIN_SOLICITAR'
                        CHECK (solicitud_orden IN ('SIN_SOLICITAR', 'EN_TRAMITE', 'DESCARGADA')),
    observacion         TEXT,
    actualizado_en      TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')),
    UNIQUE (paciente_id, mes)
);

-- Valores editables en Configuración (también los usará el MCP).
CREATE TABLE parametros (
    clave   TEXT PRIMARY KEY,
    valor   TEXT NOT NULL
);

INSERT INTO parametros (clave, valor) VALUES
    ('valor_sesion', '13902'),
    ('sesiones_por_defecto', '10'),
    ('copago_11.5', '53300'),
    ('copago_17.3', '80200'),
    ('copago_23', '106600');
-- calendario_trabajo: nombre del calendario de Google con las citas. Sin valor, el que tenga más citas con documento.

CREATE TABLE importaciones (
    id          INTEGER PRIMARY KEY,
    tipo        TEXT NOT NULL CHECK (tipo IN ('CALENDARIO', 'EXCEL')),
    archivo     TEXT,
    sha256      TEXT,
    desde       TEXT,
    hasta       TEXT,
    resumen     TEXT,                               -- JSON
    creado_en   TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime'))
);
