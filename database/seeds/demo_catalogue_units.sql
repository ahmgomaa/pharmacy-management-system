-- The demo catalogue inserts medicines for local development and screenshots but no sale units, so
-- receiving one answered 404 and selling one crashed on the missing base unit. Give every demo
-- medicine a base unit, idempotently.
INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Piece', 'قطعة', 1, TRUE, TRUE
FROM medicines m
WHERE m.data_source = 'demo_seed'
ON CONFLICT (medicine_id, unit_name_en) DO NOTHING;
