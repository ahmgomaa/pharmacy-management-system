-- Nightly and post-restore reconciliation checks (must return 0 rows on a healthy database).

-- 1. Stock balance must match sum of stock movements per (branch_id, batch_id)
SELECT
    'STOCK_DRIFT' AS check_name,
    sb.branch_id::text AS key_1,
    sb.batch_id::text AS key_2,
    sb.on_hand::text AS expected_value,
    COALESCE(m.movement_sum, 0)::text AS actual_value
FROM stock_balances sb
LEFT JOIN (
    SELECT branch_id, batch_id, SUM(quantity_change) AS movement_sum
    FROM stock_movements
    GROUP BY branch_id, batch_id
) m ON m.branch_id = sb.branch_id AND m.batch_id = sb.batch_id
WHERE sb.on_hand <> COALESCE(m.movement_sum, 0)

UNION ALL

-- 2. Every journal entry must balance: SUM(debit) = SUM(credit)
SELECT
    'GL_UNBALANCED' AS check_name,
    je.id::text AS key_1,
    je.entry_number AS key_2,
    COALESCE(SUM(jl.debit), 0)::text AS expected_value,
    COALESCE(SUM(jl.credit), 0)::text AS actual_value
FROM journal_entries je
LEFT JOIN journal_lines jl ON jl.journal_entry_id = je.id
GROUP BY je.id, je.entry_number
HAVING COALESCE(SUM(jl.debit), 0) <> COALESCE(SUM(jl.credit), 0);
