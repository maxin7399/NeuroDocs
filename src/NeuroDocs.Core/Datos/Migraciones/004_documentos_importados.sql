-- Importador de carpetas: la fecha propia de cada documento (entrevista, expedición, elaboración; "AAAA-MM" si solo
-- se conoce el mes, como la emisión del plan) y el nombre que tenía el archivo antes de copiarlo con el nombre de la app.
ALTER TABLE documentos ADD COLUMN fecha_documento TEXT;
ALTER TABLE documentos ADD COLUMN nombre_original TEXT;
