-- Demo catalogue for local development and screenshots.
-- Idempotent: existing SKUs are left untouched.
INSERT INTO medicines (sku, name_en, name_ar, generic_name, pharmaceutical_form, route, units_per_pack,
                       tax_rate_id, selling_price, prescription_required, controlled_class, data_source, external_code)
SELECT v.sku, v.name_en, v.name_ar, v.generic_name, v.form, v.route, v.units, t.id, v.price, v.rx, v.ctrl,
       'demo_seed', v.sku
FROM (VALUES
    ('MED-0001', 'Cataflam 50mg 20 tabs', 'كاتافلام 50 مجم 20 قرص', 'Diclofenac potassium', 'Tablets', 'ORAL', 20, 86.00, false, 'NONE'),
    ('MED-0002', 'Augmentin 1g 14 tabs', 'أوغمنتين 1 جم 14 قرص', 'Amoxicillin + Clavulanic acid', 'Tablets', 'ORAL', 14, 60.00, true, 'NONE'),
    ('MED-0003', 'Panadol Extra 24 tabs', 'بنادول إكسترا 24 قرص', 'Paracetamol + Caffeine', 'Tablets', 'ORAL', 24, 42.50, false, 'NONE'),
    ('MED-0004', 'Congestal 20 tabs', 'كونجستال 20 قرص', 'Paracetamol + Pseudoephedrine', 'Tablets', 'ORAL', 20, 36.00, false, 'NONE'),
    ('MED-0005', 'Voltaren 50mg 20 tabs', 'فولتارين 50 مجم 20 قرص', 'Diclofenac sodium', 'Tablets', 'ORAL', 20, 74.00, false, 'NONE'),
    ('MED-0006', 'Amoxil 500mg 12 caps', 'أموكسيل 500 مجم 12 كبسولة', 'Amoxicillin', 'Capsules', 'ORAL', 12, 55.00, true, 'NONE'),
    ('MED-0007', 'Zyrtec 10mg 10 tabs', 'زيرتك 10 مجم 10 قرص', 'Cetirizine', 'Tablets', 'ORAL', 10, 39.00, false, 'NONE'),
    ('MED-0008', 'Nexium 40mg 14 tabs', 'نيكسيوم 40 مجم 14 قرص', 'Esomeprazole', 'Tablets', 'ORAL', 14, 165.00, true, 'NONE'),
    ('MED-0009', 'Claritine 10mg 20 tabs', 'كلاريتين 10 مجم 20 قرص', 'Loratadine', 'Tablets', 'ORAL', 20, 48.00, false, 'NONE'),
    ('MED-0010', 'Tramal 50mg 20 caps', 'ترامادول 50 مجم 20 كبسولة', 'Tramadol', 'Capsules', 'ORAL', 20, 60.00, true, 'SCHEDULE_2'),
    ('MED-0011', 'Ventolin inhaler 100mcg', 'فنتولين بخاخ 100 ميكروجرام', 'Salbutamol', 'Inhaler', 'INHALATION', 1, 58.00, true, 'NONE'),
    ('MED-0012', 'Betadine solution 15ml', 'بيتادين محلول 15 مل', 'Povidone iodine', 'Solution', 'TOPICAL', 1, 32.00, false, 'NONE')
) AS v(sku, name_en, name_ar, generic_name, form, route, units, price, rx, ctrl)
CROSS JOIN (SELECT id FROM tax_rates WHERE tax_code = 'EG-EXEMPT' LIMIT 1) t
ON CONFLICT (sku) DO NOTHING;
