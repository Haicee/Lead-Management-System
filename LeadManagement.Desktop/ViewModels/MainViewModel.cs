using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using LeadManagement.Desktop.Models;
using LeadManagement.Desktop.Services;

namespace LeadManagement.Desktop.ViewModels
{
    public class MainViewModel : BaseViewModel
    {
        private bool _isLoggedIn = false; // Starts on the Login page
        private string _username = string.Empty;
        private string _password = string.Empty;
        private string _currentView = "Dashboard";
        private bool _isSidebarCollapsed = false;
        private bool _isLoggingIn = false;
        private string _loginErrorMessage = string.Empty;
        private string _activeUserDisplay = string.Empty;
        private string _activeUserRole = string.Empty;

        // Dashboard Live Summary Metrics (Total Leads, Total Clients, Total Users)
        private string _totalLeads = "0";
        private string _totalClients = "0";
        private string _totalUsers = "0";
        private bool _isLoadingDashboard = false;
        private ObservableCollection<AdminActivityModel> _adminActivities = new();

        // Real-time Sync & Notification state
        private readonly DispatcherTimer _syncTimer;
        private readonly DispatcherTimer _toastDismissTimer;
        private long _lastSyncEventId = 0;
        private bool _isSyncPolling = false;
        private bool _isSyncNotificationVisible = false;
        private string _syncNotificationTitle = string.Empty;
        private string _syncNotificationMessage = string.Empty;
        private string _syncNotificationMeta = string.Empty;

        public MainViewModel()
        {
            // Commands
            LoginCommand = new RelayCommand(async () => await ExecuteLoginAsync(), () => !IsLoggingIn);
            LogoutCommand = new RelayCommand(ExecuteLogout);
            NavigateCommand = new RelayCommand(ExecuteNavigate);
            ToggleSidebarCommand = new RelayCommand(ExecuteToggleSidebar);
            RefreshDashboardCommand = new RelayCommand(async () => await LoadDashboardStatsAsync());
            DismissSyncNotificationCommand = new RelayCommand(() => IsSyncNotificationVisible = false);

            _syncTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3)
            };
            _syncTimer.Tick += async (_, _) => await PollSyncEventsAsync();

