-- The catalogue every capture runs against.
--
-- One file, called by every workflow that photographs the program: the with-server capture, the serverless
-- capture, the clean install and the portable proof. Three copies of this seed drifted apart once already, and
-- a change that was green in one workflow was red in another because of it. Edit here and nowhere else.
--
-- What the frames need from it: items to sell and import, a pack as well as loose pieces, one barcode printed on
-- two items, a batch expiring inside the ninety days the expiry screen reports, two purchase orders, a register
-- and a drawer for the till to open a shift against, one item below its minimum with a month of sales behind it
-- so the shortage screen computes a rate instead of showing dashes, a supplier on the batch so the
-- suggestions group under a real supplier, and customers with a credit ledger so the directory, the
-- statement and the receivables screen all carry rows instead of empty grids.

INSERT INTO tax_rates (tax_code, name_en, name_ar, rate, effective_from)
VALUES ('STD14', 'Standard 14%', 'ضريبة 14%', 0.14, DATE '2020-01-01')
ON CONFLICT (tax_code, effective_from) DO NOTHING;

INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
SELECT 'SEED-' || g, 'Paracetamol ' || g, 'باراسيتامول ' || g, 20, 50 + g, t.id
FROM generate_series(1, 12) AS g
CROSS JOIN LATERAL (
    SELECT id FROM tax_rates WHERE tax_code = 'STD14' ORDER BY effective_from DESC LIMIT 1
) t
ON CONFLICT (sku) DO NOTHING;

INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Piece', 'قطعة', 1, TRUE, TRUE
FROM medicines m WHERE m.sku LIKE 'SEED-%'
ON CONFLICT DO NOTHING;

-- A real pack of 20. Without it every frame shows the unusual case - a pharmacy that
-- sells only loose pieces - and hides the one a cashier actually meets at the counter.
INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Box', 'علبة', 20, FALSE, FALSE
FROM medicines m WHERE m.sku LIKE 'SEED-%'
ON CONFLICT DO NOTHING;

-- A substitute pair and a different medicine, so the alternatives panel has something true to show.
-- SEED-1 and SEED-ALT are the same medicine in the same strength and form - paracetamol 500 mg tablets - which
-- is the only thing the till may offer as a substitute. SEED-2 is a different medicine with the same shape, and
-- the frame fails if it is offered. Attributes, not just names: the rule compares the four columns.
UPDATE medicines SET generic_name = 'Paracetamol', pharmaceutical_form = 'TABLET', route = 'ORAL', dosage = '500 MG'
WHERE sku = 'SEED-1';

UPDATE medicines SET generic_name = 'Ibuprofen', pharmaceutical_form = 'TABLET', route = 'ORAL', dosage = '400 MG'
WHERE sku = 'SEED-2';

INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id, generic_name,
                       pharmaceutical_form, route, dosage)
SELECT 'SEED-ALT', 'Paracetamol Alternative 500', 'باراسيتامول بديل ٥٠٠', 20, 48, t.id,
       'Paracetamol', 'TABLET', 'ORAL', '500 MG'
FROM (SELECT id FROM tax_rates WHERE tax_code = 'STD14' ORDER BY effective_from DESC LIMIT 1) t
ON CONFLICT (sku) DO NOTHING;

INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Piece', 'قطعة', 1, TRUE, TRUE FROM medicines m WHERE m.sku = 'SEED-ALT'
ON CONFLICT DO NOTHING;

INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
SELECT m.id, 'SEED-ALT-1', DATE '2028-06-01', 'DAY', 9, 'ACTIVE' FROM medicines m WHERE m.sku = 'SEED-ALT'
ON CONFLICT DO NOTHING;

INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
SELECT (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1), b.id, 60, 0
FROM batches b WHERE b.batch_number = 'SEED-ALT-1'
ON CONFLICT (branch_id, batch_id) DO NOTHING;

