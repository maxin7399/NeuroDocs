-- El paciente dejó de venir este mes (abandono): el mes no se cobra, aunque el calendario muestre citas
-- (respuesta del profesional, 2 de diciembre de 2026: en noviembre, dos pacientes abandonaron y no se cobraron).
ALTER TABLE meses_paciente ADD COLUMN abandono INTEGER NOT NULL DEFAULT 0;
