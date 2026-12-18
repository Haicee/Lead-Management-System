using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using ClosedXML.Excel;
using LeadManagement.Desktop.Models;
using LeadManagement.Desktop.Services;
using Microsoft.Win32;

namespace LeadManagement.Desktop.ViewModels
{
    /// <summary>
    /// Wraps a UserModel with an IsSelected flag for the agent-assignment checkbox list.
    /// </summary>
    public class AgentSelectionItem : BaseViewModel
    {
        private bool _isSelected;

        public UserModel Agent { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public AgentSelectionItem(UserModel agent, bool selected = false)
        {
            Agent = agent;
            _isSelected = selected;
        }
    }

    /// <summary>
    /// ViewModel for the Manage Clients page.
    /// Handles CRUD for clients, file uploads per client, and agent assignment.
    /// </summary>
    public class ManageClientsViewModel : BaseViewModel
    {
        // ----------------------------------------------------------------
        // State
        // ----------------------------------------------------------------
        private ObservableCollection<ClientModel> _clients = new();
        private bool _isLoading;
        private bool _isAddClientModalOpen;
        private string _newFirstName = string.Empty;
        private string _newLastName = string.Empty;
        private bool _isSaving;
        private string _formErrorMessage = string.Empty;
        private string _statusBannerMessage = string.Empty;
        private bool _isBannerVisible;
        private bool _isBannerError;

        // Preview state
        private bool _isPreviewOpen;
        private string _previewTitle = string.Empty;
        private string _previewSubtitle = string.Empty;
        private string _previewSearchText = string.Empty;
        private bool _isLoadingPreview;
        private ObservableCollection<LeadModel> _previewLeads = new();
        private ObservableCollection<LeadModel> _filteredPreviewLeads = new();
        private List<LeadModel> _allPreviewLeads = new();

        // Loading Modal State (for upload and export operations with cancellation)
        private bool _isLoadingModalOpen;
        private string _loadingModalTitle = string.Empty;
        private string _loadingModalMessage = string.Empty;
        private string _loadingModalDetail = string.Empty;
        private System.Threading.CancellationTokenSource? _loadingCts;
        private bool _isProcessingUpload;

        /// <summary>
        /// Logs diagnostic messages to both Console and System.Diagnostics.Debug.
        /// </summary>
        private static void LogInfo(string message)
        {
            var formatted = $"[ManageClients] {message}";
            Console.WriteLine(formatted);
            System.Diagnostics.Debug.WriteLine(formatted);
        }

        // Script Preview State
        private bool _isScriptPreviewOpen;
        private ClientModel? _selectedScriptClient;
        private string _selectedScriptTitle = string.Empty;
        private string _selectedScriptName = string.Empty;
        private string _selectedScriptSize = string.Empty;
        private string _selectedScriptType = string.Empty;
        private string _selectedScriptContent = string.Empty;
        private bool _isScriptTextMode = true;

        // The full agent list (all role=user accounts) — loaded once
        private List<UserModel> _allAgents = new();

        // Per-client selection items (keyed by client id)
        private readonly Dictionary<int, ObservableCollection<AgentSelectionItem>> _agentSelectionMap = new();

        // ----------------------------------------------------------------
        // Constructor
        // ----------------------------------------------------------------
        public ManageClientsViewModel()
        {
            LoadClientsCommand   = new RelayCommand(async () => await LoadClientsAsync());
            RefreshCommand       = new RelayCommand(async () => await LoadClientsAsync());
            OpenAddClientModalCommand  = new RelayCommand(ExecuteOpenAddClientModal);
            CloseAddClientModalCommand = new RelayCommand(ExecuteCloseAddClientModal);
            CreateClientCommand  = new RelayCommand(async () => await ExecuteCreateClientAsync(), () => !IsSaving);
            BrowseFileCommand    = new RelayCommand<ClientModel>(async c => await ExecuteBrowseFileAsync(c));
            ToggleExpandCommand  = new RelayCommand<ClientModel>(ExecuteToggleExpand);
            ToggleAssignDropdownCommand = new RelayCommand<ClientModel>(ExecuteToggleAssignDropdown);
            SaveAgentAssignmentCommand  = new RelayCommand<ClientModel>(async c => await ExecuteSaveAgentAssignmentAsync(c));
            DeleteClientCommand  = new RelayCommand<ClientModel>(async c => await ExecuteDeleteClientAsync(c));
            DeleteFileCommand    = new RelayCommand<ClientFileModel>(async f => await ExecuteDeleteFileAsync(f));
            PreviewFileCommand   = new RelayCommand<ClientFileModel>(async f => await ExecutePreviewFileAsync(f));
            ViewClientLeadsCommand = new RelayCommand<ClientModel>(async c => await ExecuteViewClientLeadsAsync(c));
            ExportClientLeadsCommand = new RelayCommand<ClientModel>(async c => await ExecuteExportClientLeadsAsync(c));
            RefreshClientLeadsCommand = new RelayCommand<ClientModel>(async c => await LoadClientLeadsAsync(c));
            ViewClientListCommand   = new RelayCommand<ClientListModel>(async l => await ExecuteViewClientListAsync(l));
            ExportClientListCommand = new RelayCommand<ClientListModel>(async l => await ExecuteExportClientListAsync(l));
            OpenRenameClientListCommand = new RelayCommand<ClientListModel>(ExecuteOpenRenameClientList);
            CloseRenameListModalCommand = new RelayCommand(() => IsRenameListModalOpen = false);
            ConfirmRenameListCommand = new RelayCommand(async () => await ExecuteConfirmRenameListAsync(), () => !IsRenamingList);
            DeleteClientListCommand = new RelayCommand<ClientListModel>(async l => await ExecuteDeleteClientListAsync(l));
            ClosePreviewCommand  = new RelayCommand(ExecuteClosePreview);
            ClearPreviewFiltersCommand = new RelayCommand(ExecuteClearPreviewFilters, () => HasActivePreviewFilters);
            DismissBannerCommand = new RelayCommand(ExecuteDismissBanner);
            CallLeadCommand      = new RelayCommand<LeadModel>(ExecuteCallLead);
            CancelLoadingModalCommand = new RelayCommand(ExecuteCancelLoadingModal);
            ExportFileCommand    = new RelayCommand<ClientFileModel>(async f => await ExecuteExportFileAsync(f));

            // Script Commands
            UploadScriptCommand        = new RelayCommand<ClientModel>(async c => await ExecuteUploadScriptAsync(c));
            PreviewScriptCommand       = new RelayCommand<ClientModel>(async c => await ExecutePreviewScriptAsync(c));
            RemoveScriptCommand        = new RelayCommand<ClientModel>(async c => await ExecuteRemoveScriptAsync(c));
            CloseScriptPreviewCommand  = new RelayCommand(() => IsScriptPreviewOpen = false);
            CopyScriptTextCommand      = new RelayCommand(ExecuteCopyScriptText);
            OpenScriptExternalCommand  = new RelayCommand(ExecuteOpenScriptExternal);

            // Pre-warm Zoom Workplace in background so click-to-dial opens instantaneously
            _ = Task.Run(() => ZoomPhoneService.EnsureZoomRunning());
        }

