<?php
/**
 * Lead Controller
 * 
 * Handles batch lead imports, querying leads, and import audit history.
 */

require_once __DIR__ . '/../core/Database.php';
require_once __DIR__ . '/../core/Response.php';
require_once __DIR__ . '/../core/ActivityLogger.php';

class LeadController
{
    private PDO $db;

    public function __construct()
    {
        $this->db = Database::getConnection();
    }

    /**
     * POST /leads/import
     * 
     * Stores an imported batch and all parsed lead records in the database.
     * Uses a PDO transaction to guarantee atomic persistence.
     * 
     * Expected JSON Payload:
     * {
     *   "batch_name": "Nebraska_October_2026",
     *   "file_name": "Nebraska_Restaurant_Leads_2026.csv",
     *   "initial_status": "New Lead",
     *   "user_id": 1, (optional)
     *   "leads": [ ... ]
     * }
     */
    public function import(array $input): void
    {
        @ini_set('memory_limit', '1024M');
        @set_time_limit(300);

        $batchId = !empty($input['batch_id']) ? (int) $input['batch_id'] : null;
        $batchName = trim($input['batch_name'] ?? '');
        $fileName = trim($input['file_name'] ?? '');
        $initialStatus = trim($input['initial_status'] ?? 'New Lead');
        $userId = !empty($input['user_id']) ? (int) $input['user_id'] : null;
        $leads = $input['leads'] ?? [];
        $totalLeads = isset($input['total_leads']) ? (int) $input['total_leads'] : count($leads);
        $isLastChunk = !empty($input['is_last_chunk']);

        if (empty($batchName)) {
            $batchName = 'Batch_' . date('Ymd_His');
        }

        if (empty($fileName)) {
            $fileName = 'Direct_Import_' . date('Y-m-d');
        }

        if (!is_array($leads) || empty($leads)) {
            Response::error('No lead records provided for import.', 422);
        }

        try {
            $this->db->beginTransaction();

            // 1. Create the Batch record on first chunk (if batch_id not provided)
            if (empty($batchId)) {
                $stmtBatch = $this->db->prepare("
                    INSERT INTO `import_batches` 
                    (`batch_name`, `file_name`, `total_leads`, `initial_status`, `imported_by`) 
                    VALUES (?, ?, ?, ?, ?)
                ");
                $stmtBatch->execute([$batchName, $fileName, $totalLeads, $initialStatus, $userId]);
                $batchId = (int) $this->db->lastInsertId();
            } else {
                // If batch already exists, retrieve existing batch name if not passed
                if (empty($batchName)) {
                    $stmtGetBatch = $this->db->prepare("SELECT `batch_name` FROM `import_batches` WHERE `id` = ?");
                    $stmtGetBatch->execute([$batchId]);
                    $batchName = $stmtGetBatch->fetchColumn() ?: 'Batch_' . $batchId;
                }
            }

            // 2. High-performance Multi-Row Insert in chunks of 250
            $chunkSize = 250;
            $leadChunks = array_chunk($leads, $chunkSize);
            $inserted = 0;

            foreach ($leadChunks as $chunk) {
                $placeholders = [];
                $values = [];

                foreach ($chunk as $lead) {
                    $placeholders[] = "(?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)";
                    $status = !empty($lead['status']) ? $lead['status'] : $initialStatus;
                    $businessName = trim($lead['business_name'] ?? '');

                    if (empty($businessName)) {
                        $businessName = 'Unnamed Lead #' . ($inserted + 1);
                    }

                    $callDate = !empty($lead['call_date']) ? trim((string)$lead['call_date']) : null;
                    $callDisp = trim((string)($lead['call_disposition'] ?? $lead['call_composition'] ?? ''));
                    $agent = trim((string)($lead['assigned_agent'] ?? $lead['agent'] ?? ''));
                    $notes = trim((string)($lead['notes'] ?? ''));
                    $callCount = isset($lead['call_count']) && $lead['call_count'] !== '' ? max(0, (int)$lead['call_count']) : 0;
                    $email = trim((string)($lead['email'] ?? ''));

                    array_push(
                        $values,
                        $batchId,
                        $batchName,
                        $callDate,
                        $callDisp,
                        $agent,
                        $notes,
                        $callCount,
                        $status,
                        $businessName,
                        trim((string)($lead['address'] ?? '')),
                        trim((string)($lead['city'] ?? '')),
                        trim((string)($lead['county'] ?? '')),
                        trim((string)($lead['state'] ?? 'NE')),
                        trim((string)($lead['zip_code'] ?? '')),
                        trim((string)($lead['cell_number'] ?? '')),
                        trim((string)($lead['fax'] ?? '')),
                        $email,
                        trim((string)($lead['annual_sales'] ?? 'Less than 500,000')),
                        trim((string)($lead['number_of_employees'] ?? '1 to 4')),
                        trim((string)($lead['title'] ?? '')),
                        trim((string)($lead['contact_name'] ?? '')),
                        trim((string)($lead['website'] ?? '')),
                        trim((string)($lead['sic_code'] ?? '')),
                        trim((string)($lead['sic_description'] ?? '')),
                        trim((string)($lead['naics_code'] ?? '')),
                        trim((string)($lead['naics_description'] ?? ''))
                    );
                    $inserted++;
                }

                $sql = "INSERT INTO `leads` (
                    `batch_id`, `batch_name`, `call_date`, `call_disposition`, `assigned_agent`,
                    `notes`, `call_count`, `status`, `business_name`, `address`, 
                    `city`, `county`, `state`, `zip_code`, `cell_number`, 
                    `fax`, `email`, `annual_sales`, `number_of_employees`, `title`, `contact_name`, 
                    `website`, `sic_code`, `sic_description`, `naics_code`, `naics_description`
                ) VALUES " . implode(', ', $placeholders);

                $stmtBulk = $this->db->prepare($sql);
                $stmtBulk->execute($values);
            }

            // 3. If last chunk or single import, update batch total with exact count
            $finalCount = 0;
            if ($isLastChunk || empty($input['batch_id'])) {
                $stmtCount = $this->db->prepare("SELECT COUNT(*) FROM `leads` WHERE `batch_id` = ?");
                $stmtCount->execute([$batchId]);
                $finalCount = (int) $stmtCount->fetchColumn();

                $stmtUpdate = $this->db->prepare("UPDATE `import_batches` SET `total_leads` = ? WHERE `id` = ?");
                $stmtUpdate->execute([$finalCount, $batchId]);
            }

            $this->db->commit();

            // Log activity on complete batch import
            if ($isLastChunk || empty($input['batch_id'])) {
                $countToLog = $finalCount > 0 ? $finalCount : $totalLeads;
                ActivityLogger::log(
                    'IMPORT',
                    'Imported Leads',
                    "Imported " . number_format($countToLog) . " leads into batch '{$batchName}' from '{$fileName}'",
                    $countToLog,
                    $userId
                );
            }

            Response::success([
                'batch_id'       => $batchId,
                'batch_name'     => $batchName,
                'inserted_count' => $inserted,
                'total_leads'    => $totalLeads,
                'is_last_chunk'  => $isLastChunk
            ], "Successfully imported {$inserted} leads into the database.", 201);

        } catch (Exception $e) {
            if ($this->db->inTransaction()) {
                $this->db->rollBack();
            }
            Response::serverError('Failed to import leads: ' . $e->getMessage());
        }
    }

