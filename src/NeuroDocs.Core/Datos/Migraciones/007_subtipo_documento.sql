-- Tipo de historia clínica (ECC, AD4, AD5…): va en el nombre del archivo según el estándar del profesional
-- (decisión del 4 de diciembre de 2026). Nulo en los demás documentos.
ALTER TABLE documentos ADD COLUMN subtipo TEXT;
