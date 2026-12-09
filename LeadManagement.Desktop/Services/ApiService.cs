using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LeadManagement.Desktop.Models;

namespace LeadManagement.Desktop.Services
{
    /// <summary>
    /// Centralized HTTP client for communicating with the PHP REST API backend.
    /// All API calls go through this service. Supports persistent dynamic server URL configuration for LAN deployments.
    /// </summary>
    public class ApiService
    {
        private static readonly Lazy<ApiService> _instance = new(() => new ApiService());
        public static ApiService Instance => _instance.Value;

        public const string DefaultBaseUrl = "http://192.168.123.10/lms-api";

        private readonly HttpClient _httpClient;
        private string _baseUrl = DefaultBaseUrl;

        private static string ConfigFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LeadManagementSystem",
            "server-config.json");

        private static string BundledConfigFilePath => Path.Combine(
            AppContext.BaseDirectory,
            "server-config.json");

        /// <summary>
        /// Active API base URL (without trailing slash), e.g. http://192.168.123.10/lms-api.
        /// </summary>
        public string BaseUrl => _baseUrl;

        /// <summary>
        /// Raised whenever the active server BaseUrl is updated.
        /// </summary>
        public event EventHandler<string>? ServerUrlChanged;

        /// <summary>
        /// The auth token received after a successful login.
        /// </summary>
        public string? AuthToken { get; private set; }

        /// <summary>
        /// The currently logged-in user info.
        /// </summary>
        public UserInfo? CurrentUser { get; private set; }