        // ----------------------------------------------------------------
        // Properties
        // ----------------------------------------------------------------
        public ObservableCollection<ClientModel> Clients
        {
            get => _clients;
            set => SetProperty(ref _clients, value);
        }

        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public bool IsAddClientModalOpen
        {
            get => _isAddClientModalOpen;
            set => SetProperty(ref _isAddClientModalOpen, value);
        }

        public string NewFirstName
        {
            get => _newFirstName;
            set
            {
                if (SetProperty(ref _newFirstName, value))
                    FormErrorMessage = string.Empty;
            }
        }

        public string NewLastName
        {
            get => _newLastName;
            set
            {
                if (SetProperty(ref _newLastName, value))
                    FormErrorMessage = string.Empty;
            }
        }

        public bool IsSaving
        {
            get => _isSaving;
            set
            {
                if (SetProperty(ref _isSaving, value))
                    CommandManager.InvalidateRequerySuggested();
            }
        }

        public string FormErrorMessage
        {
            get => _formErrorMessage;
            set
            {
                if (SetProperty(ref _formErrorMessage, value))
                    OnPropertyChanged(nameof(HasFormError));
            }
        }

        public bool HasFormError => !string.IsNullOrEmpty(FormErrorMessage);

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

        public bool HasNoAgents => _allAgents.Count == 0;

        /// <summary>Master list of color-coded call dispositions matching Google Sheets palette.</summary>
        public List<CallDispositionItem> CallDispositions => CallDispositionHelper.Dispositions;

