<?php
/**
 * Migration: Add Masterlist Filter & Query Performance Indexes
 *
 * Speeds up GET /leads/filters (SELECT DISTINCT) and POST /leads/query
 * multi-select filtering across county, state, SIC, NAICS, agent, and client_id.
 */

return new class {
    public function up(PDO $db): void
    {
        $this->addIndexIfNotExists($db, 'leads', 'idx_leads_county', '(`county`)');
        $this->addIndexIfNotExists($db, 'leads', 'idx_leads_state', '(`state`)');
        $this->addIndexIfNotExists($db, 'leads', 'idx_leads_sic_code', '(`sic_code`)');
        $this->addIndexIfNotExists($db, 'leads', 'idx_leads_naics_code', '(`naics_code`)');
        $this->addIndexIfNotExists($db, 'leads', 'idx_leads_naics_desc', '(`naics_description`(50))');
        $this->addIndexIfNotExists($db, 'leads', 'idx_leads_assigned_agent', '(`assigned_agent`(50))');
        $this->addIndexIfNotExists($db, 'leads', 'idx_leads_client_id', '(`client_id`)');
    }

    public function down(PDO $db): void
    {
        $this->dropIndexIfExists($db, 'leads', 'idx_leads_county');
        $this->dropIndexIfExists($db, 'leads', 'idx_leads_state');
        $this->dropIndexIfExists($db, 'leads', 'idx_leads_sic_code');
        $this->dropIndexIfExists($db, 'leads', 'idx_leads_naics_code');
        $this->dropIndexIfExists($db, 'leads', 'idx_leads_naics_desc');
        $this->dropIndexIfExists($db, 'leads', 'idx_leads_assigned_agent');
        $this->dropIndexIfExists($db, 'leads', 'idx_leads_client_id');
    }

    private function addIndexIfNotExists(PDO $db, string $table, string $indexName, string $columns): void
    {
        $stmt = $db->prepare("SHOW INDEX FROM `{$table}` WHERE `Key_name` = ?");
        $stmt->execute([$indexName]);
        if (!$stmt->fetch()) {
            $db->exec("ALTER TABLE `{$table}` ADD INDEX `{$indexName}` {$columns}");
        }
    }

    private function dropIndexIfExists(PDO $db, string $table, string $indexName): void
    {
        $stmt = $db->prepare("SHOW INDEX FROM `{$table}` WHERE `Key_name` = ?");
        $stmt->execute([$indexName]);
        if ($stmt->fetch()) {
            $db->exec("ALTER TABLE `{$table}` DROP INDEX `{$indexName}`");
        }
    }
};