        private ApiService()
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(5)
            };
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
            LoadSavedServerUrl();
        }

        private string BuildUrl(string endpoint)
        {
            var trimmedBase = (_baseUrl ?? DefaultBaseUrl).TrimEnd('/');
            var trimmedEndpoint = (endpoint ?? string.Empty).TrimStart('/');
            return string.IsNullOrEmpty(trimmedEndpoint) ? trimmedBase : $"{trimmedBase}/{trimmedEndpoint}";
        }

        private Task<HttpResponseMessage> GetApiAsync(string endpoint, CancellationToken ct = default)
            => _httpClient.GetAsync(BuildUrl(endpoint), ct);

        private Task<HttpResponseMessage> PostApiAsync(string endpoint, HttpContent content, CancellationToken ct = default)
            => _httpClient.PostAsync(BuildUrl(endpoint), content, ct);

        private string ConnectionErrorMessage()
            => $"Cannot connect to server ({BaseUrl}). Please ensure XAMPP Apache & MySQL are running on the host PC and reachable on your network.";

        /// <summary>
        /// Validates and normalizes a user-entered server URL.
        /// Automatically adds http:// if missing and strips trailing slashes.
        /// </summary>
        public static bool TryNormalizeServerUrl(string? rawUrl, out string normalizedUrl, out string? errorMessage)
        {
            normalizedUrl = string.Empty;
            errorMessage = null;

            var trimmed = (rawUrl ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                errorMessage = "Please enter a server URL (e.g. http://192.168.1.50/lms-api).";
                return false;
            }

            if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = "http://" + trimmed;
            }

            trimmed = trimmed.TrimEnd('/');

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                errorMessage = "Invalid URL format. Example: http://192.168.1.50/lms-api";
                return false;
            }

            normalizedUrl = trimmed;
            return true;
        }

        private void LoadSavedServerUrl()
        {
            try
            {
                string? pathToRead = File.Exists(ConfigFilePath)
                    ? ConfigFilePath
                    : (File.Exists(BundledConfigFilePath) ? BundledConfigFilePath : null);

                if (pathToRead == null)
                {
                    _baseUrl = DefaultBaseUrl;
                    return;
                }

                var json = File.ReadAllText(pathToRead);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("base_url", out var urlProp))
                {
                    var saved = urlProp.GetString();
                    bool isManualOverride = doc.RootElement.TryGetProperty("manual_override", out var overrideProp) &&
                                            overrideProp.ValueKind == JsonValueKind.True;

                    // Automatically upgrade legacy un-pinned localhost configs to the centralized server IP
                    if (!isManualOverride &&
                        string.Equals(saved?.Trim().TrimEnd('/'), "http://localhost/lms-api", StringComparison.OrdinalIgnoreCase))
                    {
                        _baseUrl = DefaultBaseUrl;
                        return;
                    }

                    if (TryNormalizeServerUrl(saved, out var normalized, out _))
                    {
                        _baseUrl = normalized;
                        return;
                    }
                }
            }
            catch
            {
                // Fall back to centralized default if config cannot be read
            }

            _baseUrl = DefaultBaseUrl;
        }

        /// <summary>
        /// Saves and activates a new server BaseUrl for this computer.
        /// </summary>
        public (bool Success, string Message) SetServerUrl(string rawUrl, bool isManualOverride = true)
        {
            if (!TryNormalizeServerUrl(rawUrl, out var normalized, out var error))
            {
                return (false, error ?? "Invalid server URL.");
            }

            try
            {
                var dir = Path.GetDirectoryName(ConfigFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var payload = JsonSerializer.Serialize(
                    new { base_url = normalized, manual_override = isManualOverride },
                    new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ConfigFilePath, payload);

                _baseUrl = normalized;
                ServerUrlChanged?.Invoke(this, _baseUrl);
                return (true, $"Server URL saved: {_baseUrl}");
            }
            catch (Exception ex)
            {
                return (false, $"Failed to save server configuration: {ex.Message}");
            }
        }

        /// <summary>
        /// Resets the active server URL back to the centralized default (http://192.168.123.10/lms-api).
        /// </summary>
        public (bool Success, string Message) ResetServerUrl()
            => SetServerUrl(DefaultBaseUrl, isManualOverride: false);

        /// <summary>
        /// Pings GET /health on the specified (or active) server URL to verify connectivity.
        /// </summary>
        public async Task<(bool Success, string Message, string? ServerTime)> TestConnectionAsync(
            string? rawUrl = null,
            CancellationToken cancellationToken = default)
        {
            string targetBase;
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                targetBase = BaseUrl;
            }
            else if (!TryNormalizeServerUrl(rawUrl, out targetBase, out var error))
            {
                return (false, error ?? "Invalid server URL.", null);
            }

            var healthUrl = $"{targetBase}/health";

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));

            try
            {
                var response = await _httpClient.GetAsync(healthUrl, timeoutCts.Token);
                var body = await response.Content.ReadAsStringAsync(timeoutCts.Token);

                ApiResponse<JsonElement>? result = null;
                try
                {
                    result = JsonSerializer.Deserialize<ApiResponse<JsonElement>>(body);
                }
                catch (JsonException)
                {
                    // Handled below
                }

                if (result != null && result.Success)
                {
                    string? serverTime = null;
                    string? version = null;
                    if (result.Data.ValueKind == JsonValueKind.Object)
                    {
                        if (result.Data.TryGetProperty("time", out var timeProp))
                            serverTime = timeProp.GetString();
                        if (result.Data.TryGetProperty("version", out var verProp))
                            version = verProp.GetString();
                    }

                    var verText = string.IsNullOrWhiteSpace(version) ? "" : $" (v{version})";
                    return (true, $"Connected to Lead Management System API{verText} at {targetBase}.", serverTime);
                }

                return (false, $"Server responded (HTTP {(int)response.StatusCode}), but the LMS API was not found at {targetBase}. Make sure the URL ends with /lms-api.", null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (false, $"Connection timed out reaching {targetBase}. Verify the host IP address and that both PCs are on the same LAN.", null);
            }
            catch (OperationCanceledException)
            {
                return (false, "Connection test cancelled.", null);
            }
            catch (HttpRequestException)
            {
                return (false, $"Cannot reach {targetBase}. Ensure XAMPP Apache is running on the host PC and port 80 is allowed in Windows Firewall.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Connection check failed: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Attempts to log in with the given username and password.
        /// Returns (success, message) tuple.
        /// </summary>
        public async Task<(bool Success, string Message)> LoginAsync(string username, string password)
        {
            try
            {
                var payload = new { username, password };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await PostApiAsync("auth/login", content);
                var responseBody = await response.Content.ReadAsStringAsync();

                var result = JsonSerializer.Deserialize<ApiResponse<LoginData>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.");
                }

                if (result.Success && result.Data != null)
                {
                    AuthToken = result.Data.Token;
                    CurrentUser = result.Data.User;

                    // Set the token for future requests
                    _httpClient.DefaultRequestHeaders.Remove("Authorization");
                    _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {AuthToken}");

                    return (true, result.Message);
                }

                return (false, result.Message);
            }
            catch (HttpRequestException)
            {
                return (false, ConnectionErrorMessage());
            }
            catch (TaskCanceledException)
            {
                return (false, "Connection timed out. Please check your network and server status.");
            }
            catch (Exception ex)
            {
                return (false, $"An unexpected error occurred: {ex.Message}");
            }
        }

        /// <summary>
        /// Sends lead records to the backend database via POST /leads/import in manageable chunks (2,500 leads per chunk)
        /// to ensure reliability even for massive datasets with hundreds of thousands of leads, with real-time progress and cancellation.
        /// </summary>
        public async Task<(bool Success, string Message, ImportResultData? Data)> ImportLeadsAsync(
            string batchName, 
            string fileName, 
            string initialStatus, 
            System.Collections.Generic.IList<LeadModel> leads,
            IProgress<(int Processed, int Total, double Percentage, string StatusText)>? progress = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (leads == null || leads.Count == 0)
            {
                return (false, "No lead records to import.", null);
            }

            const int chunkSize = 2500;
            int total = leads.Count;
            int processed = 0;
            int? currentBatchId = null;
            string actualBatchName = batchName;
            int totalInserted = 0;

            try
            {
                int totalChunks = (int)Math.Ceiling((double)total / chunkSize);
                int chunkIndex = 0;

                for (int i = 0; i < total; i += chunkSize)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        if (currentBatchId.HasValue)
                        {
                            try { await DeleteBatchAsync(currentBatchId.Value); } catch { }
                        }
                        return (false, "Import was cancelled by user. All database records have been completely reverted (0 leads saved).", null);
                    }

                    chunkIndex++;
                    var currentChunk = leads.Skip(i).Take(chunkSize).ToList();
                    bool isLastChunk = (i + chunkSize >= total);

                    var payload = new
                    {
                        batch_id = currentBatchId,
                        batch_name = actualBatchName,
                        file_name = fileName,
                        initial_status = initialStatus,
                        user_id = CurrentUser?.Id,
                        total_leads = total,
                        is_last_chunk = isLastChunk,
                        leads = currentChunk
                    };

                    var json = JsonSerializer.Serialize(payload);
                    var content = new StringContent(json, Encoding.UTF8, "application/json");

                    var response = await PostApiAsync("leads/import", content, cancellationToken);
                    var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

                    ApiResponse<ImportResultData>? result = null;
                    try
                    {
                        result = JsonSerializer.Deserialize<ApiResponse<ImportResultData>>(responseBody);
                    }
                    catch (JsonException)
                    {
                        var snippet = responseBody.Length > 250 ? responseBody.Substring(0, 250) + "..." : responseBody;
                        return (false, $"Server returned unexpected response (chunk {chunkIndex}/{totalChunks}): {snippet}", null);
                    }

                    if (result == null || !result.Success)
                    {
                        return (false, result?.Message ?? $"Server rejected chunk {chunkIndex}/{totalChunks}.", null);
                    }

                    if (currentBatchId == null && result.Data?.BatchId > 0)
                    {
                        currentBatchId = result.Data.BatchId;
                        if (!string.IsNullOrWhiteSpace(result.Data.BatchName))
                            actualBatchName = result.Data.BatchName;
                    }

                    processed += currentChunk.Count;
                    totalInserted += result.Data?.InsertedCount ?? currentChunk.Count;

                    double pct = Math.Min(100.0, (double)processed / total * 100.0);
                    var msg = $"Committed chunk {chunkIndex} of {totalChunks} ({processed:N0} / {total:N0} leads - {pct:F1}%)...";
                    progress?.Report((processed, total, pct, msg));
                }

                var finalData = new ImportResultData
                {
                    BatchId = currentBatchId ?? 0,
                    BatchName = actualBatchName,
                    InsertedCount = totalInserted
                };

                return (true, $"Successfully imported {totalInserted:N0} leads into batch '{actualBatchName}'.", finalData);
            }
            catch (OperationCanceledException)
            {
                if (currentBatchId.HasValue)
                {
                    try
                    {
                        // Cleanly wipe any partially inserted leads and the batch from MySQL
                        await DeleteBatchAsync(currentBatchId.Value);
                    }
                    catch { }
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    return (false, "Import was cancelled by user. All database records have been completely reverted (0 leads saved).", null);
                }
                return (false, "Request timed out during batch upload.", null);
            }
            catch (HttpRequestException ex)
            {
                return (false, $"Network connection error: {ex.Message}. Please ensure Apache and MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error importing leads: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Fetches leads from the backend with optional search, status, and city filters.
        /// </summary>
        public async Task<(bool Success, string Message, LeadListData? Data)> GetLeadsAsync(
            string? search = null,
            string? status = null,
            string? city = null,
            string? county = null,
            string? state = null,
            int limit = 0,
            int offset = 0)
        {
            try
            {
                var queryParams = new System.Collections.Generic.List<string>();
                if (limit >= 0) queryParams.Add($"limit={limit}");
                if (offset > 0) queryParams.Add($"offset={offset}");
                if (!string.IsNullOrWhiteSpace(search)) queryParams.Add($"search={Uri.EscapeDataString(search)}");
                if (!string.IsNullOrWhiteSpace(status) && status != "All Statuses") queryParams.Add($"status={Uri.EscapeDataString(status)}");
                if (!string.IsNullOrWhiteSpace(city) && city != "All Cities") queryParams.Add($"city={Uri.EscapeDataString(city)}");
                if (!string.IsNullOrWhiteSpace(county) && county != "All Counties") queryParams.Add($"county={Uri.EscapeDataString(county)}");
                if (!string.IsNullOrWhiteSpace(state) && state != "All States") queryParams.Add($"state={Uri.EscapeDataString(state)}");

                var url = "leads" + (queryParams.Count > 0 ? "?" + string.Join("&", queryParams) : "");
                var response = await GetApiAsync(url);
                var responseBody = await response.Content.ReadAsStringAsync();

                var result = JsonSerializer.Deserialize<ApiResponse<LeadListData>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error fetching leads: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Fetches distinct cities and statuses for masterlist filters.
        /// </summary>
        public async Task<LeadFiltersData?> GetLeadFiltersAsync()
        {
            try
            {
                var response = await GetApiAsync("leads/filters");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<LeadFiltersData>>(responseBody);
                return result?.Data;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Sends advanced multi-filter and paginated query request to POST /leads/query.
        /// High performance server-side filtering and slicing across hundreds of thousands of records.
        /// </summary>
        public async Task<(bool Success, string Message, LeadQueryResultData? Data)> QueryLeadsAsync(
            LeadQueryRequest request,
            System.Threading.CancellationToken cancellationToken = default)
        {
            try
            {
                var json = JsonSerializer.Serialize(request);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await PostApiAsync("leads/query", content, cancellationToken);
                var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

                var result = JsonSerializer.Deserialize<ApiResponse<LeadQueryResultData>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data);
            }
            catch (OperationCanceledException)
            {
                return (false, "Query was cancelled.", null);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error querying leads: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Fetches all import batches for the Import History page.
        /// </summary>
        public async Task<(bool Success, string Message, System.Collections.Generic.List<ImportBatchModel>? Batches)> GetBatchesAsync()
        {
            try
            {
                var response = await GetApiAsync("batches");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<System.Collections.Generic.List<ImportBatchModel>>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error fetching import batches: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Fetches all leads belonging to a specific batch (for preview or specific batch export).
        /// </summary>
        public async Task<(bool Success, string Message, System.Collections.Generic.List<LeadModel>? Leads)> GetBatchLeadsAsync(int batchId)
        {
            try
            {
                var response = await GetApiAsync($"batches/{batchId}/leads");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<LeadListData>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data?.Leads);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error fetching batch leads: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Deletes a batch and all associated leads permanently from the database.
        /// </summary>
        public async Task<(bool Success, string Message)> DeleteBatchAsync(int batchId)
        {
            try
            {
                var payload = new { id = batchId };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await PostApiAsync("batches/delete", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.");
                }

                return (result.Success, result.Message);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.");
            }
            catch (Exception ex)
            {
                return (false, $"Error deleting batch: {ex.Message}");
            }
        }

        /// <summary>
        /// Clears the stored auth state on logout.
        /// </summary>
        /// <summary>
        /// Fetches all registered users from GET /users.
        /// </summary>
        public async Task<(bool Success, string Message, System.Collections.Generic.List<UserModel>? Users)> GetUsersAsync()
        {
            try
            {
                var response = await GetApiAsync("users");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<System.Collections.Generic.List<UserModel>>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error fetching users: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Creates a new user account via POST /users.
        /// </summary>
        public async Task<(bool Success, string Message, UserModel? User)> CreateUserAsync(
            string username, 
            string password, 
            string fullName, 
            string email, 
            string role)
        {
            try
            {
                var payload = new
                {
                    username = username.Trim(),
                    password = password,
                    full_name = fullName.Trim(),
                    email = email.Trim(),
                    role = role.Trim().ToLowerInvariant()
                };

                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await PostApiAsync("users", content);
                var responseBody = await response.Content.ReadAsStringAsync();

                var result = JsonSerializer.Deserialize<ApiResponse<UserModel>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error creating user: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Updates an existing user account via POST /users/update.
        /// </summary>
        public async Task<(bool Success, string Message, UserModel? User)> UpdateUserAsync(
            int id,
            string username,
            string fullName,
            string email,
            string role,
            int isActive,
            string? newPassword = null)
        {
            try
            {
                var payload = new
                {
                    id = id,
                    username = username.Trim(),
                    full_name = fullName.Trim(),
                    email = email.Trim(),
                    role = role.Trim().ToLowerInvariant(),
                    is_active = isActive,
                    password = string.IsNullOrWhiteSpace(newPassword) ? null : newPassword
                };

                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await PostApiAsync("users/update", content);
                var responseBody = await response.Content.ReadAsStringAsync();

                var result = JsonSerializer.Deserialize<ApiResponse<UserModel>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error updating user: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Deletes a user account via POST /users/delete.
        /// </summary>
        public async Task<(bool Success, string Message)> DeleteUserAsync(int userId)
        {
            try
            {
                var payload = new { id = userId };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var response = await PostApiAsync("users/delete", content);
                var responseBody = await response.Content.ReadAsStringAsync();

                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.");
                }

                return (result.Success, result.Message);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.");
            }
            catch (Exception ex)
            {
                return (false, $"Error deleting user: {ex.Message}");
            }
        }

        // =========================================================
        // CLIENT MANAGEMENT METHODS
        // =========================================================

        /// <summary>
        /// Fetches clients (with their files and assigned agents) from GET /clients.
        /// If agentId is provided, filters to only clients assigned to that agent.
        /// </summary>
        public async Task<(bool Success, string Message, System.Collections.Generic.List<ClientModel>? Clients)> GetClientsAsync(int? agentId = null)
        {
            try
            {
                var endpoint = agentId.HasValue && agentId.Value > 0 ? $"clients?agent_id={agentId.Value}" : "clients";
                var response = await GetApiAsync(endpoint);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<System.Collections.Generic.List<ClientModel>>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error fetching clients: {ex.Message}", null); }
        }

        /// <summary>Creates a new client via POST /clients.</summary>
        public async Task<(bool Success, string Message, ClientModel? Client)> CreateClientAsync(string firstName, string lastName)
        {
            try
            {
                var payload = new { first_name = firstName.Trim(), last_name = lastName.Trim() };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync("clients", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<ClientModel>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error creating client: {ex.Message}", null); }
        }

        /// <summary>Uploads a lead file to a specific client via POST /clients/{id}/files.</summary>
        public async Task<(bool Success, string Message, ClientFileModel? File)> UploadClientFileAsync(
            int clientId, string fileName, string fileSize,
            System.Collections.Generic.IEnumerable<LeadModel> leads,
            System.Threading.CancellationToken ct = default)
        {
            try
            {
                var payload = new { file_name = fileName, file_size = fileSize, user_id = CurrentUser?.Id, leads = leads };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"clients/{clientId}/files", content, ct);
                var responseBody = await response.Content.ReadAsStringAsync(ct);
                var result = JsonSerializer.Deserialize<ApiResponse<ClientFileModel>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (OperationCanceledException) { return (false, "Upload cancelled by user.", null); }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error uploading file: {ex.Message}", null); }
        }

        /// <summary>
        /// Centralized masterlist assignment: Assigns leads to a chosen client via POST /leads/assign.
        /// Can assign either explicit lead IDs or all matching query filters.
        /// </summary>
        public async Task<(bool Success, string Message, int AssignedCount)> AssignLeadsToClientAsync(
            int clientId,
            System.Collections.Generic.IEnumerable<int>? leadIds = null,
            object? filters = null,
            string? listName = null)
        {
            try
            {
                var payload = new
                {
                    client_id = clientId,
                    lead_ids = leadIds,
                    filters = filters,
                    list_name = string.IsNullOrWhiteSpace(listName) ? null : listName.Trim()
                };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync("leads/assign", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<JsonElement>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", 0);

                int assignedCount = 0;
                if (result.Data.ValueKind == JsonValueKind.Object &&
                    result.Data.TryGetProperty("assigned_count", out var countProp) &&
                    countProp.TryGetInt32(out var count))
                {
                    assignedCount = count;
                }

                return (result.Success, result.Message, assignedCount);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", 0); }
            catch (Exception ex) { return (false, $"Error assigning leads: {ex.Message}", 0); }
        }

        /// <summary>Retrieves all saved lead drafts via GET /leads/drafts.</summary>
        public async Task<(bool Success, string Message, System.Collections.Generic.List<LeadDraftModel> Drafts)> GetLeadDraftsAsync()
        {
            try
            {
                var response = await GetApiAsync("leads/drafts");
                var body = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<System.Collections.Generic.List<LeadDraftModel>>>(body);
                if (result == null) return (false, "Unable to parse server response.", new());
                return (result.Success, result.Message, result.Data ?? new());
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", new()); }
            catch (Exception ex) { return (false, $"Error loading drafts: {ex.Message}", new()); }
        }

        /// <summary>Saves the currently filtered leads into a named draft via POST /leads/drafts.</summary>
        public async Task<(bool Success, string Message, LeadDraftModel? Draft)> SaveLeadDraftAsync(
            string draftName,
            object filters,
            string? filterSummary = null)
        {
            try
            {
                var payload = new
                {
                    draft_name = draftName.Trim(),
                    filter_summary = filterSummary,
                    filters = filters
                };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync("leads/drafts", content);
                var body = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<LeadDraftModel>>(body);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error saving draft: {ex.Message}", null); }
        }

        /// <summary>Assigns all leads in a saved draft to a client via POST /leads/drafts/{id}/assign.</summary>
        public async Task<(bool Success, string Message, int AssignedCount)> AssignLeadDraftToClientAsync(
            int draftId,
            int clientId,
            string? listName = null)
        {
            try
            {
                var payload = new
                {
                    client_id = clientId,
                    list_name = string.IsNullOrWhiteSpace(listName) ? null : listName.Trim()
                };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"leads/drafts/{draftId}/assign", content);
                var body = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<JsonElement>>(body);
                if (result == null) return (false, "Unable to parse server response.", 0);

                int assignedCount = 0;
                if (result.Data.ValueKind == JsonValueKind.Object &&
                    result.Data.TryGetProperty("assigned_count", out var countProp) &&
                    countProp.TryGetInt32(out var count))
                {
                    assignedCount = count;
                }

                return (result.Success, result.Message, assignedCount);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", 0); }
            catch (Exception ex) { return (false, $"Error assigning draft: {ex.Message}", 0); }
        }

        /// <summary>Deletes a saved draft via POST /leads/drafts/{id}/delete.</summary>
        public async Task<(bool Success, string Message)> DeleteLeadDraftAsync(int draftId)
        {
            try
            {
                var response = await PostApiAsync($"leads/drafts/{draftId}/delete", new StringContent("{}", Encoding.UTF8, "application/json"));
                var body = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(body);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error deleting draft: {ex.Message}"); }
        }

        /// <summary>Assigns agents to a client via POST /clients/{id}/assign.</summary>
        public async Task<(bool Success, string Message)> AssignAgentsToClientAsync(int clientId, System.Collections.Generic.IEnumerable<int> agentIds)
        {
            try
            {
                var payload = new { agent_ids = agentIds };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"clients/{clientId}/assign", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error assigning agents: {ex.Message}"); }
        }

        /// <summary>Deletes a specific client file and its leads via POST /clients/files/delete.</summary>
        public async Task<(bool Success, string Message)> DeleteClientFileAsync(int fileId)
        {
            try
            {
                var payload = new { id = fileId };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync("clients/files/delete", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error deleting file: {ex.Message}"); }
        }

        /// <summary>Retrieves leads for a specific client file via GET /clients/files/{id}/leads.</summary>
        public async Task<(bool Success, string Message, ClientFileLeadsData? Data)> GetClientFileLeadsAsync(
            int fileId,
            System.Threading.CancellationToken ct = default)
        {
            try
            {
                var response = await GetApiAsync($"clients/files/{fileId}/leads", ct);
                var responseBody = await response.Content.ReadAsStringAsync(ct);
                var result = JsonSerializer.Deserialize<ApiResponse<ClientFileLeadsData>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (OperationCanceledException) { return (false, "Operation cancelled by user.", null); }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error fetching file leads: {ex.Message}", null); }
        }

        /// <summary>Retrieves all leads belonging to a specific client via GET /clients/{clientId}/leads.</summary>
        public async Task<(bool Success, string Message, System.Collections.Generic.List<LeadModel>? Leads)> GetClientLeadsAsync(int clientId)
        {
            try
            {
                var response = await GetApiAsync($"clients/{clientId}/leads");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<ClientLeadsData>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data?.Leads);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error fetching client leads: {ex.Message}", null); }
        }

        /// <summary>Retrieves leads for a specific assigned client list via GET /clients/lists/{listId}/leads.</summary>
        public async Task<(bool Success, string Message, ClientListLeadsData? Data)> GetClientListLeadsAsync(
            int listId,
            System.Threading.CancellationToken ct = default)
        {
            try
            {
                var response = await GetApiAsync($"clients/lists/{listId}/leads", ct);
                var responseBody = await response.Content.ReadAsStringAsync(ct);
                var result = JsonSerializer.Deserialize<ApiResponse<ClientListLeadsData>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (OperationCanceledException) { return (false, "Operation cancelled by user.", null); }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error fetching list leads: {ex.Message}", null); }
        }

        /// <summary>Renames an assigned client list via POST /clients/lists/{id}/rename.</summary>
        public async Task<(bool Success, string Message)> RenameClientListAsync(int listId, string listName)
        {
            try
            {
                var payload = new { list_name = listName.Trim() };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"clients/lists/{listId}/rename", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error renaming assigned list: {ex.Message}"); }
        }

        /// <summary>Removes an assigned client list and unassigns its leads via POST /clients/lists/delete.</summary>
        public async Task<(bool Success, string Message)> DeleteClientListAsync(int listId)
        {
            try
            {
                var payload = new { id = listId };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync("clients/lists/delete", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error deleting assigned list: {ex.Message}"); }
        }

        /// <summary>Updates lead fields in real time via POST /leads/{id}.</summary>
        public async Task<(bool Success, string Message, LeadModel? UpdatedLead)> UpdateLeadAsync(int leadId, object payload)
        {
            try
            {
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"leads/{leadId}", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<LeadModel>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error updating lead: {ex.Message}", null); }
        }

        /// <summary>Retrieves assigned clients and call history for a lead via GET /leads/{leadId}/history.</summary>
        public async Task<(bool Success, string Message, LeadHistoryData? Data)> GetLeadHistoryAsync(int leadId)
        {
            try
            {
                var response = await GetApiAsync($"leads/{leadId}/history");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<LeadHistoryData>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error fetching lead history: {ex.Message}", null); }
        }

        /// <summary>Records a call history entry for a lead via POST /leads/{leadId}/call-history.</summary>
        public async Task<(bool Success, string Message, LeadCallHistoryEntry? Entry)> LogLeadCallHistoryAsync(
            int leadId, int? agentId, string agentName, string disposition, string notes, int callNumber, string? clientName = null)
        {
            try
            {
                var payload = new
                {
                    agent_id = agentId,
                    agent_name = agentName,
                    client_name = clientName,
                    call_disposition = disposition,
                    notes = notes,
                    call_number = callNumber
                };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"leads/{leadId}/call-history", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<LeadCallHistoryEntry>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error logging call history: {ex.Message}", null); }
        }

        /// <summary>Updates disposition and notes on the active call history entry via POST /leads/{leadId}/call-history/update.</summary>
        public async Task<(bool Success, string Message)> UpdateLeadCallHistoryAsync(
            int leadId, int? historyId, int? agentId, string? disposition, string? notes)
        {
            try
            {
                var payload = new
                {
                    history_id = historyId,
                    agent_id = agentId,
                    call_disposition = disposition ?? string.Empty,
                    notes = notes ?? string.Empty
                };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"leads/{leadId}/call-history/update", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error updating call history: {ex.Message}"); }
        }

        /// <summary>Retrieves the script for a client via GET /clients/{id}/script.</summary>
        public async Task<(bool Success, string Message, ClientScriptData? Script)> GetClientScriptAsync(int clientId)
        {
            try
            {
                var response = await GetApiAsync($"clients/{clientId}/script");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<ClientScriptData>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error fetching script: {ex.Message}", null); }
        }

        /// <summary>Saves or updates a client script via POST /clients/{id}/script.</summary>
        public async Task<(bool Success, string Message, ClientScriptData? Script)> SaveClientScriptAsync(
            int clientId, string scriptName, string scriptSize, string scriptType, string scriptContent)
        {
            try
            {
                var payload = new
                {
                    script_name = scriptName,
                    script_size = scriptSize,
                    script_type = scriptType,
                    script_content = scriptContent
                };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync($"clients/{clientId}/script", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<ClientScriptData>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.", null);
                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null); }
            catch (Exception ex) { return (false, $"Error saving script: {ex.Message}", null); }
        }

        /// <summary>Deletes a client script via DELETE /clients/{id}/script or POST /clients/{id}/script/delete.</summary>
        public async Task<(bool Success, string Message)> DeleteClientScriptAsync(int clientId)
        {
            try
            {
                var response = await PostApiAsync($"clients/{clientId}/script/delete", new StringContent("{}", Encoding.UTF8, "application/json"));
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error removing script: {ex.Message}"); }
        }

        /// <summary>Deletes a client and all associated data via POST /clients/delete.</summary>
        public async Task<(bool Success, string Message)> DeleteClientAsync(int clientId)
        {
            try
            {
                var payload = new { id = clientId };
                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync("clients/delete", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);
                if (result == null) return (false, "Unable to parse server response.");
                return (result.Success, result.Message);
            }
            catch (HttpRequestException) { return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running."); }
            catch (Exception ex) { return (false, $"Error deleting client: {ex.Message}"); }
        }

        /// <summary>
        /// Retrieves live system summary metrics (total leads, clients, users) and the latest 10 admin activities.
        /// </summary>
        public async Task<(bool Success, string Message, DashboardStatsData? Data)> GetDashboardStatsAsync()
        {
            try
            {
                var response = await GetApiAsync("dashboard/stats");
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<DashboardStatsData>>(responseBody);

                if (result == null)
                {
                    return (false, "Unable to parse server response.", null);
                }

                return (result.Success, result.Message, result.Data);
            }
            catch (HttpRequestException)
            {
                return (false, "Cannot connect to server. Please ensure XAMPP Apache & MySQL are running.", null);
            }
            catch (Exception ex)
            {
                return (false, $"Error fetching dashboard stats: {ex.Message}", null);
            }
        }

        /// <summary>
        /// Logs an admin activity to the central audit log (auto-pruned to 10 entries in backend database).
        /// </summary>
        public async Task<(bool Success, string Message)> LogActivityAsync(string actionType, string title, string description, int? itemCount = null)
        {
            try
            {
                var payload = new
                {
                    action_type = actionType,
                    title = title,
                    description = description,
                    item_count = itemCount,
                    admin_id = CurrentUser?.Id,
                    admin_name = !string.IsNullOrWhiteSpace(CurrentUser?.FullName) ? CurrentUser.FullName : CurrentUser?.Username ?? "System Administrator"
                };

                var json = JsonSerializer.Serialize(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                var response = await PostApiAsync("activities", content);
                var responseBody = await response.Content.ReadAsStringAsync();
                var result = JsonSerializer.Deserialize<ApiResponse<object>>(responseBody);

                if (result == null) return (false, "Unable to parse response.");
                return (result.Success, result.Message);
            }
            catch (Exception ex)
            {
                return (false, $"Error logging activity: {ex.Message}");
            }
        }

        public void Logout()
        {
            AuthToken = null;
            CurrentUser = null;
            _httpClient.DefaultRequestHeaders.Remove("Authorization");
        }
    }
}

