using Avalonia;
using Avalonia.Controls;
using TermFold.Data;

namespace TermFold.Desktop;

public sealed partial class MainWindow
{
    /// <summary>The settings as this window last read or stored them: what differs in <see cref="_settings"/> is its own edit.</summary>
    private AppSettings _savedSettings = new();

    private void LoadSettingsFromStore()
    {
        _settings = _store.LoadSettings();
        _savedSettings = SettingsMerge.Clone(_settings);
    }

    /// <summary>Stores what this window changed since its last read or save. Other windows' changes stay.</summary>
    private void SaveSettings()
    {
        var merged = _store.SaveSettingsChanges(_savedSettings, _settings);
        AdoptSettings(merged);
        TellOtherWindows(merged);
    }

    /// <summary>Stores what differs between two versions of a form, applies it here and tells the other windows.</summary>
    private void SaveSettingsEdit(AppSettings before, AppSettings edited)
    {
        FlushPendingSettings();
        var merged = _store.SaveSettingsChanges(before, edited);
        var previous = _settings;
        _settings = merged;
        _savedSettings = SettingsMerge.Clone(merged);
        ApplySettingsChange(previous, merged, editedHere: true);
        TellOtherWindows(merged);
    }

    private void AdoptSettings(AppSettings merged)
    {
        _savedSettings = SettingsMerge.Clone(merged);
        if (SettingsMerge.Same(_settings, merged))
        {
            return;
        }
        var previous = _settings;
        _settings = merged;
        ApplySettingsChange(previous, merged, editedHere: false);
    }

    private void TellOtherWindows(AppSettings merged)
    {
        foreach (var window in ((App)Application.Current!).Windows.Where(w => w != this).ToArray())
        {
            window.ReceiveSettings(merged);
        }
    }

    private void ReceiveSettings(AppSettings stored)
    {
        // An edit here that waits for its save, such as a sidebar being dragged, is laid over the new settings.
        var merged = SettingsMerge.Apply(_savedSettings, _settings, stored);
        _savedSettings = SettingsMerge.Clone(stored);
        if (SettingsMerge.Same(_settings, merged))
        {
            return;
        }
        var previous = _settings;
        _settings = merged;
        ApplySettingsChange(previous, merged, editedHere: false);
    }
}
