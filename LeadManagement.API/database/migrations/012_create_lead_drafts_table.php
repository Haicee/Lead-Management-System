<?php
/**
 * Migration: Create Lead Drafts Tables
 *
 * Stores saved filtered lead lists as drafts so admins can review them later
 * and assign a draft list to a chosen client.
 */

return new class {
    public function up(PDO $db): void
    {
        $db->exec("
            CREATE TABLE IF NOT EXISTS `lead_drafts` (
                `id` INT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
                `draft_name` VARCHAR(100) NOT NULL,
                `total_leads` INT UNSIGNED NOT NULL DEFAULT 0,
                `filter_summary` VARCHAR(255) NULL DEFAULT NULL,
                `created_at` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        ");

        $db->exec("
            CREATE TABLE IF NOT EXISTS `lead_draft_leads` (
                `id` INT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
                `draft_id` INT UNSIGNED NOT NULL,
                `lead_id` INT UNSIGNED NOT NULL,

                UNIQUE KEY `uk_draft_lead` (`draft_id`, `lead_id`),
                INDEX `idx_ldl_lead_id` (`lead_id`),
                CONSTRAINT `fk_ldl_draft` FOREIGN KEY (`draft_id`)
                    REFERENCES `lead_drafts` (`id`) ON DELETE CASCADE,
                CONSTRAINT `fk_ldl_lead` FOREIGN KEY (`lead_id`)
                    REFERENCES `leads` (`id`) ON DELETE CASCADE
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        ");
    }

    public function down(PDO $db): void
    {
        $db->exec("DROP TABLE IF EXISTS `lead_draft_leads`");
        $db->exec("DROP TABLE IF EXISTS `lead_drafts`");
    }
};