    /**
     * GET /leads
     * 
     * Returns leads with optional filtering and pagination.
     */
    public function index(): void
    {
        @ini_set('memory_limit', '1024M');
        @set_time_limit(300);

        $limit = isset($_GET['limit']) ? (int) $_GET['limit'] : 5000;
        $offset = isset($_GET['offset']) ? max((int) $_GET['offset'], 0) : 0;
        $status = $_GET['status'] ?? null;
        $city = $_GET['city'] ?? null;
        $county = $_GET['county'] ?? null;
        $state = $_GET['state'] ?? null;
        $annualSales = $_GET['annual_sales'] ?? null;
        $naicsCode = $_GET['naics_code'] ?? null;
        $naicsDesc = $_GET['naics_description'] ?? null;
        $sicDesc = $_GET['sic_description'] ?? null;
        $search = $_GET['search'] ?? null;
        $batchId = $_GET['batch_id'] ?? null;

        $conditions = [];
        $params = [];

        if (!empty($batchId)) {
            $conditions[] = "`batch_id` = ?";
            $params[] = (int) $batchId;
        }

        if (!empty($status) && $status !== 'All Statuses') {
            $conditions[] = "`status` = ?";
            $params[] = $status;
        }

        if (!empty($city) && $city !== 'All Cities') {
            $conditions[] = "`city` = ?";
            $params[] = $city;
        }

        if (!empty($county) && $county !== 'All Counties') {
            $conditions[] = "`county` = ?";
            $params[] = $county;
        }

        if (!empty($state) && $state !== 'All States') {
            $conditions[] = "`state` = ?";
            $params[] = $state;
        }

        if (!empty($annualSales) && $annualSales !== 'All Sales Ranges') {
            $conditions[] = "`annual_sales` = ?";
            $params[] = $annualSales;
        }

        if (!empty($naicsCode) && $naicsCode !== 'All NAICS Codes') {
            $conditions[] = "`naics_code` = ?";
            $params[] = $naicsCode;
        }

        if (!empty($naicsDesc) && $naicsDesc !== 'All NAICS Descriptions') {
            $conditions[] = "`naics_description` = ?";
            $params[] = $naicsDesc;
        }

        if (!empty($sicDesc) && $sicDesc !== 'All Industries') {
            $conditions[] = "`sic_description` = ?";
            $params[] = $sicDesc;
        }

        if (!empty($search)) {
            $conditions[] = "(`business_name` LIKE ? OR `contact_name` LIKE ? OR `cell_number` LIKE ? OR `city` LIKE ?)";
            $term = '%' . $search . '%';
            $params[] = $term;
            $params[] = $term;
            $params[] = $term;
            $params[] = $term;
        }

        $whereClause = !empty($conditions) ? 'WHERE ' . implode(' AND ', $conditions) : '';

        // Total count
        $countStmt = $this->db->prepare("SELECT COUNT(*) FROM `leads` {$whereClause}");
        $countStmt->execute($params);
        $totalCount = (int) $countStmt->fetchColumn();

        // Data rows
        $limitClause = $limit > 0 ? "LIMIT {$limit} OFFSET {$offset}" : "";
        $sql = "
            SELECT * FROM `leads` 
            {$whereClause} 
            ORDER BY `id` ASC 
            {$limitClause}
        ";
        $stmt = $this->db->prepare($sql);
        $stmt->execute($params);
        $leads = $stmt->fetchAll();

        // Attach all assigned clients for each lead in the current page
        if (!empty($leads)) {
            $leadIds = array_map(fn($r) => (int)$r['id'], $leads);
            $placeholders = implode(',', array_fill(0, count($leadIds), '?'));
            $stmtAssign = $this->db->prepare("
                SELECT lca.lead_id, CONCAT(TRIM(COALESCE(c.first_name, '')), ' ', TRIM(COALESCE(c.last_name, ''))) AS client_full_name
                FROM `lead_client_assignments` lca
                INNER JOIN `clients` c ON lca.client_id = c.id
                WHERE lca.lead_id IN ({$placeholders})
                ORDER BY lca.id ASC
            ");
            $stmtAssign->execute($leadIds);
            $assignMap = [];
            foreach ($stmtAssign->fetchAll() as $row) {
                $lid = (int)$row['lead_id'];
                $cname = trim($row['client_full_name']);
                if ($cname !== '') {
                    $assignMap[$lid][] = $cname;
                }
            }

            foreach ($leads as &$lead) {
                $lid = (int)$lead['id'];
                $names = $assignMap[$lid] ?? [];
                if (empty($names) && !empty(trim((string)($lead['client_name'] ?? '')))) {
                    $names = [trim((string)$lead['client_name'])];
                }
                $lead['assigned_clients'] = $names;
                $lead['client_name'] = $names[0] ?? '';
            }
            unset($lead);
        }

        Response::success([
            'total'  => $totalCount,
            'limit'  => $limit,
            'offset' => $offset,
            'leads'  => $leads
        ], 'Leads retrieved successfully');
    }

    /**
     * POST /leads/query
     * 
     * Advanced server-side query with multi-select filters, search, pagination, and sorting.
     */
    public function query(array $input): void
    {
        @ini_set('memory_limit', '1024M');
        @set_time_limit(300);

        $limit = isset($input['limit']) ? max((int) $input['limit'], 0) : 1000;
        $offset = isset($input['offset']) ? max((int) $input['offset'], 0) : 0;
        $search = trim($input['search'] ?? '');
        $batchId = !empty($input['batch_id']) ? (int) $input['batch_id'] : null;

        // Multi-select arrays or single strings
        $cities = $this->normalizeArray($input['cities'] ?? $input['city'] ?? []);
        $counties = $this->normalizeArray($input['counties'] ?? $input['county'] ?? []);
        $states = $this->normalizeArray($input['states'] ?? $input['state'] ?? []);
        $statuses = $this->normalizeArray($input['statuses'] ?? $input['status'] ?? []);
        $sicCodes = $this->normalizeArray($input['sic_codes'] ?? $input['sic_code'] ?? []);
        $sicDescs = $this->normalizeArray($input['sic_descriptions'] ?? $input['sic_description'] ?? $input['industries'] ?? []);
        $annualSales = $this->normalizeArray($input['annual_sales'] ?? []);
        $naicsCodes = $this->normalizeArray($input['naics_codes'] ?? $input['naics_code'] ?? []);
        $naicsDescs = $this->normalizeArray($input['naics_descriptions'] ?? $input['naics_description'] ?? []);
        $batches = $this->normalizeArray($input['batches'] ?? $input['batch_names'] ?? []);
        $clients = $this->normalizeArray($input['clients'] ?? $input['client'] ?? []);
        if (isset($input['client_id']) && $input['client_id'] !== '' && $input['client_id'] !== null) {
            $clients[] = (string)$input['client_id'];
        }
        $agents = $this->normalizeArray($input['agents'] ?? $input['agent'] ?? []);

        // Sorting
        $sortMap = [
            'id' => 'l.id',
            'status' => 'l.status',
            'businessname' => 'l.business_name',
            'business_name' => 'l.business_name',
            'address' => 'l.address',
            'city' => 'l.city',
            'county' => 'l.county',
            'state' => 'l.state',
            'zipcode' => 'l.zip_code',
            'zip_code' => 'l.zip_code',
            'cellnumber' => 'l.cell_number',
            'cell_number' => 'l.cell_number',
            'fax' => 'l.fax',
            'annualsales' => 'l.annual_sales',
            'annual_sales' => 'l.annual_sales',
            'numberofemployees' => 'l.number_of_employees',
            'number_of_employees' => 'l.number_of_employees',
            'title' => 'l.title',
            'contactname' => 'l.contact_name',
            'contact_name' => 'l.contact_name',
            'website' => 'l.website',
            'siccode' => 'l.sic_code',
            'sic_code' => 'l.sic_code',
            'sicdescription' => 'l.sic_description',
            'sic_description' => 'l.sic_description',
            'naicscode' => 'l.naics_code',
            'naics_code' => 'l.naics_code',
            'naicsdescription' => 'l.naics_description',
            'naics_description' => 'l.naics_description',
            'createdat' => 'l.created_at',
            'created_at' => 'l.created_at',
            'calldate' => 'l.call_date',
            'call_date' => 'l.call_date',
            'selecteddate' => 'l.call_date',
            'email' => 'l.email',
            'calldisposition' => 'l.call_disposition',
            'call_disposition' => 'l.call_disposition',
            'assignedagent' => 'l.assigned_agent',
            'assigned_agent' => 'l.assigned_agent',
            'notes' => 'l.notes',
            'callcount' => 'l.call_count',
            'call_count' => 'l.call_count',
            'clientid' => 'l.client_id',
            'client_id' => 'l.client_id',
            'clientname' => 'client_name',
            'client_name' => 'client_name'
        ];
        $rawSort = strtolower(str_replace('_', '', $input['sort_by'] ?? ''));
        $sortBy = $sortMap[$rawSort] ?? 'l.id';
        $sortDir = strtoupper($input['sort_direction'] ?? '') === 'DESC' ? 'DESC' : 'ASC';

        $conditions = [];
        $params = [];

        if (!empty($batchId)) {
            $conditions[] = "l.`batch_id` = ?";
            $params[] = $batchId;
        }

        $addInCondition = function(string $col, array $values) use (&$conditions, &$params) {
            $filtered = array_values(array_filter($values, function($v) {
                return $v !== null && $v !== '' && !str_starts_with($v, 'All ');
            }));
            if (!empty($filtered)) {
                $placeholders = implode(',', array_fill(0, count($filtered), '?'));
                $conditions[] = "l.`{$col}` IN ({$placeholders})";
                foreach ($filtered as $val) {
                    $params[] = $val;
                }
            }
        };

        $addInCondition('status', $statuses);
        $addInCondition('city', $cities);
        $addInCondition('county', $counties);
        $addInCondition('state', $states);
        $addInCondition('sic_code', $sicCodes);
        $addInCondition('sic_description', $sicDescs);
        $addInCondition('annual_sales', $annualSales);
        $addInCondition('naics_code', $naicsCodes);
        $addInCondition('naics_description', $naicsDescs);
        $addInCondition('batch_name', $batches);

        // Client filter (supports "Unassigned" / -1, or client ID/name via multi-client junction table)
        if (!empty($clients)) {
            $clientClauses = [];
            foreach ($clients as $cVal) {
                if ($cVal === 'Unassigned' || $cVal === '-1' || $cVal === 'unassigned') {
                    $clientClauses[] = "NOT EXISTS (SELECT 1 FROM `lead_client_assignments` lca_u WHERE lca_u.`lead_id` = l.`id`)";
                } elseif (is_numeric($cVal) && (int)$cVal > 0) {
                    $clientClauses[] = "EXISTS (SELECT 1 FROM `lead_client_assignments` lca_c WHERE lca_c.`lead_id` = l.`id` AND lca_c.`client_id` = ?)";
                    $params[] = (int)$cVal;
                } elseif (is_string($cVal) && !empty($cVal) && !str_starts_with($cVal, 'All ')) {
                    $clientClauses[] = "EXISTS (SELECT 1 FROM `lead_client_assignments` lca_c INNER JOIN `clients` c_f ON lca_c.`client_id` = c_f.`id` WHERE lca_c.`lead_id` = l.`id` AND CONCAT(TRIM(COALESCE(c_f.first_name, '')), ' ', TRIM(COALESCE(c_f.last_name, ''))) = ?)";
                    $params[] = $cVal;
                }
            }
            if (!empty($clientClauses)) {
                $conditions[] = "(" . implode(' OR ', $clientClauses) . ")";
            }
        }

        // Agent filter (supports "Unassigned" or agent name)
        if (!empty($agents)) {
            $agentClauses = [];
            foreach ($agents as $aVal) {
                $aVal = trim((string)$aVal);
                if ($aVal === 'Unassigned' || $aVal === 'unassigned') {
                    $agentClauses[] = "(l.`assigned_agent` IS NULL OR l.`assigned_agent` = '')";
                } elseif ($aVal !== '' && !str_starts_with($aVal, 'All ')) {
                    $agentClauses[] = "l.`assigned_agent` = ?";
                    $params[] = $aVal;
                }
            }
            if (!empty($agentClauses)) {
                $conditions[] = "(" . implode(' OR ', $agentClauses) . ")";
            }
        }

        if (!empty($search)) {
            $term = '%' . $search . '%';
            $conditions[] = "(l.`business_name` LIKE ? OR l.`contact_name` LIKE ? OR l.`cell_number` LIKE ? OR l.`city` LIKE ? OR l.`county` LIKE ? OR l.`address` LIKE ? OR l.`zip_code` LIKE ? OR l.`sic_code` LIKE ? OR l.`sic_description` LIKE ? OR l.`naics_code` LIKE ? OR l.`naics_description` LIKE ? OR l.`title` LIKE ? OR l.`notes` LIKE ? OR l.`assigned_agent` LIKE ? OR l.`call_disposition` LIKE ? OR EXISTS (SELECT 1 FROM `lead_client_assignments` lca_s INNER JOIN `clients` c_s ON lca_s.`client_id` = c_s.`id` WHERE lca_s.`lead_id` = l.`id` AND CONCAT(TRIM(COALESCE(c_s.first_name, '')), ' ', TRIM(COALESCE(c_s.last_name, ''))) LIKE ?))";
            for ($k = 0; $k < 16; $k++) {
                $params[] = $term;
            }
        }

        $whereClause = !empty($conditions) ? 'WHERE ' . implode(' AND ', $conditions) : '';

        // Total leads in entire database (without active filters)
        $totalAllStmt = $this->db->query("SELECT COUNT(*) FROM `leads`");
        $totalAll = (int) $totalAllStmt->fetchColumn();

        // Total leads matching current filters (skip redundant second full-table count when unfiltered)
        if ($whereClause === '') {
            $filteredTotal = $totalAll;
        } else {
            $countSql = "SELECT COUNT(*) FROM `leads` l {$whereClause}";
            $countStmt = $this->db->prepare($countSql);
            $countStmt->execute($params);
            $filteredTotal = (int) $countStmt->fetchColumn();
        }

        // Data rows with Client Full Name joined
        $limitClause = $limit > 0 ? "LIMIT {$limit} OFFSET {$offset}" : "";
        $sql = "
            SELECT l.*, 
                   CONCAT(TRIM(COALESCE(c.first_name, '')), ' ', TRIM(COALESCE(c.last_name, ''))) AS client_name 
            FROM `leads` l 
            LEFT JOIN `clients` c ON l.client_id = c.id 
            {$whereClause} 
            ORDER BY {$sortBy} {$sortDir} 
            {$limitClause}
        ";
        $stmt = $this->db->prepare($sql);
        $stmt->execute($params);
        $leads = $stmt->fetchAll();

        // Attach all assigned clients for each lead in the current page
        if (!empty($leads)) {
            $leadIds = array_map(fn($r) => (int)$r['id'], $leads);
            $placeholders = implode(',', array_fill(0, count($leadIds), '?'));
            $stmtAssign = $this->db->prepare("
                SELECT lca.lead_id, CONCAT(TRIM(COALESCE(c.first_name, '')), ' ', TRIM(COALESCE(c.last_name, ''))) AS client_full_name
                FROM `lead_client_assignments` lca
                INNER JOIN `clients` c ON lca.client_id = c.id
                WHERE lca.lead_id IN ({$placeholders})
                ORDER BY lca.id ASC
            ");
            $stmtAssign->execute($leadIds);
            $assignMap = [];
            foreach ($stmtAssign->fetchAll() as $row) {
                $lid = (int)$row['lead_id'];
                $cname = trim($row['client_full_name']);
                if ($cname !== '') {
                    $assignMap[$lid][] = $cname;
                }
            }

            foreach ($leads as &$lead) {
                $lid = (int)$lead['id'];
                $names = $assignMap[$lid] ?? [];
                if (empty($names) && !empty(trim((string)($lead['client_name'] ?? '')))) {
                    $names = [trim((string)$lead['client_name'])];
                }
                $lead['assigned_clients'] = $names;
                $lead['client_name'] = $names[0] ?? '';
            }
            unset($lead);
        }

        Response::success([
            'total'          => $totalAll,
            'filtered_total' => $filteredTotal,
            'limit'          => $limit,
            'offset'         => $offset,
            'leads'          => $leads
        ], 'Leads query successful');
    }

    private function normalizeArray($val): array
    {
        if (is_array($val)) return $val;
        if (is_string($val) && strlen(trim($val)) > 0) {
            return array_map('trim', explode(',', $val));
        }
        return [];
    }

    /**
     * GET /leads/filters
     * 
     * Returns distinct filter options present in the database.
     */
    public function filters(): void
    {
        $cities = $this->db->query("SELECT DISTINCT `city` FROM `leads` WHERE `city` IS NOT NULL AND `city` != '' ORDER BY `city` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $counties = $this->db->query("SELECT DISTINCT `county` FROM `leads` WHERE `county` IS NOT NULL AND `county` != '' ORDER BY `county` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $states = $this->db->query("SELECT DISTINCT `state` FROM `leads` WHERE `state` IS NOT NULL AND `state` != '' ORDER BY `state` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $statuses = $this->db->query("SELECT DISTINCT `status` FROM `leads` WHERE `status` IS NOT NULL AND `status` != '' ORDER BY `status` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $sicCodes = $this->db->query("SELECT DISTINCT `sic_code` FROM `leads` WHERE `sic_code` IS NOT NULL AND `sic_code` != '' ORDER BY `sic_code` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $sicDescs = $this->db->query("SELECT DISTINCT `sic_description` FROM `leads` WHERE `sic_description` IS NOT NULL AND `sic_description` != '' ORDER BY `sic_description` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $annualSales = $this->db->query("SELECT DISTINCT `annual_sales` FROM `leads` WHERE `annual_sales` IS NOT NULL AND `annual_sales` != '' ORDER BY `annual_sales` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $naicsCodes = $this->db->query("SELECT DISTINCT `naics_code` FROM `leads` WHERE `naics_code` IS NOT NULL AND `naics_code` != '' ORDER BY `naics_code` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $naicsDescs = $this->db->query("SELECT DISTINCT `naics_description` FROM `leads` WHERE `naics_description` IS NOT NULL AND `naics_description` != '' ORDER BY `naics_description` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $agents = $this->db->query("SELECT DISTINCT `assigned_agent` FROM `leads` WHERE `assigned_agent` IS NOT NULL AND `assigned_agent` != '' ORDER BY `assigned_agent` ASC")->fetchAll(PDO::FETCH_COLUMN);
        $batches = $this->db->query("
            SELECT l.`batch_name`
            FROM `leads` l
            LEFT JOIN `import_batches` b ON l.`batch_id` = b.`id`
            WHERE l.`batch_name` IS NOT NULL AND l.`batch_name` != ''
            GROUP BY l.`batch_name`
            ORDER BY MAX(COALESCE(b.`created_at`, '1970-01-01')) DESC, l.`batch_name` ASC
        ")->fetchAll(PDO::FETCH_COLUMN);
        
        // Return available clients for the Masterlist client filter and assignment
        $clients = $this->db->query("SELECT `id`, CONCAT(TRIM(`first_name`), ' ', TRIM(`last_name`)) AS `name` FROM `clients` ORDER BY `first_name` ASC, `last_name` ASC")->fetchAll();

        Response::success([
            'cities'             => $cities,
            'counties'           => $counties,
            'states'             => $states,
            'statuses'           => $statuses,
            'sic_codes'          => $sicCodes,
            'sic_descriptions'   => $sicDescs,
            'industries'         => $sicDescs,
            'annual_sales'       => $annualSales,
            'naics_codes'        => $naicsCodes,
            'naics_descriptions' => $naicsDescs,
            'agents'             => $agents,
            'batches'            => $batches,
            'clients'            => $clients
        ], 'Filter options retrieved');
    }

    /**
     * GET /leads/stats
     * 
     * Returns summary dashboard counts.
     */
    public function stats(): void
    {
        $totalLeads = (int) $this->db->query("SELECT COUNT(*) FROM `leads`")->fetchColumn();
        $newLeads = (int) $this->db->query("SELECT COUNT(*) FROM `leads` WHERE `status` = 'New Lead'")->fetchColumn();
        $qualified = (int) $this->db->query("SELECT COUNT(*) FROM `leads` WHERE `status` = 'Qualified'")->fetchColumn();
        $contacted = (int) $this->db->query("SELECT COUNT(*) FROM `leads` WHERE `status` = 'Contacted'")->fetchColumn();

        Response::success([
            'total_leads'     => $totalLeads,
            'new_leads'       => $newLeads,
            'qualified_leads' => $qualified,
            'contacted_leads' => $contacted
        ], 'Lead metrics retrieved');
    }

    /**
     * GET /batches
     * 
     * Returns all past import batches for Import History.
     */
    public function batches(): void
    {
        $stmt = $this->db->query("
            SELECT b.*, u.username as imported_by_username 
            FROM `import_batches` b
            LEFT JOIN `users` u ON b.imported_by = u.id
            ORDER BY b.id DESC
        ");

        Response::success($stmt->fetchAll(), 'Import batches retrieved');
    }

    /**
     * GET /batches/{id}/leads
     * 
     * Returns all leads belonging to a specific batch.
     */
    public function batchLeads(int $batchId): void
    {
        if ($batchId <= 0) {
            Response::error('Invalid batch ID.', 422);
        }

        $stmt = $this->db->prepare("
            SELECT * FROM `leads` 
            WHERE `batch_id` = ? 
            ORDER BY `id` ASC
        ");
        $stmt->execute([$batchId]);
        $leads = $stmt->fetchAll();

        Response::success([
            'batch_id' => $batchId,
            'total'    => count($leads),
            'leads'    => $leads
        ], 'Batch leads retrieved successfully');
    }

    /**
     * DELETE /batches/{id} or POST /batches/delete
     * 
     * Deletes a batch and all associated leads permanently.
     */
    public function deleteBatch(int $batchId): void
    {
        if ($batchId <= 0) {
            Response::error('Invalid batch ID.', 422);
        }

        // Verify batch exists
        $stmt = $this->db->prepare("SELECT id, batch_name, total_leads FROM `import_batches` WHERE id = ?");
        $stmt->execute([$batchId]);
        $batch = $stmt->fetch();

        if (!$batch) {
            Response::notFound('Batch not found.');
        }

        try {
            $this->db->beginTransaction();

            // Explicitly delete leads for this batch (cascade also covers it)
            $delLeads = $this->db->prepare("DELETE FROM `leads` WHERE `batch_id` = ?");
            $delLeads->execute([$batchId]);
            $deletedLeadsCount = $delLeads->rowCount();

            // Delete the batch record
            $delBatch = $this->db->prepare("DELETE FROM `import_batches` WHERE `id` = ?");
            $delBatch->execute([$batchId]);

            $this->db->commit();

            ActivityLogger::log(
                'DELETE_LEADS',
                'Deleted Leads',
                "Deleted " . number_format($deletedLeadsCount) . " leads from batch '{$batch['batch_name']}'",
                $deletedLeadsCount
            );

            Response::success([
                'batch_id'      => $batchId,
                'batch_name'    => $batch['batch_name'],
                'deleted_leads' => $deletedLeadsCount
            ], "Batch '{$batch['batch_name']}' and its {$deletedLeadsCount} leads were deleted successfully.");

        } catch (Exception $e) {
            if ($this->db->inTransaction()) {
                $this->db->rollBack();
            }
            Response::serverError('Failed to delete batch: ' . $e->getMessage());
        }
    }

    /**
     * POST /leads/update or POST /leads/{id} or PUT /leads/{id}
     * 
     * Updates an individual lead's fields (real-time sync).
     */
    public function update(int $leadId, array $input): void
    {
        if ($leadId <= 0) {
            $leadId = (int)($input['id'] ?? 0);
        }
        if ($leadId <= 0) {
            Response::error('Invalid lead ID.', 422);
        }

        $table = 'leads';
        $stmt = $this->db->prepare("SELECT id FROM `leads` WHERE id = ?");
        $stmt->execute([$leadId]);
        if (!$stmt->fetch()) {
            // Check client_leads table
            $stmtCl = $this->db->prepare("SELECT id FROM `client_leads` WHERE id = ?");
            $stmtCl->execute([$leadId]);
            if ($stmtCl->fetch()) {
                $table = 'client_leads';
            } else {
                Response::notFound('Lead not found.');
            }
        }

        $allowedFields = [
            'client_id',
            'call_date',
            'call_disposition',
            'assigned_agent_id',
            'assigned_agent',
            'notes',
            'call_count',
            'email',
            'status',
            'business_name',
            'address',
            'city',
            'county',
            'state',
            'zip_code',
            'cell_number',
            'fax',
            'annual_sales',
            'number_of_employees',
            'title',
            'contact_name',
            'website',
            'sic_code',
            'sic_description',
            'naics_code',
            'naics_description'
        ];

        $fieldsToUpdate = [];
        $params = [];

        foreach ($allowedFields as $field) {
            if (array_key_exists($field, $input)) {
                $fieldsToUpdate[] = "`{$field}` = ?";
                $params[] = $input[$field];
            }
        }

        if (empty($fieldsToUpdate)) {
            Response::error('No valid fields provided for update.', 422);
        }

        $params[] = $leadId;
        $sql = "UPDATE `{$table}` SET " . implode(', ', $fieldsToUpdate) . " WHERE id = ?";
        $updateStmt = $this->db->prepare($sql);
        $updateStmt->execute($params);

        $fetchStmt = $this->db->prepare("SELECT * FROM `{$table}` WHERE id = ?");
        $fetchStmt->execute([$leadId]);
        $updatedLead = $fetchStmt->fetch();

        $biz = trim((string)($updatedLead['business_name'] ?? $updatedLead['contact_name'] ?? "Lead #{$leadId}"));
        $disp = trim((string)($updatedLead['call_disposition'] ?? $updatedLead['status'] ?? ''));
        $msg = $disp !== '' ? "Updated {$biz} ({$disp})" : "Updated {$biz}";
        SyncEvent::emit('LEAD_UPDATED', 'leads', 'Lead Updated', $msg);

        Response::success($updatedLead, 'Lead updated successfully');
    }

    /**
     * DELETE /leads/{id} or POST /leads/{id}/delete or POST /leads/delete
     *
     * Permanently deletes a single lead from the masterlist (`leads`) and all client assignments (`lead_client_assignments`),
     * drafts (`lead_draft_leads`), call history (`lead_call_history`), and legacy `client_leads` if present.
     * Logs the deletion with the actor's name in `admin_activities`.
     */
    public function deleteLead(int $leadId, array $input = []): void
    {
        if ($leadId <= 0) {
            $leadId = (int)($input['id'] ?? 0);
        }
        if ($leadId <= 0) {
            Response::error('Invalid lead ID.', 422);
        }

        $actorId = !empty($input['deleted_by_id']) ? (int)$input['deleted_by_id'] : null;
        $actorName = trim((string)($input['deleted_by_name'] ?? ''));
        $reason = trim((string)($input['reason'] ?? ''));

        if ($actorName === '' && $actorId !== null && $actorId > 0) {
            $stmtUser = $this->db->prepare("SELECT `full_name`, `username` FROM `users` WHERE `id` = ?");
            $stmtUser->execute([$actorId]);
            $uRow = $stmtUser->fetch();
            if ($uRow) {
                $actorName = !empty($uRow['full_name']) ? $uRow['full_name'] : $uRow['username'];
            }
        }
        if ($actorName === '') {
            $actorName = 'System Administrator';
        }

        $stmt = $this->db->prepare("SELECT id, business_name, contact_name, cell_number FROM `leads` WHERE id = ?");
        $stmt->execute([$leadId]);
        $lead = $stmt->fetch();
        $isLegacyClientLead = false;

        if (!$lead) {
            $stmtCl = $this->db->prepare("SELECT id, business_name, contact_name, cell_number FROM `client_leads` WHERE id = ?");
            $stmtCl->execute([$leadId]);
            $lead = $stmtCl->fetch();
            if (!$lead) {
                Response::notFound('Lead not found.');
            }
            $isLegacyClientLead = true;
        }

        $businessName = trim((string)($lead['business_name'] ?? ''));
        if ($businessName === '') {
            $businessName = trim((string)($lead['contact_name'] ?? ''));
        }
        if ($businessName === '') {
            $businessName = trim((string)($lead['cell_number'] ?? "Lead #{$leadId}"));
        }

        $this->db->beginTransaction();
        try {
            if (!$isLegacyClientLead) {
                $this->db->prepare("DELETE FROM `lead_client_assignments` WHERE `lead_id` = ?")->execute([$leadId]);
                try {
                    $this->db->prepare("DELETE FROM `lead_draft_leads` WHERE `lead_id` = ?")->execute([$leadId]);
                } catch (Exception $e) {
                    // Ignore if lead_draft_leads does not exist yet
                }
                try {
                    $this->db->prepare("DELETE FROM `lead_call_history` WHERE `lead_id` = ?")->execute([$leadId]);
                } catch (Exception $e) {
                    // Ignore if lead_call_history does not exist
                }
                $this->db->prepare("DELETE FROM `leads` WHERE `id` = ?")->execute([$leadId]);
            } else {
                $this->db->prepare("DELETE FROM `client_leads` WHERE `id` = ?")->execute([$leadId]);
            }

            $this->db->commit();

            $desc = $reason !== ''
                ? "{$actorName} deleted lead '{$businessName}' (Call Disposition: {$reason}) from Masterlist & assigned clients"
                : "{$actorName} deleted lead '{$businessName}' from Masterlist & assigned clients";

            ActivityLogger::log(
                'DELETE_LEADS',
                'Deleted Lead',
                $desc,
                1,
                $actorId,
                $actorName
            );

            Response::success([
                'id'            => $leadId,
                'business_name' => $businessName,
                'deleted_by'    => $actorName
            ], "Lead '{$businessName}' was permanently deleted.");
        } catch (Exception $e) {
            if ($this->db->inTransaction()) {
                $this->db->rollBack();
            }
            Response::serverError('Failed to delete lead: ' . $e->getMessage());
        }
    }

    /**
     * POST /leads/assign-client or POST /leads/assign
     * 
     * Centralized masterlist assignment: Assigns filtered or specified leads to a chosen client.
     */
    public function assignToClient(array $input): void
    {
        $clientId = isset($input['client_id']) ? (int)$input['client_id'] : 0;
        if ($clientId <= 0) {
            Response::error('Please select a valid client.', 422);
        }

        $stmtClient = $this->db->prepare("SELECT id, first_name, last_name FROM `clients` WHERE id = ?");
        $stmtClient->execute([$clientId]);
        $client = $stmtClient->fetch();
        if (!$client) {
            Response::notFound('Client not found.');
        }
        $clientName = trim($client['first_name'] . ' ' . $client['last_name']);

        $customListName = isset($input['list_name']) ? trim((string)$input['list_name']) : '';
        if ($customListName !== '' && mb_strlen($customListName) > 100) {
            Response::error('List name must be 100 characters or fewer.', 422);
        }

        // Helper to create a client list using the provided name or sequential List XX fallback
        $createClientList = function(int $cid) use ($customListName): array {
            if ($customListName !== '') {
                $listName = $customListName;
            } else {
                $stmtLists = $this->db->prepare("SELECT `list_name` FROM `client_lists` WHERE `client_id` = ?");
                $stmtLists->execute([$cid]);
                $existingNames = $stmtLists->fetchAll(PDO::FETCH_COLUMN);
                $maxNum = 0;
                foreach ($existingNames as $name) {
                    if (preg_match('/(\d+)$/', (string)$name, $m)) {
                        $num = (int)$m[1];
                        if ($num > $maxNum) $maxNum = $num;
                    }
                }
                $nextNum = $maxNum + 1;
                $listName = sprintf('List %02d', $nextNum);
            }

            $insList = $this->db->prepare("INSERT INTO `client_lists` (`client_id`, `list_name`) VALUES (?, ?)");
            $insList->execute([$cid, $listName]);
            return [(int)$this->db->lastInsertId(), $listName];
        };

        // Case 1: Specific lead IDs provided
        if (!empty($input['lead_ids']) && is_array($input['lead_ids'])) {
            $leadIds = array_values(array_filter(array_map('intval', $input['lead_ids']), fn($id) => $id > 0));
            if (empty($leadIds)) {
                Response::error('No valid lead records selected.', 422);
            }

            [$listId, $listName] = $createClientList($clientId);

            // High performance chunked update
            $chunkSize = 500;
            $idChunks = array_chunk($leadIds, $chunkSize);
            $totalUpdated = 0;

            foreach ($idChunks as $chunk) {
                $placeholders = implode(',', array_fill(0, count($chunk), '?'));
                $sql = "UPDATE `leads` SET `client_id` = ?, `client_list_id` = ? WHERE `id` IN ({$placeholders})";
                $stmt = $this->db->prepare($sql);
                $params = array_merge([$clientId, $listId], $chunk);
                $stmt->execute($params);
                $totalUpdated += $stmt->rowCount();

                // Record in multi-client junction table
                $valueTuples = implode(',', array_fill(0, count($chunk), '(?, ?, ?)'));
                $insSql = "INSERT INTO `lead_client_assignments` (`lead_id`, `client_id`, `client_list_id`) VALUES {$valueTuples} ON DUPLICATE KEY UPDATE `client_list_id` = VALUES(`client_list_id`)";
                $insParams = [];
                foreach ($chunk as $lid) {
                    $insParams[] = $lid;
                    $insParams[] = $clientId;
                    $insParams[] = $listId;
                }
                $this->db->prepare($insSql)->execute($insParams);
            }

            if ($totalUpdated === 0) {
                $this->db->prepare("DELETE FROM `client_lists` WHERE `id` = ?")->execute([$listId]);
            }

            ActivityLogger::log(
                'CLIENT_ASSIGN',
                'Assigned Leads to Client',
                "Assigned {$totalUpdated} lead(s) to client '{$clientName}' ({$listName})"
            );

            Response::success([
                'assigned_count' => $totalUpdated,
                'client_id'      => $clientId,
                'client_name'    => $clientName,
                'list_id'        => $listId,
                'list_name'      => $listName
            ], "Successfully assigned {$totalUpdated} lead(s) to {$clientName} ({$listName}).");
            return;
        }

        // Case 2: Assign all matching current query filters
        $filters = $input['filters'] ?? $input;
        [$whereClause, $params] = $this->buildLeadFilterWhere($filters);

        [$listId, $listName] = $createClientList($clientId);

        // Update primary client fields on leads FIRST (so lead_client_assignments filters remain intact for the INSERT)
        $sql = "UPDATE `leads` l SET l.`client_id` = ?, l.`client_list_id` = ? {$whereClause}";
        $stmt = $this->db->prepare($sql);
        $stmt->execute(array_merge([$clientId, $listId], $params));

        // Insert into multi-client junction table for all matching leads
        $insSql = "INSERT INTO `lead_client_assignments` (`lead_id`, `client_id`, `client_list_id`)
                   SELECT l.`id`, ?, ? FROM `leads` l {$whereClause}
                   ON DUPLICATE KEY UPDATE `client_list_id` = VALUES(`client_list_id`)";
        $insStmt = $this->db->prepare($insSql);
        $insStmt->execute(array_merge([$clientId, $listId], $params));
        $affected = max($stmt->rowCount(), $insStmt->rowCount());

        if ($affected === 0) {
            // Check if leads actually matched (e.g. if already assigned to same client)
            $chkStmt = $this->db->prepare("SELECT COUNT(*) FROM `leads` l {$whereClause}");
            $chkStmt->execute($params);
            $matchedCount = (int)$chkStmt->fetchColumn();
            if ($matchedCount === 0) {
                $this->db->prepare("DELETE FROM `client_lists` WHERE `id` = ?")->execute([$listId]);
            } else {
                $affected = $matchedCount;
            }
        }

        ActivityLogger::log(
            'CLIENT_ASSIGN',
            'Assigned Filtered Leads to Client',
            "Assigned {$affected} filtered lead(s) to client '{$clientName}' ({$listName})"
        );

        Response::success([
            'assigned_count' => $affected,
            'client_id'      => $clientId,
            'client_name'    => $clientName,
            'list_id'        => $listId,
            'list_name'      => $listName
        ], "Successfully assigned {$affected} lead(s) to {$clientName} ({$listName}).");
    }

    /**
     * GET /leads/{id}/history
     *
     * Returns all assigned clients and call history entries for a specific lead.
     */
    public function history(int $leadId): void
    {
        if ($leadId <= 0) {
            Response::error('Invalid lead ID.', 422);
        }

        $stmtClients = $this->db->prepare("
            SELECT c.id, CONCAT(TRIM(COALESCE(c.first_name, '')), ' ', TRIM(COALESCE(c.last_name, ''))) AS full_name,
                   cl.list_name, lca.created_at AS assigned_at
            FROM `lead_client_assignments` lca
            INNER JOIN `clients` c ON lca.client_id = c.id
            LEFT JOIN `client_lists` cl ON lca.client_list_id = cl.id
            WHERE lca.lead_id = ?
            ORDER BY lca.id ASC
        ");
        $stmtClients->execute([$leadId]);
        $assignedClients = $stmtClients->fetchAll();

        $stmtHistory = $this->db->prepare("
            SELECT lch.id, lch.lead_id, lch.agent_id, lch.agent_name, lch.client_names,
                   lch.call_disposition, lch.notes, lch.call_number, lch.called_at
            FROM `lead_call_history` lch
            LEFT JOIN `users` u ON lch.agent_id = u.id
            WHERE lch.`lead_id` = ?
              AND (u.role IS NULL OR u.role != 'admin')
              AND lch.`agent_name` != 'System Administrator'
            ORDER BY lch.`called_at` DESC, lch.`id` DESC
        ");
        $stmtHistory->execute([$leadId]);
        $history = $stmtHistory->fetchAll();

        Response::success([
            'lead_id'          => $leadId,
            'assigned_clients' => $assignedClients,
            'history'          => $history
        ], 'Lead history retrieved successfully');
    }

    /**
     * POST /leads/{id}/call-history
     *
     * Records a call history entry for a lead, capturing the calling agent
     * and a snapshot of all clients assigned to the lead.
     */
    public function logCallHistory(int $leadId, array $input): void
    {
        if ($leadId <= 0) {
            Response::error('Invalid lead ID.', 422);
        }

        $agentId = !empty($input['agent_id']) ? (int)$input['agent_id'] : null;
        $agentName = trim((string)($input['agent_name'] ?? ''));

        // Call history is intended for agents only — do not record admin calls
        if ($agentId !== null) {
            $stmtRole = $this->db->prepare("SELECT `role` FROM `users` WHERE `id` = ?");
            $stmtRole->execute([$agentId]);
            $role = $stmtRole->fetchColumn();
            if ($role === 'admin') {
                Response::success(null, 'Admin call skipped from agent history');
                return;
            }
        }
        if ($agentName === '' || strcasecmp($agentName, 'System Administrator') === 0) {
            Response::success(null, 'Admin call skipped from agent history');
            return;
        }
        $disposition = trim((string)($input['call_disposition'] ?? ''));
        $notes = (string)($input['notes'] ?? '');
        $callNumber = isset($input['call_number']) ? (int)$input['call_number'] : 1;
        $specificClient = trim((string)($input['client_name'] ?? ''));

        if ($specificClient !== '') {
            $clientNames = $specificClient;
        } else {
            // Fallback: snapshot currently assigned clients for this lead
            $stmtClients = $this->db->prepare("
                SELECT CONCAT(TRIM(COALESCE(c.first_name, '')), ' ', TRIM(COALESCE(c.last_name, ''))) AS full_name
                FROM `lead_client_assignments` lca
                INNER JOIN `clients` c ON lca.client_id = c.id
                WHERE lca.lead_id = ?
                ORDER BY lca.id ASC
            ");
            $stmtClients->execute([$leadId]);
            $clientList = array_values(array_filter(array_map('trim', $stmtClients->fetchAll(PDO::FETCH_COLUMN))));
            $clientNames = !empty($clientList) ? implode(', ', $clientList) : 'Unassigned';
        }

        $stmt = $this->db->prepare("
            INSERT INTO `lead_call_history`
                (`lead_id`, `agent_id`, `agent_name`, `client_names`, `call_disposition`, `notes`, `call_number`)
            VALUES (?, ?, ?, ?, ?, ?, ?)
        ");
        $stmt->execute([$leadId, $agentId, $agentName, $clientNames, $disposition, $notes, $callNumber]);
        $newId = (int)$this->db->lastInsertId();

        $fetch = $this->db->prepare("SELECT * FROM `lead_call_history` WHERE `id` = ?");
        $fetch->execute([$newId]);
        $entry = $fetch->fetch();

        $callSummary = $disposition !== '' ? "Call #{$callNumber} ({$disposition})" : "Call #{$callNumber}";
        SyncEvent::emit(
            'CALL_LOGGED',
            'leads',
            'Call Logged',
            "{$agentName} logged {$callSummary} on {$clientNames}",
            null,
            $agentId,
            $agentName
        );

        Response::success($entry, 'Call history recorded');
    }

    /**
     * POST /leads/{id}/call-history/update
     *
     * Updates disposition and/or notes on the active call history entry in real time
     * after the agent dials and then selects a disposition or writes notes.
     */
    public function updateCallHistory(int $leadId, array $input): void
    {
        if ($leadId <= 0) {
            Response::error('Invalid lead ID.', 422);
        }

        $historyId = !empty($input['history_id']) ? (int)$input['history_id'] : 0;
        $agentId = !empty($input['agent_id']) ? (int)$input['agent_id'] : 0;

        if ($historyId <= 0) {
            if ($agentId > 0) {
                $stmtLatest = $this->db->prepare("
                    SELECT `id` FROM `lead_call_history`
                    WHERE `lead_id` = ? AND `agent_id` = ?
                    ORDER BY `id` DESC LIMIT 1
                ");
                $stmtLatest->execute([$leadId, $agentId]);
            } else {
                $stmtLatest = $this->db->prepare("
                    SELECT `id` FROM `lead_call_history`
                    WHERE `lead_id` = ?
                    ORDER BY `id` DESC LIMIT 1
                ");
                $stmtLatest->execute([$leadId]);
            }
            $historyId = (int)$stmtLatest->fetchColumn();
        }

        if ($historyId <= 0) {
            Response::success(null, 'No call history entry to update');
            return;
        }

        $fields = [];
        $params = [];
        if (array_key_exists('call_disposition', $input)) {
            $fields[] = "`call_disposition` = ?";
            $params[] = trim((string)($input['call_disposition'] ?? ''));
        }
        if (array_key_exists('notes', $input)) {
            $fields[] = "`notes` = ?";
            $params[] = (string)($input['notes'] ?? '');
        }

        if (empty($fields)) {
            Response::success(null, 'Nothing to update');
            return;
        }

        $params[] = $historyId;
        $params[] = $leadId;
        $sql = "UPDATE `lead_call_history` SET " . implode(', ', $fields) . " WHERE `id` = ? AND `lead_id` = ?";
        $this->db->prepare($sql)->execute($params);

        $fetch = $this->db->prepare("SELECT * FROM `lead_call_history` WHERE `id` = ?");
        $fetch->execute([$historyId]);
        $updatedEntry = $fetch->fetch();

        $dispLabel = trim((string)($updatedEntry['call_disposition'] ?? ''));
        $msg = $dispLabel !== '' ? "Updated call disposition to {$dispLabel}" : "Updated call notes";
        SyncEvent::emit(
            'CALL_UPDATED',
            'leads',
            'Call History Updated',
            $msg
        );

        Response::success($updatedEntry, 'Call history updated');
    }

    /**
     * Ensures lead_drafts and lead_draft_leads tables exist.
     */
    private function ensureDraftTables(): void
    {
        $this->db->exec("
            CREATE TABLE IF NOT EXISTS `lead_drafts` (
                `id` INT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
                `draft_name` VARCHAR(100) NOT NULL,
                `total_leads` INT UNSIGNED NOT NULL DEFAULT 0,
                `filter_summary` VARCHAR(255) NULL DEFAULT NULL,
                `created_at` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci
        ");

        $this->db->exec("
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

    /**
     * Builds WHERE clause and bound parameters for `leads l` matching query() filters.
     */
    private function buildLeadFilterWhere(array $filters): array
    {
        $search = trim($filters['search'] ?? '');
        $batchId = !empty($filters['batch_id']) ? (int)$filters['batch_id'] : null;

        $cities = $this->normalizeArray($filters['cities'] ?? $filters['city'] ?? []);
        $counties = $this->normalizeArray($filters['counties'] ?? $filters['county'] ?? []);
        $states = $this->normalizeArray($filters['states'] ?? $filters['state'] ?? []);
        $statuses = $this->normalizeArray($filters['statuses'] ?? $filters['status'] ?? []);
        $sicCodes = $this->normalizeArray($filters['sic_codes'] ?? $filters['sic_code'] ?? []);
        $sicDescs = $this->normalizeArray($filters['sic_descriptions'] ?? $filters['sic_description'] ?? $filters['industries'] ?? []);
        $annualSales = $this->normalizeArray($filters['annual_sales'] ?? []);
        $naicsCodes = $this->normalizeArray($filters['naics_codes'] ?? $filters['naics_code'] ?? []);
        $naicsDescs = $this->normalizeArray($filters['naics_descriptions'] ?? $filters['naics_description'] ?? []);
        $batches = $this->normalizeArray($filters['batches'] ?? $filters['batch_names'] ?? []);
        $clients = $this->normalizeArray($filters['clients'] ?? $filters['client'] ?? []);
        if (isset($filters['client_id']) && $filters['client_id'] !== '' && $filters['client_id'] !== null) {
            $clients[] = (string)$filters['client_id'];
        }
        $agents = $this->normalizeArray($filters['agents'] ?? $filters['agent'] ?? []);

        $conditions = [];
        $params = [];

        if (!empty($batchId)) {
            $conditions[] = "l.`batch_id` = ?";
            $params[] = $batchId;
        }

        $addInCondition = function(string $col, array $values) use (&$conditions, &$params) {
            $filtered = array_values(array_filter($values, function($v) {
                return $v !== null && $v !== '' && !str_starts_with($v, 'All ');
            }));
            if (!empty($filtered)) {
                $placeholders = implode(',', array_fill(0, count($filtered), '?'));
                $conditions[] = "l.`{$col}` IN ({$placeholders})";
                foreach ($filtered as $val) {
                    $params[] = $val;
                }
            }
        };

        $addInCondition('status', $statuses);
        $addInCondition('city', $cities);
        $addInCondition('county', $counties);
        $addInCondition('state', $states);
        $addInCondition('sic_code', $sicCodes);
        $addInCondition('sic_description', $sicDescs);
        $addInCondition('annual_sales', $annualSales);
        $addInCondition('naics_code', $naicsCodes);
        $addInCondition('naics_description', $naicsDescs);
        $addInCondition('batch_name', $batches);

        if (!empty($clients)) {
            $clientClauses = [];
            foreach ($clients as $cVal) {
                if ($cVal === 'Unassigned' || $cVal === '-1' || $cVal === 'unassigned') {
                    $clientClauses[] = "NOT EXISTS (SELECT 1 FROM `lead_client_assignments` lca_u WHERE lca_u.`lead_id` = l.`id`)";
                } elseif (is_numeric($cVal) && (int)$cVal > 0) {
                    $clientClauses[] = "EXISTS (SELECT 1 FROM `lead_client_assignments` lca_c WHERE lca_c.`lead_id` = l.`id` AND lca_c.`client_id` = ?)";
                    $params[] = (int)$cVal;
                } elseif (is_string($cVal) && !empty($cVal) && !str_starts_with($cVal, 'All ')) {
                    $clientClauses[] = "EXISTS (SELECT 1 FROM `lead_client_assignments` lca_c INNER JOIN `clients` c_f ON lca_c.`client_id` = c_f.`id` WHERE lca_c.`lead_id` = l.`id` AND CONCAT(TRIM(COALESCE(c_f.first_name, '')), ' ', TRIM(COALESCE(c_f.last_name, ''))) = ?)";
                    $params[] = $cVal;
                }
            }
            if (!empty($clientClauses)) {
                $conditions[] = "(" . implode(' OR ', $clientClauses) . ")";
            }
        }

        if (!empty($agents)) {
            $agentClauses = [];
            foreach ($agents as $aVal) {
                $aVal = trim((string)$aVal);
                if ($aVal === 'Unassigned' || $aVal === 'unassigned') {
                    $agentClauses[] = "(l.`assigned_agent` IS NULL OR l.`assigned_agent` = '')";
                } elseif ($aVal !== '' && !str_starts_with($aVal, 'All ')) {
                    $agentClauses[] = "l.`assigned_agent` = ?";
                    $params[] = $aVal;
                }
            }
            if (!empty($agentClauses)) {
                $conditions[] = "(" . implode(' OR ', $agentClauses) . ")";
            }
        }

        if (!empty($search)) {
            $term = '%' . $search . '%';
            $conditions[] = "(l.`business_name` LIKE ? OR l.`contact_name` LIKE ? OR l.`cell_number` LIKE ? OR l.`city` LIKE ? OR l.`county` LIKE ? OR l.`address` LIKE ? OR l.`zip_code` LIKE ? OR l.`sic_code` LIKE ? OR l.`sic_description` LIKE ? OR l.`naics_code` LIKE ? OR l.`naics_description` LIKE ? OR l.`title` LIKE ? OR l.`notes` LIKE ? OR l.`assigned_agent` LIKE ? OR l.`call_disposition` LIKE ? OR EXISTS (SELECT 1 FROM `lead_client_assignments` lca_s INNER JOIN `clients` c_s ON lca_s.`client_id` = c_s.`id` WHERE lca_s.`lead_id` = l.`id` AND CONCAT(TRIM(COALESCE(c_s.first_name, '')), ' ', TRIM(COALESCE(c_s.last_name, ''))) LIKE ?))";
            for ($k = 0; $k < 16; $k++) {
                $params[] = $term;
            }
        }

        $whereClause = !empty($conditions) ? 'WHERE ' . implode(' AND ', $conditions) : '';
        return [$whereClause, $params];
    }

    /**
     * GET /leads/drafts
     * Returns all saved lead drafts.
     */
    public function getDrafts(): void
    {
        $this->ensureDraftTables();

        $stmt = $this->db->query("
            SELECT d.id, d.draft_name, d.filter_summary, d.created_at,
                   COUNT(dl.lead_id) AS total_leads
            FROM `lead_drafts` d
            LEFT JOIN `lead_draft_leads` dl ON d.id = dl.draft_id
            GROUP BY d.id, d.draft_name, d.filter_summary, d.created_at
            ORDER BY d.id DESC
        ");
        $drafts = $stmt->fetchAll();
        foreach ($drafts as &$d) {
            $d['id'] = (int)$d['id'];
            $d['total_leads'] = (int)$d['total_leads'];
        }

        Response::success($drafts, 'Drafts retrieved successfully');
    }

    /**
     * POST /leads/drafts
     * Saves the currently filtered leads into a named draft.
     */
    public function saveDraft(array $input): void
    {
        $this->ensureDraftTables();

        $draftName = trim((string)($input['draft_name'] ?? ''));
        if ($draftName === '') {
            Response::error('Please enter a name for the draft.', 422);
        }
        if (mb_strlen($draftName) > 100) {
            Response::error('Draft name must be 100 characters or fewer.', 422);
        }

        $filterSummary = isset($input['filter_summary']) ? trim((string)$input['filter_summary']) : null;
        if ($filterSummary !== null && mb_strlen($filterSummary) > 255) {
            $filterSummary = mb_substr($filterSummary, 0, 255);
        }

        $filters = $input['filters'] ?? $input;
        [$whereClause, $params] = $this->buildLeadFilterWhere($filters);

        $countStmt = $this->db->prepare("SELECT COUNT(*) FROM `leads` l {$whereClause}");
        $countStmt->execute($params);
        $matchedCount = (int)$countStmt->fetchColumn();

        if ($matchedCount === 0) {
            Response::error('No leads match the current filters to save as a draft.', 422);
        }

        $this->db->beginTransaction();
        try {
            $insDraft = $this->db->prepare("INSERT INTO `lead_drafts` (`draft_name`, `total_leads`, `filter_summary`) VALUES (?, ?, ?)");
            $insDraft->execute([$draftName, $matchedCount, $filterSummary]);
            $draftId = (int)$this->db->lastInsertId();

            $insLeads = $this->db->prepare("
                INSERT IGNORE INTO `lead_draft_leads` (`draft_id`, `lead_id`)
                SELECT ?, l.`id` FROM `leads` l {$whereClause}
            ");
            $insLeads->execute(array_merge([$draftId], $params));

            $actualStmt = $this->db->prepare("SELECT COUNT(*) FROM `lead_draft_leads` WHERE `draft_id` = ?");
            $actualStmt->execute([$draftId]);
            $actualCount = (int)$actualStmt->fetchColumn();

            if ($actualCount !== $matchedCount) {
                $this->db->prepare("UPDATE `lead_drafts` SET `total_leads` = ? WHERE `id` = ?")->execute([$actualCount, $draftId]);
            }

            $this->db->commit();

            ActivityLogger::log(
                'DRAFT_CREATE',
                'Saved Lead Draft',
                "Saved draft '{$draftName}' with {$actualCount} lead(s)"
            );

            $fetch = $this->db->prepare("SELECT id, draft_name, total_leads, filter_summary, created_at FROM `lead_drafts` WHERE id = ?");
            $fetch->execute([$draftId]);
            $row = $fetch->fetch();
            if ($row) {
                $row['id'] = (int)$row['id'];
                $row['total_leads'] = (int)$row['total_leads'];
            }

            Response::success($row, "Saved draft '{$draftName}' with {$actualCount} lead(s).");
        } catch (Exception $e) {
            $this->db->rollBack();
            Response::serverError('Failed to save draft: ' . $e->getMessage());
        }
    }

    /**
     * POST /leads/drafts/{id}/assign
     * Assigns all leads in a saved draft to a chosen client and removes the draft.
     */
    public function assignDraftToClient(int $draftId, array $input): void
    {
        $this->ensureDraftTables();

        if ($draftId <= 0) {
            Response::error('Invalid draft ID.', 422);
        }

        $clientId = isset($input['client_id']) ? (int)$input['client_id'] : 0;
        if ($clientId <= 0) {
            Response::error('Please select a valid client.', 422);
        }

        $stmtDraft = $this->db->prepare("SELECT id, draft_name FROM `lead_drafts` WHERE id = ?");
        $stmtDraft->execute([$draftId]);
        $draft = $stmtDraft->fetch();
        if (!$draft) {
            Response::notFound('Draft not found.');
        }

        $stmtClient = $this->db->prepare("SELECT id, first_name, last_name FROM `clients` WHERE id = ?");
        $stmtClient->execute([$clientId]);
        $client = $stmtClient->fetch();
        if (!$client) {
            Response::notFound('Client not found.');
        }
        $clientName = trim($client['first_name'] . ' ' . $client['last_name']);

        $listName = isset($input['list_name']) ? trim((string)$input['list_name']) : '';
        if ($listName === '') {
            $listName = trim((string)$draft['draft_name']);
        }
        if (mb_strlen($listName) > 100) {
            Response::error('List name must be 100 characters or fewer.', 422);
        }

        $stmtIds = $this->db->prepare("SELECT `lead_id` FROM `lead_draft_leads` WHERE `draft_id` = ?");
        $stmtIds->execute([$draftId]);
        $leadIds = array_map('intval', $stmtIds->fetchAll(PDO::FETCH_COLUMN));

        if (empty($leadIds)) {
            Response::error('This draft has no leads to assign.', 422);
        }

        $this->db->beginTransaction();
        try {
            $insList = $this->db->prepare("INSERT INTO `client_lists` (`client_id`, `list_name`) VALUES (?, ?)");
            $insList->execute([$clientId, $listName]);
            $listId = (int)$this->db->lastInsertId();

            $chunkSize = 500;
            $idChunks = array_chunk($leadIds, $chunkSize);
            $totalAssigned = 0;

            foreach ($idChunks as $chunk) {
                $placeholders = implode(',', array_fill(0, count($chunk), '?'));
                $sql = "UPDATE `leads` SET `client_id` = ?, `client_list_id` = ? WHERE `id` IN ({$placeholders})";
                $stmt = $this->db->prepare($sql);
                $stmt->execute(array_merge([$clientId, $listId], $chunk));

                $valueTuples = implode(',', array_fill(0, count($chunk), '(?, ?, ?)'));
                $insSql = "INSERT INTO `lead_client_assignments` (`lead_id`, `client_id`, `client_list_id`) VALUES {$valueTuples} ON DUPLICATE KEY UPDATE `client_list_id` = VALUES(`client_list_id`)";
                $insParams = [];
                foreach ($chunk as $lid) {
                    $insParams[] = $lid;
                    $insParams[] = $clientId;
                    $insParams[] = $listId;
                }
                $this->db->prepare($insSql)->execute($insParams);
                $totalAssigned += count($chunk);
            }

            // Remove the draft after successful assignment
            $this->db->prepare("DELETE FROM `lead_drafts` WHERE `id` = ?")->execute([$draftId]);

            $this->db->commit();

            ActivityLogger::log(
                'CLIENT_ASSIGN',
                'Assigned Draft to Client',
                "Assigned draft '{$draft['draft_name']}' ({$totalAssigned} lead(s)) to client '{$clientName}' ({$listName})"
            );

            Response::success([
                'assigned_count' => $totalAssigned,
                'client_id'      => $clientId,
                'client_name'    => $clientName,
                'list_id'        => $listId,
                'list_name'      => $listName
            ], "Successfully assigned {$totalAssigned} lead(s) from draft '{$draft['draft_name']}' to {$clientName} ({$listName}).");
        } catch (Exception $e) {
            $this->db->rollBack();
            Response::serverError('Failed to assign draft: ' . $e->getMessage());
        }
    }

    /**
     * DELETE /leads/drafts/{id} or POST /leads/drafts/{id}/delete
     */
    public function deleteDraft(int $draftId): void
    {
        $this->ensureDraftTables();

        if ($draftId <= 0) {
            Response::error('Invalid draft ID.', 422);
        }

        $stmt = $this->db->prepare("SELECT id, draft_name FROM `lead_drafts` WHERE id = ?");
        $stmt->execute([$draftId]);
        $draft = $stmt->fetch();
        if (!$draft) {
            Response::notFound('Draft not found.');
        }

        $this->db->prepare("DELETE FROM `lead_drafts` WHERE `id` = ?")->execute([$draftId]);

        ActivityLogger::log(
            'DRAFT_DELETE',
            'Deleted Lead Draft',
            "Deleted draft '{$draft['draft_name']}'"
        );

        Response::success(['id' => $draftId], "Draft '{$draft['draft_name']}' deleted.");
    }
}
