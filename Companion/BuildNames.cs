using System.Text.Json;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private static readonly string NameStore = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tarian AI", "build-names.json");
    private Dictionary<string, string> _buildNames = ReadBuildNames();

    private static Dictionary<string, string> ReadBuildNames()
    {
        try
        {
            return File.Exists(NameStore)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(NameStore)) ?? []
                : [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private string? NameKey(string? buildKey) => _status?.World is { } world &&
        _status.NamingSession is { } session && buildKey is not null ? $"{session}/{world}/{buildKey}" : null;

    private string? BuildName(string? buildKey) => NameKey(buildKey) is { } key ? _buildNames.GetValueOrDefault(key) : null;

    private Choice VesselChoice(Vessel vessel)
    {
        string name = BuildName(vessel.BuildKey) ?? vessel.Name;
        string blocks = vessel.Projected is > 0 ? $" · {vessel.Projected} projected" : "";
        return new(vessel.Id, $"{name}{blocks} · {vessel.DryKg / 1000:N3} t", vessel.BuildKey);
    }

    private Choice TargetChoice(Choice target)
    {
        if (BuildName(target.BuildKey) is not { } alias) return target;
        int details = target.Name.IndexOf(" · ", StringComparison.Ordinal);
        return target with { Name = details < 0 ? alias : alias + target.Name[details..] };
    }

    private Task RenameBuild(ComboBox picker)
    {
        if (picker.SelectedItem is not Choice selected || NameKey(selected.BuildKey) is not { } key)
        {
            _feedback.Text = "Select a scanned target. Naming requires the updated game plugin.";
            return Task.CompletedTask;
        }
        using var dialog = new Form
        {
            Text = "Name build target", ClientSize = new Size(460, 144), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false,
            Padding = new Padding(14), Font = Font
        };
        var label = new Label { Text = "Enter a name. Leave it blank to restore the game label.", Dock = DockStyle.Top, Height = 34 };
        var input = new TextBox { Text = BuildName(selected.BuildKey) ?? "", Dock = DockStyle.Top, MaxLength = 64 };
        var save = new Button { Text = "Save name", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = Row(save, cancel);
        buttons.Dock = DockStyle.Bottom;
        dialog.Controls.AddRange([buttons, input, label]);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        dialog.Shown += (_, _) => { input.Focus(); input.SelectAll(); };
        ApplyTheme(dialog);
        if (dialog.ShowDialog(this) != DialogResult.OK) return Task.CompletedTask;

        string alias = input.Text.Trim();
        if (alias.Length == 0) _buildNames.Remove(key);
        else _buildNames[key] = alias;
        try
        {
            string folder = Path.GetDirectoryName(NameStore)!;
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, $"build-names-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(_buildNames));
                File.Move(temp, NameStore, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _feedback.Text = "Name applied, but the companion could not save it.";
            _displayedQuote = null;
            Apply();
            return Task.CompletedTask;
        }
        _displayedQuote = null;
        Apply();
        _feedback.Text = alias.Length == 0 ? "Game label restored." : $"Saved build name: {alias}";
        return Task.CompletedTask;
    }
}
