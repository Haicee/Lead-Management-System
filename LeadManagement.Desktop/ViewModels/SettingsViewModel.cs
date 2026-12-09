using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using LeadManagement.Desktop.Services;

namespace LeadManagement.Desktop.ViewModels
{
    /// <summary>
    /// Manages central API server connection settings for single-PC (localhost) and LAN multi-computer setups.
    /// Shared by LoginView (pre-login configuration) and SettingsView (admin settings page).
    /// </summary>
    public class SettingsViewModel : BaseViewModel
    {
        private string _serverUrlInput;
        private string _activeServerUrl;
        private bool _isTestingConnection;
        private string _connectionStatusMessage = string.Empty;
        private bool _hasConnectionStatus;
        private bool _isConnectionSuccess;
        private bool _isLoginServerEditorOpen;
        private string _localLanUrlHint = string.Empty;
        private string _firstLanUrl = string.Empty;

        public event EventHandler<string>? ServerUrlApplied;

        public SettingsViewModel()
        {
            _activeServerUrl = ApiService.Instance.BaseUrl;
            _serverUrlInput = _activeServerUrl;

            ApiService.Instance.ServerUrlChanged += (_, newUrl) =>
            {
                ActiveServerUrl = newUrl;
                ServerUrlInput = newUrl;
            };

            TestConnectionCommand = new RelayCommand(async () => await ExecuteTestConnectionAsync(), () => !IsTestingConnection);
            SaveServerUrlCommand = new RelayCommand(async () => await ExecuteSaveServerUrlAsync(), () => !IsTestingConnection);
            ResetToDefaultCommand = new RelayCommand(async () => await ExecuteResetToDefaultAsync(), () => !IsTestingConnection);
            ToggleLoginServerEditorCommand = new RelayCommand(ExecuteToggleLoginServerEditor);
            CloseLoginServerEditorCommand = new RelayCommand(() => IsLoginServerEditorOpen = false);
            CopyLanUrlCommand = new RelayCommand(ExecuteCopyLanUrl, () => HasDetectedLanUrl);
            DismissStatusCommand = new RelayCommand(() => HasConnectionStatus = false);

            DetectLocalLanUrls();
        }

        public string ServerUrlInput
        {
            get => _serverUrlInput;
            set
            {
                if (SetProperty(ref _serverUrlInput, value))
                {
                    HasConnectionStatus = false;
                }
            }
        }

        public string ActiveServerUrl
        {
            get => _activeServerUrl;
            private set
            {
                if (SetProperty(ref _activeServerUrl, value))
                {
                    OnPropertyChanged(nameof(IsCentralDefaultMode));
                    OnPropertyChanged(nameof(IsLocalhostMode));
                    OnPropertyChanged(nameof(ConnectionModeLabel));
                    OnPropertyChanged(nameof(ConnectionModeBadgeBg));
                    OnPropertyChanged(nameof(ConnectionModeBadgeFg));
                }
            }
        }

        public bool IsCentralDefaultMode =>
            string.Equals(ActiveServerUrl, ApiService.DefaultBaseUrl, StringComparison.OrdinalIgnoreCase);

        public bool IsLocalhostMode =>
            ActiveServerUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
            ActiveServerUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);

        public string ConnectionModeLabel => IsCentralDefaultMode
            ? "Central Server (192.168.123.10)"
            : (IsLocalhostMode ? "Localhost (This PC)" : "Custom LAN Server");

        public string ConnectionModeBadgeBg => IsCentralDefaultMode
            ? "#ECFDF5"
            : (IsLocalhostMode ? "#EFF6FF" : "#FEF3C7");

        public string ConnectionModeBadgeFg => IsCentralDefaultMode
            ? "#047857"
            : (IsLocalhostMode ? "#1D4ED8" : "#B45309");

