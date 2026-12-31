using DynamicsCrm.DevKit.Lib;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder.Metadata;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DynamicsCrm.DevKit.Lib.Forms
{
    public partial class FormConnection : BaseDialogWindow
    {
        private const string ERROR_SELECT_CONNECTION = "Please select a connection or create a new one.";
        private const string ERROR_SELECT_TYPE = "Please select Type";
        private const string ERROR_ENTER_NAME = "Please enter Name";
        private const string ERROR_ENTER_URL = "Please enter Dynamics 365 URL";
        private const string ERROR_ENTER_CLIENT_ID = "Please enter Client ID";
        private const string ERROR_ENTER_CLIENT_SECRET = "Please enter Client Secret";
        private const string ERROR_ENTER_CERT_THUMBPRINT = "Please enter Certificate Thumbprint";
        private const string ERROR_ENTER_CERT_PATH = "Please select or enter Certificate Path";
        private const string ERROR_ENTER_USERNAME = "Please enter Username";
        private const string ERROR_ENTER_PASSWORD = "Please enter Password";
        private const string ERROR_CONNECTION_FAILED = "Failed to connect to Dataverse. Please check your connection settings.";
        private const string ENV_AUTH_TYPE = "DEVKIT_AUTH_TYPE";
        private const string ENV_URL = "DEVKIT_URL";
        private const string ENV_CLIENT_ID = "DEVKIT_CLIENT_ID";
        private const string ENV_CLIENT_SECRET = "DEVKIT_CLIENT_SECRET";
        private const string ENV_TENANT_ID = "DEVKIT_TENANT_ID";
        private const string ENV_CERT_THUMBPRINT = "DEVKIT_CERT_THUMBPRINT";
        private const string ENV_CERT_PATH = "DEVKIT_CERT_PATH";
        private const string ENV_CERT_PASSWORD = "DEVKIT_CERT_PASSWORD";
        private const string ENV_CERT_STORE = "DEVKIT_CERT_STORE";
        private const string ENV_PAC_PROFILE = "DEVKIT_PAC_PROFILE";
        private const string ENV_USERNAME = "DEVKIT_USERNAME";
        private const string ENV_PASSWORD = "DEVKIT_PASSWORD";
        private const string ENV_DOMAIN = "DEVKIT_DOMAIN";
        private const string ICON_SHOW_SECRET = "\uE890";
        private const string ICON_HIDE_SECRET = "\uED1A";
        private string _projectEnvironmentFilePath;
        private bool _syncingPasswordText;
        private bool _syncingClientSecretText;
        private bool _syncingCertPasswordText;

        public FormConnection()
        {
            InitializeComponent();
            Loaded += FormConnection_Loaded;
            textboxName.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxUrl.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxClientId.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxTenantId.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxCertThumbprint.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxCertPath.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxCertStore.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxUserName.TextChanged += (_, __) => UpdateProjectEnvPreview();
            textboxClientSecret.PasswordChanged += (_, __) => SyncClientSecretFromPasswordBox();
            textboxClientSecretVisible.TextChanged += (_, __) => SyncClientSecretFromVisibleTextBox();
            textboxCertPassword.PasswordChanged += (_, __) => SyncCertPasswordFromPasswordBox();
            textboxCertPasswordVisible.TextChanged += (_, __) => SyncCertPasswordFromVisibleTextBox();
            textboxPassword.PasswordChanged += (_, __) => SyncPasswordFromPasswordBox();
            textboxPasswordVisible.TextChanged += (_, __) => SyncPasswordFromVisibleTextBox();
        }

        private void FormConnection_Loaded(object sender, System.Windows.RoutedEventArgs e)
        {
            _ = InitializeFormAsync();
        }

        private void SyncPasswordFromPasswordBox()
        {
            if (!_syncingPasswordText)
            {
                _syncingPasswordText = true;
                textboxPasswordVisible.Text = textboxPassword.Password;
                _syncingPasswordText = false;
            }

            UpdateProjectEnvPreview();
        }

        private void SyncPasswordFromVisibleTextBox()
        {
            if (!_syncingPasswordText)
            {
                _syncingPasswordText = true;
                textboxPassword.Password = textboxPasswordVisible.Text;
                _syncingPasswordText = false;
            }

            UpdateProjectEnvPreview();
        }

        private void SyncClientSecretFromPasswordBox()
        {
            if (!_syncingClientSecretText)
            {
                _syncingClientSecretText = true;
                textboxClientSecretVisible.Text = textboxClientSecret.Password;
                _syncingClientSecretText = false;
            }

            UpdateProjectEnvPreview();
        }

        private void SyncClientSecretFromVisibleTextBox()
        {
            if (!_syncingClientSecretText)
            {
                _syncingClientSecretText = true;
                textboxClientSecret.Password = textboxClientSecretVisible.Text;
                _syncingClientSecretText = false;
            }

            UpdateProjectEnvPreview();
        }

        private void ButtonTogglePassword_Checked(object sender, RoutedEventArgs e)
        {
            SetSecretVisibility(textboxPassword, textboxPasswordVisible, iconTogglePassword, buttonTogglePassword, isVisible: true, "password");
        }

        private void ButtonTogglePassword_Unchecked(object sender, RoutedEventArgs e)
        {
            SetSecretVisibility(textboxPassword, textboxPasswordVisible, iconTogglePassword, buttonTogglePassword, isVisible: false, "password");
        }

        private void ButtonToggleClientSecret_Checked(object sender, RoutedEventArgs e)
        {
            SetSecretVisibility(textboxClientSecret, textboxClientSecretVisible, iconToggleClientSecret, buttonToggleClientSecret, isVisible: true, "client secret");
        }

        private void ButtonToggleClientSecret_Unchecked(object sender, RoutedEventArgs e)
        {
            SetSecretVisibility(textboxClientSecret, textboxClientSecretVisible, iconToggleClientSecret, buttonToggleClientSecret, isVisible: false, "client secret");
        }

        private void SyncCertPasswordFromPasswordBox()
        {
            if (!_syncingCertPasswordText)
            {
                _syncingCertPasswordText = true;
                textboxCertPasswordVisible.Text = textboxCertPassword.Password;
                _syncingCertPasswordText = false;
            }

            UpdateProjectEnvPreview();
        }

        private void SyncCertPasswordFromVisibleTextBox()
        {
            if (!_syncingCertPasswordText)
            {
                _syncingCertPasswordText = true;
                textboxCertPassword.Password = textboxCertPasswordVisible.Text;
                _syncingCertPasswordText = false;
            }

            UpdateProjectEnvPreview();
        }

        private void ButtonToggleCertPassword_Checked(object sender, RoutedEventArgs e)
        {
            SetSecretVisibility(textboxCertPassword, textboxCertPasswordVisible, iconToggleCertPassword, buttonToggleCertPassword, isVisible: true, "certificate password");
        }

        private void ButtonToggleCertPassword_Unchecked(object sender, RoutedEventArgs e)
        {
            SetSecretVisibility(textboxCertPassword, textboxCertPasswordVisible, iconToggleCertPassword, buttonToggleCertPassword, isVisible: false, "certificate password");
        }

        private static void SetSecretVisibility(PasswordBox hiddenTextBox, TextBox visibleTextBox, TextBlock icon, System.Windows.Controls.Primitives.ToggleButton button, bool isVisible, string label)
        {
            if (isVisible)
            {
                visibleTextBox.Text = hiddenTextBox.Password;
                visibleTextBox.Visibility = Visibility.Visible;
                hiddenTextBox.Visibility = Visibility.Collapsed;
                icon.Text = ICON_SHOW_SECRET;
                button.ToolTip = $"Hide {label}";
                visibleTextBox.Focus();
                visibleTextBox.CaretIndex = visibleTextBox.Text.Length;
                return;
            }

            hiddenTextBox.Password = visibleTextBox.Text;
            visibleTextBox.Visibility = Visibility.Collapsed;
            hiddenTextBox.Visibility = Visibility.Visible;
            icon.Text = ICON_HIDE_SECRET;
            button.ToolTip = $"Show {label}";
            hiddenTextBox.Focus();
        }

        private async Task InitializeFormAsync()
        {
            _projectEnvironmentFilePath = Path.Combine(await VsixHelper.GetSolutionFolderAsync(), ProjectEnvironment.FileName);
            await LoadConnectionTypesAsync();
            await LoadConnectionsAsync();
        }

        private async Task LoadConnectionTypesAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Load connection types from registry (VSIX-supported only)
            var types = new List<IConnectionTypeMetadata> { new EmptyConnectionTypeMetadata() };
            types.AddRange(ConnectionTypeRegistry.GetSupportedTypes(vsixOnly: true));
            comboBoxType.ItemsSource = types;
            comboBoxType.SelectedIndex = 0;
            UpdateConnectionInputState();
        }

        public ServiceClient ServiceClient { get; set; }
        public CrmConnection CrmConnection { get; set; }

        private void ButtonCancel_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CloseDialog(false);
        }

        private void ButtonOK_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            _ = ButtonOK_ClickAsync();
        }

        private async Task ButtonOK_ClickAsync()
        {
            try
            {
                if (comboBoxSavedConnection.SelectedItem is CrmConnection selectedConnection)
                {
                    var connectionToConnect = selectedConnection;
                    if (selectedConnection.UseProjectEnvironment)
                    {
                        connectionToConnect = CreateCrmConnectionFromProjectEnvironment(selectedConnection, out var missing);
                        if (connectionToConnect == null)
                        {
                            await VS.MessageBox.ShowErrorAsync($"Connection uses project .env DEVKIT_* values, but {missing} is missing.");
                            return;
                        }
                    }

                    // Handle DeviceCode specially to allow user copy code
                    Action<string> deviceCodeCallback = null;
                    if (connectionToConnect.Type == "DeviceCode")
                    {
                        await SetUIBusyStateAsync(true, disableForm: false);
                        deviceCodeCallback = CreateDeviceCodeCallback(connectionToConnect.Type);
                    }
                    else
                    {
                        await SetUIBusyStateAsync(true);
                    }

                    CrmConnection = selectedConnection;
                    await VsixHelper.SaveDefaultCrmConnectionAsync(CrmConnection.Name);
                    
                    var serviceClient = await Task.Run(() => VsixHelper.CreateServiceClientAsync(connectionToConnect, deviceCodeCallback));
                    
                    if (serviceClient?.IsReady == true)
                    {
                        ServiceClient = serviceClient;
                        UpdateProjectEnvironmentAuthTypeAfterConnect(selectedConnection, connectionToConnect);
                        CloseDialog(true);
                        return;
                    }

                    await VS.MessageBox.ShowErrorAsync(ERROR_CONNECTION_FAILED);
                }
                else
                {
                    await VS.MessageBox.ShowErrorAsync(ERROR_SELECT_CONNECTION);
                }
            }
            catch (Exception ex)
            {
                await VS.MessageBox.ShowErrorAsync($"An error occurred: {ex.Message}");
            }
            finally
            {
                // Ensure all controls are re-enabled
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                comboBoxSavedConnection.IsEnabled = true;
                comboBoxType.IsEnabled = true;
                UpdateConnectionInputState();
                UpdateConnectionActionState();
                buttonCancel.IsEnabled = true;
                
                await SetUIBusyStateAsync(false);
            }
        }

        private void ButtonCheckConnection_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            _ = ButtonCheckConnection_ClickAsync();
        }

        private async Task ButtonCheckConnection_ClickAsync()
        {
            try
            {
                if (!await IsValidAsync()) return;

                var crmConnection = CreateCrmConnectionFromInput();
                
                // For DeviceCode, don't disable form so user can copy URL/code
                var isDeviceCode = crmConnection.Type == "DeviceCode";
                await SetUIBusyStateAsync(true, disableForm: !isDeviceCode);

                var deviceCodeCallback = CreateDeviceCodeCallback(crmConnection.Type);
                var serviceClient = await VsixHelper.CreateServiceClientAsync(crmConnection, deviceCodeCallback);
                
                if (serviceClient?.IsReady == true)
                {
                    var savedToProjectEnvironment = crmConnection.UseProjectEnvironment;
                    await SaveConnectionAsync(crmConnection);
                    if (savedToProjectEnvironment)
                    {
                        await VS.MessageBox.ShowAsync(
                            "Connection saved and project .env was updated. DevKit VSIX, CLI, and MCP will use this project-local connection.",
                            icon: Microsoft.VisualStudio.Shell.Interop.OLEMSGICON.OLEMSGICON_INFO,
                            buttons: Microsoft.VisualStudio.Shell.Interop.OLEMSGBUTTON.OLEMSGBUTTON_OK,
                            defaultButton: Microsoft.VisualStudio.Shell.Interop.OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                    }
                    await LoadConnectionsAsync();
                    await ClearFormDataAsync();
                }
                else
                {
                    await VS.MessageBox.ShowErrorAsync(ERROR_CONNECTION_FAILED);
                }
            }
            catch (Exception ex)
            {
                await VS.MessageBox.ShowErrorAsync($"An error occurred while testing connection: {ex.Message}");
            }
            finally
            {
                // Ensure all controls are re-enabled (needed if DeviceCode disabled them)
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                comboBoxSavedConnection.IsEnabled = true;
                comboBoxType.IsEnabled = true;
                UpdateConnectionInputState();
                UpdateConnectionActionState();
                buttonCancel.IsEnabled = true;

                await SetUIBusyStateAsync(false);
            }
        }

        private void UpdateProjectEnvironmentAuthTypeAfterConnect(CrmConnection selectedConnection, CrmConnection connectedConnection)
        {
            if (selectedConnection?.UseProjectEnvironment != true ||
                string.IsNullOrWhiteSpace(_projectEnvironmentFilePath) ||
                !File.Exists(_projectEnvironmentFilePath) ||
                string.IsNullOrWhiteSpace(connectedConnection?.Type))
            {
                return;
            }

            ProjectEnvironment.WriteOrUpdate(
                _projectEnvironmentFilePath,
                new Dictionary<string, string>
                {
                    [ENV_AUTH_TYPE] = connectedConnection.Type
                });
        }

        /// <summary>
        /// Creates a callback for DeviceCode authentication that parses the message
        /// and updates UI with the authentication URL and code.
        /// </summary>
        private Action<string> CreateDeviceCodeCallback(string connectionType)
        {
            if (connectionType != "DeviceCode") return null;

            return message =>
            {
                // Parse message format: "To sign in, use a web browser to open the page https://microsoft.com/devicelogin and enter the code XXXXXXX to authenticate."
                var url = "https://microsoft.com/devicelogin";
                var code = "";

                // Extract URL from message
                var urlMatch = System.Text.RegularExpressions.Regex.Match(message, @"https?://[^\s]+");
                if (urlMatch.Success)
                {
                    url = urlMatch.Value;
                }

                // Extract code from message (format: "enter the code XXXXXXX")
                var codeMatch = System.Text.RegularExpressions.Regex.Match(message, @"enter the code ([A-Z0-9]+)");
                if (codeMatch.Success && codeMatch.Groups.Count > 1)
                {
                    code = codeMatch.Groups[1].Value;
                }
                // Update UI on main thread
#pragma warning disable VSSDK007
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    textboxDeviceUrl.Text = url;
                    textboxDeviceCode.Text = code;
                    
                    // Disable other controls so user focuses on copying URL/code
                    comboBoxSavedConnection.IsEnabled = false;
                    comboBoxType.IsEnabled = false;
                    textboxName.IsEnabled = false;
                    textboxUrl.IsEnabled = false;
                    buttonCheckConnection.IsEnabled = false;
                    buttonOK.IsEnabled = false;
                    buttonCancel.IsEnabled = false;
                }).Task.Forget();
#pragma warning restore VSSDK007
            };
        }

        private CrmConnection CreateCrmConnectionFromInput()
        {
            // Get selected connection type metadata
            var selectedType = comboBoxType.SelectedItem as IConnectionTypeMetadata;
            var typeName = selectedType?.Type;

            var connection = new CrmConnection
            {
                Name = textboxName.Text,
                Type = typeName,
                Url = textboxUrl.Text,
                CreatedAt = DateTime.UtcNow,
                UseProjectEnvironment = checkBoxUseProjectEnv.IsChecked == true
            };

            // Set type-specific fields
            switch (typeName)
            {
                case "OAuth":
                case "AD":  // AD uses same fields as OAuth
                    connection.UserName = textboxUserName.Text;
                    connection.Password = !string.IsNullOrEmpty(textboxPassword.Password)
                        ? textboxPassword.Password
                        : connection.UseProjectEnvironment
                            ? GetProjectEnvironmentValue(ENV_PASSWORD)
                            : null;
                    break;
                case "ClientSecret":
                    connection.ClientId = textboxClientId.Text;
                    connection.ClientSecret = !string.IsNullOrEmpty(textboxClientSecret.Password)
                        ? textboxClientSecret.Password
                        : connection.UseProjectEnvironment
                            ? GetProjectEnvironmentValue(ENV_CLIENT_SECRET)
                            : null;
                    connection.TenantId = NullIfWhiteSpace(textboxTenantId.Text);
                    break;
                case "Certificate":
                    connection.ClientId = textboxClientId.Text;
                    connection.TenantId = NullIfWhiteSpace(textboxTenantId.Text);
                    if (IsCertificateFileMode())
                    {
                        connection.CertificatePath = NullIfWhiteSpace(textboxCertPath.Text);
                        connection.CertificatePassword = !string.IsNullOrEmpty(textboxCertPassword.Password)
                            ? textboxCertPassword.Password
                            : connection.UseProjectEnvironment
                                ? GetProjectEnvironmentValue(ENV_CERT_PASSWORD)
                                : null;
                    }
                    else
                    {
                        connection.CertificateThumbprint = NullIfWhiteSpace(textboxCertThumbprint.Text);
                        connection.CertificateStoreName = NullIfWhiteSpace(textboxCertStore.Text);
                    }
                    break;
                case "DefaultAzure":
                case "Interactive":
                case "DeviceCode":
                    connection.TenantId = NullIfWhiteSpace(textboxTenantId.Text);
                    break;
                case "FromPac":
                    // Get selected PAC profile name
                    if (comboBoxPacProfile.SelectedItem is PacProfileInfo selectedProfile)
                    {
                        connection.PacProfile = selectedProfile.Identifier;
                        // Get URL from profile for display purposes
                        connection.Url = selectedProfile.Resource;
                    }
                    break;
            }

            return connection;
        }

        private async Task SaveConnectionAsync(CrmConnection crmConnection)
        {
            EnsureProjectEnvironmentFile();

            if (crmConnection.UseProjectEnvironment)
            {
                SaveProjectEnvironment(crmConnection);
                crmConnection = CreateProjectEnvironmentMarker(crmConnection);
            }

            // Clear unused fields based on connection type before saving
            ClearUnusedFieldsForType(crmConnection);

            // Encrypt sensitive fields before saving
            if (!string.IsNullOrEmpty(crmConnection.ClientSecret))
            {
                crmConnection.ClientSecret = Helper.EncryptString(crmConnection.ClientSecret);
            }
            if (!string.IsNullOrEmpty(crmConnection.Password))
            {
                crmConnection.Password = Helper.EncryptString(crmConnection.Password);
            }
            if (!string.IsNullOrEmpty(crmConnection.CertificatePassword))
            {
                crmConnection.CertificatePassword = Helper.EncryptString(crmConnection.CertificatePassword);
            }

            var devKitConnections = await VsixHelper.GetDevKitConnectionsAsync();
            devKitConnections.DefaultCrmConnection = crmConnection.Name;

            var existingConnection = devKitConnections.CrmConnections.FirstOrDefault(x => x.Name == crmConnection.Name);
            if (existingConnection != null)
            {
                UpdateExistingConnection(existingConnection, crmConnection);
            }
            else
            {
                devKitConnections.CrmConnections.Add(crmConnection);
            }

            await VsixHelper.SaveDevKitConnectionsAsync(devKitConnections);
        }

        private static void UpdateExistingConnection(CrmConnection existing, CrmConnection updated)
        {
            // Update common fields
            existing.Type = updated.Type;
            existing.Url = updated.Url;
            existing.ModifiedAt = DateTime.UtcNow;

            // Update type-specific fields based on connection type
            switch (updated.Type)
            {
                case "OAuth":
                case "AD":  // AD uses same fields as OAuth
                    existing.UserName = updated.UserName;
                    existing.Password = updated.Password;
                    existing.UseProjectEnvironment = updated.UseProjectEnvironment;
                    existing.ClientId = null;
                    existing.ClientSecret = null;
                    existing.TenantId = null;
                    existing.CertificateThumbprint = null;
                    existing.CertificatePath = null;
                    existing.CertificatePassword = null;
                    existing.CertificateStoreName = null;
                    existing.PacProfile = null;
                    break;
                case "ClientSecret":
                    existing.ClientId = updated.ClientId;
                    existing.ClientSecret = updated.ClientSecret;
                    existing.TenantId = updated.TenantId;
                    existing.UseProjectEnvironment = updated.UseProjectEnvironment;
                    existing.UserName = null;
                    existing.Password = null;
                    existing.CertificateThumbprint = null;
                    existing.CertificatePath = null;
                    existing.CertificatePassword = null;
                    existing.CertificateStoreName = null;
                    existing.PacProfile = null;
                    break;
                case "Certificate":
                    existing.ClientId = updated.ClientId;
                    existing.TenantId = updated.TenantId;
                    existing.CertificateThumbprint = updated.CertificateThumbprint;
                    existing.CertificatePath = updated.CertificatePath;
                    existing.CertificatePassword = updated.CertificatePassword;
                    existing.CertificateStoreName = updated.CertificateStoreName;
                    existing.UseProjectEnvironment = updated.UseProjectEnvironment;
                    existing.UserName = null;
                    existing.Password = null;
                    existing.ClientSecret = null;
                    existing.PacProfile = null;
                    break;
                case "DefaultAzure":
                case "Interactive":
                case "DeviceCode":
                    existing.UserName = null;
                    existing.Password = null;
                    existing.ClientId = null;
                    existing.ClientSecret = null;
                    existing.TenantId = updated.TenantId;
                    existing.CertificateThumbprint = null;
                    existing.CertificatePath = null;
                    existing.CertificatePassword = null;
                    existing.CertificateStoreName = null;
                    existing.PacProfile = null;
                    existing.UseProjectEnvironment = updated.UseProjectEnvironment;
                    break;
                case "FromPac":
                    existing.PacProfile = updated.PacProfile;
                    existing.UserName = null;
                    existing.Password = null;
                    existing.ClientId = null;
                    existing.ClientSecret = null;
                    existing.TenantId = null;
                    existing.CertificateThumbprint = null;
                    existing.CertificatePath = null;
                    existing.CertificatePassword = null;
                    existing.CertificateStoreName = null;
                    existing.Url = updated.Url;
                    existing.UseProjectEnvironment = updated.UseProjectEnvironment;
                    break;
            }

            if (updated.UseProjectEnvironment)
            {
                existing.Url = null;
                existing.UserName = null;
                existing.Password = null;
                existing.ClientId = null;
                existing.ClientSecret = null;
                existing.TenantId = null;
                existing.CertificateThumbprint = null;
                existing.CertificatePath = null;
                existing.CertificatePassword = null;
                existing.CertificateStoreName = null;
                existing.PacProfile = null;
            }
        }

        private async Task ClearFormDataAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            comboBoxType.SelectedIndex = 0;
            textboxName.Text = string.Empty;
            textboxUrl.Text = string.Empty;
            textboxClientId.Text = string.Empty;
            textboxClientSecret.Password = string.Empty;
            buttonToggleClientSecret.IsChecked = false;
            textboxTenantId.Text = string.Empty;
            radioCertStore.IsChecked = true;
            textboxCertThumbprint.Text = string.Empty;
            textboxCertPath.Text = string.Empty;
            textboxCertPassword.Password = string.Empty;
            buttonToggleCertPassword.IsChecked = false;
            textboxCertStore.Text = string.Empty;
            textboxUserName.Text = string.Empty;
            textboxPassword.Password = string.Empty;
            buttonTogglePassword.IsChecked = false;
            comboBoxPacProfile.SelectedIndex = -1;
            checkBoxUseProjectEnv.IsChecked = false;
            UpdateProjectEnvPreview();
            UpdateConnectionInputState();
            UpdateConnectionActionState();
        }

        private async Task LoadConnectionsAsync()
        {
            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var devKitConnections = await VsixHelper.GetDevKitConnectionsAsync();

                comboBoxSavedConnection.DisplayMemberPath = null;
                comboBoxSavedConnection.ItemsSource = devKitConnections.CrmConnections;

                if (!string.IsNullOrEmpty(devKitConnections.DefaultCrmConnection))
                {
                    comboBoxSavedConnection.SelectedItem = devKitConnections.CrmConnections
                        .FirstOrDefault(x => x.Name == devKitConnections.DefaultCrmConnection);
                }

                if (comboBoxSavedConnection.SelectedItem == null && comboBoxSavedConnection.Items.Count > 0)
                {
                    comboBoxSavedConnection.SelectedIndex = 0;
                }

                UpdateConnectionActionState();
            }
            catch (Exception ex)
            {
                await VS.MessageBox.ShowErrorAsync($"Failed to load connections: {ex.Message}");
            }
        }

        private async Task<bool> IsValidAsync()
        {
            var selectedType = comboBoxType.SelectedItem as IConnectionTypeMetadata;
            var typeName = selectedType?.Type;

            // Common validation rules (Type and Name always required)
            if (string.IsNullOrWhiteSpace(typeName))
            {
                await VS.MessageBox.ShowErrorAsync(ERROR_SELECT_TYPE);
                comboBoxType.Focus();
                return false;
            }
            if (typeName == "FromPac")
            {
                SyncNameFromSelectedPacProfile();
            }
            else if (string.IsNullOrWhiteSpace(textboxName.Text))
            {
                await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_NAME);
                textboxName.Focus();
                return false;
            }
            // URL validation (skip for FromPac - URL comes from profile)
            if (typeName != "FromPac")
            {
                if (string.IsNullOrWhiteSpace(textboxUrl.Text))
                {
                    await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_URL);
                    textboxUrl.Focus();
                    return false;
                }
            }

            // Type-specific validation
            switch (typeName)
            {
                case "OAuth":
                case "AD":  // AD uses same validation as OAuth
                    if (string.IsNullOrWhiteSpace(textboxUserName.Text))
                    {
                        await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_USERNAME);
                        textboxUserName.Focus();
                        return false;
                    }
                    if (string.IsNullOrWhiteSpace(textboxPassword.Password) &&
                        !(checkBoxUseProjectEnv.IsChecked == true && !string.IsNullOrWhiteSpace(GetProjectEnvironmentValue(ENV_PASSWORD))))
                    {
                        await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_PASSWORD);
                        textboxPassword.Focus();
                        return false;
                    }
                    break;
                case "ClientSecret":
                    if (string.IsNullOrWhiteSpace(textboxClientId.Text))
                    {
                        await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_CLIENT_ID);
                        textboxClientId.Focus();
                        return false;
                    }
                    if (string.IsNullOrWhiteSpace(textboxClientSecret.Password) &&
                        !(checkBoxUseProjectEnv.IsChecked == true && !string.IsNullOrWhiteSpace(GetProjectEnvironmentValue(ENV_CLIENT_SECRET))))
                    {
                        await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_CLIENT_SECRET);
                        textboxClientSecret.Focus();
                        return false;
                    }
                    break;
                case "Certificate":
                    if (string.IsNullOrWhiteSpace(textboxClientId.Text))
                    {
                        await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_CLIENT_ID);
                        textboxClientId.Focus();
                        return false;
                    }
                    if (IsCertificateFileMode())
                    {
                        var hasCertPath = !string.IsNullOrWhiteSpace(textboxCertPath.Text) ||
                            (checkBoxUseProjectEnv.IsChecked == true && !string.IsNullOrWhiteSpace(GetProjectEnvironmentValue(ENV_CERT_PATH)));
                        if (!hasCertPath)
                        {
                            await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_CERT_PATH);
                            textboxCertPath.Focus();
                            return false;
                        }
                    }
                    else
                    {
                        var hasThumbprint = !string.IsNullOrWhiteSpace(textboxCertThumbprint.Text) ||
                            (checkBoxUseProjectEnv.IsChecked == true && !string.IsNullOrWhiteSpace(GetProjectEnvironmentValue(ENV_CERT_THUMBPRINT)));
                        if (!hasThumbprint)
                        {
                            await VS.MessageBox.ShowErrorAsync(ERROR_ENTER_CERT_THUMBPRINT);
                            textboxCertThumbprint.Focus();
                            return false;
                        }
                    }
                    break;
                case "DefaultAzure":
                case "Interactive":
                case "DeviceCode":
                    // Only needs Url - already validated in common rules; TenantId is optional
                    break;
                case "FromPac":
                    if (comboBoxPacProfile.SelectedItem == null || !(comboBoxPacProfile.SelectedItem is PacProfileInfo))
                    {
                        await VS.MessageBox.ShowErrorAsync("Please select a PAC CLI profile");
                        comboBoxPacProfile.Focus();
                        return false;
                    }
                    break;
            }

            // Validate URL format (skip for FromPac - URL comes from profile)
            if (typeName != "FromPac")
            {
                if (!Uri.TryCreate(textboxUrl.Text, UriKind.Absolute, out var uri) || 
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    await VS.MessageBox.ShowErrorAsync("Please enter a valid URL (e.g., https://yourorg.crm.dynamics.com)");
                    textboxUrl.Focus();
                    return false;
                }
            }

            return true;
        }

        private async Task SetUIBusyStateAsync(bool isBusy, bool disableForm = true)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            // Only disable form if disableForm is true (skip for DeviceCode)
            if (disableForm)
            {
                stackPanelForm.IsEnabled = !isBusy;
            }
            progressBar.Visibility = isBusy ? System.Windows.Visibility.Visible : System.Windows.Visibility.Hidden;
        }

        private void CloseDialog(bool result)
        {
            if (IsLoaded && IsVisible)
            {
                DialogResult = result;
            }
            Close();
        }

        private void ComboBoxType_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (comboBoxType.SelectedItem is IConnectionTypeMetadata selectedType)
            {
                // First hide all optional fields
                HideAllOptionalFields();

                // Then show fields based on connection type
                switch (selectedType.Type)
                {
                    case "ClientSecret":
                        ShowClientSecretFields();
                        break;
                    case "Certificate":
                        ShowCertificateFields();
                        break;
                    case "DefaultAzure":
                        ShowDefaultAzureFields();
                        break;
                    case "OAuth":
                    case "AD":  // AD uses same fields as OAuth
                        ShowOAuthFields();
                        break;
                    case "Interactive":
                        ShowInteractiveFields();
                        break;
                    case "DeviceCode":
                        ShowDeviceCodeFields();
                        break;
                    case "FromPac":
                        ShowFromPacFields();
                        break;
                }

                UpdateProjectEnvPreview();
                UpdateConnectionInputState();
            }
        }

        private void ComboBoxPacProfile_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            SyncNameFromSelectedPacProfile();
            UpdateProjectEnvPreview();
        }

        private void CheckBoxUseProjectEnv_Changed(object sender, System.Windows.RoutedEventArgs e)
        {
            UpdateProjectEnvPreview();
        }

        private void UpdateConnectionInputState()
        {
            var hasType = !string.IsNullOrWhiteSpace((comboBoxType?.SelectedItem as IConnectionTypeMetadata)?.Type);
            var isFromPac = string.Equals((comboBoxType?.SelectedItem as IConnectionTypeMetadata)?.Type, "FromPac", StringComparison.Ordinal);

            textboxName.IsEnabled = hasType && !isFromPac;
            textboxUrl.IsEnabled = hasType;
            textboxUserName.IsEnabled = hasType;
            gridPassword.IsEnabled = hasType;
            textboxPassword.IsEnabled = hasType;
            textboxClientId.IsEnabled = hasType;
            gridClientSecret.IsEnabled = hasType;
            textboxClientSecret.IsEnabled = hasType;
            textboxTenantId.IsEnabled = hasType;
            panelCertSource.IsEnabled = hasType;
            textboxCertThumbprint.IsEnabled = hasType;
            gridCertPath.IsEnabled = hasType;
            textboxCertPath.IsEnabled = hasType;
            buttonBrowseCertPath.IsEnabled = hasType;
            gridCertPassword.IsEnabled = hasType;
            textboxCertPassword.IsEnabled = hasType;
            textboxCertStore.IsEnabled = hasType;
            comboBoxPacProfile.IsEnabled = hasType;
            checkBoxUseProjectEnv.IsEnabled = hasType;

            if (!hasType)
            {
                checkBoxUseProjectEnv.IsChecked = false;
                HideAllOptionalFields();
            }

            UpdateConnectionActionState();
            UpdateProjectEnvPreview();
        }

        private void UpdateConnectionActionState()
        {
            var hasType = !string.IsNullOrWhiteSpace((comboBoxType?.SelectedItem as IConnectionTypeMetadata)?.Type);
            buttonCheckConnection.IsEnabled = hasType;
            buttonOK.IsEnabled = comboBoxSavedConnection?.SelectedItem is CrmConnection;
        }

        private void HideAllOptionalFields()
        {
            // DeviceCode fields
            labelDeviceUrl.Visibility = System.Windows.Visibility.Collapsed;
            textboxDeviceUrl.Visibility = System.Windows.Visibility.Collapsed;
            labelDeviceCode.Visibility = System.Windows.Visibility.Collapsed;
            textboxDeviceCode.Visibility = System.Windows.Visibility.Collapsed;

            // OAuth fields
            labelUserName.Visibility = System.Windows.Visibility.Collapsed;
            textboxUserName.Visibility = System.Windows.Visibility.Collapsed;
            labelPassword.Visibility = System.Windows.Visibility.Collapsed;
            gridPassword.Visibility = System.Windows.Visibility.Collapsed;
            buttonTogglePassword.IsChecked = false;

            // ClientSecret / Certificate / TenantId fields
            labelClientId.Visibility = System.Windows.Visibility.Collapsed;
            textboxClientId.Visibility = System.Windows.Visibility.Collapsed;
            labelClientSecret.Visibility = System.Windows.Visibility.Collapsed;
            gridClientSecret.Visibility = System.Windows.Visibility.Collapsed;
            buttonToggleClientSecret.IsChecked = false;
            labelTenantId.Visibility = System.Windows.Visibility.Collapsed;
            textboxTenantId.Visibility = System.Windows.Visibility.Collapsed;
            labelCertSource.Visibility = System.Windows.Visibility.Collapsed;
            panelCertSource.Visibility = System.Windows.Visibility.Collapsed;
            labelCertThumbprint.Visibility = System.Windows.Visibility.Collapsed;
            textboxCertThumbprint.Visibility = System.Windows.Visibility.Collapsed;
            labelCertPath.Visibility = System.Windows.Visibility.Collapsed;
            gridCertPath.Visibility = System.Windows.Visibility.Collapsed;
            labelCertPassword.Visibility = System.Windows.Visibility.Collapsed;
            gridCertPassword.Visibility = System.Windows.Visibility.Collapsed;
            buttonToggleCertPassword.IsChecked = false;
            labelCertStore.Visibility = System.Windows.Visibility.Collapsed;
            textboxCertStore.Visibility = System.Windows.Visibility.Collapsed;

            // PAC Profile fields
            labelPacProfile.Visibility = System.Windows.Visibility.Collapsed;
            comboBoxPacProfile.Visibility = System.Windows.Visibility.Collapsed;

            // Name is hidden only for FromPac because the PAC profile name is the connection name.
            labelName.Visibility = System.Windows.Visibility.Visible;
            textboxName.Visibility = System.Windows.Visibility.Visible;

            // URL field (visible by default, hidden for FromPac)
            labelUrl.Visibility = System.Windows.Visibility.Visible;
            textboxUrl.Visibility = System.Windows.Visibility.Visible;
        }

        private void ShowClientSecretFields()
        {
            labelClientId.Visibility = System.Windows.Visibility.Visible;
            textboxClientId.Visibility = System.Windows.Visibility.Visible;
            labelClientSecret.Visibility = System.Windows.Visibility.Visible;
            gridClientSecret.Visibility = System.Windows.Visibility.Visible;
            labelTenantId.Visibility = System.Windows.Visibility.Visible;
            textboxTenantId.Visibility = System.Windows.Visibility.Visible;
        }

        private void ShowCertificateFields()
        {
            labelClientId.Visibility = System.Windows.Visibility.Visible;
            textboxClientId.Visibility = System.Windows.Visibility.Visible;
            labelTenantId.Visibility = System.Windows.Visibility.Visible;
            textboxTenantId.Visibility = System.Windows.Visibility.Visible;
            labelCertSource.Visibility = System.Windows.Visibility.Visible;
            panelCertSource.Visibility = System.Windows.Visibility.Visible;
            UpdateCertificateSourceFields();
        }

        private bool IsCertificateFileMode()
        {
            return radioCertFile?.IsChecked == true;
        }

        private void UpdateCertificateSourceFields()
        {
            if (labelCertThumbprint == null || labelCertPath == null) return;

            var isFileMode = IsCertificateFileMode();
            var storeVisibility = isFileMode ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
            var fileVisibility = isFileMode ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

            labelCertThumbprint.Visibility = storeVisibility;
            textboxCertThumbprint.Visibility = storeVisibility;
            labelCertStore.Visibility = storeVisibility;
            textboxCertStore.Visibility = storeVisibility;

            labelCertPath.Visibility = fileVisibility;
            gridCertPath.Visibility = fileVisibility;
            labelCertPassword.Visibility = fileVisibility;
            gridCertPassword.Visibility = fileVisibility;
            if (!isFileMode)
            {
                buttonToggleCertPassword.IsChecked = false;
            }
        }

        private void RadioCertSource_Changed(object sender, RoutedEventArgs e)
        {
            if (string.Equals(GetSelectedTypeName(), "Certificate", StringComparison.Ordinal))
            {
                UpdateCertificateSourceFields();
                UpdateProjectEnvPreview();
            }
        }

        private void ButtonBrowseCertPath_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Certificate File",
                Filter = "Certificate files (*.pfx;*.p12;*.pem)|*.pfx;*.p12;*.pem|All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() == true)
            {
                textboxCertPath.Text = dialog.FileName;
            }
        }

        private void ShowDefaultAzureFields()
        {
            labelTenantId.Visibility = System.Windows.Visibility.Visible;
            textboxTenantId.Visibility = System.Windows.Visibility.Visible;
        }

        private void ShowOAuthFields()
        {
            labelUserName.Visibility = System.Windows.Visibility.Visible;
            textboxUserName.Visibility = System.Windows.Visibility.Visible;
            labelPassword.Visibility = System.Windows.Visibility.Visible;
            gridPassword.Visibility = System.Windows.Visibility.Visible;
        }

        private void ShowInteractiveFields()
        {
            labelTenantId.Visibility = System.Windows.Visibility.Visible;
            textboxTenantId.Visibility = System.Windows.Visibility.Visible;
        }

        private void ShowDeviceCodeFields()
        {
            // DeviceCode shows readonly fields for displaying URL and code, plus optional TenantId
            labelDeviceUrl.Visibility = System.Windows.Visibility.Visible;
            textboxDeviceUrl.Visibility = System.Windows.Visibility.Visible;
            textboxDeviceUrl.Text = "Click 'Check Connection' to get URL...";
            labelDeviceCode.Visibility = System.Windows.Visibility.Visible;
            textboxDeviceCode.Visibility = System.Windows.Visibility.Visible;
            textboxDeviceCode.Text = "Waiting for code...";
            labelTenantId.Visibility = System.Windows.Visibility.Visible;
            textboxTenantId.Visibility = System.Windows.Visibility.Visible;
        }

        private void ShowFromPacFields()
        {
            // FromPac uses ComboBox to select PAC CLI profile
            // Hide URL field since it comes from the profile
            labelUrl.Visibility = System.Windows.Visibility.Collapsed;
            textboxUrl.Visibility = System.Windows.Visibility.Collapsed;

            // Show PAC Profile ComboBox
            labelPacProfile.Visibility = System.Windows.Visibility.Visible;
            comboBoxPacProfile.Visibility = System.Windows.Visibility.Visible;
            labelName.Visibility = System.Windows.Visibility.Collapsed;
            textboxName.Visibility = System.Windows.Visibility.Collapsed;

            // Load PAC profiles into ComboBox
            try
            {
                var profiles = PacProfileHelper.GetPacProfiles();
                
                if (profiles.Count > 0)
                {
                    comboBoxPacProfile.ItemsSource = profiles;
                    comboBoxPacProfile.DisplayMemberPath = "DisplayText";
                    comboBoxPacProfile.SelectedIndex = 0;
                    SyncNameFromSelectedPacProfile();
                }
                else
                {
                    // No profiles found - show message
                    comboBoxPacProfile.ItemsSource = null;
                    comboBoxPacProfile.DisplayMemberPath = null;
                    comboBoxPacProfile.Items.Clear();
                    comboBoxPacProfile.Items.Add("No PAC profiles found. Run 'pac auth create' first.");
                    comboBoxPacProfile.SelectedIndex = 0;
                }
            }
            catch (Exception ex)
            {
                comboBoxPacProfile.ItemsSource = null;
                comboBoxPacProfile.DisplayMemberPath = null;
                comboBoxPacProfile.Items.Clear();
                comboBoxPacProfile.Items.Add($"Error loading profiles: {ex.Message}");
                comboBoxPacProfile.SelectedIndex = 0;
            }
        }

        /// <summary>
        /// Clears fields that are not relevant for the connection type.
        /// This ensures clean JSON output and prevents data leakage from connection builders
        /// that may modify the connection object during authentication.
        /// </summary>
        private static void ClearUnusedFieldsForType(CrmConnection connection)
        {
            switch (connection.Type)
            {
                case "ClientSecret":
                    connection.UserName = null;
                    connection.Password = null;
                    connection.CertificateThumbprint = null;
                    connection.CertificatePath = null;
                    connection.CertificatePassword = null;
                    connection.CertificateStoreName = null;
                    connection.PacProfile = null;
                    break;
                case "Certificate":
                    connection.UserName = null;
                    connection.Password = null;
                    connection.ClientSecret = null;
                    connection.PacProfile = null;
                    break;
                case "OAuth":
                case "AD":  // AD uses same fields as OAuth
                    connection.ClientId = null;
                    connection.ClientSecret = null;
                    connection.TenantId = null;
                    connection.CertificateThumbprint = null;
                    connection.CertificatePath = null;
                    connection.CertificatePassword = null;
                    connection.CertificateStoreName = null;
                    connection.PacProfile = null;
                    break;
                case "DefaultAzure":
                case "Interactive":
                case "DeviceCode":
                    connection.UserName = null;
                    connection.Password = null;
                    connection.ClientId = null;
                    connection.ClientSecret = null;
                    connection.CertificateThumbprint = null;
                    connection.CertificatePath = null;
                    connection.CertificatePassword = null;
                    connection.CertificateStoreName = null;
                    connection.PacProfile = null;
                    break;
                case "FromPac":
                    connection.UserName = null;
                    connection.Password = null;
                    connection.ClientId = null;
                    connection.ClientSecret = null;
                    connection.TenantId = null;
                    connection.CertificateThumbprint = null;
                    connection.CertificatePath = null;
                    connection.CertificatePassword = null;
                    connection.CertificateStoreName = null;
                    break;
            }
        }

        private static CrmConnection CreateProjectEnvironmentMarker(CrmConnection connection)
        {
            return new CrmConnection
            {
                Name = connection.Name,
                Type = connection.Type,
                UseProjectEnvironment = true,
                CreatedAt = connection.CreatedAt,
                ModifiedAt = DateTime.UtcNow
            };
        }

        private CrmConnection CreateCrmConnectionFromProjectEnvironment(CrmConnection marker, out string missingVariable)
        {
            missingVariable = null;
            if (marker == null) return null;

            var values = ProjectEnvironment.Read(_projectEnvironmentFilePath);
            var type = ResolveProjectEnvironmentConnectionType(marker, values);
            var connection = new CrmConnection
            {
                Name = marker.Name,
                Type = type,
                UseProjectEnvironment = true
            };

            connection.Type = type;

            if (string.IsNullOrWhiteSpace(connection.Type))
            {
                missingVariable = ENV_AUTH_TYPE;
                return null;
            }

            switch (connection.Type)
            {
                case "ClientSecret":
                    connection.Url = ProjectEnvironment.GetValue(values, ENV_URL);
                    connection.ClientId = ProjectEnvironment.GetValue(values, ENV_CLIENT_ID);
                    connection.ClientSecret = ProjectEnvironment.GetValue(values, ENV_CLIENT_SECRET);
                    connection.TenantId = ProjectEnvironment.GetValue(values, ENV_TENANT_ID);
                    if (string.IsNullOrWhiteSpace(connection.Url)) { missingVariable = ENV_URL; return null; }
                    if (string.IsNullOrWhiteSpace(connection.ClientId)) { missingVariable = ENV_CLIENT_ID; return null; }
                    if (string.IsNullOrWhiteSpace(connection.ClientSecret)) { missingVariable = ENV_CLIENT_SECRET; return null; }
                    break;
                case "Certificate":
                    connection.Url = ProjectEnvironment.GetValue(values, ENV_URL);
                    connection.ClientId = ProjectEnvironment.GetValue(values, ENV_CLIENT_ID);
                    connection.TenantId = ProjectEnvironment.GetValue(values, ENV_TENANT_ID);
                    connection.CertificateThumbprint = ProjectEnvironment.GetValue(values, ENV_CERT_THUMBPRINT);
                    connection.CertificatePath = ProjectEnvironment.GetValue(values, ENV_CERT_PATH);
                    connection.CertificatePassword = ProjectEnvironment.GetValue(values, ENV_CERT_PASSWORD);
                    connection.CertificateStoreName = ProjectEnvironment.GetValue(values, ENV_CERT_STORE);
                    if (string.IsNullOrWhiteSpace(connection.Url)) { missingVariable = ENV_URL; return null; }
                    if (string.IsNullOrWhiteSpace(connection.ClientId)) { missingVariable = ENV_CLIENT_ID; return null; }
                    if (string.IsNullOrWhiteSpace(connection.CertificateThumbprint) &&
                        string.IsNullOrWhiteSpace(connection.CertificatePath))
                    {
                        missingVariable = $"{ENV_CERT_THUMBPRINT} or {ENV_CERT_PATH}";
                        return null;
                    }
                    break;
                case "DefaultAzure":
                case "Interactive":
                case "DeviceCode":
                    connection.Url = ProjectEnvironment.GetValue(values, ENV_URL);
                    connection.TenantId = ProjectEnvironment.GetValue(values, ENV_TENANT_ID);
                    if (string.IsNullOrWhiteSpace(connection.Url)) { missingVariable = ENV_URL; return null; }
                    break;
                case "FromPac":
                    connection.PacProfile = ProjectEnvironment.GetValue(values, ENV_PAC_PROFILE);
                    if (string.IsNullOrWhiteSpace(connection.PacProfile)) { missingVariable = ENV_PAC_PROFILE; return null; }
                    break;
                case "OAuth":
                    connection.Url = ProjectEnvironment.GetValue(values, ENV_URL);
                    connection.UserName = ProjectEnvironment.GetValue(values, ENV_USERNAME);
                    connection.Password = ProjectEnvironment.GetValue(values, ENV_PASSWORD);
                    if (string.IsNullOrWhiteSpace(connection.Url)) { missingVariable = ENV_URL; return null; }
                    if (string.IsNullOrWhiteSpace(connection.UserName)) { missingVariable = ENV_USERNAME; return null; }
                    if (string.IsNullOrWhiteSpace(connection.Password)) { missingVariable = ENV_PASSWORD; return null; }
                    break;
                case "AD":
                    connection.Url = ProjectEnvironment.GetValue(values, ENV_URL);
                    connection.UserName = ProjectEnvironment.GetValue(values, ENV_USERNAME);
                    connection.Password = ProjectEnvironment.GetValue(values, ENV_PASSWORD);
                    if (string.IsNullOrWhiteSpace(connection.Url)) { missingVariable = ENV_URL; return null; }
                    if (string.IsNullOrWhiteSpace(connection.UserName)) { missingVariable = ENV_USERNAME; return null; }
                    if (string.IsNullOrWhiteSpace(connection.Password)) { missingVariable = ENV_PASSWORD; return null; }
                    break;
            }

            return connection;
        }

        private static string ResolveProjectEnvironmentConnectionType(CrmConnection marker, IDictionary<string, string> values)
        {
            var markerType = NormalizeProjectEnvironmentConnectionType(marker?.Type);
            if (!string.IsNullOrWhiteSpace(markerType)) return markerType;

            var nameType = ResolveProjectEnvironmentConnectionTypeFromName(marker?.Name);
            if (!string.IsNullOrWhiteSpace(nameType)) return nameType;

            var envAuthType = NormalizeProjectEnvironmentConnectionType(ProjectEnvironment.GetValue(values, ENV_AUTH_TYPE));
            if (!string.IsNullOrWhiteSpace(envAuthType)) return envAuthType;

            return InferProjectEnvironmentConnectionType(values);
        }

        private static string ResolveProjectEnvironmentConnectionTypeFromName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            var compactName = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            if (compactName.Contains("CLIENTSECRET")) return "ClientSecret";
            if (compactName.Contains("CERTIFICATE") || HasNameToken(name, "CERT")) return "Certificate";
            if (compactName.Contains("DEFAULTAZURE")) return "DefaultAzure";
            if (compactName.Contains("FROMPAC") || HasNameToken(name, "PAC")) return "FromPac";
            if (HasNameToken(name, "AD")) return "AD";
            if (compactName.Contains("OAUTH") || HasNameToken(name, "AUTH")) return "OAuth";

            return null;
        }

        private static string InferProjectEnvironmentConnectionType(IDictionary<string, string> values)
        {
            var hasClientSecret = HasProjectEnvironmentValue(values, ENV_URL) &&
                                  HasProjectEnvironmentValue(values, ENV_CLIENT_ID) &&
                                  HasProjectEnvironmentValue(values, ENV_CLIENT_SECRET);
            var hasCertificate = HasProjectEnvironmentValue(values, ENV_URL) &&
                                 HasProjectEnvironmentValue(values, ENV_CLIENT_ID) &&
                                 (HasProjectEnvironmentValue(values, ENV_CERT_THUMBPRINT) ||
                                  HasProjectEnvironmentValue(values, ENV_CERT_PATH));
            var hasOAuthOrAd = HasProjectEnvironmentValue(values, ENV_URL) &&
                               HasProjectEnvironmentValue(values, ENV_USERNAME) &&
                               HasProjectEnvironmentValue(values, ENV_PASSWORD);
            var hasFromPac = HasProjectEnvironmentValue(values, ENV_PAC_PROFILE);

            var matches = new List<string>();
            if (hasClientSecret) matches.Add("ClientSecret");
            if (hasCertificate) matches.Add("Certificate");
            if (hasOAuthOrAd) matches.Add("OAuth");
            if (hasFromPac) matches.Add("FromPac");

            return matches.Count == 1 ? matches[0] : null;
        }

        private static string NormalizeProjectEnvironmentConnectionType(string type)
        {
            if (string.IsNullOrWhiteSpace(type)) return null;

            switch (type.Trim().ToUpperInvariant())
            {
                case "CLIENTSECRET":
                case "CLIENT_SECRET":
                case "CLIENT SECRET":
                    return "ClientSecret";
                case "CERTIFICATE":
                case "CLIENTCERTIFICATE":
                case "CLIENT_CERTIFICATE":
                case "CLIENT CERTIFICATE":
                    return "Certificate";
                case "DEFAULTAZURE":
                case "DEFAULT_AZURE":
                case "DEFAULT AZURE":
                case "DEFAULTAZURECREDENTIAL":
                    return "DefaultAzure";
                case "OAUTH":
                case "AUTH":
                    return "OAuth";
                case "AD":
                    return "AD";
                case "FROMPAC":
                case "FROM_PAC":
                case "FROM PAC":
                case "PAC":
                    return "FromPac";
                case "INTERACTIVE":
                    return "Interactive";
                case "DEVICECODE":
                case "DEVICE_CODE":
                case "DEVICE CODE":
                    return "DeviceCode";
                default:
                    return null;
            }
        }

        private static bool HasProjectEnvironmentValue(IDictionary<string, string> values, string name)
        {
            return !string.IsNullOrWhiteSpace(ProjectEnvironment.GetValue(values, name));
        }

        private static bool HasNameToken(string name, params string[] tokens)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;

            var parts = name.Split(new[] { ' ', '.', '-', '_', '[', ']', '(', ')', '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Any(part => tokens.Any(token => string.Equals(part, token, StringComparison.OrdinalIgnoreCase)));
        }

        private void SaveProjectEnvironment(CrmConnection connection)
        {
            EnsureProjectEnvironmentFile();

            var values = new Dictionary<string, string>
            {
                [ENV_AUTH_TYPE] = connection.Type
            };

            switch (connection.Type)
            {
                case "ClientSecret":
                    values[ENV_URL] = connection.Url;
                    values[ENV_CLIENT_ID] = connection.ClientId;
                    values[ENV_CLIENT_SECRET] = connection.ClientSecret;
                    if (!string.IsNullOrWhiteSpace(connection.TenantId))
                        values[ENV_TENANT_ID] = connection.TenantId;
                    break;
                case "Certificate":
                    values[ENV_URL] = connection.Url;
                    values[ENV_CLIENT_ID] = connection.ClientId;
                    if (!string.IsNullOrWhiteSpace(connection.TenantId))
                        values[ENV_TENANT_ID] = connection.TenantId;
                    if (!string.IsNullOrWhiteSpace(connection.CertificateThumbprint))
                        values[ENV_CERT_THUMBPRINT] = connection.CertificateThumbprint;
                    if (!string.IsNullOrWhiteSpace(connection.CertificatePath))
                        values[ENV_CERT_PATH] = connection.CertificatePath;
                    if (!string.IsNullOrWhiteSpace(connection.CertificatePassword))
                        values[ENV_CERT_PASSWORD] = connection.CertificatePassword;
                    if (!string.IsNullOrWhiteSpace(connection.CertificateStoreName))
                        values[ENV_CERT_STORE] = connection.CertificateStoreName;
                    break;
                case "DefaultAzure":
                    values[ENV_URL] = connection.Url;
                    if (!string.IsNullOrWhiteSpace(connection.TenantId))
                        values[ENV_TENANT_ID] = connection.TenantId;
                    break;
                case "Interactive":
                case "DeviceCode":
                    values[ENV_URL] = connection.Url;
                    if (!string.IsNullOrWhiteSpace(connection.ClientId))
                        values[ENV_CLIENT_ID] = connection.ClientId;
                    if (!string.IsNullOrWhiteSpace(connection.TenantId))
                        values[ENV_TENANT_ID] = connection.TenantId;
                    break;
                case "FromPac":
                    values[ENV_PAC_PROFILE] = connection.PacProfile;
                    break;
                case "OAuth":
                    values[ENV_URL] = connection.Url;
                    values[ENV_USERNAME] = connection.UserName;
                    values[ENV_PASSWORD] = connection.Password;
                    if (!string.IsNullOrWhiteSpace(connection.ClientId))
                        values[ENV_CLIENT_ID] = connection.ClientId;
                    break;
                case "AD":
                    values[ENV_URL] = connection.Url;
                    values[ENV_USERNAME] = connection.UserName;
                    values[ENV_PASSWORD] = connection.Password;
                    var domain = ExtractDomain(connection.UserName);
                    if (!string.IsNullOrWhiteSpace(domain))
                        values[ENV_DOMAIN] = domain;
                    break;
            }

            ProjectEnvironment.WriteOrUpdate(_projectEnvironmentFilePath, values);
        }

        private void EnsureProjectEnvironmentFile()
        {
            ProjectEnvironment.EnsureFile(Path.GetDirectoryName(_projectEnvironmentFilePath));
        }

        private void UpdateProjectEnvPreview()
        {
            if (textBlockProjectEnvPreview == null) return;

            var selectedTypeName = GetSelectedTypeName();
            if (checkBoxUseProjectEnv?.IsChecked != true || string.IsNullOrWhiteSpace(selectedTypeName))
            {
                textBlockProjectEnvPreview.Visibility = System.Windows.Visibility.Collapsed;
                textBlockProjectEnvPreview.Text = string.Empty;
                return;
            }

            textBlockProjectEnvPreview.Visibility = System.Windows.Visibility.Visible;
            var preview = new List<string>
            {
                $".env={_projectEnvironmentFilePath}",
                $"{ENV_AUTH_TYPE}={selectedTypeName}"
            };

            switch (selectedTypeName)
            {
                case "ClientSecret":
                    preview.Add($"{ENV_URL}={textboxUrl.Text}");
                    preview.Add($"{ENV_CLIENT_ID}={textboxClientId.Text}");
                    preview.Add($"{ENV_CLIENT_SECRET}={(HasProjectValue(textboxClientSecret.Password, ENV_CLIENT_SECRET) ? "[set]" : "[missing]")}");
                    if (!string.IsNullOrWhiteSpace(textboxTenantId.Text))
                        preview.Add($"{ENV_TENANT_ID}={textboxTenantId.Text}");
                    break;
                case "Certificate":
                    preview.Add($"{ENV_URL}={textboxUrl.Text}");
                    preview.Add($"{ENV_CLIENT_ID}={textboxClientId.Text}");
                    if (!string.IsNullOrWhiteSpace(textboxTenantId.Text))
                        preview.Add($"{ENV_TENANT_ID}={textboxTenantId.Text}");
                    if (IsCertificateFileMode())
                    {
                        preview.Add($"{ENV_CERT_PATH}={textboxCertPath.Text}");
                        if (HasProjectValue(textboxCertPassword.Password, ENV_CERT_PASSWORD))
                            preview.Add($"{ENV_CERT_PASSWORD}=[set]");
                    }
                    else
                    {
                        preview.Add($"{ENV_CERT_THUMBPRINT}={textboxCertThumbprint.Text}");
                        if (!string.IsNullOrWhiteSpace(textboxCertStore.Text))
                            preview.Add($"{ENV_CERT_STORE}={textboxCertStore.Text}");
                    }
                    break;
                case "DefaultAzure":
                    preview.Add($"{ENV_URL}={textboxUrl.Text}");
                    if (!string.IsNullOrWhiteSpace(textboxTenantId.Text))
                        preview.Add($"{ENV_TENANT_ID}={textboxTenantId.Text}");
                    break;
                case "Interactive":
                case "DeviceCode":
                    preview.Add($"{ENV_URL}={textboxUrl.Text}");
                    if (!string.IsNullOrWhiteSpace(textboxClientId.Text))
                        preview.Add($"{ENV_CLIENT_ID}={textboxClientId.Text}");
                    if (!string.IsNullOrWhiteSpace(textboxTenantId.Text))
                        preview.Add($"{ENV_TENANT_ID}={textboxTenantId.Text}");
                    break;
                case "FromPac":
                    preview.Add($"{ENV_PAC_PROFILE}={GetSelectedPacProfileName()}");
                    break;
                case "OAuth":
                    preview.Add($"{ENV_URL}={textboxUrl.Text}");
                    preview.Add($"{ENV_USERNAME}={textboxUserName.Text}");
                    preview.Add($"{ENV_PASSWORD}={(HasProjectValue(textboxPassword.Password, ENV_PASSWORD) ? "[set]" : "[missing]")}");
                    break;
                case "AD":
                    preview.Add($"{ENV_URL}={textboxUrl.Text}");
                    preview.Add($"{ENV_USERNAME}={textboxUserName.Text}");
                    preview.Add($"{ENV_PASSWORD}={(HasProjectValue(textboxPassword.Password, ENV_PASSWORD) ? "[set]" : "[missing]")}");
                    var domain = ExtractDomain(textboxUserName.Text);
                    if (!string.IsNullOrWhiteSpace(domain))
                        preview.Add($"{ENV_DOMAIN}={domain}");
                    break;
            }

            textBlockProjectEnvPreview.Text = string.Join(Environment.NewLine, preview);
        }

        private string GetSelectedTypeName()
        {
            return (comboBoxType?.SelectedItem as IConnectionTypeMetadata)?.Type;
        }

        private string GetSelectedPacProfileName()
        {
            return comboBoxPacProfile?.SelectedItem is PacProfileInfo profile ? profile.Identifier : string.Empty;
        }

        private void SyncNameFromSelectedPacProfile()
        {
            if (comboBoxPacProfile?.SelectedItem is PacProfileInfo profile)
            {
                textboxName.Text = profile.ConnectionName;
            }
        }

        private bool HasProjectValue(string fieldValue, string envName)
        {
            return !string.IsNullOrWhiteSpace(fieldValue) ||
                   !string.IsNullOrWhiteSpace(GetProjectEnvironmentValue(envName));
        }

        private string GetProjectEnvironmentValue(string name)
        {
            return ProjectEnvironment.GetValue(ProjectEnvironment.Read(_projectEnvironmentFilePath), name);
        }

        private static string NullIfWhiteSpace(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static string ExtractDomain(string username)
        {
            if (string.IsNullOrWhiteSpace(username) || !username.Contains("\\")) return string.Empty;
            var parts = username.Split('\\');
            return parts.Length == 2 ? parts[0] : string.Empty;
        }

        private sealed class EmptyConnectionTypeMetadata : IConnectionTypeMetadata
        {
            public string Type => string.Empty;
            public string DisplayName => string.Empty;
            public string Description => string.Empty;
            public bool SupportedInVsix => true;
            public IReadOnlyList<ConnectionFieldDefinition> Fields => Array.Empty<ConnectionFieldDefinition>();
        }
    }
}
