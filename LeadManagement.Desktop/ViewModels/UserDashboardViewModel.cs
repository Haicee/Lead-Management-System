using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ClosedXML.Excel;
using LeadManagement.Desktop.Models;
using LeadManagement.Desktop.Services;
using Microsoft.Win32;

namespace LeadManagement.Desktop.ViewModels
{
    /// <summary>
    /// ViewModel for the Agent Portal.
    /// Exclusively displays clients and lead files assigned to the logged-in agent,
    /// with folder-based organization, lead preview with live call dialer, and file export.
    /// </summary>
    public class UserDashboardViewModel : BaseViewModel
    {
        private string _agentName = "Agent";
        private string _currentUserView = "MyLeads";
        private bool _isSidebarCollapsed = false;

        private ObservableCollection<ClientModel> _assignedClients = new();
        private bool _isLoading;
        private string _statusBannerMessage = string.Empty;
        private bool _isBannerVisible;
        private bool _isBannerError;

        // Preview State
        private bool _isPreviewOpen;
        private string _previewTitle = string.Empty;
        private string _previewSubtitle = string.Empty;
        private string _previewSearchText = string.Empty;
        private bool _isLoadingPreview;
        private ObservableCollection<LeadModel> _filteredPreviewLeads = new();
        private List<LeadModel> _allPreviewLeads = new();
        private string _activePreviewClientName = string.Empty;
        private ClientModel? _activePreviewClient;
        private ClientFileModel? _activePreviewFile;
        private int _previewPageSize = 100;
        private int _previewCurrentPage = 1;
        private int _previewTotalCount = 0;
        private int _previewFilteredCount = 0;
        private CancellationTokenSource? _previewQueryCts;
        private int? _previewFacetsLoadedForClientId;
        private bool _suppressPreviewFilterChanges;
        private Views.ScriptViewerWindow? _activeScriptWindow;
        private int _activeScriptClientId;

        // Loading Modal State (for Export with cancel support)
        private bool _isLoadingModalOpen;
        private string _loadingModalTitle = string.Empty;
        private string _loadingModalMessage = string.Empty;
        private string _loadingModalDetail = string.Empty;
        private CancellationTokenSource? _loadingCts;

        // Script Preview State (Read-only for agents)
        private bool _isScriptPreviewOpen;
        private ClientModel? _selectedScriptClient;
        private string _selectedScriptTitle = string.Empty;
        private string _selectedScriptName = string.Empty;
        private string _selectedScriptSize = string.Empty;
        private string _selectedScriptType = string.Empty;
        private string _selectedScriptContent = string.Empty;
        private bool _isScriptTextMode = true;

        public UserDashboardViewModel()
        {
            NavigateUserCommand       = new RelayCommand(param =>
            {
                if (param is string dest && !string.IsNullOrWhiteSpace(dest))
                {
                    CurrentUserView = dest;
                }
            });

            ToggleSidebarCommand      = new RelayCommand(() => IsSidebarCollapsed = !IsSidebarCollapsed);
            RefreshCommand            = new RelayCommand(async () => await LoadAssignedClientsAsync());
            ToggleExpandCommand       = new RelayCommand<ClientModel>(ExecuteToggleExpand);
            PreviewFileCommand        = new RelayCommand<ClientFileModel>(async f => await ExecutePreviewFileAsync(f));
            ViewClientLeadsCommand    = new RelayCommand<ClientModel>(async c => await ExecuteViewClientLeadsAsync(c));
            ClosePreviewCommand       = new RelayCommand(ExecuteClosePreview);
            ClearPreviewFiltersCommand = new RelayCommand(ExecuteClearPreviewFilters, () => HasActivePreviewFilters);
            PreviewFirstPageCommand   = new RelayCommand(() => GoToPreviewPage(1), () => HasPreviewPreviousPage);
            PreviewPreviousPageCommand = new RelayCommand(() => GoToPreviewPage(PreviewCurrentPage - 1), () => HasPreviewPreviousPage);
            PreviewNextPageCommand    = new RelayCommand(() => GoToPreviewPage(PreviewCurrentPage + 1), () => HasPreviewNextPage);
            PreviewLastPageCommand    = new RelayCommand(() => GoToPreviewPage(PreviewTotalPages), () => HasPreviewNextPage);
            CallLeadCommand           = new RelayCommand<LeadModel>(ExecuteCallLead);
            OpenLeadProfileCommand    = new RelayCommand<LeadModel>(async l => await ExecuteOpenLeadProfileAsync(l));
            CloseLeadProfileCommand   = new RelayCommand(() => IsLeadProfileModalOpen = false);
            ToggleProfileNotesCommand = new RelayCommand(() => IsProfileNotesExpanded = !IsProfileNotesExpanded);
            UpdateLeadProfileCommand  = new RelayCommand(async () => await ExecuteUpdateLeadProfileAsync(), () => HasProfileChanges && !IsSavingProfile);
            CancelDeleteLeadWarningCommand = new RelayCommand(ExecuteCancelDeleteLeadWarning);
            ConfirmDeleteLeadWarningCommand = new RelayCommand(async () => await ExecuteConfirmDeleteLeadWarningAsync(), () => !IsDeletingLead);
            CallProfileLeadCommand    = new RelayCommand(async () => await ExecuteCallProfileLeadAsync());
            PreviousProfileLeadCommand = new RelayCommand(async () => await ExecuteNavigateProfileLeadAsync(-1), () => HasPreviousProfileLead);
            NextProfileLeadCommand     = new RelayCommand(async () => await ExecuteNavigateProfileLeadAsync(1), () => HasNextProfileLead);
            ExportFileCommand         = new RelayCommand<ClientFileModel>(async f => await ExecuteExportFileAsync(f));
            CancelLoadingModalCommand = new RelayCommand(ExecuteCancelLoadingModal);
            DismissBannerCommand      = new RelayCommand(() => IsBannerVisible = false);

            // Script Commands (View-only for agents)
            ViewScriptCommand         = new RelayCommand<ClientModel>(async c => await ExecuteViewScriptAsync(c));
            CloseScriptPreviewCommand = new RelayCommand(() => IsScriptPreviewOpen = false);
            CopyScriptTextCommand     = new RelayCommand(ExecuteCopyScriptText);
            OpenScriptExternalCommand = new RelayCommand(ExecuteOpenScriptExternal);

            // Pre-warm Zoom Workplace in background
            _ = Task.Run(() => ZoomPhoneService.EnsureZoomRunning());
        }

        // ----------------------------------------------------------------
        // Properties
        // ----------------------------------------------------------------
        public string AgentName
        {
            get => _agentName;
            set => SetProperty(ref _agentName, value);
        }

        public string CurrentUserView
        {
            get => _currentUserView;
            set => SetProperty(ref _currentUserView, value);
        }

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

        public ObservableCollection<ClientModel> AssignedClients
        {
            get => _assignedClients;
            set
            {
                if (SetProperty(ref _assignedClients, value))
                {
                    OnPropertyChanged(nameof(HasNoAssignedClients));
                    OnPropertyChanged(nameof(TotalAssignedLeadsCount));
                }
            }
        }

        public bool HasNoAssignedClients => _assignedClients.Count == 0;

        public int TotalAssignedLeadsCount => _assignedClients.Sum(c => c.TotalLeads);

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public string StatusBannerMessage
        {
            get => _statusBannerMessage;
            set => SetProperty(ref _statusBannerMessage, value);
        }

        public bool IsBannerVisible
        {
            get => _isBannerVisible;
            set => SetProperty(ref _isBannerVisible, value);
        }

        public bool IsBannerError
        {
            get => _isBannerError;
            set => SetProperty(ref _isBannerError, value);
        }

        // Preview properties
        public bool IsPreviewOpen
        {
            get => _isPreviewOpen;
            set => SetProperty(ref _isPreviewOpen, value);
        }

        public string PreviewTitle
        {
            get => _previewTitle;
            set => SetProperty(ref _previewTitle, value);
        }

        public string PreviewSubtitle
        {
            get => _previewSubtitle;
            set => SetProperty(ref _previewSubtitle, value);
        }

        public string PreviewSearchText
        {
            get => _previewSearchText;
            set
            {
                if (SetProperty(ref _previewSearchText, value))
                {
                    OnPropertyChanged(nameof(HasActivePreviewFilters));
                    CommandManager.InvalidateRequerySuggested();
                    if (_activePreviewClient != null && _activePreviewFile == null)
                    {
                        PreviewCurrentPage = 1;
                        _ = TriggerPreviewQueryAsync(debounced: true, debounceMs: 300);
                    }
                    else
                    {
                        ApplyPreviewSearch();
                    }
                }
            }
        }

        public List<int> PreviewPageSizeOptions { get; } = new() { 100, 200, 500 };

        public int PreviewPageSize
        {
            get => _previewPageSize;
            set
            {
                if (value > 0 && SetProperty(ref _previewPageSize, value))
                {
                    PreviewCurrentPage = 1;
                    if (_activePreviewClient != null && _activePreviewFile == null)
                    {
                        _ = FetchClientLeadsPageAsync();
                    }
                }
            }
        }

        public int PreviewCurrentPage
        {
            get => _previewCurrentPage;
            set => SetProperty(ref _previewCurrentPage, value);
        }

        public int PreviewTotalCount
        {
            get => _previewTotalCount;
            set => SetProperty(ref _previewTotalCount, value);
        }

        public int PreviewFilteredCount
        {
            get => _previewFilteredCount;
            set => SetProperty(ref _previewFilteredCount, value);
        }

        public int PreviewTotalPages => PreviewFilteredCount == 0 ? 1 : (int)Math.Ceiling((double)PreviewFilteredCount / PreviewPageSize);
        public bool HasPreviewPreviousPage => PreviewCurrentPage > 1;
        public bool HasPreviewNextPage => PreviewCurrentPage < PreviewTotalPages;
        public string PreviewPageNumberText => $"Page {PreviewCurrentPage:N0} of {PreviewTotalPages:N0}";
        public bool IsPreviewClientPaged => _activePreviewClient != null && _activePreviewFile == null;

