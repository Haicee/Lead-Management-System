<?php
/**
 * Migration: Expand Notes and Lead Text Columns
 *
 * Increases `notes` to MEDIUMTEXT (up to 16MB) across `leads`, `client_leads`,
 * and `lead_call_history`, and widens text columns on `leads` and `client_leads`
 * so long imported spreadsheet values are stored accurately without truncation.
 */

return new class {
    public function up(PDO $db): void
    {
        $alterTableColumns = function (string $table) use ($db): void {
            $stmtCheck = $db->query("SHOW TABLES LIKE '{$table}'");
            if (!$stmtCheck || !$stmtCheck->fetch()) {
                return;
            }

            $db->exec("
                ALTER TABLE `{$table}`
                    MODIFY COLUMN `call_date` VARCHAR(100) NULL DEFAULT NULL,
                    MODIFY COLUMN `assigned_agent` VARCHAR(255) NOT NULL DEFAULT '',
                    MODIFY COLUMN `notes` MEDIUMTEXT NULL,
                    MODIFY COLUMN `business_name` VARCHAR(500) NOT NULL DEFAULT '',
                    MODIFY COLUMN `address` TEXT NULL,
                    MODIFY COLUMN `city` VARCHAR(150) NULL DEFAULT '',
                    MODIFY COLUMN `county` VARCHAR(150) NULL DEFAULT '',
                    MODIFY COLUMN `state` VARCHAR(50) NULL DEFAULT 'NE',
                    MODIFY COLUMN `zip_code` VARCHAR(50) NULL DEFAULT '',
                    MODIFY COLUMN `cell_number` VARCHAR(100) NULL DEFAULT '',
                    MODIFY COLUMN `fax` VARCHAR(100) NULL DEFAULT '',
                    MODIFY COLUMN `email` VARCHAR(500) NULL DEFAULT '',
                    MODIFY COLUMN `annual_sales` VARCHAR(255) NULL DEFAULT '',
                    MODIFY COLUMN `number_of_employees` VARCHAR(255) NULL DEFAULT '',
                    MODIFY COLUMN `title` VARCHAR(500) NULL DEFAULT '',
                    MODIFY COLUMN `contact_name` VARCHAR(500) NULL DEFAULT '',
                    MODIFY COLUMN `website` TEXT NULL,
                    MODIFY COLUMN `sic_code` VARCHAR(100) NULL DEFAULT '',
                    MODIFY COLUMN `sic_description` TEXT NULL,
                    MODIFY COLUMN `naics_code` VARCHAR(100) NULL DEFAULT '',
                    MODIFY COLUMN `naics_description` TEXT NULL
            ");
        };

        $alterTableColumns('leads');
        $alterTableColumns('client_leads');

        $stmtHist = $db->query("SHOW TABLES LIKE 'lead_call_history'");
        if ($stmtHist && $stmtHist->fetch()) {
            $db->exec("ALTER TABLE `lead_call_history` MODIFY COLUMN `notes` MEDIUMTEXT NULL");
        }
    }

    public function down(PDO $db): void
    {
        // Non-destructive down migration to avoid truncating existing data
    }
};