-- One distributor code printed on two different items: the till has to list both and add neither.
INSERT INTO medicine_barcodes (id, medicine_id, barcode, barcode_type, source, is_primary)
SELECT gen_random_uuid(), m.id, '2000000000017', 'EAN13', 'TEST', FALSE
FROM medicines m WHERE m.sku IN ('SEED-1', 'SEED-2')
ON CONFLICT DO NOTHING;

INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
SELECT m.id, 'SEED-1', DATE '2028-01-01', 'DAY', 10, 'ACTIVE'
FROM medicines m WHERE m.sku LIKE 'SEED-%'
ON CONFLICT DO NOTHING;

INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
SELECT (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1), b.id, 100, 0
FROM batches b WHERE b.batch_number = 'SEED-1'
ON CONFLICT (branch_id, batch_id) DO NOTHING;

-- Two purchase orders, one approved and one part received: without them the orders screen is
-- photographed with no order at all, and nothing on it - the batch box included - is proved.
-- One batch that expires inside the thirty days the expiry screen's first window reports on, so that
-- screen shows a row, and its quarantine button has a batch to take off the shelf, instead of three
-- empty tables and a zero at the top.
-- It hangs on SEED-3, which no frame sells, on purpose: the till draws stock oldest-expiry-first, so a
-- near-expiry batch on SEED-1 was emptied by the frames that sell and count SEED-1 before the expiry
-- screen was ever photographed, and the screen then read as genuinely empty. Do not move it back to a
-- medicine the capture sells; a batch that exists but has no stock left proves nothing about the screen.
INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
SELECT m.id, 'SEED-NEAR', CURRENT_DATE + 21, 'DAY', 9, 'ACTIVE'
FROM medicines m WHERE m.sku = 'SEED-3'
ON CONFLICT DO NOTHING;

INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
SELECT (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1), b.id, 40, 0
FROM batches b WHERE b.batch_number = 'SEED-NEAR'
ON CONFLICT (branch_id, batch_id) DO NOTHING;

-- An item stocked as two batches of ten. A line of twenty cannot be filled by either batch alone,
-- so the only way the till can post it is by drawing from both - and the portable proof sells it and
-- then requires both batches at zero. It is the one place allocation is exercised against a real
-- engine, so it is seeded here where every proof can see it.
INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
SELECT 'TWO-BATCH', 'Amoxicillin 500', 'أموكسيسيلين ٥٠٠', 20, 90, t.id
FROM (SELECT id FROM tax_rates WHERE tax_code = 'STD14' ORDER BY effective_from DESC LIMIT 1) t
ON CONFLICT (sku) DO NOTHING;

INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Piece', 'قطعة', 1, TRUE, TRUE FROM medicines m WHERE m.sku = 'TWO-BATCH'
ON CONFLICT DO NOTHING;

INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Box', 'علبة', 20, FALSE, FALSE FROM medicines m WHERE m.sku = 'TWO-BATCH'
ON CONFLICT DO NOTHING;

INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
SELECT m.id, 'TWO-A', DATE '2027-12-01', 'DAY', 5, 'ACTIVE' FROM medicines m WHERE m.sku = 'TWO-BATCH'
ON CONFLICT DO NOTHING;

INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
SELECT m.id, 'TWO-B', DATE '2028-06-01', 'DAY', 5, 'ACTIVE' FROM medicines m WHERE m.sku = 'TWO-BATCH'
ON CONFLICT DO NOTHING;

-- On every active branch, not on whichever one a subquery happens to name first: the shelf has to be
-- there wherever the shift opens, and the portable proof is exactly where a second branch can exist.
INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
SELECT br.id, b.id, 10, 0
FROM batches b
CROSS JOIN branches br
WHERE b.batch_number IN ('TWO-A', 'TWO-B') AND br.is_active
ON CONFLICT (branch_id, batch_id) DO NOTHING;

