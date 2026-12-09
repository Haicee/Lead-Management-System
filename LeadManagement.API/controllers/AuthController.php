<?php
/**
 * Authentication Controller
 * 
 * Handles user login and session/token management.
 * Passwords are verified using PHP's password_verify() against bcrypt hashes.
 */

class AuthController
{
    private PDO $db;

    public function __construct()
    {
        $this->db = Database::getConnection();
    }

    /**
     * POST /auth/login
     * 
     * Authenticates a user with username and password.
     * Returns user data and a simple token on success.
     * 
     * Body: { "username": "Admin", "password": "Admin123" }
     */
    public function login(array $input): void
    {
        // Validate required fields
        $username = trim($input['username'] ?? '');
        $password = $input['password'] ?? '';

        if (empty($username) || empty($password)) {
            Response::error('Username and password are required.', 422);
        }

        // Look up user (case-insensitive username)
        $stmt = $this->db->prepare("
            SELECT id, username, password, full_name, email, role, is_active 
            FROM users 
            WHERE LOWER(username) = LOWER(?)
            LIMIT 1
        ");
        $stmt->execute([$username]);
        $user = $stmt->fetch();

        if (!$user) {
            Response::error('Invalid username or password.', 401);
        }

        // Check if account is active
        if (!$user['is_active']) {
            Response::error('This account has been deactivated. Contact your administrator.', 403);
        }

        // Verify password case-insensitively (supports both normalized lowercase hashes and legacy mixed-case hashes)
        $lowerPassword = function_exists('mb_strtolower') ? mb_strtolower($password, 'UTF-8') : strtolower($password);
        $isExactMatch = password_verify($password, $user['password']);
        $isLowerMatch = !$isExactMatch && $lowerPassword !== $password && password_verify($lowerPassword, $user['password']);

        if (!$isExactMatch && !$isLowerMatch) {
            Response::error('Invalid username or password.', 401);
        }

        // Normalize legacy mixed-case hash to lowercase on login so future logins are case-insensitive
        if ($isExactMatch && $lowerPassword !== $password && !password_verify($lowerPassword, $user['password'])) {
            $rehash = password_hash($lowerPassword, PASSWORD_BCRYPT);
            $rehashStmt = $this->db->prepare("UPDATE users SET password = ? WHERE id = ?");
            $rehashStmt->execute([$rehash, $user['id']]);
        }

        // Update last login timestamp
        $updateStmt = $this->db->prepare("UPDATE users SET last_login_at = NOW() WHERE id = ?");
        $updateStmt->execute([$user['id']]);

        // Generate a simple session token (for desktop app use)
        $token = bin2hex(random_bytes(32));

        // Return user data (never return the password hash)
        Response::success([
            'token' => $token,
            'user'  => [
                'id'        => (int) $user['id'],
                'username'  => $user['username'],
                'full_name' => $user['full_name'],
                'email'     => $user['email'],
                'role'      => $user['role'],
            ],
        ], 'Login successful');
    }

    /**
     * GET /auth/me
     * 
     * Returns the currently authenticated user's info.
     * (Placeholder — will be implemented with proper token validation later)
     */
    public function me(): void
    {
        // TODO: Implement token-based auth validation
        Response::error('Token authentication not yet implemented.', 501);
    }
}
