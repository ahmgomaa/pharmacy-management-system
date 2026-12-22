-- Applied after 02_Database_Schema_PostgreSQL.sql, on a database that already exists.
-- Safe to run more than once: widening a type never narrows it, so a second run changes nothing.
--
-- Why: the owner's item file carries legitimate text longer than the columns allowed. His longest
-- ingredient list is 772 characters and his longest category name 260, and 105 of his 38,728 rows were
-- refused outright by Postgres - 50 ingredient names past 180, 47 ingredient lists past 300, 7 category
-- names past 120. The item's code and its barcode keep their limits: those are identities, not prose.

ALTER TABLE medicines ALTER COLUMN generic_name TYPE TEXT;
ALTER TABLE ingredients ALTER COLUMN name TYPE TEXT;
ALTER TABLE ingredients ALTER COLUMN name_ar TYPE TEXT;
ALTER TABLE categories ALTER COLUMN name_en TYPE VARCHAR(300);
ALTER TABLE categories ALTER COLUMN name_ar TYPE VARCHAR(300);
