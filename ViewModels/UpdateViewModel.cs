using System.Windows;
using System.Windows.Input;
using ACL_SIM_2.Services.Infrastructure;
using ACL_SIM_2.Services.Updates;

namespace ACL_SIM_2.ViewModels;

/// <summary>"Check for updates" in the Settings window: looks on GitHub, asks, downloads.</summary>
public sealed class UpdateViewModel : ViewModelBase
{
    private readonly Updater _updater;
    private readonly IAppLogger? _logger;
    private readonly CancellationTokenSource _cancel = new();
    private string _status = $"You have version {AppVersion.Text}.";
    private bool _canCheck = true;

    public UpdateViewModel(Updater updater, IAppLogger? logger = null)
    {
        _updater = updater ?? throw new ArgumentNullException(nameof(updater));
        _logger = logger;
        CheckCommand = new RelayCommand(async _ => await CheckAsync());
    }

    public ICommand CheckCommand { get; }

    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    /// <summary>False while a check or a download runs.</summary>
    public bool CanCheck { get => _canCheck; private set => SetProperty(ref _canCheck, value); }

    /// <summary>An update the user wants is downloaded: the app must close and install it.</summary>
    public bool ReadyToInstall { get; private set; }

    /// <summary>Called when <see cref="ReadyToInstall"/> is set.</summary>
    public Action? InstallRequested { get; set; }

    /// <summary>Asks the user (a message box; replaced in tests).</summary>
    internal Func<string, bool> Ask { get; set; } =
        text => MessageBox.Show(text, "Update", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    /// <summary>The folder the app runs from (another one in tests).</summary>
    internal string AppFolder { get; set; } = AppContext.BaseDirectory;

    /// <summary>The window closed: stops a check or a download.</summary>
    public void Cancel() => _cancel.Cancel();

    /// <summary>Never throws: what goes wrong is shown and logged.</summary>
    internal async Task CheckAsync()
    {
        if (!CanCheck) return;
        CanCheck = false;
        var downloading = false;
        try
        {
            Status = "Checking…";
            var latest = await _updater.GetLatestAsync(_cancel.Token);
            if (latest.Version <= AppVersion.Current)
            {
                Status = $"You have the latest version ({AppVersion.Text}).";
                return;
            }

            Status = $"Version {latest.Version} is available. You have {AppVersion.Text}.";
            if (!Ask(Question(latest)) || _cancel.IsCancellationRequested) return;
            if (!Updater.CanWrite(AppFolder))
                throw new UpdateException("ACL-SIM may not change files in its own folder. Move it to another folder (not under Program Files), or install the new version by hand.");

            Status = "Downloading…";
            downloading = true; // a report can still arrive after the end
            var progress = new Progress<int>(percent => { if (downloading) Status = $"Downloading… {percent} %"; });
            await _updater.DownloadAsync(latest, AppFolder, progress, _cancel.Token);
            downloading = false;
            if (_cancel.IsCancellationRequested)
            {
                Updater.DeleteFolder(Updater.WorkFolder(AppFolder));
                return;
            }
            Status = "Installing…";
            _logger?.Log($"[Update] Version {latest.Version} downloaded: closing ACL-SIM to install it");
            ReadyToInstall = true;
            InstallRequested?.Invoke();
        }
        catch (OperationCanceledException) { } // the window closed
        catch (Exception ex)
        {
            downloading = false;
            Status = ex.Message;
            _logger?.Log($"[Update] {ex.Message}");
        }
        finally
        {
            CanCheck = !ReadyToInstall;
        }
    }

    private static string Question(UpdateInfo latest)
    {
        var notes = Updater.ShortNotes(latest.Notes);
        return $"Version {latest.Version} is available. You have {AppVersion.Text}.\n\n"
            + (notes == "" ? "" : notes + "\n\n")
            + "Install it now? Not in flight: ACL-SIM closes, the motors stop, and it starts again by itself. Center the axes again after it.\n\n"
            + "Your settings are kept. Changes you did not save are lost.";
    }
}
