-- De dónde salió el nombre guardado del paciente: 'HISTORIA' (historia clínica, o plan e informe hechos con ella),
-- 'ASIGNACION' (correo de asignación) u 'OTRO' (Excel, calendario). Nulo en los registrados antes de esta versión.
-- Si dos fuentes escriben el mismo nombre con una letra distinta, manda la de más prioridad sin preguntar.
ALTER TABLE pacientes ADD COLUMN nombre_origen TEXT;