-- The item the import frame's own file names, in the catalogue with a batch behind it. The frame that
-- trades from an import sells the first item it finds whose code is not one of the SEED ones, and until
-- this row existed there was nothing for it to sell: the import screen is a preview by design and writes
-- nothing, so that frame failed in every run - with a server and without one - and a red that cannot
-- turn green stops being read. Same code as the file the frame imports, a pack of twenty, stock on
-- every active branch so the frame can open its shift anywhere.
INSERT INTO medicines (sku, name_en, name_ar, units_per_pack, selling_price, tax_rate_id)
SELECT 'IMP-0001', 'Paracetamol imported 500', 'باراسيتامول مستورد ٥٠٠', 20, 60, t.id
FROM (SELECT id FROM tax_rates WHERE tax_code = 'STD14' ORDER BY effective_from DESC LIMIT 1) t
ON CONFLICT (sku) DO NOTHING;

INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Piece', 'قطعة', 1, TRUE, TRUE FROM medicines m WHERE m.sku = 'IMP-0001'
ON CONFLICT DO NOTHING;

INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit, is_default_sale_unit)
SELECT m.id, 'Box', 'علبة', 20, FALSE, FALSE FROM medicines m WHERE m.sku = 'IMP-0001'
ON CONFLICT DO NOTHING;

INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
SELECT m.id, 'IMP-BATCH-1', DATE '2029-06-01', 'DAY', 12, 'ACTIVE' FROM medicines m WHERE m.sku = 'IMP-0001'
ON CONFLICT DO NOTHING;

INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
SELECT br.id, b.id, 100, 0
FROM batches b CROSS JOIN branches br
WHERE b.batch_number = 'IMP-BATCH-1' AND br.is_active
ON CONFLICT (branch_id, batch_id) DO NOTHING;

-- One item whose minimum is above what is on the shelf, so the reorder screen has a line with a
-- suggestion instead of an empty grid and "no item is below its minimum stock".
UPDATE medicines SET minimum_stock = 150 WHERE sku = 'SEED-2';

INSERT INTO purchase_orders (id, order_number, supplier_id, branch_id, order_date, expected_date, status, created_by, created_at, updated_at)
SELECT gen_random_uuid(), 'PO-SEED-1',
       (SELECT id FROM suppliers WHERE is_active ORDER BY name LIMIT 1),
       (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1),
       CURRENT_DATE, CURRENT_DATE + 2, 'APPROVED',
       (SELECT id FROM users ORDER BY created_at LIMIT 1),
       now(), now()
WHERE NOT EXISTS (SELECT 1 FROM purchase_orders WHERE order_number = 'PO-SEED-1');

INSERT INTO purchase_order_items (id, purchase_order_id, medicine_id, unit_id, quantity, unit_cost)
SELECT gen_random_uuid(), o.id, m.id,
       (SELECT u.id FROM medicine_units u WHERE u.medicine_id = m.id AND u.is_base_unit LIMIT 1),
       100, 10
FROM purchase_orders o
JOIN medicines m ON m.sku IN ('SEED-1', 'SEED-2')
WHERE o.order_number = 'PO-SEED-1'
  AND NOT EXISTS (SELECT 1 FROM purchase_order_items i WHERE i.purchase_order_id = o.id AND i.medicine_id = m.id);

INSERT INTO purchase_orders (id, order_number, supplier_id, branch_id, order_date, expected_date, status, created_by, created_at, updated_at)
SELECT gen_random_uuid(), 'PO-SEED-2',
       (SELECT id FROM suppliers WHERE is_active ORDER BY name LIMIT 1),
       (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1),
       CURRENT_DATE - 3, CURRENT_DATE - 1, 'PARTIALLY_RECEIVED',
       (SELECT id FROM users ORDER BY created_at LIMIT 1),
       now(), now()
WHERE NOT EXISTS (SELECT 1 FROM purchase_orders WHERE order_number = 'PO-SEED-2');