        // --- Preview Properties ---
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
                    ApplyPreviewSearch();
                }
            }
        }

        private bool _suppressPreviewFilterChanges;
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
            ApplyPreviewSearch();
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

        private void PopulatePreviewFiltersFromLeads(IEnumerable<LeadModel> leads, IEnumerable<string>? extraAgentNames = null)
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
            if (extraAgentNames != null)
            {
                agentOptions.AddRange(extraAgentNames.Where(a => !string.IsNullOrWhiteSpace(a)));
            }
            agentOptions.AddRange(list.Select(l => l.AssignedAgent).Where(a => !string.IsNullOrWhiteSpace(a)).OrderBy(a => a));
            PopulateFilterItems(PreviewAgentItems, agentOptions);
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
            ApplyPreviewSearch();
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

        // Loading Modal properties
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
        public ICommand LoadClientsCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand OpenAddClientModalCommand { get; }
        public ICommand CloseAddClientModalCommand { get; }
        public ICommand CreateClientCommand { get; }
        public ICommand BrowseFileCommand { get; }
        public ICommand ToggleExpandCommand { get; }
        public ICommand ToggleAssignDropdownCommand { get; }
        public ICommand SaveAgentAssignmentCommand { get; }
        public ICommand DeleteClientCommand { get; }
        public ICommand DeleteFileCommand { get; }
        public ICommand PreviewFileCommand { get; }
        public ICommand ViewClientLeadsCommand { get; }
        public ICommand ExportClientLeadsCommand { get; }
        public ICommand RefreshClientLeadsCommand { get; }
        public ICommand ViewClientListCommand { get; }
        public ICommand ExportClientListCommand { get; }
        public ICommand OpenRenameClientListCommand { get; }
        public ICommand CloseRenameListModalCommand { get; }
        public ICommand ConfirmRenameListCommand { get; }
        public ICommand DeleteClientListCommand { get; }

        // ─── Rename Assigned List Modal State ───────────────────────────────────
        private ClientListModel? _renamingList;
        private bool _isRenameListModalOpen;
        private string _renameListName = string.Empty;
        private string _renameListSubtitle = string.Empty;
        private string _renameListError = string.Empty;
        private bool _isRenamingList;

        public bool IsRenameListModalOpen
        {
            get => _isRenameListModalOpen;
            set => SetProperty(ref _isRenameListModalOpen, value);
        }

        public string RenameListName
        {
            get => _renameListName;
            set => SetProperty(ref _renameListName, value);
        }

        public string RenameListSubtitle
        {
            get => _renameListSubtitle;
            set => SetProperty(ref _renameListSubtitle, value);
        }

        public string RenameListError
        {
            get => _renameListError;
            set
            {
                if (SetProperty(ref _renameListError, value))
                    OnPropertyChanged(nameof(HasRenameListError));
            }
        }

        public bool HasRenameListError => !string.IsNullOrEmpty(RenameListError);

        public bool IsRenamingList
        {
            get => _isRenamingList;
            set
            {
                if (SetProperty(ref _isRenamingList, value))
                    CommandManager.InvalidateRequerySuggested();
            }
        }
        public ICommand ClosePreviewCommand { get; }
        public ICommand DismissBannerCommand { get; }
        public ICommand CallLeadCommand { get; }
        public ICommand CancelLoadingModalCommand { get; }
        public ICommand ExportFileCommand { get; }
        public ICommand UploadScriptCommand { get; }
        public ICommand PreviewScriptCommand { get; }
        public ICommand RemoveScriptCommand { get; }
        public ICommand CloseScriptPreviewCommand { get; }
        public ICommand CopyScriptTextCommand { get; }
        public ICommand OpenScriptExternalCommand { get; }

        // ----------------------------------------------------------------
        // Agent selection helpers (called from the View code-behind)
        // ----------------------------------------------------------------
        public ObservableCollection<AgentSelectionItem> GetAgentSelectionItems(int clientId)
        {
            if (_agentSelectionMap.TryGetValue(clientId, out var items))
                return items;
            return new ObservableCollection<AgentSelectionItem>();
        }

        // ----------------------------------------------------------------
        // Public entry point called by MainViewModel when navigating here
        // ----------------------------------------------------------------
        public async Task LoadClientsAsync(bool preserveBanner = false)
        {
            IsLoading = true;
            if (!preserveBanner)
            {
                IsBannerVisible = false;
            }

            try
            {
                // Save currently expanded client IDs so folder state is preserved
                var expandedIds = new HashSet<int>(Clients.Where(c => c.IsExpanded).Select(c => c.Id));

                // Load agents (users) in parallel with clients
                var agentsTask  = ApiService.Instance.GetUsersAsync();
                var clientsTask = ApiService.Instance.GetClientsAsync();

                await Task.WhenAll(agentsTask, clientsTask);

                var (aOk, _, agents) = agentsTask.Result;
                if (aOk && agents != null)
                {
                    _allAgents = agents.Where(u => u.Role == "user").ToList();
                    OnPropertyChanged(nameof(HasNoAgents));
                }

                var (cOk, cMsg, clients) = clientsTask.Result;
                if (cOk && clients != null)
                {
                    // Rebuild agent-selection maps and restore expansion state
                    _agentSelectionMap.Clear();
                    foreach (var client in clients)
                    {
                        if (client.Lists != null)
                        {
                            foreach (var lst in client.Lists)
                            {
                                lst.ClientName = client.FullName;
                            }
                        }
                        RebuildAgentSelection(client);
                        if (expandedIds.Contains(client.Id))
                        {
                            client.IsExpanded = true;
                            _ = LoadClientLeadsAsync(client);
                        }
                    }

                    Clients = new ObservableCollection<ClientModel>(clients);
                }
                else
                {
                    ShowBanner($"Could not load clients: {cMsg}", isError: true);
                }
            }
            catch (Exception ex)
            {
                ShowBanner($"Unexpected error: {ex.Message}", isError: true);
            }
            finally
            {
                IsLoading = false;
            }
        }

        // ----------------------------------------------------------------
        // Add Client Modal
        // ----------------------------------------------------------------
        private void ExecuteOpenAddClientModal()
        {
            NewFirstName     = string.Empty;
            NewLastName      = string.Empty;
            FormErrorMessage = string.Empty;
            IsAddClientModalOpen = true;
        }

        private void ExecuteCloseAddClientModal()
        {
            IsAddClientModalOpen = false;
        }

        private async Task ExecuteCreateClientAsync()
        {
            if (string.IsNullOrWhiteSpace(NewFirstName))
            {
                FormErrorMessage = "First name is required.";
                return;
            }
            if (string.IsNullOrWhiteSpace(NewLastName))
            {
                FormErrorMessage = "Last name is required.";
                return;
            }

            IsSaving = true;
            FormErrorMessage = string.Empty;
            try
            {
                var (ok, msg, client) = await ApiService.Instance.CreateClientAsync(NewFirstName, NewLastName);
                if (ok && client != null)
                {
                    IsAddClientModalOpen = false;
                    ShowBanner($"✓ Client '{client.FullName}' added successfully.", isError: false);
                    await LoadClientsAsync(preserveBanner: true);
                }
                else
                {
                    FormErrorMessage = msg;
                }
            }
            finally
            {
                IsSaving = false;
            }
        }

        // ----------------------------------------------------------------
        // Expand / Collapse client card
        // ----------------------------------------------------------------
        private async void ExecuteToggleExpand(ClientModel? client)
        {
            if (client == null) return;
            client.IsExpanded = !client.IsExpanded;
            if (client.IsExpanded && (client.Leads == null || client.Leads.Count == 0))
            {
                await LoadClientLeadsAsync(client);
            }
        }

        public async Task LoadClientLeadsAsync(ClientModel? client)
        {
            if (client == null) return;
            client.IsLoadingLeads = true;
            try
            {
                var (ok, msg, leads) = await ApiService.Instance.GetClientLeadsAsync(client.Id);
                if (ok && leads != null)
                {
                    foreach (var lead in leads)
                    {
                        lead.AvailableAgentOptions = client.AssignedAgentNames;
                        lead.OnFieldChanged = (l, field) => SyncLeadField(l, field);
                    }
                    client.Leads = new ObservableCollection<LeadModel>(leads);
                }
                else
                {
                    client.Leads = new ObservableCollection<LeadModel>();
                }
            }
            catch (Exception ex)
            {
                ShowBanner($"Failed to load leads for '{client.FullName}': {ex.Message}", isError: true);
            }
            finally
            {
                client.IsLoadingLeads = false;
            }
        }

        private void SyncLeadField(LeadModel lead, string fieldName)
        {
            if (lead == null || lead.Id <= 0) return;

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
                            var foundAgent = _allAgents.FirstOrDefault(a => a.FullName.Equals(lead.AssignedAgent, StringComparison.OrdinalIgnoreCase));
                            if (foundAgent != null)
                            {
                                payload["assigned_agent_id"] = foundAgent.Id;
                                lead.AssignedAgentId = foundAgent.Id;
                            }
                            else if (string.IsNullOrEmpty(lead.AssignedAgent))
                            {
                                payload["assigned_agent_id"] = null!;
                                lead.AssignedAgentId = null;
                            }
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
                    }
                }
                catch
                {
                    // Background sync
                }
            });
        }

        // ----------------------------------------------------------------
        // File upload — browse dialog
        // ----------------------------------------------------------------
        private async Task ExecuteBrowseFileAsync(ClientModel? client)
        {
            if (client == null) return;

            var dialog = new OpenFileDialog
            {
                Title  = $"Select Leads File for {client.FullName}",
                Filter = "Spreadsheets (*.csv;*.xlsx;*.xls)|*.csv;*.xlsx;*.xls",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() != true) return;

            await ProcessFileUploadAsync(client, dialog.FileName);
        }

        // Called from View code-behind on drag-drop (kept for backward compat)
        public async Task HandleDroppedFileAsync(ClientModel client, string filePath)
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext != ".csv" && ext != ".xlsx" && ext != ".xls")
            {
                ShowBanner("Only .csv, .xlsx and .xls files are supported.", isError: true);
                return;
            }
            await ProcessFileUploadAsync(client, filePath);
        }

        private void ExecuteCancelLoadingModal()
        {
            LogInfo("Cancel requested on Loading Modal by user.");
            try
            {
                _loadingCts?.Cancel();
            }
            catch (Exception ex)
            {
                LogInfo($"Exception when requesting cancellation: {ex.Message}");
            }
            IsLoadingModalOpen = false;
        }

        private async Task ProcessFileUploadAsync(ClientModel client, string filePath)
        {
            // If another upload is already running or cancelling, signal it and wait/reset
            if (_isProcessingUpload)
            {
                LogInfo("Another upload process is already running. Requesting cancellation of the previous operation...");
                try { _loadingCts?.Cancel(); } catch { }
            }

            _isProcessingUpload = true;

            var fileInfo = new FileInfo(filePath);
            var ext      = fileInfo.Extension.ToLowerInvariant();
            var sizeDisplay = $"{fileInfo.Length / 1024.0:F1} KB";

            LogInfo($"[Start] ProcessFileUploadAsync for Client '{client.FullName}' (ID: {client.Id}) | File: '{fileInfo.Name}' ({sizeDisplay})");

            // Create fresh cancellation token source (do not dispose old one immediately to avoid in-flight race conditions)
            _loadingCts = new System.Threading.CancellationTokenSource();
            var ct = _loadingCts.Token;

            LoadingModalTitle   = "Uploading Leads File";
            LoadingModalMessage = $"Reading and parsing '{fileInfo.Name}'...";
            LoadingModalDetail  = "Detecting columns and validating lead records...";
            IsLoadingModalOpen  = true;

            try
            {
                List<LeadModel>? leads = null;

                // Background parsing with graceful cancellation checking (no ThrowIfCancellationRequested inside lambda)
                await Task.Run(() =>
                {
                    if (ct.IsCancellationRequested) return;

                    leads = ext == ".csv"
                        ? ParseCsvFile(filePath, ct)
                        : ParseExcelFile(filePath, ct);
                }, ct);

                // If user clicked cancel during parsing, abort cleanly without throwing exceptions
                if (ct.IsCancellationRequested || leads == null)
                {
                    LogInfo("[Cancelled] Parsing cancelled by user.");
                    ShowBanner("Upload cancelled by user.", isError: false);
                    return;
                }

                if (leads.Count == 0)
                {
                    LogInfo("[Notice] No data rows found in the selected file.");
                    ShowBanner("No data rows found in the selected file.", isError: true);
                    return;
                }

                LogInfo($"[Parsed] Successfully prepared {leads.Count:N0} leads. Sending to API...");
                LoadingModalMessage = $"Uploading {leads.Count:N0} leads for '{client.FullName}'...";
                LoadingModalDetail  = "Sending records to server and creating file entry...";

                var (ok, msg, _) = await ApiService.Instance.UploadClientFileAsync(
                    client.Id, fileInfo.Name, sizeDisplay, leads, ct);

                if (ok)
                {
                    LogInfo($"[Success] Uploaded {leads.Count:N0} leads for '{client.FullName}'.");
                    client.IsExpanded = true;
                    ShowBanner($"✓ {leads.Count:N0} leads uploaded to '{client.FullName}' from '{fileInfo.Name}'.", isError: false);
                    await LoadClientsAsync(preserveBanner: true);
                    var updatedClient = Clients.FirstOrDefault(c => c.Id == client.Id);
                    if (updatedClient != null)
                    {
                        updatedClient.IsExpanded = true;
                        await LoadClientLeadsAsync(updatedClient);
                    }
                }
                else
                {
                    if (ct.IsCancellationRequested)
                    {
                        LogInfo("[Cancelled] Upload API call was cancelled by user.");
                        ShowBanner("Upload cancelled by user.", isError: false);
                    }
                    else
                    {
                        LogInfo($"[Failed] Upload API failed: {msg}");
                        ShowBanner($"Upload failed: {msg}", isError: true);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                LogInfo("[Cancelled] OperationCanceledException caught. Upload workflow cancelled cleanly.");
                ShowBanner("Upload cancelled by user.", isError: false);
            }
            catch (Exception ex)
            {
                LogInfo($"[Error] Could not parse or upload file: {ex.Message}");
                ShowBanner($"Could not parse or upload file: {ex.Message}", isError: true);
            }
            finally
            {
                IsLoadingModalOpen = false;
                _isProcessingUpload = false;
                LogInfo("[Completed] Upload workflow finished.");
            }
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
            _loadingCts = new System.Threading.CancellationTokenSource();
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
                        using var writer = new StreamWriter(savePath, false, System.Text.Encoding.UTF8);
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
        // Script Management Methods
        // ----------------------------------------------------------------
        private async Task ExecuteUploadScriptAsync(ClientModel? client)
        {
            if (client == null) return;

            var dialog = new OpenFileDialog
            {
                Title = $"Select Calling Script for {client.FullName}",
                Filter = "Script Documents (*.txt;*.pdf;*.docx;*.doc;*.rtf;*.md)|*.txt;*.pdf;*.docx;*.doc;*.rtf;*.md|Text Files (*.txt;*.md)|*.txt;*.md|PDF Documents (*.pdf)|*.pdf|Word Documents (*.docx;*.doc)|*.docx;*.doc|All Files (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() != true) return;

            string filePath = dialog.FileName;
            string fileName = System.IO.Path.GetFileName(filePath);
            string ext = System.IO.Path.GetExtension(filePath).ToLowerInvariant();

            var fi = new System.IO.FileInfo(filePath);
            if (fi.Length > 20 * 1024 * 1024)
            {
                ShowBanner("Selected file is too large. Script size must be under 20 MB.", isError: true);
                return;
            }

            string fileSize = $"{fi.Length / 1024.0:F1} KB";
            string scriptContent;
            bool isText = ext == ".txt" || ext == ".md" || ext == ".rtf";

            try
            {
                if (isText)
                {
                    scriptContent = await System.IO.File.ReadAllTextAsync(filePath);
                }
                else
                {
                    byte[] bytes = await System.IO.File.ReadAllBytesAsync(filePath);
                    scriptContent = Convert.ToBase64String(bytes);
                }
            }
            catch (Exception ex)
            {
                ShowBanner($"Failed to read script file: {ex.Message}", isError: true);
                return;
            }

            IsLoading = true;
            try
            {
                var (success, msg, data) = await ApiService.Instance.SaveClientScriptAsync(client.Id, fileName, fileSize, ext, scriptContent);
                if (success)
                {
                    client.ScriptName = fileName;
                    client.ScriptSize = fileSize;
                    client.ScriptType = ext;
                    client.ScriptContent = scriptContent;
                    client.ScriptUpdatedAt = Helpers.EasternTimeHelper.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    client.HasScript = true;

                    ShowBanner($"✓ Calling script '{fileName}' uploaded successfully for client {client.FullName}.", isError: false);
                }
                else
                {
                    ShowBanner(msg, isError: true);
                }
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async Task ExecutePreviewScriptAsync(ClientModel? client)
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
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var win = new Views.ScriptViewerWindow(client, client.ScriptContent);
                win.Show();
            });
        }

        private async Task ExecuteRemoveScriptAsync(ClientModel? client)
        {
            if (client == null) return;

            var result = System.Windows.MessageBox.Show(
                $"Are you sure you want to remove the calling script '{client.ScriptName}' for client '{client.FullName}'?",
                "Remove Script",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);

            if (result != System.Windows.MessageBoxResult.Yes) return;

            IsLoading = true;
            try
            {
                var (success, msg) = await ApiService.Instance.DeleteClientScriptAsync(client.Id);
                if (success)
                {
                    client.ScriptName = null;
                    client.ScriptSize = null;
                    client.ScriptType = null;
                    client.ScriptContent = null;
                    client.ScriptUpdatedAt = null;
                    client.HasScript = false;

                    if (IsScriptPreviewOpen && SelectedScriptClient?.Id == client.Id)
                    {
                        IsScriptPreviewOpen = false;
                    }

                    ShowBanner($"Calling script removed for client {client.FullName}.", isError: false);
                }
                else
                {
                    ShowBanner(msg, isError: true);
                }
            }
            finally
            {
                IsLoading = false;
            }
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

        // ----------------------------------------------------------------
        // Delete file
        // ----------------------------------------------------------------
        private async Task ExecuteDeleteFileAsync(ClientFileModel? file)
        {
            if (file == null) return;

            var confirm = System.Windows.MessageBox.Show(
                $"Delete '{file.FileName}'?\n\nThis will permanently remove the file and all {file.TotalLeads:N0} leads associated with it.",
                "Delete File",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (confirm != System.Windows.MessageBoxResult.Yes) return;

            var (ok, msg) = await ApiService.Instance.DeleteClientFileAsync(file.Id);
            if (ok)
            {
                // If the preview is open for this file, close it
                if (IsPreviewOpen && PreviewTitle.Contains(file.FileName))
                    ExecuteClosePreview();

                ShowBanner($"✓ File '{file.FileName}' and its leads were deleted.", isError: false);
                await LoadClientsAsync(preserveBanner: true);
                var updatedClient = Clients.FirstOrDefault(c => c.Id == file.ClientId);
                if (updatedClient != null && updatedClient.IsExpanded)
                {
                    await LoadClientLeadsAsync(updatedClient);
                }
            }
            else
            {
                ShowBanner($"Delete failed: {msg}", isError: true);
            }
        }

        // ----------------------------------------------------------------
        // Preview file leads
        // ----------------------------------------------------------------
        private async Task ExecutePreviewFileAsync(ClientFileModel? file)
        {
            if (file == null) return;

            IsLoadingPreview = true;
            IsPreviewOpen    = true;
            PreviewTitle     = file.FileName;
            PreviewSubtitle  = $"{file.ClientName}  ·  {file.TotalLeads:N0} leads  ·  {file.FileSize}  ·  {file.FormattedDate}";
            _previewSearchText = string.Empty;
            OnPropertyChanged(nameof(PreviewSearchText));
            ResetPreviewFilterSelections(clearItems: true);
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
                    var client = Clients.FirstOrDefault(c => c.Id == targetClientId)
                                 ?? Clients.FirstOrDefault(c => c.FullName.Equals(file.ClientName, StringComparison.OrdinalIgnoreCase));

                    client?.UpdateAssignedAgentNames();

                    var agentNames = new ObservableCollection<string> { "" };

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

                    foreach (var lead in _allPreviewLeads)
                    {
                        lead.AvailableAgentOptions = agentNames;
                        lead.OnFieldChanged = (l, field) => SyncLeadField(l, field);
                    }

                    PreviewSubtitle  = $"{file.ClientName}  ·  {_allPreviewLeads.Count:N0} leads  ·  {file.FileSize}  ·  {file.FormattedDate}";
                    PopulatePreviewFiltersFromLeads(_allPreviewLeads, agentNames);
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

        // ----------------------------------------------------------------
        // Centralized Masterlist: View all leads assigned to this client
        // ----------------------------------------------------------------
        private async Task ExecuteViewClientLeadsAsync(ClientModel? client)
        {
            if (client == null) return;

            IsLoadingPreview = true;
            IsPreviewOpen    = true;
            PreviewTitle     = $"{client.FullName}'s Assigned Leads";
            PreviewSubtitle  = $"{client.FullName}  ·  {client.TotalLeads:N0} leads assigned from Masterlist";
            _previewSearchText = string.Empty;
            OnPropertyChanged(nameof(PreviewSearchText));
            ResetPreviewFilterSelections(clearItems: true);
            _allPreviewLeads.Clear();
            FilteredPreviewLeads = new ObservableCollection<LeadModel>();

            // Ensure Zoom is running in background while leads are being viewed
            _ = Task.Run(() => ZoomPhoneService.EnsureZoomRunning());

            try
            {
                var (ok, msg, leads) = await ApiService.Instance.GetClientLeadsAsync(client.Id);
                if (ok && leads != null)
                {
                    _allPreviewLeads = leads;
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

                    foreach (var lead in _allPreviewLeads)
                    {
                        if (!string.IsNullOrWhiteSpace(lead.AssignedAgent) && !agentNames.Contains(lead.AssignedAgent.Trim()))
                        {
                            agentNames.Add(lead.AssignedAgent.Trim());
                        }
                    }

                    client.AssignedAgentNames = agentNames;

                    foreach (var lead in _allPreviewLeads)
                    {
                        lead.AvailableAgentOptions = agentNames;
                        lead.OnFieldChanged = (l, field) => SyncLeadField(l, field);
                    }

                    PreviewSubtitle  = $"{client.FullName}  ·  {_allPreviewLeads.Count:N0} leads assigned from Masterlist";
                    PopulatePreviewFiltersFromLeads(_allPreviewLeads, agentNames);
                    ApplyPreviewSearch();
                }
                else
                {
                    ShowBanner($"Could not load client leads: {msg}", isError: true);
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

        private async Task ExecuteExportClientLeadsAsync(ClientModel? client)
        {
            if (client == null) return;
            var (ok, msg, leads) = await ApiService.Instance.GetClientLeadsAsync(client.Id);
            if (!ok || leads == null || leads.Count == 0)
            {
                ShowBanner(string.IsNullOrWhiteSpace(msg) ? "No leads to export for this client." : msg, isError: true);
                return;
            }

            var saveDlg = new SaveFileDialog
            {
                FileName = $"{client.FullName}_Leads_{Helpers.EasternTimeHelper.Now:yyyyMMdd_HHmmss}.xlsx",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                Title = "Export Client Leads to Excel"
            };

            if (saveDlg.ShowDialog() != true) return;

            var savePath = saveDlg.FileName;
            try
            {
                await Task.Run(() => WriteLeadsToFile(savePath, "Leads", leads, isCsv: false, System.Threading.CancellationToken.None));

                ShowBanner($"Successfully exported {leads.Count:N0} leads for {client.FullName}!");
            }
            catch (Exception ex)
            {
                ShowBanner($"Export failed: {ex.Message}", isError: true);
            }
        }

        private static void WriteLeadsToFile(string savePath, string sheetName, IList<LeadModel> leads, bool isCsv, System.Threading.CancellationToken ct)
        {
            var headers = new[]
            {
                "DATE", "CALL DISPOSITION", "AGENT", "NOTES", "# OF CALL",
                "CELL NUMBER", "BUSINESS NAME", "TITLE", "CONTACT NAME", "EMAIL",
                "ADDRESS", "CITY", "COUNTY", "STATE", "ZIP CODE", "FAX",
                "ANNUAL SALES", "NUMBER OF EMPLOYEES", "WEBSITE", "SIC CODE",
                "SIC DESCRIPTION", "NAICS CODE", "NAICS DESCRIPTION"
            };

            if (isCsv)
            {
                using var writer = new StreamWriter(savePath, false, System.Text.Encoding.UTF8);
                static string EscapeCsv(string? val)
                {
                    if (val == null) return "";
                    if (val.Contains(',') || val.Contains('"') || val.Contains('\n') || val.Contains('\r'))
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
                        lead.SicDescription, lead.NaicsCode, lead.NaicsDescription
                    };
                    writer.WriteLine(string.Join(",", rowVals.Select(EscapeCsv)));
                }
                return;
            }

            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add(sheetName);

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
                row++;
            }

            ws.Columns().AdjustToContents();
            workbook.SaveAs(savePath);
        }

        // ----------------------------------------------------------------
        // Assigned Client Lists (List 01, List 02, ...): View, Export, Delete
        // ----------------------------------------------------------------
        private async Task ExecuteViewClientListAsync(ClientListModel? list)
        {
            if (list == null) return;

            IsLoadingPreview  = true;
            IsPreviewOpen     = true;
            PreviewTitle      = $"{list.ClientName} — {list.ListName}";
            PreviewSubtitle   = $"{list.ClientName}  ·  {list.ListName}  ·  {list.TotalLeads:N0} leads  ·  {list.FormattedDate}";
            _previewSearchText = string.Empty;
            OnPropertyChanged(nameof(PreviewSearchText));
            ResetPreviewFilterSelections(clearItems: true);
            _allPreviewLeads.Clear();
            FilteredPreviewLeads = new ObservableCollection<LeadModel>();

            _ = Task.Run(() => ZoomPhoneService.EnsureZoomRunning());

            try
            {
                var (ok, msg, data) = await ApiService.Instance.GetClientListLeadsAsync(list.Id);
                if (ok && data?.Leads != null)
                {
                    _allPreviewLeads = data.Leads;

                    var targetClientId = list.ClientId > 0 ? list.ClientId : data.ClientId;
                    var client = Clients.FirstOrDefault(c => c.Id == targetClientId)
                                 ?? Clients.FirstOrDefault(c => c.FullName.Equals(list.ClientName, StringComparison.OrdinalIgnoreCase));

                    client?.UpdateAssignedAgentNames();

                    var agentNames = new ObservableCollection<string> { "" };

                    if (client?.AssignedAgents != null && client.AssignedAgents.Count > 0)
                    {
                        foreach (var a in client.AssignedAgents)
                        {
                            var name = !string.IsNullOrWhiteSpace(a.FullName) ? a.FullName.Trim() : a.Username.Trim();
                            if (!string.IsNullOrWhiteSpace(name) && !agentNames.Contains(name))
                                agentNames.Add(name);
                        }
                    }

                    if (client?.AssignedAgentNames != null)
                    {
                        foreach (var name in client.AssignedAgentNames)
                        {
                            if (!string.IsNullOrWhiteSpace(name) && !agentNames.Contains(name.Trim()))
                                agentNames.Add(name.Trim());
                        }
                    }

                    foreach (var lead in _allPreviewLeads)
                    {
                        if (!string.IsNullOrWhiteSpace(lead.AssignedAgent) && !agentNames.Contains(lead.AssignedAgent.Trim()))
                            agentNames.Add(lead.AssignedAgent.Trim());
                    }

                    if (client != null)
                        client.AssignedAgentNames = agentNames;

                    foreach (var lead in _allPreviewLeads)
                    {
                        lead.AvailableAgentOptions = agentNames;
                        lead.OnFieldChanged = (l, field) => SyncLeadField(l, field);
                    }

                    PreviewSubtitle = $"{list.ClientName}  ·  {list.ListName}  ·  {_allPreviewLeads.Count:N0} leads  ·  {list.FormattedDate}";
                    PopulatePreviewFiltersFromLeads(_allPreviewLeads, agentNames);
                    ApplyPreviewSearch();
                }
                else
                {
                    ShowBanner($"Could not load list leads: {msg}", isError: true);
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

        private async Task ExecuteExportClientListAsync(ClientListModel? list)
        {
            if (list == null) return;

            var clientDisplayName = !string.IsNullOrWhiteSpace(list.ClientName)
                ? list.ClientName
                : (Clients.FirstOrDefault(c => c.Id == list.ClientId)?.FullName ?? $"Client {list.ClientId}");

            var sfd = new SaveFileDialog
            {
                Title = $"Export {clientDisplayName} {list.ListName}",
                FileName = $"{clientDisplayName} {list.ListName}.xlsx",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx|CSV File (*.csv)|*.csv",
                FilterIndex = 1
            };

            if (sfd.ShowDialog() != true) return;

            var savePath = sfd.FileName;
            var isSaveCsv = savePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

            _loadingCts?.Dispose();
            _loadingCts = new System.Threading.CancellationTokenSource();
            var ct = _loadingCts.Token;

            LoadingModalTitle   = "Exporting Assigned List";
            LoadingModalMessage = $"Fetching leads for '{clientDisplayName} {list.ListName}'...";
            LoadingModalDetail  = "Retrieving real-time dispositions, call counts, and agent notes...";
            IsLoadingModalOpen  = true;

            try
            {
                var (ok, msg, data) = await ApiService.Instance.GetClientListLeadsAsync(list.Id, ct);
                if (!ok || data?.Leads == null)
                {
                    if (ct.IsCancellationRequested) return;
                    ShowBanner($"Export failed: {msg}", isError: true);
                    return;
                }

                var leads = data.Leads;
                if (leads.Count == 0)
                {
                    ShowBanner($"No leads found in {list.ListName} to export.", isError: true);
                    return;
                }

                LoadingModalMessage = $"Writing {leads.Count:N0} records to '{Path.GetFileName(savePath)}'...";
                LoadingModalDetail  = "Building formatted spreadsheet with updated CRM columns...";

                await Task.Run(() => WriteLeadsToFile(savePath, list.ListName, leads, isSaveCsv, ct), ct);

                _ = ApiService.Instance.LogActivityAsync(
                    "EXPORT",
                    "Exported Assigned List",
                    $"Exported {leads.Count:N0} leads from '{clientDisplayName} {list.ListName}' to {Path.GetFileName(savePath)}",
                    leads.Count
                );

                ShowBanner($"✓ Exported {leads.Count:N0} leads to '{Path.GetFileName(savePath)}'.", isError: false);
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

        private async Task ExecuteDeleteClientListAsync(ClientListModel? list)
        {
            if (list == null) return;

            var clientDisplayName = !string.IsNullOrWhiteSpace(list.ClientName)
                ? list.ClientName
                : (Clients.FirstOrDefault(c => c.Id == list.ClientId)?.FullName ?? $"Client {list.ClientId}");

            var confirm = System.Windows.MessageBox.Show(
                $"Delete '{list.ListName}' from {clientDisplayName}?\n\nThis will unassign all {list.TotalLeads:N0} lead(s) in this list from {clientDisplayName} (the leads will remain in the Lead Masterlist).",
                "Delete Assigned List",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (confirm != System.Windows.MessageBoxResult.Yes) return;

            var (ok, msg) = await ApiService.Instance.DeleteClientListAsync(list.Id);
            if (ok)
            {
                if (IsPreviewOpen && PreviewTitle.Contains(list.ListName))
                    ExecuteClosePreview();

                ShowBanner($"✓ '{list.ListName}' removed from {clientDisplayName} and leads unassigned.", isError: false);
                await LoadClientsAsync(preserveBanner: true);
            }
            else
            {
                ShowBanner($"Delete failed: {msg}", isError: true);
            }
        }

        private void ExecuteOpenRenameClientList(ClientListModel? list)
        {
            if (list == null) return;

            var clientDisplayName = !string.IsNullOrWhiteSpace(list.ClientName)
                ? list.ClientName
                : (Clients.FirstOrDefault(c => c.Id == list.ClientId)?.FullName ?? $"Client {list.ClientId}");

            _renamingList = list;
            RenameListError = string.Empty;
            RenameListName = list.ListName;
            RenameListSubtitle = $"Rename assigned list for {clientDisplayName} ({list.FormattedLeadCount}).";
            IsRenameListModalOpen = true;
        }

        private async Task ExecuteConfirmRenameListAsync()
        {
            if (_renamingList == null) return;

            var trimmedName = (RenameListName ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                RenameListError = "Please enter a name for this list.";
                return;
            }

            if (trimmedName.Length > 100)
            {
                RenameListError = "List name must be 100 characters or fewer.";
                return;
            }

            IsRenamingList = true;
            RenameListError = string.Empty;
            try
            {
                var (ok, msg) = await ApiService.Instance.RenameClientListAsync(_renamingList.Id, trimmedName);
                if (ok)
                {
                    var oldName = _renamingList.ListName;
                    IsRenameListModalOpen = false;
                    _renamingList = null;
                    ShowBanner($"✓ Renamed '{oldName}' to '{trimmedName}'.", isError: false);
                    await LoadClientsAsync(preserveBanner: true);
                }
                else
                {
                    RenameListError = msg;
                }
            }
            catch (Exception ex)
            {
                RenameListError = ex.Message;
            }
            finally
            {
                IsRenamingList = false;
            }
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
            IsPreviewOpen = false;
            ResetPreviewFilterSelections(clearItems: true);
            _previewSearchText = string.Empty;
            OnPropertyChanged(nameof(PreviewSearchText));
            _allPreviewLeads.Clear();
            FilteredPreviewLeads = new ObservableCollection<LeadModel>();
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

            // Auto-increment the call count as recommended by manager
            lead.CallCount++;
            ShowBanner($"✓ Calling {lead.CellNumber} via Zoom Phone. Call count updated to {lead.CallCount}.", isError: false);
        }

        // ----------------------------------------------------------------
        // Assign agents dropdown
        // ----------------------------------------------------------------
        private void ExecuteToggleAssignDropdown(ClientModel? client)
        {
            if (client == null) return;

            bool targetState = !client.IsAssignDropdownOpen;

            // Close all others first without modifying collection
            foreach (var c in Clients)
            {
                if (!ReferenceEquals(c, client) && c.IsAssignDropdownOpen)
                {
                    c.IsAssignDropdownOpen = false;
                }
            }

            client.IsAssignDropdownOpen = targetState;
        }

        private async Task ExecuteSaveAgentAssignmentAsync(ClientModel? client)
        {
            if (client == null) return;

            var selectedIds = client.AgentSelectionItems
                .OfType<AgentSelectionItem>()
                .Where(i => i.IsSelected)
                .Select(i => i.Agent.Id)
                .ToList();

            var (ok, msg) = await ApiService.Instance.AssignAgentsToClientAsync(client.Id, selectedIds);

            client.IsAssignDropdownOpen = false;

            if (ok)
            {
                ShowBanner($"✓ Agents updated for '{client.FullName}'.", isError: false);
                await LoadClientsAsync(preserveBanner: true);
            }
            else
            {
                ShowBanner($"Assignment failed: {msg}", isError: true);
            }
        }

        // ----------------------------------------------------------------
        // Delete client
        // ----------------------------------------------------------------
        private async Task ExecuteDeleteClientAsync(ClientModel? client)
        {
            if (client == null) return;

            var confirm = System.Windows.MessageBox.Show(
                $"Delete client '{client.FullName}'?\n\nThis will permanently remove the client and all {client.FileCount} file(s) with {client.TotalLeads:N0} leads.",
                "Delete Client",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (confirm != System.Windows.MessageBoxResult.Yes) return;

            var (ok, msg) = await ApiService.Instance.DeleteClientAsync(client.Id);
            if (ok)
            {
                if (IsPreviewOpen)
                    ExecuteClosePreview();

                ShowBanner($"✓ Client '{client.FullName}' and all associated files deleted.", isError: false);
                await LoadClientsAsync(preserveBanner: true);
            }
            else
            {
                ShowBanner($"Delete failed: {msg}", isError: true);
            }
        }

        // ----------------------------------------------------------------
        // Banner
        // ----------------------------------------------------------------
        private void ExecuteDismissBanner() => IsBannerVisible = false;

        private void ShowBanner(string message, bool isError = false)
        {
            StatusBannerMessage = message;
            IsBannerError       = isError;
            IsBannerVisible     = true;
        }

        // ----------------------------------------------------------------
        // Helpers
        // ----------------------------------------------------------------
        private void RebuildAgentSelection(ClientModel client)
        {
            var assignedIds = new HashSet<int>(client.AssignedAgents?.Select(a => a.Id) ?? Enumerable.Empty<int>());
            var items = new System.Collections.ObjectModel.ObservableCollection<object>(
                _allAgents.Select(a => (object)new AgentSelectionItem(a, assignedIds.Contains(a.Id)))
            );
            client.AgentSelectionItems = items;
            _agentSelectionMap[client.Id] = new ObservableCollection<AgentSelectionItem>(
                items.Cast<AgentSelectionItem>()
            );

            var agentNames = new ObservableCollection<string> { "" };
            if (client.AssignedAgents != null)
            {
                foreach (var agent in client.AssignedAgents)
                {
                    if (!string.IsNullOrWhiteSpace(agent.FullName))
                    {
                        agentNames.Add(agent.FullName);
                    }
                }
            }
            client.AssignedAgentNames = agentNames;

            if (client.Leads != null)
            {
                foreach (var lead in client.Leads)
                {
                    lead.AvailableAgentOptions = client.AssignedAgentNames;
                }
            }
        }



        // ----------------------------------------------------------------
        // File parsing (reused from ImportLeadsViewModel)
        // ----------------------------------------------------------------
        /// <summary>
        /// Parses a CSV file into LeadModel records. Checks the cancellation token on each row
        /// so the user can abort large files immediately without waiting or throwing unhandled exceptions.
        /// </summary>
        private static List<LeadModel>? ParseCsvFile(string path, CancellationToken ct = default)
        {
            LogInfo($"[ParseCsv] Starting parse for file: '{Path.GetFileName(path)}'");
            if (ct.IsCancellationRequested) return null;

            var records = new List<LeadModel>();
            var lines   = LeadColumnMatcher.ReadAllLinesShared(path);
            if (lines.Length <= 1) return records;

            var candidateRows = lines.Take(15).Select(SplitCsvLine).ToList();
            var (headerIdx, mapping) = LeadColumnMatcher.DetectHeaderRow(candidateRows);

            int rowId = 1;
            foreach (var line in lines.Skip(headerIdx + 1))
            {
                // Immediate cooperative cancellation check
                if (ct.IsCancellationRequested)
                {
                    LogInfo($"[ParseCsv] Cancelled at row {rowId}. Aborting parse.");
                    return null;
                }

                if (string.IsNullOrWhiteSpace(line)) continue;
                var parts = SplitCsvLine(line);
                if (parts.All(string.IsNullOrWhiteSpace)) continue;

                var lead = LeadColumnMatcher.BuildLead(parts, mapping, rowId++, "New Lead");
                if (lead.BusinessName.Equals("business name", StringComparison.OrdinalIgnoreCase) ||
                    lead.BusinessName.Equals("business", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // Skip repeated header row
                }

                if (mapping.CallDateIndex >= 0 && mapping.CallDateIndex < parts.Length)
                    lead.CallDate = parts[mapping.CallDateIndex].Trim();
                if (mapping.CallDispositionIndex >= 0 && mapping.CallDispositionIndex < parts.Length)
                    lead.CallDisposition = parts[mapping.CallDispositionIndex].Trim();
                if (mapping.AssignedAgentIndex >= 0 && mapping.AssignedAgentIndex < parts.Length)
                    lead.AssignedAgent = parts[mapping.AssignedAgentIndex].Trim();
                if (mapping.NotesIndex >= 0 && mapping.NotesIndex < parts.Length)
                    lead.Notes = parts[mapping.NotesIndex].Trim();
                if (mapping.CallCountIndex >= 0 && mapping.CallCountIndex < parts.Length)
                {
                    var rawCalls = parts[mapping.CallCountIndex].Trim();
                    lead.CallCount = int.TryParse(rawCalls, out var cc) && cc >= 0 ? cc : 0;
                }
                else
                {
                    lead.CallCount = 0;
                }

                records.Add(lead);
            }

            LogInfo($"[ParseCsv] Successfully parsed {records.Count:N0} leads.");
            return records;
        }

        /// <summary>
        /// Parses an Excel file (.xlsx/.xls) into LeadModel records. Checks the cancellation token
        /// on each row so the user can abort immediately.
        /// </summary>
        private static List<LeadModel>? ParseExcelFile(string path, CancellationToken ct = default)
        {
            LogInfo($"[ParseExcel] Starting parse for file: '{Path.GetFileName(path)}'");
            if (ct.IsCancellationRequested) return null;

            var records = new List<LeadModel>();
            var rows = LeadColumnMatcher.ReadExcelRows(path, ct);
            if (ct.IsCancellationRequested) return null;
            if (rows.Count <= 1) return records;

            var (headerIdx, mapping) = LeadColumnMatcher.DetectHeaderRow(rows);
            int rowId = 1;

            foreach (var parts in rows.Skip(headerIdx + 1))
            {
                // Immediate cooperative cancellation check
                if (ct.IsCancellationRequested)
                {
                    LogInfo($"[ParseExcel] Cancelled at row {rowId}. Aborting parse.");
                    return null;
                }

                if (parts.All(string.IsNullOrWhiteSpace)) continue;

                var lead = LeadColumnMatcher.BuildLead(parts, mapping, rowId++, "New Lead");
                if (lead.BusinessName.Equals("business name", StringComparison.OrdinalIgnoreCase) ||
                    lead.BusinessName.Equals("business", StringComparison.OrdinalIgnoreCase))
                {
                    continue; // Skip repeated header row
                }

                records.Add(lead);
            }

            LogInfo($"[ParseExcel] Successfully parsed {records.Count:N0} leads.");
            return records;
        }

        private static string[] SplitCsvLine(string line)
        {
            var result  = new List<string>();
            bool inQuotes = false;
            var current = new System.Text.StringBuilder();
            foreach (char c in line)
            {
                if (c == '"') { inQuotes = !inQuotes; }
                else if (c == ',' && !inQuotes) { result.Add(current.ToString().Trim('"', ' ')); current.Clear(); }
                else { current.Append(c); }
            }
            result.Add(current.ToString().Trim('"', ' '));
            return result.ToArray();
        }
    }
}