        public string PreviewPaginationSummary
        {
            get
            {
                if (IsLoadingPreview) return "Loading leads...";
                if (PreviewFilteredCount == 0) return "No leads found";
                int start = (PreviewCurrentPage - 1) * PreviewPageSize + 1;
                int end = Math.Min(PreviewCurrentPage * PreviewPageSize, PreviewFilteredCount);
                if (HasActivePreviewFilters)
                {
                    return $"Showing {start:N0}–{end:N0} of {PreviewFilteredCount:N0} leads (filtered from {PreviewTotalCount:N0} total)";
                }
                return $"Showing {start:N0}–{end:N0} of {PreviewTotalCount:N0} leads";
            }
        }

        public RangeObservableCollection<FilterItem> PreviewDispositionItems { get; } = new();
        public RangeObservableCollection<FilterItem> PreviewStateItems { get; } = new();
        public RangeObservableCollection<FilterItem> PreviewAgentItems { get; } = new();

        public bool HasActivePreviewFilters =>
            !string.IsNullOrWhiteSpace(PreviewSearchText) ||
            PreviewDispositionItems.Any(i => i.IsSelected) ||
            PreviewStateItems.Any(i => i.IsSelected) ||
            PreviewAgentItems.Any(i => i.IsSelected);

        public ICommand ClearPreviewFiltersCommand { get; }

        private static List<string> GetSelectedFilterNames(IEnumerable<FilterItem> items) =>
            items.Where(i => i.IsSelected && !string.IsNullOrWhiteSpace(i.Name))
                 .Select(i => i.Name)
                 .ToList();

        private void OnPreviewFilterItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_suppressPreviewFilterChanges || e.PropertyName != nameof(FilterItem.IsSelected))
                return;

            OnPropertyChanged(nameof(HasActivePreviewFilters));
            CommandManager.InvalidateRequerySuggested();