INSERT INTO purchase_order_items (id, purchase_order_id, medicine_id, unit_id, quantity, unit_cost)
SELECT gen_random_uuid(), o.id, m.id,
       (SELECT u.id FROM medicine_units u WHERE u.medicine_id = m.id AND u.is_base_unit LIMIT 1),
       200, 9.5
FROM purchase_orders o
JOIN medicines m ON m.sku IN ('SEED-1', 'SEED-2')
WHERE o.order_number = 'PO-SEED-2'
  AND NOT EXISTS (SELECT 1 FROM purchase_order_items i WHERE i.purchase_order_id = o.id AND i.medicine_id = m.id);

INSERT INTO registers (branch_id, register_code, register_name)
SELECT b.id, 'POS-1', 'Main drawer'
FROM branches b
WHERE b.is_active
ORDER BY b.name_en
LIMIT 1
ON CONFLICT DO NOTHING;

INSERT INTO cash_containers (branch_id, register_id, container_type, name_en, name_ar)
SELECT r.branch_id, r.id, 'DRAWER', 'Main drawer', 'درج رئيسي'
FROM registers r
WHERE r.register_code = 'POS-1'
  AND NOT EXISTS (SELECT 1 FROM cash_containers c WHERE c.register_id = r.id);

-- The shortage list is only worth reading if its rate columns carry a rate: a month of sales for the
-- item that sits below its minimum, and a supplier on its batch, so Per day, Days left and Why read as
-- arithmetic instead of dashes and the group is a real supplier rather than "No supplier".
UPDATE batches SET supplier_id = (SELECT id FROM suppliers WHERE is_active ORDER BY name LIMIT 1)
WHERE batch_number IN ('SEED-1', 'SEED-NEAR');

DO $$
DECLARE
  v_branch uuid; v_register uuid; v_container uuid; v_user uuid;
  v_medicine uuid; v_unit uuid; v_tax uuid; v_session uuid; v_sale uuid; i int;
BEGIN
  SELECT id INTO v_branch FROM branches WHERE is_active ORDER BY name_en LIMIT 1;
  SELECT id INTO v_register FROM registers WHERE branch_id = v_branch ORDER BY register_code LIMIT 1;
  SELECT id INTO v_container FROM cash_containers WHERE register_id = v_register LIMIT 1;
  SELECT id INTO v_user FROM users ORDER BY created_at LIMIT 1;
  SELECT id INTO v_medicine FROM medicines WHERE sku = 'SEED-2';
  SELECT id INTO v_unit FROM medicine_units WHERE medicine_id = v_medicine AND is_base_unit LIMIT 1;
  SELECT id INTO v_tax FROM tax_rates ORDER BY effective_from LIMIT 1;
  IF v_register IS NULL OR v_container IS NULL OR v_medicine IS NULL OR v_unit IS NULL OR v_tax IS NULL THEN
    RAISE NOTICE 'sale history skipped: register, drawer, item or tax rate missing';
    RETURN;
  END IF;

  INSERT INTO cash_sessions (branch_id, register_id, cash_container_id, opened_by, opening_amount, opened_at, closed_at, status)
  VALUES (v_branch, v_register, v_container, v_user, 0, now() - interval '40 days', now() - interval '39 days', 'CLOSED')
  RETURNING id INTO v_session;

  FOR i IN 1..12 LOOP
    INSERT INTO sales (invoice_number, branch_id, register_id, cash_session_id, cashier_id, sale_date,
                       subtotal, total_amount, status, payment_status, posted_at)
    VALUES ('SEED-HIST-' || i, v_branch, v_register, v_session, v_user,
            now() - ((i * 2) || ' days')::interval, 25, 25, 'COMPLETED', 'PAID',
            now() - ((i * 2) || ' days')::interval)
    RETURNING id INTO v_sale;

    INSERT INTO sale_items (sale_id, medicine_id, unit_id, quantity, unit_price, tax_rate_id, tax_rate, line_total)
    VALUES (v_sale, v_medicine, v_unit, 10, 2.5, v_tax, 0, 25);
  END LOOP;