        public bool IsTestingConnection
        {
            get => _isTestingConnection;
            private set
            {
                if (SetProperty(ref _isTestingConnection, value))
                {
                    OnPropertyChanged(nameof(TestButtonText));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public string TestButtonText => IsTestingConnection ? "Testing..." : "🔌 Test Connection";

        public string ConnectionStatusMessage
        {
            get => _connectionStatusMessage;
            private set => SetProperty(ref _connectionStatusMessage, value);
        }

        public bool HasConnectionStatus
        {
            get => _hasConnectionStatus;
            private set => SetProperty(ref _hasConnectionStatus, value);
        }

        public bool IsConnectionSuccess
        {
            get => _isConnectionSuccess;
            private set
            {
                if (SetProperty(ref _isConnectionSuccess, value))
                {
                    OnPropertyChanged(nameof(IsConnectionError));
                }
            }
        }

        public bool IsConnectionError => HasConnectionStatus && !IsConnectionSuccess;

        public bool IsLoginServerEditorOpen
        {
            get => _isLoginServerEditorOpen;
            set
            {
                if (SetProperty(ref _isLoginServerEditorOpen, value) && value)
                {
                    ServerUrlInput = ActiveServerUrl;
                    HasConnectionStatus = false;
                }
            }
        }

        public string LocalLanUrlHint
        {
            get => _localLanUrlHint;
            private set => SetProperty(ref _localLanUrlHint, value);
        }

        public bool HasDetectedLanUrl => !string.IsNullOrWhiteSpace(_firstLanUrl);

        public string ConfigFileLocation => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LeadManagementSystem",
            "server-config.json");

        public ICommand TestConnectionCommand { get; }
        public ICommand SaveServerUrlCommand { get; }
        public ICommand ResetToDefaultCommand { get; }
        public ICommand ToggleLoginServerEditorCommand { get; }
        public ICommand CloseLoginServerEditorCommand { get; }
        public ICommand CopyLanUrlCommand { get; }
        public ICommand DismissStatusCommand { get; }

        private void ExecuteToggleLoginServerEditor()
        {
            IsLoginServerEditorOpen = !IsLoginServerEditorOpen;
        }

        private async Task ExecuteTestConnectionAsync()
        {
            IsTestingConnection = true;
            HasConnectionStatus = false;
            try
            {
                if (ApiService.TryNormalizeServerUrl(ServerUrlInput, out var normalized, out _))
                {
                    ServerUrlInput = normalized;
                }

                var (ok, message, _) = await ApiService.Instance.TestConnectionAsync(ServerUrlInput);
                ShowStatus(ok, message);
            }
            finally
            {
                IsTestingConnection = false;
            }
        }

        private async Task ExecuteSaveServerUrlAsync()
        {
            IsTestingConnection = true;
            HasConnectionStatus = false;
            try
            {
                var (saved, saveMsg) = ApiService.Instance.SetServerUrl(ServerUrlInput);
                if (!saved)
                {
                    ShowStatus(false, saveMsg);
                    return;
                }

                ServerUrlApplied?.Invoke(this, ApiService.Instance.BaseUrl);

                var (ok, testMsg, _) = await ApiService.Instance.TestConnectionAsync();
                if (ok)
                {
                    ShowStatus(true, $"Saved! {testMsg}");
                }
                else
                {
                    ShowStatus(false, $"Server URL saved ({ApiService.Instance.BaseUrl}), but connection check failed: {testMsg}");
                }
            }
            finally
            {
                IsTestingConnection = false;
            }
        }

        private async Task ExecuteResetToDefaultAsync()
        {
            IsTestingConnection = true;
            HasConnectionStatus = false;
            try
            {
                var (saved, saveMsg) = ApiService.Instance.ResetServerUrl();
                if (!saved)
                {
                    ShowStatus(false, saveMsg);
                    return;
                }

                ServerUrlApplied?.Invoke(this, ApiService.Instance.BaseUrl);

                var (ok, testMsg, _) = await ApiService.Instance.TestConnectionAsync();
                ShowStatus(ok, ok ? $"Connected to central server. {testMsg}" : $"Reset to {ApiService.DefaultBaseUrl}, but connection check failed: {testMsg}");
            }
            finally
            {
                IsTestingConnection = false;
            }
        }

        private void ExecuteCopyLanUrl()
        {
            if (string.IsNullOrWhiteSpace(_firstLanUrl)) return;
            try
            {
                Clipboard.SetText(_firstLanUrl);
                ShowStatus(true, $"Copied '{_firstLanUrl}' to clipboard. Paste this into the Server URL on other LAN computers.");
            }
            catch (Exception ex)
            {
                ShowStatus(false, $"Could not copy to clipboard: {ex.Message}");
            }
        }

        private void ShowStatus(bool success, string message)
        {
            IsConnectionSuccess = success;
            ConnectionStatusMessage = message;
            HasConnectionStatus = true;
            OnPropertyChanged(nameof(IsConnectionError));
        }

        private void DetectLocalLanUrls()
        {
            try
            {
                var ips = new List<string>();
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !System.Net.IPAddress.IsLoopback(ua.Address))
                        {
                            var ip = ua.Address.ToString();
                            if (!ip.StartsWith("169.254.", StringComparison.Ordinal))
                            {
                                ips.Add($"http://{ip}/lms-api");
                            }
                        }
                    }
                }

                if (ips.Count > 0)
                {
                    _firstLanUrl = ips[0];
                    LocalLanUrlHint = string.Join("   |   ", ips.Distinct());
                }
                else
                {
                    _firstLanUrl = string.Empty;
                    LocalLanUrlHint = "No active LAN IPv4 address detected";
                }
            }
            catch
            {
                _firstLanUrl = string.Empty;
                LocalLanUrlHint = "Unable to detect local LAN IP";
            }

            OnPropertyChanged(nameof(HasDetectedLanUrl));
        }
    }
}