            if (_activePreviewClient != null && _activePreviewFile == null)
            {
                PreviewCurrentPage = 1;
                _ = TriggerPreviewQueryAsync(debounced: true, debounceMs: 150);
            }
            else
            {
                ApplyPreviewSearch();
            }
        }

        private void PopulateFilterItems(RangeObservableCollection<FilterItem> target, IEnumerable<string> values)
        {
            var previouslySelected = new HashSet<string>(
                target.Where(i => i.IsSelected).Select(i => i.Name),
                StringComparer.OrdinalIgnoreCase);

            foreach (var old in target)
                old.PropertyChanged -= OnPreviewFilterItemPropertyChanged;

            var newItems = values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(v =>
                {
                    var item = new FilterItem
                    {
                        Name = v,
                        IsSelected = previouslySelected.Contains(v)
                    };
                    item.PropertyChanged += OnPreviewFilterItemPropertyChanged;
                    return item;
                })
                .ToList();

            _suppressPreviewFilterChanges = true;
            try
            {
                target.ReplaceAll(newItems);
            }
            finally
            {
                _suppressPreviewFilterChanges = false;
            }
        }

        private void ResetPreviewFilterSelections(bool clearItems)
        {
            _suppressPreviewFilterChanges = true;
            try
            {
                if (clearItems)
                {
                    foreach (var item in PreviewDispositionItems) item.PropertyChanged -= OnPreviewFilterItemPropertyChanged;
                    foreach (var item in PreviewStateItems) item.PropertyChanged -= OnPreviewFilterItemPropertyChanged;
                    foreach (var item in PreviewAgentItems) item.PropertyChanged -= OnPreviewFilterItemPropertyChanged;
                    PreviewDispositionItems.ReplaceAll(Array.Empty<FilterItem>());
                    PreviewStateItems.ReplaceAll(Array.Empty<FilterItem>());
                    PreviewAgentItems.ReplaceAll(Array.Empty<FilterItem>());
                }
                else
                {
                    foreach (var item in PreviewDispositionItems) item.IsSelected = false;
                    foreach (var item in PreviewStateItems) item.IsSelected = false;
                    foreach (var item in PreviewAgentItems) item.IsSelected = false;
                }
            }
            finally
            {
                _suppressPreviewFilterChanges = false;
            }
            OnPropertyChanged(nameof(HasActivePreviewFilters));
            CommandManager.InvalidateRequerySuggested();
        }

        private void ExecuteClearPreviewFilters()
        {
            ResetPreviewFilterSelections(clearItems: false);
            _previewSearchText = string.Empty;
            OnPropertyChanged(nameof(PreviewSearchText));
            OnPropertyChanged(nameof(HasActivePreviewFilters));
            CommandManager.InvalidateRequerySuggested();

            if (_activePreviewClient != null && _activePreviewFile == null)
            {
                PreviewCurrentPage = 1;
                _ = TriggerPreviewQueryAsync(debounced: false);
            }
            else
            {
                ApplyPreviewSearch();
            }
        }

        private void GoToPreviewPage(int page)
        {
            int maxPages = PreviewTotalPages;
            if (page < 1) page = 1;
            if (page > maxPages) page = maxPages;
            if (PreviewCurrentPage == page) return;

            PreviewCurrentPage = page;
            _ = FetchClientLeadsPageAsync();
        }

        private void NotifyPreviewPaginationProperties()
        {
            OnPropertyChanged(nameof(PreviewCurrentPage));
            OnPropertyChanged(nameof(PreviewTotalPages));
            OnPropertyChanged(nameof(HasPreviewPreviousPage));
            OnPropertyChanged(nameof(HasPreviewNextPage));
            OnPropertyChanged(nameof(PreviewPageNumberText));
            OnPropertyChanged(nameof(PreviewPaginationSummary));
            OnPropertyChanged(nameof(PreviewFilteredCount));
            OnPropertyChanged(nameof(PreviewTotalCount));
            OnPropertyChanged(nameof(IsPreviewClientPaged));
        }

        public bool IsLoadingPreview
        {
            get => _isLoadingPreview;
            set => SetProperty(ref _isLoadingPreview, value);
        }

        public ObservableCollection<LeadModel> FilteredPreviewLeads
        {
            get => _filteredPreviewLeads;
            set => SetProperty(ref _filteredPreviewLeads, value);
        }

        // Loading modal properties
        public bool IsLoadingModalOpen
        {
            get => _isLoadingModalOpen;
            set => SetProperty(ref _isLoadingModalOpen, value);
        }

        public string LoadingModalTitle
        {
            get => _loadingModalTitle;
            set => SetProperty(ref _loadingModalTitle, value);
        }

        public string LoadingModalMessage
        {
            get => _loadingModalMessage;
            set => SetProperty(ref _loadingModalMessage, value);
        }

        public string LoadingModalDetail
        {
            get => _loadingModalDetail;
            set => SetProperty(ref _loadingModalDetail, value);
        }

        // Script Preview Properties
        public bool IsScriptPreviewOpen
        {
            get => _isScriptPreviewOpen;
            set => SetProperty(ref _isScriptPreviewOpen, value);
        }

        public ClientModel? SelectedScriptClient
        {
            get => _selectedScriptClient;
            set => SetProperty(ref _selectedScriptClient, value);
        }

        public string SelectedScriptTitle
        {
            get => _selectedScriptTitle;
            set => SetProperty(ref _selectedScriptTitle, value);
        }

        public string SelectedScriptName
        {
            get => _selectedScriptName;
            set => SetProperty(ref _selectedScriptName, value);
        }

        public string SelectedScriptSize
        {
            get => _selectedScriptSize;
            set => SetProperty(ref _selectedScriptSize, value);
        }

        public string SelectedScriptType
        {
            get => _selectedScriptType;
            set => SetProperty(ref _selectedScriptType, value);
        }

        public string SelectedScriptContent
        {
            get => _selectedScriptContent;
            set => SetProperty(ref _selectedScriptContent, value);
        }

        public bool IsScriptTextMode
        {
            get => _isScriptTextMode;
            set => SetProperty(ref _isScriptTextMode, value);
        }

        // ----------------------------------------------------------------
        // Commands
        // ----------------------------------------------------------------
        public ICommand NavigateUserCommand { get; }
        public ICommand ToggleSidebarCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand ToggleExpandCommand { get; }
        public ICommand PreviewFileCommand { get; }
        public ICommand ViewClientLeadsCommand { get; }
        public ICommand ClosePreviewCommand { get; }
        public ICommand CallLeadCommand { get; }
        public ICommand OpenLeadProfileCommand { get; }
        public ICommand CloseLeadProfileCommand { get; }
        public ICommand UpdateLeadProfileCommand { get; }
        public ICommand CancelDeleteLeadWarningCommand { get; }
        public ICommand ConfirmDeleteLeadWarningCommand { get; }

        private static readonly HashSet<string> AutoDeleteDispositions = new(StringComparer.OrdinalIgnoreCase)
        {
            "DNC",
            "Fax Tone",
            "Invalid Number",
            "Not in Service",
            "Disconnected Number"
        };

        private readonly Dictionary<int, string> _lastSyncedDispositions = new();
        private LeadModel? _pendingDeleteLead;
        private string _pendingDeleteReason = string.Empty;
        private bool _pendingDeleteFromProfileModal;
        private bool _isDeleteLeadWarningOpen;
        private bool _isDeletingLead;
        private string _deleteLeadWarningTitle = "Delete Lead Permanently";
        private string _deleteLeadWarningMessage = string.Empty;
        private string _deleteLeadErrorMessage = string.Empty;

        public bool IsDeleteLeadWarningOpen
        {
            get => _isDeleteLeadWarningOpen;
            set => SetProperty(ref _isDeleteLeadWarningOpen, value);
        }

        public bool IsDeletingLead
        {
            get => _isDeletingLead;
            set
            {
                if (SetProperty(ref _isDeletingLead, value))
                    CommandManager.InvalidateRequerySuggested();
            }
        }

        public string DeleteLeadWarningTitle
        {
            get => _deleteLeadWarningTitle;
            set => SetProperty(ref _deleteLeadWarningTitle, value);
        }

        public string DeleteLeadWarningMessage
        {
            get => _deleteLeadWarningMessage;
            set => SetProperty(ref _deleteLeadWarningMessage, value);
        }

        public string DeleteLeadErrorMessage
        {
            get => _deleteLeadErrorMessage;
            set
            {
                if (SetProperty(ref _deleteLeadErrorMessage, value))
                    OnPropertyChanged(nameof(HasDeleteLeadError));
            }
        }

        public bool HasDeleteLeadError => !string.IsNullOrEmpty(DeleteLeadErrorMessage);
        public ICommand CallProfileLeadCommand { get; }
        public ICommand PreviousProfileLeadCommand { get; }
        public ICommand NextProfileLeadCommand { get; }
        public ICommand ExportFileCommand { get; }
        public ICommand CancelLoadingModalCommand { get; }
        public ICommand PreviewFirstPageCommand { get; }
        public ICommand PreviewPreviousPageCommand { get; }
        public ICommand PreviewNextPageCommand { get; }
        public ICommand PreviewLastPageCommand { get; }
        public ICommand DismissBannerCommand { get; }
        public ICommand ViewScriptCommand { get; }
        public ICommand CloseScriptPreviewCommand { get; }
        public ICommand CopyScriptTextCommand { get; }
        public ICommand OpenScriptExternalCommand { get; }

        // ----------------------------------------------------------------
        // Data Loading
        // ----------------------------------------------------------------
        public async Task LoadAssignedClientsAsync()
        {
            IsLoading = true;
            IsBannerVisible = false;

            try
            {
                var currentUser = ApiService.Instance.CurrentUser;
                var currentUserId = currentUser?.Id ?? 0;

                var (ok, msg, allClients) = await ApiService.Instance.GetClientsAsync(currentUserId > 0 ? currentUserId : null);
                if (ok && allClients != null)
                {
                    // Filter exclusively to clients assigned to this agent
                    var assigned = allClients
                        .Where(c => c.AssignedAgents != null && c.AssignedAgents.Any(a => a.Id == currentUserId))
                        .ToList();

                    // If expanded state previously existed, preserve it
                    var prevExpandedIds = new HashSet<int>(_assignedClients.Where(c => c.IsExpanded).Select(c => c.Id));
                    foreach (var c in assigned)
                    {
                        c.UpdateAssignedAgentNames();
                        if (prevExpandedIds.Contains(c.Id) || assigned.Count == 1)
                        {
                            c.IsExpanded = true;
                        }
                    }

                    AssignedClients = new ObservableCollection<ClientModel>(assigned);
                }
                else
                {
                    ShowBanner($"Failed to load assigned clients: {msg}", isError: true);
                }
            }
            catch (Exception ex)
            {
                ShowBanner($"Error loading assigned clients: {ex.Message}", isError: true);
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void ExecuteToggleExpand(ClientModel? client)
        {
            if (client == null) return;
            client.IsExpanded = !client.IsExpanded;
        }

        // ----------------------------------------------------------------
        // Preview File Leads
        // ----------------------------------------------------------------
        private async Task ExecutePreviewFileAsync(ClientFileModel? file)
        {
            if (file == null) return;

            IsLoadingPreview = true;
            IsPreviewOpen    = true;
            _activePreviewClientName = file.ClientName ?? string.Empty;
            _activePreviewClient = AssignedClients.FirstOrDefault(c => c.Id == file.ClientId);
            _activePreviewFile = file;
            PreviewTitle     = file.FileName;
            PreviewSubtitle  = $"{file.ClientName}  ·  {file.TotalLeads:N0} leads  ·  {file.FileSize}  ·  {file.FormattedDate}";
            PreviewSearchText = string.Empty;
            _allPreviewLeads.Clear();
            FilteredPreviewLeads = new ObservableCollection<LeadModel>();

            // Ensure Zoom is running in background while leads are being viewed
            _ = Task.Run(() => ZoomPhoneService.EnsureZoomRunning());

            try
            {
                var (ok, msg, data) = await ApiService.Instance.GetClientFileLeadsAsync(file.Id);
                if (ok && data?.Leads != null)
                {
                    _allPreviewLeads = data.Leads;

                    var targetClientId = file.ClientId > 0 ? file.ClientId : (data.ClientId > 0 ? data.ClientId : 0);
                    var client = AssignedClients.FirstOrDefault(c => c.Id == targetClientId)
                                 ?? AssignedClients.FirstOrDefault(c => c.FullName.Equals(file.ClientName, StringComparison.OrdinalIgnoreCase))
                                 ?? AssignedClients.FirstOrDefault();

                    // Ensure the client's assigned agents list is populated
                    client?.UpdateAssignedAgentNames();

                    // Build full list of agent options for this client
                    var agentNames = new ObservableCollection<string> { "" }; // empty option for unassigned

                    // 1. All agents assigned to this client
                    if (client?.AssignedAgents != null && client.AssignedAgents.Count > 0)
                    {
                        foreach (var a in client.AssignedAgents)
                        {
                            var name = !string.IsNullOrWhiteSpace(a.FullName) ? a.FullName.Trim() : a.Username.Trim();
                            if (!string.IsNullOrWhiteSpace(name) && !agentNames.Contains(name))
                            {
                                agentNames.Add(name);
                            }
                        }
                    }

                    if (client?.AssignedAgentNames != null)
                    {
                        foreach (var name in client.AssignedAgentNames)
                        {
                            if (!string.IsNullOrWhiteSpace(name) && !agentNames.Contains(name.Trim()))
                            {
                                agentNames.Add(name.Trim());
                            }
                        }
                    }

                    // 2. Ensure current agent is available to assign to themselves
                    if (!string.IsNullOrWhiteSpace(AgentName) && !agentNames.Contains(AgentName.Trim()))
                    {
                        agentNames.Add(AgentName.Trim());
                    }
                    var currentFullName = ApiService.Instance.CurrentUser?.FullName?.Trim();
                    if (!string.IsNullOrWhiteSpace(currentFullName) && !agentNames.Contains(currentFullName))
                    {
                        agentNames.Add(currentFullName);
                    }
                    var currentUsername = ApiService.Instance.CurrentUser?.Username?.Trim();
                    if (!string.IsNullOrWhiteSpace(currentUsername) && !agentNames.Contains(currentUsername))
                    {
                        agentNames.Add(currentUsername);
                    }

                    // 3. Preserve any agent names already assigned to leads in this file
                    foreach (var lead in _allPreviewLeads)
                    {
                        if (!string.IsNullOrWhiteSpace(lead.AssignedAgent) && !agentNames.Contains(lead.AssignedAgent.Trim()))
                        {
                            agentNames.Add(lead.AssignedAgent.Trim());
                        }
                    }

                    if (client != null)
                    {
                        client.AssignedAgentNames = agentNames;
                    }

                    _lastSyncedDispositions.Clear();
                    foreach (var lead in _allPreviewLeads)
                    {
                        _lastSyncedDispositions[lead.Id] = lead.CallDisposition ?? string.Empty;
                        lead.AvailableAgentOptions = agentNames;
                        lead.OnFieldChanged = (l, field) => SyncLeadField(l, field);
                    }
                    ProfileAgentOptions = agentNames;

                    PreviewSubtitle  = $"{file.ClientName}  ·  {_allPreviewLeads.Count:N0} leads  ·  {file.FileSize}  ·  {file.FormattedDate}";
                    PopulatePreviewFiltersFromLeads(_allPreviewLeads);
                    ApplyPreviewSearch();
                }
                else
                {
                    ShowBanner($"Could not load preview: {msg}", isError: true);
                    IsPreviewOpen = false;
                }
            }
            catch (Exception ex)
            {
                ShowBanner($"Preview error: {ex.Message}", isError: true);
                IsPreviewOpen = false;
            }
            finally
            {
                IsLoadingPreview = false;
            }
        }

        private async Task ExecuteViewClientLeadsAsync(ClientModel? client)
        {
            if (client == null) return;

            _activePreviewClient = client;
            _activePreviewFile = null;
            _activePreviewClientName = client.FullName ?? string.Empty;
            PreviewTitle     = $"{client.FullName}'s Assigned Leads";
            PreviewSubtitle  = $"{client.FullName}  ·  {client.TotalLeads:N0} assigned leads";
            _previewSearchText = string.Empty;
            OnPropertyChanged(nameof(PreviewSearchText));
            _previewFacetsLoadedForClientId = null;
            ResetPreviewFilterSelections(clearItems: true);
            PreviewCurrentPage = 1;
            PreviewTotalCount = client.TotalLeads;
            PreviewFilteredCount = client.TotalLeads;
            _allPreviewLeads.Clear();
            FilteredPreviewLeads = new ObservableCollection<LeadModel>();
            IsPreviewOpen    = true;
            NotifyPreviewPaginationProperties();

            _ = Task.Run(() => ZoomPhoneService.EnsureZoomRunning());

            await FetchClientLeadsPageAsync();
        }

        private async Task TriggerPreviewQueryAsync(bool debounced, int debounceMs = 300)
        {
            _previewQueryCts?.Cancel();
            _previewQueryCts?.Dispose();
            _previewQueryCts = new CancellationTokenSource();
            var token = _previewQueryCts.Token;

            if (debounced)
            {
                try
                {
                    await Task.Delay(debounceMs, token);
                }
                catch (TaskCanceledException)
                {
                    return;
                }
            }

            if (token.IsCancellationRequested) return;

            await FetchClientLeadsPageAsync(token);
        }

        public async Task FetchClientLeadsPageAsync(CancellationToken token = default, bool silent = false)
        {
            var client = _activePreviewClient;
            if (client == null) return;

            if (!silent)
                IsLoadingPreview = true;

            try
            {
                int offset = (PreviewCurrentPage - 1) * PreviewPageSize;
                var selectedDispositions = GetSelectedFilterNames(PreviewDispositionItems);
                var selectedStates = GetSelectedFilterNames(PreviewStateItems);
                var selectedAgents = GetSelectedFilterNames(PreviewAgentItems);
                bool needFacets = _previewFacetsLoadedForClientId != client.Id;

                var (ok, msg, data) = await ApiService.Instance.GetClientLeadsPagedAsync(
                    client.Id,
                    PreviewPageSize,
                    offset,
                    PreviewSearchText,
                    token,
                    selectedDispositions,
                    selectedStates,
                    selectedAgents,
                    includeFacets: needFacets);

                if (token.IsCancellationRequested) return;

                if (ok && data != null)
                {
                    var leads = data.Leads ?? new List<LeadModel>();
                    _allPreviewLeads = leads;
                    PreviewTotalCount = data.Total;
                    bool hasAnyFilter = HasActivePreviewFilters;
                    PreviewFilteredCount = hasAnyFilter
                        ? data.FilteredTotal
                        : (data.FilteredTotal > 0 ? data.FilteredTotal : data.Total);

                    client.UpdateAssignedAgentNames();

                    var agentNames = new ObservableCollection<string> { "" };

                    if (client.AssignedAgents != null && client.AssignedAgents.Count > 0)
                    {
                        foreach (var a in client.AssignedAgents)
                        {
                            var name = !string.IsNullOrWhiteSpace(a.FullName) ? a.FullName.Trim() : a.Username.Trim();
                            if (!string.IsNullOrWhiteSpace(name) && !agentNames.Contains(name))
                            {
                                agentNames.Add(name);
                            }
                        }
                    }

                    if (client.AssignedAgentNames != null)
                    {
                        foreach (var name in client.AssignedAgentNames)
                        {
                            if (!string.IsNullOrWhiteSpace(name) && !agentNames.Contains(name.Trim()))
                            {
                                agentNames.Add(name.Trim());
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(AgentName) && !agentNames.Contains(AgentName.Trim()))
                    {
                        agentNames.Add(AgentName.Trim());
                    }

                    foreach (var lead in _allPreviewLeads)
                    {
                        if (!string.IsNullOrWhiteSpace(lead.AssignedAgent) && !agentNames.Contains(lead.AssignedAgent.Trim()))
                        {
                            agentNames.Add(lead.AssignedAgent.Trim());
                        }
                    }

                    client.AssignedAgentNames = agentNames;

                    _lastSyncedDispositions.Clear();
                    foreach (var lead in _allPreviewLeads)
                    {
                        _lastSyncedDispositions[lead.Id] = lead.CallDisposition ?? string.Empty;
                        lead.AvailableAgentOptions = agentNames;
                        lead.OnFieldChanged = (l, field) => SyncLeadField(l, field);
                    }
                    ProfileAgentOptions = agentNames;

                    if (data.Facets != null)
                    {
                        _previewFacetsLoadedForClientId = client.Id;

                        var dispOptions = new List<string> { "(No Disposition)" };
                        dispOptions.AddRange(CallDispositionHelper.Dispositions.Select(d => d.Name));
                        dispOptions.AddRange(data.Facets.Dispositions ?? new List<string>());
                        PopulateFilterItems(PreviewDispositionItems, dispOptions);

                        var stateOptions = new List<string> { "(No State)" };
                        stateOptions.AddRange((data.Facets.States ?? new List<string>()).OrderBy(s => s));
                        PopulateFilterItems(PreviewStateItems, stateOptions);

                        var agentFilterOptions = new List<string> { "Unassigned" };
                        agentFilterOptions.AddRange(agentNames.Where(a => !string.IsNullOrWhiteSpace(a)));
                        agentFilterOptions.AddRange((data.Facets.Agents ?? new List<string>()).OrderBy(a => a));
                        PopulateFilterItems(PreviewAgentItems, agentFilterOptions);
                    }

                    PreviewSubtitle = $"{client.FullName}  ·  {PreviewTotalCount:N0} leads assigned from Masterlist";
                    FilteredPreviewLeads = new ObservableCollection<LeadModel>(_allPreviewLeads);
                }
                else if (!silent && !token.IsCancellationRequested)
                {
                    ShowBanner($"Could not load preview: {msg}", isError: true);
                    IsPreviewOpen = false;
                }
            }
            catch (OperationCanceledException)
            {
                // Ignore cancelled search/pagination requests
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    ShowBanner($"Preview error: {ex.Message}", isError: true);
                    IsPreviewOpen = false;
                }
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    if (!silent)
                        IsLoadingPreview = false;
                    NotifyPreviewPaginationProperties();
                }
            }
        }

        private void PopulatePreviewFiltersFromLeads(IEnumerable<LeadModel> leads)
        {
            var list = leads.ToList();
            var dispOptions = new List<string> { "(No Disposition)" };
            dispOptions.AddRange(CallDispositionHelper.Dispositions.Select(d => d.Name));
            dispOptions.AddRange(list.Select(l => l.CallDisposition).Where(d => !string.IsNullOrWhiteSpace(d)));
            PopulateFilterItems(PreviewDispositionItems, dispOptions);

            var stateOptions = new List<string> { "(No State)" };
            stateOptions.AddRange(list.Select(l => l.State).Where(s => !string.IsNullOrWhiteSpace(s)).OrderBy(s => s));
            PopulateFilterItems(PreviewStateItems, stateOptions);

            var agentOptions = new List<string> { "Unassigned" };
            agentOptions.AddRange(list.Select(l => l.AssignedAgent).Where(a => !string.IsNullOrWhiteSpace(a)).OrderBy(a => a));
            PopulateFilterItems(PreviewAgentItems, agentOptions);
        }

        private void ApplyPreviewSearch()
        {
            var q = PreviewSearchText?.Trim() ?? string.Empty;
            var selDisp = GetSelectedFilterNames(PreviewDispositionItems);
            var selState = GetSelectedFilterNames(PreviewStateItems);
            var selAgent = GetSelectedFilterNames(PreviewAgentItems);

            if (string.IsNullOrEmpty(q) && selDisp.Count == 0 && selState.Count == 0 && selAgent.Count == 0)
            {
                FilteredPreviewLeads = new ObservableCollection<LeadModel>(_allPreviewLeads);
                return;
            }

            var filtered = _allPreviewLeads.Where(l =>
            {
                if (!string.IsNullOrEmpty(q))
                {
                    bool matchesSearch =
                        (l.BusinessName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.ContactName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.Email?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.AssignedAgent?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.CallDisposition?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.Notes?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.City?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.State?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.CellNumber?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                        (l.Status?.Contains(q, StringComparison.OrdinalIgnoreCase) == true);
                    if (!matchesSearch) return false;
                }

                if (selDisp.Count > 0)
                {
                    var d = l.CallDisposition?.Trim() ?? string.Empty;
                    bool match = selDisp.Any(sd =>
                        (sd.Equals("(No Disposition)", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(d)) ||
                        d.Equals(sd, StringComparison.OrdinalIgnoreCase));
                    if (!match) return false;
                }

                if (selState.Count > 0)
                {
                    var s = l.State?.Trim() ?? string.Empty;
                    bool match = selState.Any(ss =>
                        (ss.Equals("(No State)", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(s)) ||
                        s.Equals(ss, StringComparison.OrdinalIgnoreCase));
                    if (!match) return false;
                }

                if (selAgent.Count > 0)
                {
                    var a = l.AssignedAgent?.Trim() ?? string.Empty;
                    bool match = selAgent.Any(sa =>
                        (sa.Equals("Unassigned", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(a)) ||
                        a.Equals(sa, StringComparison.OrdinalIgnoreCase));
                    if (!match) return false;
                }

                return true;
            });

            FilteredPreviewLeads = new ObservableCollection<LeadModel>(filtered);
        }

        private void ExecuteClosePreview()
        {
            _previewQueryCts?.Cancel();
            IsPreviewOpen = false;
            _activePreviewFile = null;
            _activePreviewClient = null;
            _previewFacetsLoadedForClientId = null;
            ResetPreviewFilterSelections(clearItems: true);
            _previewSearchText = string.Empty;
            OnPropertyChanged(nameof(PreviewSearchText));
            PreviewCurrentPage = 1;
            PreviewTotalCount = 0;
            PreviewFilteredCount = 0;
            _allPreviewLeads.Clear();
            FilteredPreviewLeads = new ObservableCollection<LeadModel>();
            NotifyPreviewPaginationProperties();
        }

        /// <summary>
        /// Silently refreshes the currently open file or client lead preview when
        /// real-time sync detects changes from another user, preserving search filters.
        /// </summary>
        public async Task RefreshActivePreviewSilentlyAsync()
        {
            if (!IsPreviewOpen || IsLoadingPreview || IsLeadProfileModalOpen)
            {
                return;
            }

            try
            {
                List<LeadModel>? leads = null;
                ClientModel? client = null;

                if (_activePreviewFile != null)
                {
                    var (ok, _, data) = await ApiService.Instance.GetClientFileLeadsAsync(_activePreviewFile.Id);
                    if (ok && data?.Leads != null)
                    {
                        leads = data.Leads;
                        var targetClientId = _activePreviewFile.ClientId > 0 ? _activePreviewFile.ClientId : data.ClientId;
                        client = AssignedClients.FirstOrDefault(c => c.Id == targetClientId) ?? _activePreviewClient;
                    }
                }
                else if (_activePreviewClient != null)
                {
                    await FetchClientLeadsPageAsync(silent: true);
                    return;
                }

                if (leads == null || !IsPreviewOpen || IsLeadProfileModalOpen)
                {
                    return;
                }

                _allPreviewLeads = leads;
                var agentOptions = ProfileAgentOptions.Count > 0
                    ? new ObservableCollection<string>(ProfileAgentOptions)
                    : new ObservableCollection<string> { "" };

                if (client?.AssignedAgentNames != null)
                {
                    foreach (var name in client.AssignedAgentNames)
                    {
                        if (!string.IsNullOrWhiteSpace(name) && !agentOptions.Contains(name.Trim()))
                        {
                            agentOptions.Add(name.Trim());
                        }
                    }
                }

                _lastSyncedDispositions.Clear();
                foreach (var lead in _allPreviewLeads)
                {
                    _lastSyncedDispositions[lead.Id] = lead.CallDisposition ?? string.Empty;
                    lead.AvailableAgentOptions = agentOptions;
                    lead.OnFieldChanged = (l, field) => SyncLeadField(l, field);
                }

                ApplyPreviewSearch();
            }
            catch
            {
                // Ignore transient network errors during silent background refresh
            }
        }

        // ----------------------------------------------------------------
        // Zoom Phone Click-to-Dial & Auto-Incrementing Call Count
        // ----------------------------------------------------------------
        private string? ApplyCallMetadata(LeadModel lead)
        {
            lead.CallCount++;
            lead.CallDate = Helpers.EasternTimeHelper.Now.ToString("MM/dd/yy", System.Globalization.CultureInfo.InvariantCulture);
            SyncLeadField(lead, "call_count");
            SyncLeadField(lead, "call_date");

            var currentUser = ApiService.Instance.CurrentUser;
            if (currentUser == null) return null;

            var callerName = !string.IsNullOrWhiteSpace(currentUser.FullName)
                ? currentUser.FullName.Trim()
                : currentUser.Username.Trim();

            if (!string.IsNullOrWhiteSpace(callerName))
            {
                lead.AssignedAgent = callerName;
                SyncLeadField(lead, "assigned_agent");
            }

            return callerName;
        }

        private void ExecuteCallLead(LeadModel? lead)
        {
            if (lead == null) return;

            if (string.IsNullOrWhiteSpace(lead.CellNumber))
            {
                ShowBanner("Please provide a phone number before calling.", isError: true);
                return;
            }

            var (success, error) = ZoomPhoneService.Dial(lead.CellNumber);
            if (!success)
            {
                ShowBanner(error ?? "Could not initiate call via Zoom.", isError: true);
                return;
            }

            var callerName = ApplyCallMetadata(lead);
            ShowBanner($"✓ Calling {lead.CellNumber} via Zoom Phone. Call count updated to {lead.CallCount}.", isError: false);
            _ = OpenScriptForActiveClientAsync(lead);

            var currentUser = ApiService.Instance.CurrentUser;
            if (currentUser != null && !string.Equals(currentUser.Role, "admin", StringComparison.OrdinalIgnoreCase))
            {
                var clientName = !string.IsNullOrWhiteSpace(_activePreviewClientName)
                    ? _activePreviewClientName
                    : lead.PrimaryClientName;

                _ = Task.Run(async () =>
                {
                    var (ok, _, entry) = await ApiService.Instance.LogLeadCallHistoryAsync(
                        lead.Id,
                        currentUser.Id,
                        callerName ?? string.Empty,
                        lead.CallDisposition ?? string.Empty,
                        lead.Notes ?? string.Empty,
                        lead.CallCount,
                        clientName);

                    if (ok && entry != null)
                    {
                        lead.LastCallHistoryId = entry.Id;
                    }
                });
            }
        }

        // ----------------------------------------------------------------
        // Live Database Sync on Lead Field Edit
        // ----------------------------------------------------------------
        private void SyncLeadField(LeadModel lead, string fieldName)
        {
            if (lead == null || lead.Id <= 0) return;

            if (fieldName == "call_disposition")
            {
                var disp = lead.CallDisposition?.Trim() ?? string.Empty;
                if (AutoDeleteDispositions.Contains(disp))
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() => PromptDeleteLeadForDisposition(lead, disp, fromProfileModal: false));
                    return;
                }
                _lastSyncedDispositions[lead.Id] = disp;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var payload = new Dictionary<string, object>();
                    switch (fieldName)
                    {
                        case "call_date":
                            payload["call_date"] = lead.CallDate;
                            break;
                        case "call_disposition":
                            payload["call_disposition"] = lead.CallDisposition;
                            break;
                        case "assigned_agent":
                            payload["assigned_agent"] = lead.AssignedAgent;
                            break;
                        case "notes":
                            payload["notes"] = lead.Notes;
                            break;
                        case "call_count":
                            payload["call_count"] = lead.CallCount;
                            break;
                        case "cell_number":
                            payload["cell_number"] = lead.CellNumber;
                            break;
                        case "business_name":
                            payload["business_name"] = lead.BusinessName;
                            break;
                        case "contact_name":
                            payload["contact_name"] = lead.ContactName;
                            break;
                        case "email":
                            payload["email"] = lead.Email;
                            break;
                    }

                    if (payload.Count > 0)
                    {
                        await ApiService.Instance.UpdateLeadAsync(lead.Id, payload);

                        if (fieldName == "call_disposition" || fieldName == "notes")
                        {
                            var currentUser = ApiService.Instance.CurrentUser;
                            if (currentUser != null && !string.Equals(currentUser.Role, "admin", StringComparison.OrdinalIgnoreCase))
                            {
                                await ApiService.Instance.UpdateLeadCallHistoryAsync(
                                    lead.Id,
                                    lead.LastCallHistoryId,
                                    currentUser.Id,
                                    lead.CallDisposition,
                                    lead.Notes);
                            }
                        }
                    }
                }
                catch
                {
                    // Soft fail in background
                }
            });
        }

        // ----------------------------------------------------------------
        // Export Updated Leads
        // ----------------------------------------------------------------
        private void ExecuteCancelLoadingModal()
        {
            try
            {
                _loadingCts?.Cancel();
            }
            catch { }
            IsLoadingModalOpen = false;
        }

        private async Task ExecuteExportFileAsync(ClientFileModel? file)
        {
            if (file == null) return;

            var baseName = Path.GetFileNameWithoutExtension(file.FileName);
            var isCsv = file.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

            var sfd = new SaveFileDialog
            {
                Title = $"Export Updated Leads for {file.ClientName}",
                FileName = $"{baseName}_updated{(isCsv ? ".csv" : ".xlsx")}",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx|CSV File (*.csv)|*.csv",
                FilterIndex = isCsv ? 2 : 1
            };

            if (sfd.ShowDialog() != true) return;

            var savePath = sfd.FileName;
            var isSaveCsv = savePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

            _loadingCts?.Dispose();
            _loadingCts = new CancellationTokenSource();
            var ct = _loadingCts.Token;

            LoadingModalTitle   = "Exporting Leads";
            LoadingModalMessage = $"Fetching updated leads for '{file.FileName}'...";
            LoadingModalDetail  = "Retrieving real-time dispositions, call counts, and agent notes...";
            IsLoadingModalOpen  = true;

            try
            {
                var (ok, msg, data) = await ApiService.Instance.GetClientFileLeadsAsync(file.Id, ct);
                if (!ok || data?.Leads == null)
                {
                    if (ct.IsCancellationRequested) return;
                    ShowBanner($"Export failed: {msg}", isError: true);
                    return;
                }

                var leads = data.Leads;
                LoadingModalMessage = $"Writing {leads.Count:N0} records to '{Path.GetFileName(savePath)}'...";
                LoadingModalDetail  = "Building formatted spreadsheet with updated CRM columns...";

                await Task.Run(() =>
                {
                    var headers = new[]
                    {
                        "Call Date", "Call Disposition", "Assigned Agent", "Notes", "# Of Call",
                        "Cell Number", "Business Name", "Title", "Contact Name", "Email",
                        "Address", "City", "County", "State", "Zip Code", "Fax",
                        "Annual Sales", "Number of Employees", "Website", "SIC Code",
                        "SIC Description", "NAICS Code", "NAICS Description", "Status"
                    };

                    if (isSaveCsv)
                    {
                        using var writer = new StreamWriter(savePath, false, Encoding.UTF8);
                        string EscapeCsv(string? val)
                        {
                            if (val == null) return "";
                            if (val.Contains(",") || val.Contains("\"") || val.Contains("\n") || val.Contains("\r"))
                                return $"\"{val.Replace("\"", "\"\"")}\"";
                            return val;
                        }

                        writer.WriteLine(string.Join(",", headers.Select(EscapeCsv)));
                        foreach (var lead in leads)
                        {
                            ct.ThrowIfCancellationRequested();
                            var rowVals = new[]
                            {
                                lead.CallDate, lead.CallDisposition, lead.AssignedAgent, lead.Notes, lead.CallCount.ToString(),
                                lead.CellNumber, lead.BusinessName, lead.Title, lead.ContactName, lead.Email,
                                lead.Address, lead.City, lead.County, lead.State, lead.ZipCode, lead.Fax,
                                lead.AnnualSales, lead.NumberOfEmployees, lead.Website, lead.SicCode,
                                lead.SicDescription, lead.NaicsCode, lead.NaicsDescription, lead.Status
                            };
                            writer.WriteLine(string.Join(",", rowVals.Select(EscapeCsv)));
                        }
                    }
                    else
                    {
                        using var workbook = new XLWorkbook();
                        var ws = workbook.Worksheets.Add("Updated Leads");

                        for (int col = 0; col < headers.Length; col++)
                        {
                            var cell = ws.Cell(1, col + 1);
                            cell.Value = headers[col];
                            cell.Style.Font.Bold = true;
                            cell.Style.Font.FontColor = XLColor.White;
                            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
                            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        }

                        int row = 2;
                        foreach (var lead in leads)
                        {
                            ct.ThrowIfCancellationRequested();
                            ws.Cell(row, 1).SetValue(lead.CallDate ?? string.Empty);
                            ws.Cell(row, 2).SetValue(lead.CallDisposition ?? string.Empty);
                            ws.Cell(row, 3).SetValue(lead.AssignedAgent ?? string.Empty);
                            ws.Cell(row, 4).SetValue(lead.Notes ?? string.Empty);
                            ws.Cell(row, 5).SetValue(lead.CallCount);
                            ws.Cell(row, 6).SetValue(lead.CellNumber ?? string.Empty);
                            ws.Cell(row, 7).SetValue(lead.BusinessName ?? string.Empty);
                            ws.Cell(row, 8).SetValue(lead.Title ?? string.Empty);
                            ws.Cell(row, 9).SetValue(lead.ContactName ?? string.Empty);
                            ws.Cell(row, 10).SetValue(lead.Email ?? string.Empty);
                            ws.Cell(row, 11).SetValue(lead.Address ?? string.Empty);
                            ws.Cell(row, 12).SetValue(lead.City ?? string.Empty);
                            ws.Cell(row, 13).SetValue(lead.County ?? string.Empty);
                            ws.Cell(row, 14).SetValue(lead.State ?? string.Empty);
                            ws.Cell(row, 15).SetValue(lead.ZipCode ?? string.Empty);
                            ws.Cell(row, 16).SetValue(lead.Fax ?? string.Empty);
                            ws.Cell(row, 17).SetValue(lead.AnnualSales ?? string.Empty);
                            ws.Cell(row, 18).SetValue(lead.NumberOfEmployees ?? string.Empty);
                            ws.Cell(row, 19).SetValue(lead.Website ?? string.Empty);
                            ws.Cell(row, 20).SetValue(lead.SicCode ?? string.Empty);
                            ws.Cell(row, 21).SetValue(lead.SicDescription ?? string.Empty);
                            ws.Cell(row, 22).SetValue(lead.NaicsCode ?? string.Empty);
                            ws.Cell(row, 23).SetValue(lead.NaicsDescription ?? string.Empty);
                            ws.Cell(row, 24).SetValue(lead.Status ?? string.Empty);
                            row++;
                        }

                        ws.Columns().AdjustToContents();
                        workbook.SaveAs(savePath);
                    }
                }, ct);

                _ = ApiService.Instance.LogActivityAsync(
                    "EXPORT",
                    "Exported Leads",
                    $"Exported {leads.Count:N0} client leads from file '{file.FileName}' to Excel ({Path.GetFileName(savePath)})",
                    leads.Count
                );

                ShowBanner($"✓ Exported {leads.Count:N0} updated leads to '{Path.GetFileName(savePath)}'.", isError: false);
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(savePath)) File.Delete(savePath); } catch { }
                ShowBanner("Export cancelled by user.", isError: false);
            }
            catch (Exception ex)
            {
                ShowBanner($"Export error: {ex.Message}", isError: true);
            }
            finally
            {
                IsLoadingModalOpen = false;
            }
        }

        // ----------------------------------------------------------------
        // Lead Profile Modal & Call History (Agent Side)
        // ----------------------------------------------------------------
        private bool _isLeadProfileModalOpen;
        private LeadModel? _profileLead;
        private bool _isSavingProfile;
        private bool _isLoadingProfileHistory;
        private ObservableCollection<string> _profileAgentOptions = new() { "" };
        private ObservableCollection<LeadAssignedClientInfo> _profileAssignedClients = new();
        private ObservableCollection<LeadCallHistoryEntry> _profileCallHistory = new();

        private string _origCallDate = string.Empty;
        private string _origCallDisposition = string.Empty;
        private string _origAssignedAgent = string.Empty;
        private string _origNotes = string.Empty;
        private string _origCallCount = "0";
        private string _origBusinessName = string.Empty;
        private string _origContactName = string.Empty;
        private string _origTitle = string.Empty;
        private string _origCellNumber = string.Empty;
        private string _origEmail = string.Empty;
        private string _origFax = string.Empty;
        private string _origWebsite = string.Empty;
        private string _origAddress = string.Empty;
        private string _origCity = string.Empty;
        private string _origCounty = string.Empty;
        private string _origState = string.Empty;
        private string _origZipCode = string.Empty;
        private string _origAnnualSales = string.Empty;
        private string _origNumberOfEmployees = string.Empty;
        private string _origSicCode = string.Empty;
        private string _origSicDescription = string.Empty;
        private string _origNaicsCode = string.Empty;
        private string _origNaicsDescription = string.Empty;

        private string _profileCallDate = string.Empty;
        private string _profileCallDisposition = string.Empty;
        private string _profileAssignedAgent = string.Empty;
        private string _profileNotes = string.Empty;
        private bool _isProfileNotesExpanded;
        private string _profileCallCount = "0";
        private string _profileBusinessName = string.Empty;
        private string _profileContactName = string.Empty;
        private string _profileTitle = string.Empty;
        private string _profileCellNumber = string.Empty;
        private string _profileEmail = string.Empty;
        private string _profileFax = string.Empty;
        private string _profileWebsite = string.Empty;
        private string _profileAddress = string.Empty;
        private string _profileCity = string.Empty;
        private string _profileCounty = string.Empty;
        private string _profileState = string.Empty;
        private string _profileZipCode = string.Empty;
        private string _profileAnnualSales = string.Empty;
        private string _profileNumberOfEmployees = string.Empty;
        private string _profileSicCode = string.Empty;
        private string _profileSicDescription = string.Empty;
        private string _profileNaicsCode = string.Empty;
        private string _profileNaicsDescription = string.Empty;

        public bool IsLeadProfileModalOpen { get => _isLeadProfileModalOpen; set => SetProperty(ref _isLeadProfileModalOpen, value); }
        public LeadModel? ProfileLead { get => _profileLead; set => SetProperty(ref _profileLead, value); }

        public int ProfileLeadIndex =>
            ProfileLead != null ? FilteredPreviewLeads.IndexOf(ProfileLead) : -1;

        public bool HasPreviousProfileLead => ProfileLeadIndex > 0;

        public bool HasNextProfileLead =>
            ProfileLeadIndex >= 0 && ProfileLeadIndex < FilteredPreviewLeads.Count - 1;

        public string ProfilePositionText =>
            ProfileLeadIndex >= 0
                ? $"Lead {ProfileLeadIndex + 1:N0} of {FilteredPreviewLeads.Count:N0}"
                : string.Empty;
        public bool IsSavingProfile
        {
            get => _isSavingProfile;
            set { if (SetProperty(ref _isSavingProfile, value)) CommandManager.InvalidateRequerySuggested(); }
        }
        public bool IsLoadingProfileHistory { get => _isLoadingProfileHistory; set => SetProperty(ref _isLoadingProfileHistory, value); }
        public ObservableCollection<string> ProfileAgentOptions { get => _profileAgentOptions; set => SetProperty(ref _profileAgentOptions, value); }

        public ObservableCollection<LeadAssignedClientInfo> ProfileAssignedClients
        {
            get => _profileAssignedClients;
            set { if (SetProperty(ref _profileAssignedClients, value)) OnPropertyChanged(nameof(HasProfileAssignedClients)); }
        }
        public bool HasProfileAssignedClients => ProfileAssignedClients.Count > 0;

        public ObservableCollection<LeadCallHistoryEntry> ProfileCallHistory
        {
            get => _profileCallHistory;
            set { if (SetProperty(ref _profileCallHistory, value)) OnPropertyChanged(nameof(HasProfileCallHistory)); }
        }
        public bool HasProfileCallHistory => ProfileCallHistory.Count > 0;

        private void SetProfileField(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string? propName = null)
        {
            if (SetProperty(ref field, value ?? string.Empty, propName))
            {
                OnPropertyChanged(nameof(HasProfileChanges));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public string ProfileCallDate
        {
            get => _profileCallDate;
            set
            {
                if (SetProperty(ref _profileCallDate, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(ProfileSelectedDate));
                    OnPropertyChanged(nameof(HasProfileChanges));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public DateTime? ProfileSelectedDate
        {
            get => LeadModel.ParseCallDate(ProfileCallDate);
            set
            {
                var formatted = value?.ToString("MM/dd/yy", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                if (ProfileCallDate != formatted) ProfileCallDate = formatted;
            }
        }

        public string ProfileCallDisposition { get => _profileCallDisposition; set => SetProfileField(ref _profileCallDisposition, value); }
        public string ProfileAssignedAgent { get => _profileAssignedAgent; set => SetProfileField(ref _profileAssignedAgent, value); }
        public string ProfileNotes { get => _profileNotes; set => SetProfileField(ref _profileNotes, value); }
        public bool IsProfileNotesExpanded
        {
            get => _isProfileNotesExpanded;
            set => SetProperty(ref _isProfileNotesExpanded, value);
        }
        public ICommand ToggleProfileNotesCommand { get; }
        public string ProfileCallCount { get => _profileCallCount; set => SetProfileField(ref _profileCallCount, value); }
        public string ProfileBusinessName { get => _profileBusinessName; set => SetProfileField(ref _profileBusinessName, value); }
        public string ProfileContactName { get => _profileContactName; set => SetProfileField(ref _profileContactName, value); }
        public string ProfileTitle { get => _profileTitle; set => SetProfileField(ref _profileTitle, value); }
        public string ProfileCellNumber { get => _profileCellNumber; set => SetProfileField(ref _profileCellNumber, value); }
        public string ProfileEmail { get => _profileEmail; set => SetProfileField(ref _profileEmail, value); }
        public string ProfileFax { get => _profileFax; set => SetProfileField(ref _profileFax, value); }
        public string ProfileWebsite { get => _profileWebsite; set => SetProfileField(ref _profileWebsite, value); }
        public string ProfileAddress { get => _profileAddress; set => SetProfileField(ref _profileAddress, value); }
        public string ProfileCity { get => _profileCity; set => SetProfileField(ref _profileCity, value); }
        public string ProfileCounty { get => _profileCounty; set => SetProfileField(ref _profileCounty, value); }
        public string ProfileState { get => _profileState; set => SetProfileField(ref _profileState, value); }
        public string ProfileZipCode { get => _profileZipCode; set => SetProfileField(ref _profileZipCode, value); }
        public string ProfileAnnualSales { get => _profileAnnualSales; set => SetProfileField(ref _profileAnnualSales, value); }
        public string ProfileNumberOfEmployees { get => _profileNumberOfEmployees; set => SetProfileField(ref _profileNumberOfEmployees, value); }
        public string ProfileSicCode { get => _profileSicCode; set => SetProfileField(ref _profileSicCode, value); }
        public string ProfileSicDescription { get => _profileSicDescription; set => SetProfileField(ref _profileSicDescription, value); }
        public string ProfileNaicsCode { get => _profileNaicsCode; set => SetProfileField(ref _profileNaicsCode, value); }
        public string ProfileNaicsDescription { get => _profileNaicsDescription; set => SetProfileField(ref _profileNaicsDescription, value); }

        public bool HasProfileChanges =>
            _profileCallDate != _origCallDate ||
            _profileCallDisposition != _origCallDisposition ||
            _profileAssignedAgent != _origAssignedAgent ||
            _profileNotes != _origNotes ||
            _profileCallCount != _origCallCount ||
            _profileBusinessName != _origBusinessName ||
            _profileContactName != _origContactName ||
            _profileTitle != _origTitle ||
            _profileCellNumber != _origCellNumber ||
            _profileEmail != _origEmail ||
            _profileFax != _origFax ||
            _profileWebsite != _origWebsite ||
            _profileAddress != _origAddress ||
            _profileCity != _origCity ||
            _profileCounty != _origCounty ||
            _profileState != _origState ||
            _profileZipCode != _origZipCode ||
            _profileAnnualSales != _origAnnualSales ||
            _profileNumberOfEmployees != _origNumberOfEmployees ||
            _profileSicCode != _origSicCode ||
            _profileSicDescription != _origSicDescription ||
            _profileNaicsCode != _origNaicsCode ||
            _profileNaicsDescription != _origNaicsDescription;

        private async Task ExecuteOpenLeadProfileAsync(LeadModel? lead)
        {
            if (lead == null) return;
            ProfileLead = lead;

            if (lead.AvailableAgentOptions != null)
            {
                ProfileAgentOptions = new ObservableCollection<string>(lead.AvailableAgentOptions);
            }

            _origCallDate = lead.CallDate ?? string.Empty;
            _origCallDisposition = lead.CallDisposition ?? string.Empty;
            _origAssignedAgent = lead.AssignedAgent ?? string.Empty;
            _origNotes = lead.Notes ?? string.Empty;
            _origCallCount = lead.CallCount.ToString();
            _origBusinessName = lead.BusinessName ?? string.Empty;
            _origContactName = lead.ContactName ?? string.Empty;
            _origTitle = lead.Title ?? string.Empty;
            _origCellNumber = lead.CellNumber ?? string.Empty;
            _origEmail = lead.Email ?? string.Empty;
            _origFax = lead.Fax ?? string.Empty;
            _origWebsite = lead.Website ?? string.Empty;
            _origAddress = lead.Address ?? string.Empty;
            _origCity = lead.City ?? string.Empty;
            _origCounty = lead.County ?? string.Empty;
            _origState = lead.State ?? string.Empty;
            _origZipCode = lead.ZipCode ?? string.Empty;
            _origAnnualSales = lead.AnnualSales ?? string.Empty;
            _origNumberOfEmployees = lead.NumberOfEmployees ?? string.Empty;
            _origSicCode = lead.SicCode ?? string.Empty;
            _origSicDescription = lead.SicDescription ?? string.Empty;
            _origNaicsCode = lead.NaicsCode ?? string.Empty;
            _origNaicsDescription = lead.NaicsDescription ?? string.Empty;

            ProfileCallDate = _origCallDate;
            ProfileCallDisposition = _origCallDisposition;
            ProfileAssignedAgent = _origAssignedAgent;
            ProfileNotes = _origNotes;
            IsProfileNotesExpanded = false;
            ProfileCallCount = _origCallCount;
            ProfileBusinessName = _origBusinessName;
            ProfileContactName = _origContactName;
            ProfileTitle = _origTitle;
            ProfileCellNumber = _origCellNumber;
            ProfileEmail = _origEmail;
            ProfileFax = _origFax;
            ProfileWebsite = _origWebsite;
            ProfileAddress = _origAddress;
            ProfileCity = _origCity;
            ProfileCounty = _origCounty;
            ProfileState = _origState;
            ProfileZipCode = _origZipCode;
            ProfileAnnualSales = _origAnnualSales;
            ProfileNumberOfEmployees = _origNumberOfEmployees;
            ProfileSicCode = _origSicCode;
            ProfileSicDescription = _origSicDescription;
            ProfileNaicsCode = _origNaicsCode;
            ProfileNaicsDescription = _origNaicsDescription;

            OnPropertyChanged(nameof(HasProfileChanges));
            OnPropertyChanged(nameof(HasPreviousProfileLead));
            OnPropertyChanged(nameof(HasNextProfileLead));
            OnPropertyChanged(nameof(ProfilePositionText));
            CommandManager.InvalidateRequerySuggested();
            ProfileAssignedClients = new ObservableCollection<LeadAssignedClientInfo>();
            ProfileCallHistory = new ObservableCollection<LeadCallHistoryEntry>();
            IsLeadProfileModalOpen = true;

            IsLoadingProfileHistory = true;
            try
            {
                var (ok, _, histData) = await ApiService.Instance.GetLeadHistoryAsync(lead.Id);
                if (ok && histData != null)
                {
                    ProfileAssignedClients = new ObservableCollection<LeadAssignedClientInfo>(histData.AssignedClients ?? new List<LeadAssignedClientInfo>());
                    ProfileCallHistory = new ObservableCollection<LeadCallHistoryEntry>(histData.History ?? new List<LeadCallHistoryEntry>());
                }
            }
            finally
            {
                IsLoadingProfileHistory = false;
            }
        }

        private async Task ExecuteUpdateLeadProfileAsync()
        {
            if (ProfileLead == null || !HasProfileChanges) return;

            var trimmedDisp = ProfileCallDisposition?.Trim() ?? string.Empty;
            if (!string.Equals(trimmedDisp, _origCallDisposition?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                AutoDeleteDispositions.Contains(trimmedDisp))
            {
                PromptDeleteLeadForDisposition(ProfileLead, trimmedDisp, fromProfileModal: true);
                return;
            }

            IsSavingProfile = true;
            try
            {
                int parsedCallCount = int.TryParse(ProfileCallCount, out var cc) && cc >= 0 ? cc : ProfileLead.CallCount;
                bool dispositionOrNotesChanged = _profileCallDisposition != _origCallDisposition || _profileNotes != _origNotes;

                var payload = new
                {
                    call_date = ProfileCallDate,
                    call_disposition = ProfileCallDisposition,
                    assigned_agent = ProfileAssignedAgent,
                    notes = ProfileNotes,
                    call_count = parsedCallCount,
                    business_name = ProfileBusinessName,
                    contact_name = ProfileContactName,
                    title = ProfileTitle,
                    cell_number = ProfileCellNumber,
                    email = ProfileEmail,
                    fax = ProfileFax,
                    website = ProfileWebsite,
                    address = ProfileAddress,
                    city = ProfileCity,
                    county = ProfileCounty,
                    state = ProfileState,
                    zip_code = ProfileZipCode,
                    annual_sales = ProfileAnnualSales,
                    number_of_employees = ProfileNumberOfEmployees,
                    sic_code = ProfileSicCode,
                    sic_description = ProfileSicDescription,
                    naics_code = ProfileNaicsCode,
                    naics_description = ProfileNaicsDescription
                };

                var (ok, msg, _) = await ApiService.Instance.UpdateLeadAsync(ProfileLead.Id, payload);
                if (ok)
                {
                    var prevCallback = ProfileLead.OnFieldChanged;
                    ProfileLead.OnFieldChanged = null;
                    try
                    {
                        ProfileLead.CallDate = ProfileCallDate;
                        ProfileLead.CallDisposition = ProfileCallDisposition;
                        ProfileLead.AssignedAgent = ProfileAssignedAgent;
                        ProfileLead.Notes = ProfileNotes;
                        ProfileLead.CallCount = parsedCallCount;
                        ProfileLead.BusinessName = ProfileBusinessName;
                        ProfileLead.ContactName = ProfileContactName;
                        ProfileLead.Title = ProfileTitle;
                        ProfileLead.CellNumber = ProfileCellNumber;
                        ProfileLead.Email = ProfileEmail;
                        ProfileLead.Fax = ProfileFax;
                        ProfileLead.Website = ProfileWebsite;
                        ProfileLead.Address = ProfileAddress;
                        ProfileLead.City = ProfileCity;
                        ProfileLead.County = ProfileCounty;
                        ProfileLead.State = ProfileState;
                        ProfileLead.ZipCode = ProfileZipCode;
                        ProfileLead.AnnualSales = ProfileAnnualSales;
                        ProfileLead.NumberOfEmployees = ProfileNumberOfEmployees;
                        ProfileLead.SicCode = ProfileSicCode;
                        ProfileLead.SicDescription = ProfileSicDescription;
                        ProfileLead.NaicsCode = ProfileNaicsCode;
                        ProfileLead.NaicsDescription = ProfileNaicsDescription;
                    }
                    finally
                    {
                        ProfileLead.OnFieldChanged = prevCallback;
                    }

                    if (dispositionOrNotesChanged)
                    {
                        var currentUser = ApiService.Instance.CurrentUser;
                        if (currentUser != null && !string.Equals(currentUser.Role, "admin", StringComparison.OrdinalIgnoreCase))
                        {
                            await ApiService.Instance.UpdateLeadCallHistoryAsync(
                                ProfileLead.Id,
                                ProfileLead.LastCallHistoryId,
                                currentUser.Id,
                                ProfileCallDisposition,
                                ProfileNotes);

                            var (hOk, _, histData) = await ApiService.Instance.GetLeadHistoryAsync(ProfileLead.Id);
                            if (hOk && histData != null)
                            {
                                ProfileCallHistory = new ObservableCollection<LeadCallHistoryEntry>(histData.History ?? new List<LeadCallHistoryEntry>());
                            }
                        }
                    }

                    _origCallDate = ProfileCallDate;
                    _origCallDisposition = ProfileCallDisposition;
                    _origAssignedAgent = ProfileAssignedAgent;
                    _origNotes = ProfileNotes;
                    _origCallCount = parsedCallCount.ToString();
                    _origBusinessName = ProfileBusinessName;
                    _origContactName = ProfileContactName;
                    _origTitle = ProfileTitle;
                    _origCellNumber = ProfileCellNumber;
                    _origEmail = ProfileEmail;
                    _origFax = ProfileFax;
                    _origWebsite = ProfileWebsite;
                    _origAddress = ProfileAddress;
                    _origCity = ProfileCity;
                    _origCounty = ProfileCounty;
                    _origState = ProfileState;
                    _origZipCode = ProfileZipCode;
                    _origAnnualSales = ProfileAnnualSales;
                    _origNumberOfEmployees = ProfileNumberOfEmployees;
                    _origSicCode = ProfileSicCode;
                    _origSicDescription = ProfileSicDescription;
                    _origNaicsCode = ProfileNaicsCode;
                    _origNaicsDescription = ProfileNaicsDescription;

                    OnPropertyChanged(nameof(HasProfileChanges));
                    ShowBanner($"✓ Lead '{ProfileBusinessName}' updated successfully.", isError: false);
                }
                else
                {
                    ShowBanner($"Update failed: {msg}", isError: true);
                }
            }
            catch (Exception ex)
            {
                ShowBanner($"Update error: {ex.Message}", isError: true);
            }
            finally
            {
                IsSavingProfile = false;
            }
        }

        private void PromptDeleteLeadForDisposition(LeadModel lead, string disposition, bool fromProfileModal)
        {
            _pendingDeleteLead = lead;
            _pendingDeleteReason = disposition;
            _pendingDeleteFromProfileModal = fromProfileModal;

            var name = !string.IsNullOrWhiteSpace(lead.BusinessName)
                ? lead.BusinessName
                : (!string.IsNullOrWhiteSpace(lead.ContactName) ? lead.ContactName : $"Lead #{lead.Id}");

            DeleteLeadErrorMessage = string.Empty;
            DeleteLeadWarningTitle = $"Delete Lead ({disposition})";
            DeleteLeadWarningMessage = $"Setting Call Disposition to \"{disposition}\" will permanently delete \"{name}\" from both the client's assigned leads and the Masterlist database.\n\nDo you want to proceed?";
            IsDeleteLeadWarningOpen = true;
        }

        private void ExecuteCancelDeleteLeadWarning()
        {
            IsDeleteLeadWarningOpen = false;
            if (!_pendingDeleteFromProfileModal && _pendingDeleteLead != null)
            {
                var prevDisp = _lastSyncedDispositions.TryGetValue(_pendingDeleteLead.Id, out var prev) ? prev : string.Empty;
                var prevCb = _pendingDeleteLead.OnFieldChanged;
                _pendingDeleteLead.OnFieldChanged = null;
                try
                {
                    _pendingDeleteLead.CallDisposition = prevDisp;
                }
                finally
                {
                    _pendingDeleteLead.OnFieldChanged = prevCb;
                }
            }
            _pendingDeleteLead = null;
            _pendingDeleteReason = string.Empty;
        }

        private async Task ExecuteConfirmDeleteLeadWarningAsync()
        {
            if (_pendingDeleteLead == null) return;

            IsDeletingLead = true;
            DeleteLeadErrorMessage = string.Empty;
            try
            {
                var lead = _pendingDeleteLead;
                var reason = _pendingDeleteReason;
                var displayName = !string.IsNullOrWhiteSpace(lead.BusinessName)
                    ? lead.BusinessName
                    : (!string.IsNullOrWhiteSpace(lead.ContactName) ? lead.ContactName : $"Lead #{lead.Id}");

                var (ok, msg) = await ApiService.Instance.DeleteLeadAsync(lead.Id, reason);
                if (ok)
                {
                    IsDeleteLeadWarningOpen = false;
                    if (IsLeadProfileModalOpen && ProfileLead?.Id == lead.Id)
                    {
                        IsLeadProfileModalOpen = false;
                        ProfileLead = null;
                    }

                    _allPreviewLeads.Remove(lead);
                    FilteredPreviewLeads.Remove(lead);
                    _lastSyncedDispositions.Remove(lead.Id);
                    _pendingDeleteLead = null;
                    _pendingDeleteReason = string.Empty;

                    ShowBanner($"✓ Deleted '{displayName}' ({reason}) from client list and Masterlist.", isError: false);
                }
                else
                {
                    DeleteLeadErrorMessage = msg;
                }
            }
            catch (Exception ex)
            {
                DeleteLeadErrorMessage = ex.Message;
            }
            finally
            {
                IsDeletingLead = false;
            }
        }

        private async Task ExecuteCallProfileLeadAsync()
        {
            if (ProfileLead == null) return;

            var phone = !string.IsNullOrWhiteSpace(ProfileCellNumber)
                ? ProfileCellNumber.Trim()
                : ProfileLead.CellNumber;

            if (string.IsNullOrWhiteSpace(phone))
            {
                ShowBanner("Please provide a phone number before calling.", isError: true);
                return;
            }

            // Ensure row has the current phone if user edited it in the modal
            if (ProfileLead.CellNumber != phone)
            {
                ProfileLead.CellNumber = phone;
            }

            var (success, error) = ZoomPhoneService.Dial(phone);
            if (!success)
            {
                ShowBanner(error ?? "Could not initiate call via Zoom.", isError: true);
                return;
            }

            var callerName = ApplyCallMetadata(ProfileLead);

            // Sync modal fields without marking the form dirty
            _origCallCount = ProfileLead.CallCount.ToString();
            _origCallDate = ProfileLead.CallDate;
            ProfileCallCount = _origCallCount;
            ProfileCallDate = _origCallDate;

            if (!string.IsNullOrWhiteSpace(callerName))
            {
                if (!ProfileAgentOptions.Contains(callerName))
                {
                    ProfileAgentOptions.Add(callerName);
                }
                _origAssignedAgent = callerName;
                ProfileAssignedAgent = callerName;
            }

            OnPropertyChanged(nameof(HasProfileChanges));

            ShowBanner($"✓ Calling {phone} via Zoom Phone. Call count updated to {ProfileLead.CallCount}.", isError: false);
            await OpenScriptForActiveClientAsync(ProfileLead);

            var currentUser = ApiService.Instance.CurrentUser;
            if (currentUser != null && !string.Equals(currentUser.Role, "admin", StringComparison.OrdinalIgnoreCase))
            {
                var clientName = !string.IsNullOrWhiteSpace(_activePreviewClientName)
                    ? _activePreviewClientName
                    : ProfileLead.PrimaryClientName;

                var (ok, _, entry) = await ApiService.Instance.LogLeadCallHistoryAsync(
                    ProfileLead.Id,
                    currentUser.Id,
                    callerName ?? string.Empty,
                    ProfileCallDisposition ?? string.Empty,
                    ProfileNotes ?? string.Empty,
                    ProfileLead.CallCount,
                    clientName);

                if (ok && entry != null)
                {
                    ProfileLead.LastCallHistoryId = entry.Id;
                }

                var (hOk, _, histData) = await ApiService.Instance.GetLeadHistoryAsync(ProfileLead.Id);
                if (hOk && histData != null)
                {
                    ProfileCallHistory = new ObservableCollection<LeadCallHistoryEntry>(histData.History ?? new List<LeadCallHistoryEntry>());
                }
            }
        }

        private async Task ExecuteNavigateProfileLeadAsync(int delta)
        {
            var nextIdx = ProfileLeadIndex + delta;
            if (nextIdx < 0 || nextIdx >= FilteredPreviewLeads.Count) return;

            if (HasProfileChanges)
            {
                var result = System.Windows.MessageBox.Show(
                    "You have unsaved changes on this lead. Do you want to save them before moving to the next lead?",
                    "Unsaved Changes",
                    System.Windows.MessageBoxButton.YesNoCancel,
                    System.Windows.MessageBoxImage.Question);

                if (result == System.Windows.MessageBoxResult.Cancel) return;
                if (result == System.Windows.MessageBoxResult.Yes)
                {
                    await ExecuteUpdateLeadProfileAsync();
                }
            }

            await ExecuteOpenLeadProfileAsync(FilteredPreviewLeads[nextIdx]);
        }

        // ----------------------------------------------------------------
        // Script Preview Methods (Agent View-Only)
        // ----------------------------------------------------------------
        private async Task ExecuteViewScriptAsync(ClientModel? client)
        {
            if (client == null) return;

            // If content is not yet populated, fetch from API
            if (string.IsNullOrEmpty(client.ScriptContent))
            {
                IsLoading = true;
                try
                {
                    var (success, _, data) = await ApiService.Instance.GetClientScriptAsync(client.Id);
                    if (success && data != null)
                    {
                        client.ScriptContent = data.ScriptContent;
                    }
                }
                finally
                {
                    IsLoading = false;
                }
            }

            // Open as independent, resizable Window
            ShowScriptWindow(client);
        }

        private ClientModel? ResolveActiveClient(LeadModel? lead)
        {
            if (_activePreviewClient != null)
                return _activePreviewClient;

            var clientName = !string.IsNullOrWhiteSpace(_activePreviewClientName)
                ? _activePreviewClientName
                : lead?.PrimaryClientName;

            if (!string.IsNullOrWhiteSpace(clientName) && AssignedClients != null)
            {
                return AssignedClients.FirstOrDefault(c =>
                    string.Equals(c.FullName?.Trim(), clientName.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }

        private async Task OpenScriptForActiveClientAsync(LeadModel? lead)
        {
            var client = ResolveActiveClient(lead);
            if (client == null) return;

            if (string.IsNullOrEmpty(client.ScriptContent))
            {
                try
                {
                    var (success, _, data) = await ApiService.Instance.GetClientScriptAsync(client.Id);
                    if (success && data != null)
                    {
                        client.ScriptContent = data.ScriptContent;
                        if (!string.IsNullOrWhiteSpace(data.ScriptName))
                            client.ScriptName = data.ScriptName;
                        if (!string.IsNullOrWhiteSpace(data.ScriptSize))
                            client.ScriptSize = data.ScriptSize;
                    }
                }
                catch
                {
                    return;
                }
            }

            if (string.IsNullOrWhiteSpace(client.ScriptContent))
                return;

            ShowScriptWindow(client);
        }

        private void ShowScriptWindow(ClientModel client)
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (_activeScriptWindow != null && _activeScriptWindow.IsLoaded && _activeScriptClientId == client.Id)
                {
                    if (_activeScriptWindow.WindowState == System.Windows.WindowState.Minimized)
                        _activeScriptWindow.WindowState = System.Windows.WindowState.Normal;
                    _activeScriptWindow.Activate();
                    return;
                }

                if (_activeScriptWindow != null && _activeScriptWindow.IsLoaded)
                {
                    _activeScriptWindow.Close();
                }

                var win = new Views.ScriptViewerWindow(client, client.ScriptContent);
                win.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_activeScriptWindow, win))
                    {
                        _activeScriptWindow = null;
                        _activeScriptClientId = 0;
                    }
                };
                _activeScriptWindow = win;
                _activeScriptClientId = client.Id;
                win.Show();
                win.Activate();
            });
        }

        private void ExecuteCopyScriptText()
        {
            if (!string.IsNullOrEmpty(SelectedScriptContent))
            {
                if (IsScriptTextMode)
                {
                    System.Windows.Clipboard.SetText(SelectedScriptContent);
                    ShowBanner("✓ Calling script copied to clipboard!", isError: false);
                }
                else
                {
                    ExecuteOpenScriptExternal();
                }
            }
        }

        private void ExecuteOpenScriptExternal()
        {
            if (SelectedScriptClient == null || string.IsNullOrEmpty(SelectedScriptContent)) return;

            try
            {
                string fileName = SelectedScriptName;
                if (string.IsNullOrWhiteSpace(fileName)) fileName = "Calling_Script.txt";

                string tempFolder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LMS_Scripts");
                System.IO.Directory.CreateDirectory(tempFolder);
                string tempPath = System.IO.Path.Combine(tempFolder, fileName);

                if (IsScriptTextMode)
                {
                    System.IO.File.WriteAllText(tempPath, SelectedScriptContent);
                }
                else
                {
                    byte[] bytes = Convert.FromBase64String(SelectedScriptContent);
                    System.IO.File.WriteAllBytes(tempPath, bytes);
                }

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tempPath)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShowBanner($"Could not open document: {ex.Message}", isError: true);
            }
        }

        private void ShowBanner(string message, bool isError)
        {
            StatusBannerMessage = message;
            IsBannerError       = isError;
            IsBannerVisible     = true;
        }
    }
}