END $$;

-- The customer directory, the receivables screen and the customer statement all read customers, and the
-- last two read them through the credit ledger. Seeded here so the directory frame shows a directory
-- instead of "No customers match this search", a balance has somewhere to come from, and the statement
-- has lines inside its own default thirty-day window.
INSERT INTO customers (customer_code, full_name, phone, address, credit_limit, is_active)
VALUES
  ('CUS-00001', 'Ahmed Gamal', '01001234567', 'Dokki, Giza', 500.00, TRUE),
  ('CUS-00002', 'Nour El Din Hassan', '01112223344', 'Mohandessin, Giza', 750.00, TRUE),
  ('CUS-00003', 'Salma Abdel Rahman', '01223334455', 'Haram, Giza', 0.00, TRUE),
  ('CUS-00004', 'Mostafa Kamel', '01098887766', 'Faisal, Giza', 300.00, TRUE),
  ('CUS-00005', 'Hoda Ibrahim', '01555667788', 'Zamalek, Cairo', 1000.00, TRUE)
ON CONFLICT (customer_code) DO NOTHING;

DO $$
DECLARE
  v_branch uuid; v_register uuid; v_user uuid; v_session uuid; v_customer uuid; v_sale uuid;
BEGIN
  SELECT id INTO v_branch FROM branches WHERE is_active ORDER BY name_en LIMIT 1;
  SELECT id INTO v_register FROM registers WHERE branch_id = v_branch ORDER BY register_code LIMIT 1;
  SELECT id INTO v_user FROM users ORDER BY created_at LIMIT 1;
  SELECT id INTO v_customer FROM customers WHERE customer_code = 'CUS-00001';
  SELECT id INTO v_session FROM cash_sessions WHERE branch_id = v_branch ORDER BY opened_at DESC LIMIT 1;
  IF v_customer IS NULL OR v_session IS NULL OR v_user IS NULL THEN
    RAISE NOTICE 'customer credit history skipped: no customer, no shift or no user to hang it on';
    RETURN;
  END IF;

  -- Two credit invoices and one part payment, all inside the last thirty days: the statement's default
  -- window carries them, and the receivables screen has a balance to bucket by age.
  IF NOT EXISTS (SELECT 1 FROM sales WHERE invoice_number = 'SEED-CREDIT-1') THEN
    INSERT INTO sales (invoice_number, branch_id, register_id, cash_session_id, customer_id, cashier_id,
                       sale_date, subtotal, total_amount, amount_due, payment_status, status, posted_at)
    VALUES ('SEED-CREDIT-1', v_branch, v_register, v_session, v_customer, v_user,
            now() - interval '12 days', 320, 320, 320, 'UNPAID', 'COMPLETED', now() - interval '12 days')
    RETURNING id INTO v_sale;

    INSERT INTO customer_ledger (customer_id, branch_id, entry_date, document_type, document_id,
                                 debit, credit, balance_after)
    VALUES (v_customer, v_branch, now() - interval '12 days', 'SALE', v_sale, 320, 0, 320);
  END IF;

  IF NOT EXISTS (SELECT 1 FROM sales WHERE invoice_number = 'SEED-CREDIT-2') THEN
    INSERT INTO sales (invoice_number, branch_id, register_id, cash_session_id, customer_id, cashier_id,
                       sale_date, subtotal, total_amount, amount_due, payment_status, status, posted_at)
    VALUES ('SEED-CREDIT-2', v_branch, v_register, v_session, v_customer, v_user,
            now() - interval '5 days', 180, 180, 180, 'UNPAID', 'COMPLETED', now() - interval '5 days')
    RETURNING id INTO v_sale;

    INSERT INTO customer_ledger (customer_id, branch_id, entry_date, document_type, document_id,
                                 debit, credit, balance_after)
    VALUES (v_customer, v_branch, now() - interval '5 days', 'SALE', v_sale, 180, 0, 500);
  END IF;

  IF NOT EXISTS (SELECT 1 FROM customer_ledger WHERE customer_id = v_customer AND document_type = 'RECEIPT') THEN
    INSERT INTO customer_ledger (customer_id, branch_id, entry_date, document_type, document_id,
                                 debit, credit, balance_after)
    VALUES (v_customer, v_branch, now() - interval '3 days', 'RECEIPT', gen_random_uuid(), 0, 120, 380);
  END IF;
