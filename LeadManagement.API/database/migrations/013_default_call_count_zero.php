<?php
/**
 * Migration: Set default call_count to 0 for uncalled leads
 *
 * Updates the column default on `leads` and `client_leads` to 0 and resets
 * existing uncalled leads (those with no recorded call history and call_count = 1)
 * back to 0 so call counts start at 0 and become 1 on the first call.
 */

return new class {
    public function up(PDO $db): void
    {
        $db->exec("ALTER TABLE `leads` MODIFY COLUMN `call_count` INT UNSIGNED NOT NULL DEFAULT 0");

        $stmtCheck = $db->query("SHOW TABLES LIKE 'client_leads'");
        if ($stmtCheck && $stmtCheck->fetch()) {
            $db->exec("ALTER TABLE `client_leads` MODIFY COLUMN `call_count` INT UNSIGNED NOT NULL DEFAULT 0");
            $db->exec("UPDATE `client_leads` SET `call_count` = 0 WHERE `call_count` = 1");
        }

        // Reset leads that have no call history recorded and still have the old default call_count = 1
        $stmtHist = $db->query("SHOW TABLES LIKE 'lead_call_history'");
        if ($stmtHist && $stmtHist->fetch()) {
            $db->exec("
                UPDATE `leads` l
                LEFT JOIN (
                    SELECT `lead_id`, COUNT(*) AS `cnt`
                    FROM `lead_call_history`
                    GROUP BY `lead_id`
                ) h ON h.`lead_id` = l.`id`
                SET l.`call_count` = 0
                WHERE COALESCE(h.`cnt`, 0) = 0
                  AND l.`call_count` = 1
            ");
        } else {
            $db->exec("UPDATE `leads` SET `call_count` = 0 WHERE `call_count` = 1");
        }
    }

    public function down(PDO $db): void
    {
        $db->exec("ALTER TABLE `leads` MODIFY COLUMN `call_count` INT UNSIGNED NOT NULL DEFAULT 1");

        $stmtCheck = $db->query("SHOW TABLES LIKE 'client_leads'");
        if ($stmtCheck && $stmtCheck->fetch()) {
            $db->exec("ALTER TABLE `client_leads` MODIFY COLUMN `call_count` INT UNSIGNED NOT NULL DEFAULT 1");
        }
    }
};
