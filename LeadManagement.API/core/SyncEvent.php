<?php
/**
 * SyncEvent
 *
 * Lightweight real-time sync event bus backed by MySQL.
 * Records mutations performed by admins and agents so connected desktop
 * clients can poll /sync/events every few seconds, display real-time
 * notifications, and refresh affected views automatically.
 */

require_once __DIR__ . '/Database.php';

class SyncEvent
{
    private static bool $tableEnsured = false;

    /**
     * Ensures the sync_events table exists (idempotent per request).
     */
    public static function ensureTable(PDO $db): void
    {
        if (self::$tableEnsured) {
            return;
        }

        $db->exec("
            CREATE TABLE IF NOT EXISTS `sync_events` (
                `id` BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
                `actor_id` INT UNSIGNED NULL DEFAULT NULL,
                `actor_name` VARCHAR(150) NOT NULL DEFAULT 'System',
                `actor_role` VARCHAR(30) NOT NULL DEFAULT 'system',
                `event_type` VARCHAR(60) NOT NULL,
                `scope` VARCHAR(60) NOT NULL,
                `target_client_id` INT UNSIGNED NULL DEFAULT NULL,
                `title` VARCHAR(255) NOT NULL,
                `message` TEXT NOT NULL,
                `created_at` TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
                INDEX `idx_sync_created` (`created_at`),
                INDEX `idx_sync_scope` (`scope`)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
        ");

        self::$tableEnsured = true;
    }

    /**
     * Emits a real-time sync event and prunes old rows beyond the latest 200.
     */
    public static function emit(
        string $eventType,
        string $scope,
        string $title,
        string $message,
        ?int $targetClientId = null,
        ?int $actorId = null,
        ?string $actorName = null,
        ?string $actorRole = null
    ): int {
        try {
            $db = Database::getConnection();
            self::ensureTable($db);

            // Resolve actor from request headers when not explicitly provided
            if ($actorId === null && isset($_SERVER['HTTP_X_USER_ID']) && is_numeric($_SERVER['HTTP_X_USER_ID'])) {
                $parsedId = (int) $_SERVER['HTTP_X_USER_ID'];
                if ($parsedId > 0) {
                    $actorId = $parsedId;
                }
            }
            if (empty($actorName) && !empty($_SERVER['HTTP_X_USER_NAME'])) {
                $actorName = trim((string) $_SERVER['HTTP_X_USER_NAME']);
            }
            if (empty($actorRole) && !empty($_SERVER['HTTP_X_USER_ROLE'])) {
                $actorRole = strtolower(trim((string) $_SERVER['HTTP_X_USER_ROLE']));
            }

            if (empty($actorName) && !empty($actorId)) {
                $stmtUser = $db->prepare("SELECT `full_name`, `username`, `role` FROM `users` WHERE `id` = ? LIMIT 1");
                $stmtUser->execute([$actorId]);
                $row = $stmtUser->fetch();
                if ($row) {
                    $actorName = !empty($row['full_name']) ? $row['full_name'] : $row['username'];
                    if (empty($actorRole)) {
                        $actorRole = strtolower((string) ($row['role'] ?? 'user'));
                    }
                }
            }

            if (empty($actorName)) {
                $actorName = 'System';
            }
            if (empty($actorRole)) {
                $actorRole = 'system';
            }

            $stmt = $db->prepare("
                INSERT INTO `sync_events`
                (`actor_id`, `actor_name`, `actor_role`, `event_type`, `scope`, `target_client_id`, `title`, `message`, `created_at`)
                VALUES (?, ?, ?, ?, ?, ?, ?, ?, NOW())
            ");
            $stmt->execute([
                $actorId,
                $actorName,
                $actorRole,
                strtoupper(trim($eventType)),
                strtolower(trim($scope)),
                $targetClientId,
                trim($title),
                trim($message),
            ]);
            $newId = (int) $db->lastInsertId();

            // Keep table compact (latest 200 events)
            if ($newId > 200 && ($newId % 20 === 0)) {
                $cutoff = $newId - 200;
                $prune = $db->prepare("DELETE FROM `sync_events` WHERE `id` < ?");
                $prune->execute([$cutoff]);
            }

            return $newId;
        } catch (Throwable $e) {
            error_log('SyncEvent emit error: ' . $e->getMessage());
            return 0;
        }
    }

    /**
     * Fetches sync events newer than $sinceId.
     * When $sinceId <= 0, returns the current latest_id and an empty events list
     * so newly connected clients start from "now".
     */
    public static function getSince(int $sinceId): array
    {
        $db = Database::getConnection();
        self::ensureTable($db);

        $latestId = (int) $db->query("SELECT COALESCE(MAX(`id`), 0) FROM `sync_events`")->fetchColumn();

        if ($sinceId <= 0 || $latestId <= $sinceId) {
            return [
                'latest_id' => $latestId,
                'events'    => [],
            ];
        }

        $stmt = $db->prepare("
            SELECT `id`, `actor_id`, `actor_name`, `actor_role`, `event_type`, `scope`,
                   `target_client_id`, `title`, `message`, `created_at`
            FROM `sync_events`
            WHERE `id` > ?
            ORDER BY `id` ASC
            LIMIT 25
        ");
        $stmt->execute([$sinceId]);
        $rows = $stmt->fetchAll();

        foreach ($rows as &$row) {
            $row['id'] = (int) $row['id'];
            $row['actor_id'] = $row['actor_id'] !== null ? (int) $row['actor_id'] : null;
            $row['target_client_id'] = $row['target_client_id'] !== null ? (int) $row['target_client_id'] : null;
        }

        return [
            'latest_id' => $latestId,
            'events'    => $rows,
        ];
    }
}