END $$;

-- The expense screen reads categories and booked spending. Without them the frame shows an empty grid and
-- "no expenses in this range", which reads like a fact about the pharmacy rather than a frame with nothing
-- in it. One category per source, and three expenses inside the screen's default thirty day window.
INSERT INTO expense_categories (name_en, name_ar)
SELECT v.name_en, v.name_ar
FROM (VALUES ('Cleaning and supplies', 'نظافة ومستلزمات'),
             ('Utilities', 'مرافق'),
             ('Delivery', 'توصيل'),
             ('Rent', 'إيجار')) AS v(name_en, name_ar)
WHERE NOT EXISTS (SELECT 1 FROM expense_categories c WHERE c.name_en = v.name_en);

DO $$
DECLARE
  v_branch uuid; v_user uuid; v_container uuid; v_category uuid;
BEGIN
  SELECT id INTO v_branch FROM branches WHERE is_active ORDER BY name_en LIMIT 1;
  SELECT id INTO v_user FROM users ORDER BY created_at LIMIT 1;
  SELECT id INTO v_container FROM cash_containers WHERE branch_id = v_branch ORDER BY name_en LIMIT 1;
  IF v_branch IS NULL OR v_user IS NULL THEN
    RAISE NOTICE 'expenses skipped: no branch or no user to book them against';
    RETURN;
  END IF;

  SELECT id INTO v_category FROM expense_categories WHERE name_en = 'Cleaning and supplies';
  IF v_category IS NOT NULL AND NOT EXISTS (SELECT 1 FROM expenses WHERE expense_number = 'EXP-SEED-1') THEN
    INSERT INTO expenses (branch_id, category_id, expense_number, description, amount, expense_date,
                          payment_method, cash_container_id, created_by, status)
    VALUES (v_branch, v_category, 'EXP-SEED-1', 'Packaging bags and receipt rolls', 35.00, CURRENT_DATE - 1,
            'CASH', v_container, v_user, 'POSTED');
  END IF;

  SELECT id INTO v_category FROM expense_categories WHERE name_en = 'Utilities';
  IF v_category IS NOT NULL AND NOT EXISTS (SELECT 1 FROM expenses WHERE expense_number = 'EXP-SEED-2') THEN
    INSERT INTO expenses (branch_id, category_id, expense_number, description, amount, expense_date,
                          payment_method, created_by, status)
    VALUES (v_branch, v_category, 'EXP-SEED-2', 'Electricity meter top-up', 260.00, CURRENT_DATE - 4,
            'INSTAPAY', v_user, 'POSTED');
  END IF;

  SELECT id INTO v_category FROM expense_categories WHERE name_en = 'Delivery';
  IF v_category IS NOT NULL AND NOT EXISTS (SELECT 1 FROM expenses WHERE expense_number = 'EXP-SEED-3') THEN
    INSERT INTO expenses (branch_id, category_id, expense_number, description, amount, expense_date,
                          payment_method, created_by, status)
    VALUES (v_branch, v_category, 'EXP-SEED-3', 'Motorbike delivery for three orders', 45.00, CURRENT_DATE - 6,
            'WALLET', v_user, 'POSTED');
  END IF;
END $$;

