using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using ModernUoLauncher.Models;
using ModernUoLauncher.Services;

namespace ModernUoLauncher;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private const string ClientExeName = Distribution.ClientExeName;
    private const string AutoVersionLabel = "Auto (version the pack was converted from)";
    private const string CustomVersionLabel = "Custom…";

    private readonly LauncherConfig _config;
    private readonly ObservableCollection<ShardEntry> _shards;
    private readonly ObservableCollection<string> _versionChoices = new()
    {
        AutoVersionLabel,
        "7.0.118.46",
        "7.0.90.13",
        "7.0.45.65",
        "7.0.23.1",
        "7.0.15.1",
        "7.0.9.4",
        "6.0.14.2",
        "6.0.1.7",
        "5.0.9.1",
        "5.0.8.3",
        "4.0.11e",
        CustomVersionLabel,
    };
    private readonly string _installPath;
    private readonly string _updateUrl;

    private ShardEntry? _selectedShard;
    private Process? _clientProcess;
    private CancellationTokenSource? _installCts;
    private ReleaseManifest? _remoteManifest;
    private string? _remoteBaseUrl;
    private ReleaseManifest? _installedManifest;
    private bool _clientRunning;
    private bool _canLaunch;
    private bool _isInstalling;
    private bool _checkingUpdates;
    private bool _checkingLauncher;
    private bool _updateAvailable;
    private string _clientPath;
    private string _uoPath;
    private string _clientVersion;
    private string _statusText = "";
    private string _updateStatusText = "Check for updates";
    private string _launcherUpdateText = "";
    private string _progressDetail = "";
    private string _primaryLabel = "Launch ModernUO Client";
    private string _installLabel = "Installing client…";
    private bool _primaryEnabled;
    private double _progressValue;
    private Brush _statusBrush = Brushes.Gray;

    public MainWindow()
    {
        _config = LauncherConfigStore.Load();
        _shards = new ObservableCollection<ShardEntry>(_config.Shards ?? new List<ShardEntry>());
        _installPath = ResolveInstallPath(_config.InstallPath);
        _updateUrl = ResolveUpdateUrl(_config.UpdateUrl);
        _clientPath = ResolveClientPath(_config.ClientPath);
        _uoPath = _config.UoPath ?? "";
        _clientVersion = (_config.ClientVersion ?? "").Trim();

        ImportExistingShard();

        InitializeComponent();
        DataContext = this;

        RestoreWindowPlacement();

        VersionCombo.ItemsSource = _versionChoices;
        ShowVersionChoice();

        SelectedShard = _shards.FirstOrDefault(s => s.Id == _config.SelectedShardId) ?? _shards.FirstOrDefault();

        _clientRunning = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ClientExeName)).Length > 0;

        UpdateStatus();
        _ = CheckForUpdatesAsync(silent: true);
    }

    public ObservableCollection<ShardEntry> Shards => _shards;

    private static string ResolveUpdateUrl(string? configured)
    {
        string url = string.IsNullOrWhiteSpace(configured) ? Distribution.DefaultUpdateUrl : configured.Trim();

        // The shipped build still carries the placeholder until the host is known.
        return url.Contains("YOUR-VPS-HOST", StringComparison.OrdinalIgnoreCase) ? string.Empty : url;
    }

    public ShardEntry? SelectedShard
    {
        get => _selectedShard;
        set
        {
            if (ReferenceEquals(_selectedShard, value)) return;

            if (_selectedShard is not null) _selectedShard.PropertyChanged -= Shard_PropertyChanged;

            _selectedShard = value;

            if (_selectedShard is not null) _selectedShard.PropertyChanged += Shard_PropertyChanged;

            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(NoSelection));
            SaveConfig();
            UpdateStatus();
        }
    }

    public bool HasSelection => _selectedShard is not null;

    public bool NoSelection => _selectedShard is null;

    public string ClientPath
    {
        get => _clientPath;
        set
        {
            if (_clientPath == value) return;
            _clientPath = value;
            OnPropertyChanged();
            SaveConfig();
            UpdateStatus();
        }
    }

    public string UoPath
    {
        get => _uoPath;
        set
        {
            if (_uoPath == value) return;
            _uoPath = value;
            OnPropertyChanged();
            SaveConfig();
            UpdateStatus();
        }
    }

    public string ClientVersion
    {
        get => _clientVersion;
        set
        {
            string next = (value ?? "").Trim();

            if (_clientVersion == next) return;

            _clientVersion = next;
            OnPropertyChanged();
            SaveConfig();
            UpdateStatus();
        }
    }

    private void ShowVersionChoice()
    {
        string choice = string.IsNullOrWhiteSpace(_clientVersion)
            ? AutoVersionLabel
            : _versionChoices.Contains(_clientVersion)
                ? _clientVersion
                : CustomVersionLabel;

        VersionCombo.SelectedItem = choice;
        CustomVersionBox.Visibility = choice == CustomVersionLabel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void VersionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VersionCombo.SelectedItem is not string choice) return;

        if (choice == CustomVersionLabel)
        {
            bool wasHidden = CustomVersionBox.Visibility != Visibility.Visible;

            CustomVersionBox.Visibility = Visibility.Visible;

            if (wasHidden && IsLoaded) CustomVersionBox.Focus();

            return;
        }

        CustomVersionBox.Visibility = Visibility.Collapsed;
        ClientVersion = choice == AutoVersionLabel ? "" : choice;
    }

    public bool IsClientRunning
    {
        get => _clientRunning;
        private set
        {
            if (_clientRunning == value) return;
            _clientRunning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanDownloadStandalone));
            RefreshPrimary();
        }
    }

    public bool IsInstalling
    {
        get => _isInstalling;
        private set
        {
            if (_isInstalling == value) return;
            _isInstalling = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanCheckUpdates));
            OnPropertyChanged(nameof(CanDownloadStandalone));
            RefreshPrimary();
        }
    }

    public bool CanCheckUpdates => !_isInstalling && !_checkingUpdates && !_clientRunning;

    public bool CanDownloadStandalone => !_isInstalling && !_clientRunning && !string.IsNullOrWhiteSpace(_updateUrl);

    public bool CanLaunch
    {
        get => _canLaunch;
        private set
        {
            if (_canLaunch == value) return;
            _canLaunch = value;
            OnPropertyChanged();
        }
    }

    public string PrimaryLabel
    {
        get => _primaryLabel;
        private set
        {
            if (_primaryLabel == value) return;
            _primaryLabel = value;
            OnPropertyChanged();
        }
    }

    public bool PrimaryEnabled
    {
        get => _primaryEnabled;
        private set
        {
            if (_primaryEnabled == value) return;
            _primaryEnabled = value;
            OnPropertyChanged();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value) return;
            _statusText = value;
            OnPropertyChanged();
        }
    }

    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set
        {
            if (_updateStatusText == value) return;
            _updateStatusText = value;
            OnPropertyChanged();
        }
    }

    public string LauncherUpdateText
    {
        get => _launcherUpdateText;
        private set
        {
            if (_launcherUpdateText == value) return;
            _launcherUpdateText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasLauncherUpdate));
        }
    }

    public bool HasLauncherUpdate => _launcherUpdateText.Length > 0;

    public string ProgressDetail
    {
        get => _progressDetail;
        private set
        {
            if (_progressDetail == value) return;
            _progressDetail = value;
            OnPropertyChanged();
        }
    }

    public double ProgressValue
    {
        get => _progressValue;
        private set
        {
            if (Math.Abs(_progressValue - value) < 0.01) return;
            _progressValue = value;
            OnPropertyChanged();
        }
    }

    public Brush StatusBrush
    {
        get => _statusBrush;
        private set
        {
            if (ReferenceEquals(_statusBrush, value)) return;
            _statusBrush = value;
            OnPropertyChanged();
        }
    }

    public string VersionText => $"v{Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"}";

    private void AddShard_Click(object sender, RoutedEventArgs e)
    {
        var shard = new ShardEntry { Name = "New shard" };
        _shards.Add(shard);
        SelectedShard = shard;
        ShardList.ScrollIntoView(shard);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void RemoveShard_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedShard is null) return;

        MessageBoxResult answer = MessageBox.Show(
            this,
            $"Remove \"{_selectedShard.DisplayName}\" from the list?",
            "Remove shard",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        int index = _shards.IndexOf(_selectedShard);
        _shards.Remove(_selectedShard);
        SelectedShard = _shards.Count == 0 ? null : _shards[Math.Min(index, _shards.Count - 1)];
    }

    private void BrowseClient_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select cuo.exe",
            Filter = "ModernUO client (cuo.exe)|cuo.exe|Executables (*.exe)|*.exe",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true) ClientPath = dialog.FileName;
    }

    private void BrowseUo_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select your Ultima Online files folder",
        };

        if (dialog.ShowDialog(this) == true) UoPath = dialog.FolderName;
    }

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (IsInstalling) return;

        if (!File.Exists(_clientPath) || _updateAvailable)
        {
            await InstallOrUpdateAsync();
            return;
        }

        Launch_Click(sender, e);
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(silent: false);
    }

    private void CancelInstall_Click(object sender, RoutedEventArgs e)
    {
        _installCts?.Cancel();
    }

    private async void Launch_Click(object sender, RoutedEventArgs e)
    {
        if (!CanLaunch || _selectedShard is null) return;

        try
        {
            ClientSettings.Apply(
                _clientPath,
                _selectedShard,
                string.IsNullOrWhiteSpace(_uoPath) ? null : _uoPath,
                FindPack(_clientPath, _uoPath),
                string.IsNullOrWhiteSpace(_clientVersion) ? null : _clientVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowError("Could not update settings.json", ex);
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _clientPath,
                WorkingDirectory = Path.GetDirectoryName(_clientPath) ?? AppContext.BaseDirectory,
                // The client is started directly so the launcher keeps a handle to
                // it; ActivateClientWindow then hands it the foreground before the
                // launcher minimizes. A client that starts behind another window
                // is paced by the compositor and shows roughly half the fps it
                // reaches once focused, even though its draw work is unchanged.
                UseShellExecute = false,
            };

            Process? process = Process.Start(startInfo);

            if (process is null)
            {
                SetStatus("The client did not start.", "ErrorBrush");
                return;
            }

            _clientProcess = process;
            process.EnableRaisingEvents = true;
            process.Exited += ClientProcess_Exited;

            IsClientRunning = true;
            ActivateClientWindow(process);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            ShowError("Could not start cuo.exe", ex);
        }
    }

    /// <summary>
    /// Hands the foreground to the game window before the launcher minimizes.
    /// A client that starts behind another window is paced by the compositor:
    /// it measures roughly half the fps it reaches once the window is focused,
    /// even though its draw work is unchanged.
    /// </summary>
    private void ActivateClientWindow(Process process)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        int attempts = 0;

        timer.Tick += (_, _) =>
        {
            attempts++;

            try
            {
                process.Refresh();
                IntPtr handle = process.MainWindowHandle;

                if (handle != IntPtr.Zero)
                {
                    timer.Stop();

                    if (IsIconic(handle))
                    {
                        ShowWindow(handle, SW_RESTORE);
                    }
                    else
                    {
                        ShowWindow(handle, SW_SHOW);
                    }

                    // SetForegroundWindow can be refused while another app owns
                    // the foreground; the Alt-Tab path is the fallback that is not.
                    BringWindowToTop(handle);
                    SetForegroundWindow(handle);
                    SwitchToThisWindow(handle, true);

                    WindowState = WindowState.Minimized;

                    return;
                }
            }
            catch (InvalidOperationException)
            {
                // The client exited before it ever showed a window.
                timer.Stop();
                WindowState = WindowState.Minimized;

                return;
            }

            if (attempts >= 50)
            {
                timer.Stop();
                WindowState = WindowState.Minimized;
            }
        };

        timer.Start();
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;

    private void ClientProcess_Exited(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (ReferenceEquals(sender, _clientProcess)) _clientProcess = null;

            IsClientRunning = false;

            if (WindowState == WindowState.Minimized)
            {
                Show();
                WindowState = WindowState.Normal;
                Activate();
            }
        });
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_checkingUpdates || _isInstalling) return;

        string url = _updateUrl;

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            UpdateStatusText = "No update source configured";
            return;
        }

        _checkingUpdates = true;
        OnPropertyChanged(nameof(CanCheckUpdates));

        if (!silent) UpdateStatusText = "Checking for updates…";

        try
        {
            ManifestSource source = await ClientUpdater.FetchManifestAsync(url, CancellationToken.None);
            ReleaseManifest manifest = source.Manifest;
            _remoteManifest = manifest;
            _remoteBaseUrl = source.BaseUrl;
            _installedManifest = ClientUpdater.ReadInstalled(_installPath);

            long pending = ClientUpdater.PendingBytes(manifest, _installedManifest);

            if (IsManagedClient)
            {
                _updateAvailable = pending > 0;
                UpdateStatusText = _updateAvailable
                    ? $"Update available · {manifest.Version} · {FormatBytes(pending)}"
                    : $"Up to date · {manifest.Version}";
            }
            else if (!File.Exists(_clientPath))
            {
                _updateAvailable = false;
                UpdateStatusText = $"Not installed · {FormatBytes(pending)} · {manifest.Version}";
            }
            else
            {
                _updateAvailable = false;
                UpdateStatusText = "Local client build · updates disabled";
            }
        }
        catch (Exception ex)
        {
            _updateAvailable = false;
            UpdateStatusText = silent ? "Update check failed" : "Update check failed: " + ex.Message;
        }
        finally
        {
            _checkingUpdates = false;
            OnPropertyChanged(nameof(CanCheckUpdates));
            RefreshPrimary();
        }

        await CheckLauncherUpdateAsync();
    }

    // Runs alongside the client check but never blocks it: the launcher only
    // stages its own update and swaps it in before the next launch.
    private async Task CheckLauncherUpdateAsync()
    {
        if (_checkingLauncher || _isInstalling) return;

        _checkingLauncher = true;

        try
        {
            LauncherManifest? manifest = await SelfUpdater.FetchAsync(_updateUrl, CancellationToken.None);

            if (manifest is null || !await SelfUpdater.NeedsUpdateAsync(manifest, CancellationToken.None)) return;

            LauncherUpdateText = $"Updating launcher to {manifest.Version}…";

            var progress = new Progress<LauncherDownloadProgress>(p =>
                LauncherUpdateText = $"Updating launcher… {FormatBytes(p.DownloadedBytes)} of {FormatBytes(p.TotalBytes)}");

            await SelfUpdater.StageAsync(manifest, _updateUrl, progress, CancellationToken.None);

            LauncherUpdateText = $"Launcher {manifest.Version} is ready — it installs the next time you open the launcher.";
        }
        catch (Exception)
        {
            LauncherUpdateText = "";
        }
        finally
        {
            _checkingLauncher = false;
        }
    }

    private async Task InstallOrUpdateAsync()
    {
        string url = _updateUrl;

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            ShowError("No update source configured", new InvalidOperationException(
                "Set updateUrl in launcher.json to the address that hosts latest.json."));
            return;
        }

        try
        {
            if (_remoteManifest is null)
            {
                ManifestSource source = await ClientUpdater.FetchManifestAsync(url, CancellationToken.None);
                _remoteManifest = source.Manifest;
                _remoteBaseUrl = source.BaseUrl;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            ShowError("Could not reach the update server", ex);
            return;
        }

        ReleaseManifest manifest = _remoteManifest;
        _installCts = new CancellationTokenSource();

        _installLabel = "Installing client…";
        IsInstalling = true;
        ProgressValue = 0;
        ProgressDetail = "Preparing…";

        var progress = CreateProgressReporter();

        try
        {
            await ClientUpdater.InstallAsync(manifest, _remoteBaseUrl ?? url, _installPath, progress, _installCts.Token);

            _installedManifest = ClientUpdater.ReadInstalled(_installPath);
            _updateAvailable = false;
            UpdateStatusText = $"Up to date · {manifest.Version}";
            ClientPath = Path.Combine(_installPath, ClientExeName);
            SetStatus("Client installed.", "OkBrush");
        }
        catch (OperationCanceledException)
        {
            SetStatus("Download cancelled.", "WarnBrush");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowError("Client download failed", ex);
        }
        finally
        {
            _installCts?.Dispose();
            _installCts = null;
            IsInstalling = false;
            ProgressValue = 0;
            ProgressDetail = "";
            RefreshPrimary();
        }
    }

    private Progress<InstallProgress> CreateProgressReporter()
    {
        long lastBytes = 0;
        long lastTick = Environment.TickCount64;

        return new Progress<InstallProgress>(report =>
        {
            if (report.TotalBytes > 0)
                ProgressValue = Math.Clamp(report.DownloadedBytes / (double)report.TotalBytes * 100.0, 0, 100);

            long now = Environment.TickCount64;
            double elapsed = (now - lastTick) / 1000.0;
            string speed = "";

            if (elapsed >= 0.4)
            {
                double rate = (report.DownloadedBytes - lastBytes) / elapsed;
                lastBytes = report.DownloadedBytes;
                lastTick = now;

                if (rate > 0) speed = " · " + FormatBytes((long)rate) + "/s";
            }

            ProgressDetail = (report.Verifying ? "Verifying " : "Downloading ")
                             + report.CurrentFile
                             + " · "
                             + FormatBytes(report.DownloadedBytes)
                             + " / "
                             + FormatBytes(report.TotalBytes)
                             + speed;
        });
    }

    private async void DownloadStandalone_Click(object sender, RoutedEventArgs e)
    {
        if (IsInstalling) return;

        if (string.IsNullOrWhiteSpace(_updateUrl))
        {
            ShowError("No update source configured", new InvalidOperationException(
                "Set updateUrl in launcher.json to the address that hosts latest.json."));
            return;
        }

        var dialog = new OpenFolderDialog { Title = "Choose where to put the standalone copy" };

        if (dialog.ShowDialog(this) != true) return;

        string target = Path.Combine(dialog.FolderName, Distribution.StandaloneFolderName);

        if (SamePath(target, _installPath))
        {
            MessageBox.Show(this,
                "That folder is the launcher's own client folder. Use the main button to install or update it.",
                "Standalone copy", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (Directory.Exists(target)
            && !File.Exists(Path.Combine(target, ClientExeName))
            && Directory.EnumerateFileSystemEntries(target).Any())
        {
            MessageBoxResult answer = MessageBox.Show(this,
                $"\"{target}\" already has files in it and does not look like a ModernUO client. Install there anyway?",
                "Standalone copy", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes) return;
        }

        await InstallStandaloneAsync(target);
    }

    private async Task InstallStandaloneAsync(string target)
    {
        string url = _updateUrl;

        try
        {
            if (_remoteManifest is null)
            {
                ManifestSource source = await ClientUpdater.FetchManifestAsync(url, CancellationToken.None);
                _remoteManifest = source.Manifest;
                _remoteBaseUrl = source.BaseUrl;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
        {
            ShowError("Could not reach the update server", ex);
            return;
        }

        ReleaseManifest manifest = _remoteManifest;
        _installCts = new CancellationTokenSource();

        _installLabel = "Downloading standalone copy…";
        IsInstalling = true;
        ProgressValue = 0;
        ProgressDetail = "Preparing…";

        try
        {
            await ClientUpdater.InstallAsync(manifest, _remoteBaseUrl ?? url, target, CreateProgressReporter(), _installCts.Token);

            string clientExe = Path.Combine(target, ClientExeName);
            string? packRoot = FindPack(clientExe);
            bool configured = false;

            if (_selectedShard is not null
                && !string.IsNullOrWhiteSpace(_selectedShard.Host)
                && _selectedShard.Port is >= 1 and <= 65535)
            {
                try
                {
                    ClientSettings.Apply(
                        clientExe,
                        _selectedShard,
                        string.IsNullOrWhiteSpace(_uoPath) ? null : _uoPath,
                        packRoot,
                        string.IsNullOrWhiteSpace(_clientVersion) ? null : _clientVersion);

                    configured = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // The copy is still usable; the client asks for details on first run.
                }
            }

            SetStatus("Standalone copy installed.", "OkBrush");

            MessageBox.Show(this,
                $"The standalone client is in:\n{target}\n\nRun cuo.exe from that folder. The launcher does not update this copy."
                + (configured ? $"\n\nsettings.json is set to {_selectedShard!.DisplayName}." : ""),
                "Standalone copy", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Download cancelled.", "WarnBrush");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowError("Standalone download failed", ex);
        }
        finally
        {
            _installCts?.Dispose();
            _installCts = null;
            IsInstalling = false;
            ProgressValue = 0;
            ProgressDetail = "";
            RefreshPrimary();
        }
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Window_StateChanged(object sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;

        MaximizeGlyph.Data = Geometry.Parse(maximized
            ? "M0,2.5 H6.5 V9 H0 Z M3,0 H9 V6.5 H3 Z"
            : "M0.5,0.5 H8.5 V8.5 H0.5 Z");

        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";

        WindowChrome? chrome = WindowChrome.GetWindowChrome(this);

        if (chrome is not null) chrome.CornerRadius = new CornerRadius(maximized ? 0 : 10);
    }

    private void RestoreWindowPlacement()
    {
        double width = _config.WindowWidth ?? 0;
        double height = _config.WindowHeight ?? 0;

        if (width > 0 && height > 0)
        {
            Width = Math.Max(MinWidth, width);
            Height = Math.Max(MinHeight, height);
        }

        // A window sized on a bigger monitor must still fit this one.
        Rect work = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(MinWidth, work.Width - 48));
        Height = Math.Min(Height, Math.Max(MinHeight, work.Height - 48));

        if (_config.WindowMaximized == true) WindowState = WindowState.Maximized;
    }

    private void CaptureWindowPlacement()
    {
        // RestoreBounds is empty until the window has been shown; keep the
        // previous saved size in that case.
        Rect bounds = RestoreBounds;

        if (bounds.Width > 0 && bounds.Height > 0)
        {
            _config.WindowWidth = bounds.Width;
            _config.WindowHeight = bounds.Height;
        }

        _config.WindowMaximized = WindowState == WindowState.Maximized;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _installCts?.Cancel();
        SaveConfig();
        base.OnClosing(e);
    }

    private void Shard_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SaveConfig();
        UpdateStatus();
    }

    private bool IsManagedClient
    {
        get
        {
            if (!File.Exists(_clientPath)) return false;

            string root = Path.GetFullPath(_installPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            return Path.GetFullPath(_clientPath).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void UpdateStatus()
    {
        if (_clientRunning)
        {
            SetStatus("The client is already running.", "WarnBrush");
        }
        else if (_selectedShard is null)
        {
            SetStatus("Add a shard to get started.", "TextMutedBrush");
        }
        else if (string.IsNullOrWhiteSpace(_selectedShard.Host))
        {
            SetStatus("Enter the server address (IP or host name).", "WarnBrush");
        }
        else if (!ClientSettings.IsConnectableHost(_selectedShard.Host))
        {
            SetStatus("The server address isn't valid — check for commas, spaces or a stray path.", "WarnBrush");
        }
        else if (_selectedShard.Port is < 1 or > 65535)
        {
            SetStatus("Port must be between 1 and 65535.", "WarnBrush");
        }
        else if (!File.Exists(_clientPath))
        {
            SetStatus("The client is not installed yet.", "WarnBrush");
        }
        else if (FindPack(_clientPath, _uoPath) is null)
        {
            SetStatus("No asset pack beside cuo.exe — the client cannot start without one.", "WarnBrush");
        }
        else if (!string.IsNullOrWhiteSpace(_uoPath) && !Directory.Exists(_uoPath))
        {
            SetStatus("The UO files folder does not exist.", "WarnBrush");
        }
        else if (!ClientSettings.IsVersionText(_clientVersion))
        {
            SetStatus("UO version isn't valid — use something like 7.0.90.13.", "WarnBrush");
        }
        else
        {
            // The pack supplies art, maps, statics, tiledata and hues; the UO folder only feeds the
            // few remaining loose-file reads, so it shows as context rather than as a blocker.
            string? pack = FindPack(_clientPath, _uoPath);
            string notes = "";

            if (string.IsNullOrWhiteSpace(_uoPath))
                notes += "  ·  no UO folder set, so loose files come from the client's own folder";
            else if (!HasTileData(_uoPath))
                notes += "  ·  no tiledata.mul in the UO folder (the pack supplies it)";

            if (string.IsNullOrWhiteSpace(_clientVersion) && ClientSettings.PackVersion(pack) is string packVersion)
                notes += "  ·  UO version " + packVersion + " from the pack";

            SetStatus("Ready to launch." + notes, "OkBrush");
        }

        CanLaunch = !_clientRunning
                    && !_isInstalling
                    && _selectedShard is not null
                    && ClientSettings.IsConnectableHost(_selectedShard.Host)
                    && _selectedShard.Port is >= 1 and <= 65535
                    && File.Exists(_clientPath)
                    && FindPack(_clientPath, _uoPath) is not null
                    && (string.IsNullOrWhiteSpace(_uoPath) || Directory.Exists(_uoPath))
                    && ClientSettings.IsVersionText(_clientVersion);

        RefreshPrimary();
    }

    private void RefreshPrimary()
    {
        bool needsClientWork = !File.Exists(_clientPath) || _updateAvailable;

        PrimaryLabel = _isInstalling
            ? _installLabel
            : needsClientWork
                ? (_updateAvailable ? "Update client" : "Download & install client")
                : "Launch ModernUO Client";

        PrimaryEnabled = !_isInstalling
                         && !_clientRunning
                         && (needsClientWork ? !string.IsNullOrWhiteSpace(_updateUrl) : CanLaunch);
    }

    private void SetStatus(string text, string brushKey)
    {
        StatusText = text;
        StatusBrush = (Brush)FindResource(brushKey);
    }

    private void ShowError(string title, Exception exception)
    {
        SetStatus(exception.Message, "ErrorBrush");
        MessageBox.Show(this, exception.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void SaveConfig()
    {
        CaptureWindowPlacement();
        _config.Shards = _shards.ToList();
        _config.ClientPath = _clientPath;
        _config.UoPath = _uoPath;
        _config.ClientVersion = _clientVersion;
        _config.InstallPath = _installPath;
        _config.UpdateUrl = _updateUrl;
        _config.SelectedShardId = _selectedShard?.Id;
        LauncherConfigStore.Save(_config);
    }

    private void ImportExistingShard()
    {
        if (_shards.Count > 0 || !File.Exists(_clientPath)) return;

        ClientSettingsSnapshot? snapshot = ClientSettings.TryRead(_clientPath);

        if (snapshot is null) return;

        if (string.IsNullOrWhiteSpace(_uoPath)) _uoPath = snapshot.UoDirectory ?? "";

        if (string.IsNullOrWhiteSpace(_clientVersion)) _clientVersion = snapshot.ClientVersion ?? "";

        if (string.IsNullOrWhiteSpace(snapshot.Ip)) return;

        _shards.Add(new ShardEntry
        {
            Name = string.IsNullOrWhiteSpace(snapshot.LastServerName) ? "My shard" : snapshot.LastServerName!,
            Host = snapshot.Ip,
            Port = snapshot.Port,
        });
    }

    private static string ResolveInstallPath(string? saved)
    {
        if (!string.IsNullOrWhiteSpace(saved)) return saved;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Distribution.InstallFolderName,
            "client");
    }

    private string ResolveClientPath(string? saved)
    {
        string installed = Path.Combine(_installPath, ClientExeName);

        if (File.Exists(installed)) return installed;
        if (!string.IsNullOrWhiteSpace(saved)) return saved;

        return installed;
    }

    private static bool HasTileData(string directory) =>
        File.Exists(Path.Combine(directory, "tiledata.mul"))
        || File.Exists(Path.Combine(directory, "tiledata", "tiledata.json"));

    /// <summary>
    /// The pack a launch will use. The client tries its "pack" setting, then a "pack" folder beside
    /// cuo.exe, then "pack" inside the UO directory, and refuses to start when none of them holds a
    /// manifest.json: the pack is its only source of art, maps, statics, tiledata and hues.
    /// </summary>
    private static string? FindPack(string clientPath, string? uoPath = null)
    {
        foreach (string? root in new[] { Path.GetDirectoryName(clientPath), uoPath })
        {
            if (string.IsNullOrEmpty(root)) continue;

            string candidate = Path.Combine(root, "pack");

            if (File.Exists(Path.Combine(candidate, "manifest.json"))) return candidate;
        }

        return null;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        string format = unit == 0 || value >= 100 ? "0" : "0.0";

        return value.ToString(format, CultureInfo.InvariantCulture) + " " + units[unit];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