            _toastDismissTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(6)
            };
            _toastDismissTimer.Tick += (_, _) =>
            {
                _toastDismissTimer.Stop();
                IsSyncNotificationVisible = false;
            };
        }

        public string AppTitle => "Leads Management System";
        public string BackendStatus => "Online";

        public LeadMasterlistViewModel Masterlist { get; } = new();
        public ImportLeadsViewModel ImportLeads { get; } = new();
        public ImportHistoryViewModel ImportHistory { get; } = new();
        public UserManagementViewModel UserManagement { get; } = new();
        public UserDashboardViewModel UserDashboard { get; } = new();
        public ManageClientsViewModel ManageClients { get; } = new();

        // --- Active User Display (populated from API response) ---

        public string ActiveUser
        {
            get => _activeUserDisplay;
            set => SetProperty(ref _activeUserDisplay, value);
        }

        public string ActiveUserRole
        {
            get => _activeUserRole;
            set
            {
                if (SetProperty(ref _activeUserRole, value))
                {
                    OnPropertyChanged(nameof(IsAdmin));
                    OnPropertyChanged(nameof(IsStandardUser));
                    OnPropertyChanged(nameof(IsAdminShellVisible));
                    OnPropertyChanged(nameof(IsUserShellVisible));
                }
            }
        }

        public bool IsAdmin => _activeUserRole.Equals("Administrator", StringComparison.OrdinalIgnoreCase);
        public bool IsStandardUser => !IsAdmin;

        public bool IsLoginViewVisible => !IsLoggedIn;
        public bool IsAdminShellVisible => IsLoggedIn && IsAdmin;
        public bool IsUserShellVisible => IsLoggedIn && IsStandardUser;

        // --- Sidebar ---

        public bool IsSidebarCollapsed
        {
            get => _isSidebarCollapsed;
            set
            {
                if (SetProperty(ref _isSidebarCollapsed, value))
                {
                    OnPropertyChanged(nameof(SidebarWidth));
                }
            }
        }

        public double SidebarWidth => _isSidebarCollapsed ? 68.0 : 230.0;

        // --- Login State ---

        public bool IsLoggedIn
        {
            get => _isLoggedIn;
            set
            {
                if (SetProperty(ref _isLoggedIn, value))
                {
                    OnPropertyChanged(nameof(IsLoginViewVisible));
                    OnPropertyChanged(nameof(IsAdminShellVisible));
                    OnPropertyChanged(nameof(IsUserShellVisible));
                }
            }
        }

        public string Username
        {
            get => _username;
            set
            {
                if (SetProperty(ref _username, value))
                {
                    // Clear error when user starts typing
                    LoginErrorMessage = string.Empty;
                }
            }
        }

        public string Password
        {
            get => _password;
            set
            {
                if (SetProperty(ref _password, value))
                {
                    LoginErrorMessage = string.Empty;
                }
            }
        }

        /// <summary>
        /// True while the login API call is in progress Ã¢â‚¬â€ used to show a spinner and disable the button.
        /// </summary>
        public bool IsLoggingIn
        {
            get => _isLoggingIn;
            set
            {
                if (SetProperty(ref _isLoggingIn, value))
                {
                    OnPropertyChanged(nameof(LoginButtonText));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Error message displayed below the login form when auth fails.
        /// </summary>
        public string LoginErrorMessage
        {
            get => _loginErrorMessage;
            set
            {
                if (SetProperty(ref _loginErrorMessage, value))
                {
                    OnPropertyChanged(nameof(HasLoginError));
                }
            }
        }

        public bool HasLoginError => !string.IsNullOrEmpty(LoginErrorMessage);
        public string LoginButtonText => IsLoggingIn ? "Signing In..." : "Sign In to Dashboard";

        // --- View Navigation ---

        public string CurrentView
        {
            get => _currentView;
            set
            {
                if (SetProperty(ref _currentView, value))
                {
                    OnPropertyChanged(nameof(IsDashboardActive));
                    OnPropertyChanged(nameof(IsMasterlistActive));
                    OnPropertyChanged(nameof(IsImportLeadsActive));
                    OnPropertyChanged(nameof(IsImportHistoryActive));
                    OnPropertyChanged(nameof(IsUserManagementActive));
                    OnPropertyChanged(nameof(IsSettingsActive));
                }
            }
        }

        // Active State Helpers for Sidebar Buttons
        public bool IsDashboardActive => CurrentView == "Dashboard";
        public bool IsMasterlistActive => CurrentView == "LeadMasterlist";
        public bool IsImportLeadsActive => CurrentView == "ImportLeads";
        public bool IsImportHistoryActive => CurrentView == "ImportHistory";
        public bool IsManageClientsActive => CurrentView == "ManageClients";
        public bool IsUserManagementActive => CurrentView == "UserManagement";
        public bool IsSettingsActive => CurrentView == "Settings";

        // Metric Card Properties (Total Leads, Total Clients, Total Users)
        public string TotalLeads
        {
            get => _totalLeads;
            set => SetProperty(ref _totalLeads, value);
        }

        public string TotalClients
        {
            get => _totalClients;
            set => SetProperty(ref _totalClients, value);
        }

        public string TotalUsers
        {
            get => _totalUsers;
            set => SetProperty(ref _totalUsers, value);
        }

        public bool IsLoadingDashboard
        {
            get => _isLoadingDashboard;
            set => SetProperty(ref _isLoadingDashboard, value);
        }

        public ObservableCollection<AdminActivityModel> AdminActivities
        {
            get => _adminActivities;
            set => SetProperty(ref _adminActivities, value);
        }

        public bool HasActivities => AdminActivities != null && AdminActivities.Count > 0;

        // --- Commands ---

        public ICommand LoginCommand { get; }
        public ICommand LogoutCommand { get; }
        public ICommand NavigateCommand { get; }
        public ICommand ToggleSidebarCommand { get; }
        public ICommand RefreshDashboardCommand { get; }
        public ICommand DismissSyncNotificationCommand { get; }

        // --- Real-Time Notification Toast Properties ---

        public bool IsSyncNotificationVisible
        {
            get => _isSyncNotificationVisible;
            set => SetProperty(ref _isSyncNotificationVisible, value);
        }

        public string SyncNotificationTitle
        {
            get => _syncNotificationTitle;
            set => SetProperty(ref _syncNotificationTitle, value);
        }

        public string SyncNotificationMessage
        {
            get => _syncNotificationMessage;
            set => SetProperty(ref _syncNotificationMessage, value);
        }

        public string SyncNotificationMeta
        {
            get => _syncNotificationMeta;
            set => SetProperty(ref _syncNotificationMeta, value);
        }

        private void ExecuteToggleSidebar()
        {
            IsSidebarCollapsed = !IsSidebarCollapsed;
        }

        /// <summary>
        /// Calls the PHP backend to authenticate the user.
        /// On success, sets IsLoggedIn = true and populates user info.
        /// On failure, shows a clean error message in the UI.
        /// </summary>
        private async Task ExecuteLoginAsync()
        {
            // Client-side validation
            if (string.IsNullOrWhiteSpace(Username))
            {
                LoginErrorMessage = "Please enter your username.";
                return;
            }

            if (string.IsNullOrWhiteSpace(Password))
            {
                LoginErrorMessage = "Please enter your password.";
                return;
            }

            IsLoggingIn = true;
            LoginErrorMessage = string.Empty;

            try
            {
                var (success, message) = await ApiService.Instance.LoginAsync(Username, Password);

                if (success)
                {
                    // Populate user display info from the API response
                    var user = ApiService.Instance.CurrentUser;
                    if (user != null)
                    {
                        ActiveUser = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : user.Username;
                        UserDashboard.AgentName = ActiveUser;
                        ActiveUserRole = user.Role == "admin" ? "Administrator" : "User";
                    }

                    // Clear sensitive data from memory
                    Password = string.Empty;

                    // Transition to the main dashboard
                    IsLoggedIn = true;
                    if (IsAdmin)
                    {
                        CurrentView = "Dashboard";
                        _ = LoadDashboardStatsAsync();
                    }
                    else
                    {
                        CurrentView = "UserDashboard";
                        UserDashboard.CurrentUserView = "MyLeads";
                        _ = UserDashboard.LoadAssignedClientsAsync();
                    }

                    // Start real-time sync polling
                    StartRealtimeSync();
                }
                else
                {
                    LoginErrorMessage = message;
                }
            }
            finally
            {
                IsLoggingIn = false;
            }
        }

        private void ExecuteLogout()
        {
            StopRealtimeSync();
            ApiService.Instance.Logout();

            // Reset all login state
            IsLoggedIn = false;
            Username = string.Empty;
            Password = string.Empty;
            LoginErrorMessage = string.Empty;
            ActiveUser = string.Empty;
            ActiveUserRole = string.Empty;
            CurrentView = "Dashboard";
        }

        private void ExecuteNavigate(object? parameter)
        {
            if (parameter is string destination && !string.IsNullOrWhiteSpace(destination))
            {
                CurrentView = destination;
                if (destination == "Dashboard")
                {
                    _ = LoadDashboardStatsAsync();
                }
                else if (destination == "LeadMasterlist")
                {
                    _ = Masterlist.LoadLeadsAsync();
                }
                else if (destination == "ImportHistory")
                {
                    _ = ImportHistory.LoadBatchesAsync();
                }
                else if (destination == "UserManagement")
                {
                    _ = UserManagement.LoadUsersAsync();
                }
            }
        }

        /// <summary>
        /// Fetches the latest system-wide counts (Total Leads, Total Clients, Total Users)
        /// and the latest 10 admin activities directly from the database.
        /// </summary>
        public async Task LoadDashboardStatsAsync()
        {
            if (IsLoadingDashboard) return;

            IsLoadingDashboard = true;
            try
            {
                var (success, _, data) = await ApiService.Instance.GetDashboardStatsAsync();
                if (success && data != null)
                {
                    TotalLeads = data.TotalLeads.ToString("N0");
                    TotalClients = data.TotalClients.ToString("N0");
                    TotalUsers = data.TotalUsers.ToString("N0");

                    AdminActivities.Clear();
                    if (data.Activities != null)
                    {
                        // Ensure at most 10 items in the frontend view
                        foreach (var act in data.Activities.Take(10))
                        {
                            AdminActivities.Add(act);
                        }
                    }

                    OnPropertyChanged(nameof(HasActivities));
                }
            }
            catch (Exception)
            {
                // Silently keep current numbers if network glitch
            }
            finally
            {
                IsLoadingDashboard = false;
            }
        }

        // --- Real-Time Sync & Notifications ---

        private void StartRealtimeSync()
        {
            _lastSyncEventId = 0;
            IsSyncNotificationVisible = false;
            _syncTimer.Start();
            _ = PollSyncEventsAsync();
        }

        private void StopRealtimeSync()
        {
            _syncTimer.Stop();
            _toastDismissTimer.Stop();
            _lastSyncEventId = 0;
            IsSyncNotificationVisible = false;
        }

        private async Task PollSyncEventsAsync()
        {
            if (!IsLoggedIn || _isSyncPolling)
            {
                return;
            }

            _isSyncPolling = true;
            try
            {
                var (success, data) = await ApiService.Instance.GetSyncEventsAsync(_lastSyncEventId);
                if (!success || data == null)
                {
                    return;
                }

                if (data.LatestId > _lastSyncEventId)
                {
                    _lastSyncEventId = data.LatestId;
                }

                if (data.Events == null || data.Events.Count == 0)
                {
                    return;
                }

                var currentUserId = ApiService.Instance.CurrentUser?.Id;
                var externalEvents = data.Events
                    .Where(e => !currentUserId.HasValue || !e.ActorId.HasValue || e.ActorId.Value != currentUserId.Value)
                    .ToList();

                if (externalEvents.Count == 0)
                {
                    return;
                }

                // Show toast for the latest change from another user
                var latest = externalEvents[^1];
                ShowSyncNotification(latest);

                // Refresh affected views silently
                var scopes = new HashSet<string>(externalEvents.Select(e => e.Scope), StringComparer.OrdinalIgnoreCase);
                await RefreshViewsForScopesAsync(scopes);
            }
            catch
            {
                // Silently ignore transient network blips during background sync
            }
            finally
            {
                _isSyncPolling = false;
            }
        }

        private void ShowSyncNotification(SyncEventModel syncEvent)
        {
            var actor = string.IsNullOrWhiteSpace(syncEvent.ActorName) ? "System" : syncEvent.ActorName;
            var roleTag = string.Equals(syncEvent.ActorRole, "admin", StringComparison.OrdinalIgnoreCase)
                ? "Admin"
                : "Agent";

            SyncNotificationTitle = string.IsNullOrWhiteSpace(syncEvent.Title) ? "Live Update" : syncEvent.Title;
            SyncNotificationMessage = syncEvent.Message;
            SyncNotificationMeta = $"Updated by {actor} ({roleTag}) • Just now";
            IsSyncNotificationVisible = true;

            _toastDismissTimer.Stop();
            _toastDismissTimer.Start();
        }

        private async Task RefreshViewsForScopesAsync(HashSet<string> scopes)
        {
            if (!IsLoggedIn)
            {
                return;
            }

            if (IsAdmin)
            {
                if (CurrentView == "Dashboard")
                {
                    await LoadDashboardStatsAsync();
                }
                else if (CurrentView == "LeadMasterlist" && (scopes.Contains("leads") || scopes.Contains("clients")) && !Masterlist.IsLeadProfileModalOpen)
                {
                    await Masterlist.LoadLeadsAsync();
                }
                else if (CurrentView == "ManageClients" && (scopes.Contains("clients") || scopes.Contains("leads")))
                {
                    await ManageClients.LoadClientsAsync(preserveBanner: true);
                }
                else if (CurrentView == "ImportHistory" && (scopes.Contains("batches") || scopes.Contains("leads")))
                {
                    await ImportHistory.LoadBatchesAsync();
                }
                else if (CurrentView == "UserManagement" && scopes.Contains("users"))
                {
                    await UserManagement.LoadUsersAsync();
                }
            }
            else
            {
                if (scopes.Contains("clients") || scopes.Contains("leads"))
                {
                    await UserDashboard.LoadAssignedClientsAsync();
                }
            }
        }
    }
}