-- The six basic data screens - companies, categories, shelves, doctors, couriers and payment accounts - were
-- photographed blank for as long as they were photographed at all: nothing ever seeded a row in any of their
-- tables, so the frames passed with an empty grid. The counts here are the counts the capture asserts, so a
-- change to this block is a change to what the frames prove.
INSERT INTO manufacturers (name, name_ar, country)
SELECT v.name, v.name_ar, v.country
FROM (VALUES ('Nile Pharma', 'النيل فارما', 'EG'),
             ('Eva Pharma', 'إيفا فارما', 'EG'),
             ('Sanofi Egypt', 'سانوفي مصر', 'FR')) AS v(name, name_ar, country)
WHERE NOT EXISTS (SELECT 1 FROM manufacturers m WHERE m.name = v.name);

INSERT INTO categories (name_en, name_ar)
SELECT v.name_en, v.name_ar
FROM (VALUES ('Analgesics', 'مسكنات'),
             ('Antibiotics', 'مضادات حيوية'),
             ('Vitamins', 'فيتامينات')) AS v(name_en, name_ar)
WHERE NOT EXISTS (SELECT 1 FROM categories c WHERE c.name_en = v.name_en AND c.parent_id IS NULL);

INSERT INTO storage_locations (branch_id, location_code, zone, cabinet, shelf, bin, description)
SELECT b.id, v.location_code, v.zone, v.cabinet, v.shelf, v.bin, v.description
FROM (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1) b
CROSS JOIN (VALUES ('Z1-C01-S1-B1', 'Z1', 'C01', 'S1', 'B1', 'Front counter shelf'),
                   ('Z1-C02-S1-B1', 'Z1', 'C02', 'S1', 'B1', 'Cold chain cabinet'),
                   ('Z2-C01-S2-B3', 'Z2', 'C01', 'S2', 'B3', 'Back store, controlled cupboard')) AS
    v(location_code, zone, cabinet, shelf, bin, description)
WHERE NOT EXISTS (SELECT 1 FROM storage_locations l
                  WHERE l.branch_id = b.id AND l.location_code = v.location_code);

INSERT INTO doctors (branch_id, full_name, clinic, phone, license)
SELECT b.id, v.full_name, v.clinic, v.phone, v.license
FROM (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1) b
CROSS JOIN (VALUES ('Dr. Hany Farouk', 'Al Shifa Clinic, Dokki', '01001112223', 'EG-PH-4471'),
                   ('Dr. Mona Selim', 'Nile Medical Centre, Mohandessin', '01122223334', 'EG-PH-5512')) AS
    v(full_name, clinic, phone, license)
WHERE NOT EXISTS (SELECT 1 FROM doctors d WHERE d.branch_id = b.id AND d.full_name = v.full_name);

INSERT INTO couriers (branch_id, full_name, phone)
SELECT b.id, v.full_name, v.phone
FROM (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1) b
CROSS JOIN (VALUES ('Hossam Fathy', '01223334445'),
                   ('Karim Adel', '01555667778')) AS v(full_name, phone)
WHERE NOT EXISTS (SELECT 1 FROM couriers c WHERE c.branch_id = b.id AND c.phone = v.phone);

INSERT INTO payment_accounts (branch_id, name, kind, account_number, holder_name)
SELECT b.id, v.name, v.kind, v.account_number, v.holder_name
FROM (SELECT id FROM branches WHERE is_active ORDER BY name_en LIMIT 1) b
CROSS JOIN (VALUES ('InstaPay - Al Amal Pharmacy', 'WALLET', '01001234567', 'Al Amal Pharmacy'),
                   ('NBE current account', 'BANK', 'EG380003000123456789012345', 'Al Amal Pharmacy')) AS
    v(name, kind, account_number, holder_name)
WHERE NOT EXISTS (SELECT 1 FROM payment_accounts p WHERE p.branch_id = b.id AND p.name = v.name);
