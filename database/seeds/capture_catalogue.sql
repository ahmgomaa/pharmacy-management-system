-- The catalogue every capture runs against.
--
-- One file, called by every workflow that photographs the program: the with-server capture, the serverless
-- capture, the clean install and the portable proof. Three copies of this seed drifted apart once already, and
-- a change that was green in one workflow was red in another because of it. Edit here and nowhere else.
--
-- What the frames need from it: items to sell and import, a pack as well as loose pieces, one barcode printed on
-- two items, a batch expiring inside the ninety days the expiry screen reports, two purchase orders, a register
-- and a drawer for the till to open a shift against, one item below its minimum with a month of sales behind it
-- so the shortage screen computes a rate instead of showing dashes, and a supplier on the batch so the
-- suggestions group under a real supplier.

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
-- One batch that expires inside the ninety days the expiry screen reports on, so that screen
-- shows a row and its window, instead of three empty tables and a zero at the top.
INSERT INTO batches (medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
SELECT m.id, 'SEED-NEAR', CURRENT_DATE + 21, 'DAY', 9, 'ACTIVE'
FROM medicines m WHERE m.sku = 'SEED-1'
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

-- The customers the till's frames pick. The customer search reads the terminal's database now, so a frame that
-- picks one needs somebody to find: the credit frame searches for "Ahmed" and needs a limit to pass.
INSERT INTO customers (id, customer_code, full_name, phone, address, credit_limit, is_active)
VALUES
    ('c0000000-0000-4000-8000-000000000001', 'CUS-CAP-01', 'Ahmed Capture', '01000000001', 'Giza', 120.00, TRUE),
    ('c0000000-0000-4000-8000-000000000002', 'CUS-CAP-02', 'Mona Capture', '01000000002', 'Dokki', 0.00, TRUE)
ON CONFLICT (customer_code) DO NOTHING;
