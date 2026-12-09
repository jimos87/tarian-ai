using SE2TARIAN;

namespace Tarian.Companion;

internal sealed partial class Dashboard
{
    private Task UploadPortrait()
    {
        using var picker = new OpenFileDialog { Filter = "Portraits (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg" };
        if (picker.ShowDialog(this) != DialogResult.OK) return Task.CompletedTask;
        try
        {
            using var input = File.OpenRead(picker.FileName);
            if (input.Length > 10 * 1024 * 1024)
            {
                _feedback.Text = "Choose a portrait smaller than 10 MB.";
                return Task.CompletedTask;
            }
            using var source = Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: true);
            const int width = TurnaroundProfile.PortraitWidth, height = TurnaroundProfile.PortraitHeight;
            using var image = new Bitmap(width, height);
            using (var draw = Graphics.FromImage(image))
            {
                draw.Clear(Color.FromArgb(8, 18, 28));
                double scale = Math.Min((double)width / source.Width, (double)height / source.Height);
                int w = Math.Max(1, (int)Math.Round(source.Width * scale));
                int h = Math.Max(1, (int)Math.Round(source.Height * scale));
                draw.DrawImage(source, (width - w) / 2, (height - h) / 2, w, h);
            }
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var color = image.GetPixel(x, y);
                    int offset = (y * width + x) * 4;
                    pixels[offset] = color.B;
                    pixels[offset + 1] = color.G;
                    pixels[offset + 2] = color.R;
                    pixels[offset + 3] = 255;
                }
            TurnaroundProfile.SavePortrait(pixels);
            _feedback.Text = "Portrait saved. Reopen Character & Skills in game to see it.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            _feedback.Text = "The selected portrait could not be opened or saved.";
        }
        return Task.CompletedTask;
    }

    private void AddIdentityWorkspace()
    {
        var profile = TurnaroundProfile.Read();
        var identity = profile.Identity ?? new IdentityDossier();
        var faction = Field(profile.Faction, "Faction name");
        var motto = Field(identity.Motto, "Motto");
        var home = Field(identity.HomePort, "Home port");
        var lore = Field(identity.FactionLore, "Faction lore", paragraph: true);
        var name = Field(identity.Character, "In-game character name");
        var callsign = Field(identity.Callsign, "Callsign");
        var role = Field(identity.Role, "Role or rank");
        var history = Field(identity.CharacterHistory, "Character history", paragraph: true);

        var page = Workspace("Faction & Character", Row(Button("Save profile", Save), Button("Reload saved sheet", Reload), Button("Upload portrait", UploadPortrait),
            Button("Customize faction logo", async () =>
            {
                await CustomizeTurnaround();
                faction.Text = TurnaroundProfile.Read().Faction;
            })));
        var factionFields = Fields(("Faction name", faction), ("Motto", motto), ("Home port", home), ("Faction lore", lore));
        var characterFields = Fields(("In-game name", name), ("Callsign", callsign), ("Role or rank", role), ("Character history", history));
        AddWorkspaceBody(page, SplitCards(TableCard("FACTION", factionFields), TableCard("CHARACTER", characterFields), 50));

        Task Reload()
        {
            var saved = TurnaroundProfile.Read();
            var card = saved.Identity ?? new IdentityDossier();
            faction.Text = saved.Faction;
            name.Text = card.Character;
            callsign.Text = card.Callsign;
            role.Text = card.Role;
            history.Text = card.CharacterHistory;
            lore.Text = card.FactionLore;
            motto.Text = card.Motto;
            home.Text = card.HomePort;
            _feedback.Text = "Saved sheet loaded.";
            return Task.CompletedTask;
        }

        Task Save()
        {
            var draft = new IdentityDossier(name.Text.Trim(), callsign.Text.Trim(), role.Text.Trim(), history.Text.Trim(),
                lore.Text.Trim(), motto.Text.Trim(), home.Text.Trim());
            try
            {
                var latest = TurnaroundProfile.Read();
                draft = draft with { Background = latest.Identity?.Background };
                (latest with { Faction = string.IsNullOrWhiteSpace(faction.Text) ? "Tarian" : faction.Text.Trim(), Identity = draft }).Save();
                _feedback.Text = "Faction and character profile saved.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _feedback.Text = $"Could not save the profile. {error.Message}";
            }
            return Task.CompletedTask;
        }

        static TextBox Field(string value, string label, bool paragraph = false) => new()
        {
            Text = value, AccessibleName = label, Dock = DockStyle.Fill, Multiline = paragraph,
            ScrollBars = paragraph ? ScrollBars.Vertical : ScrollBars.None, MaxLength = paragraph ? 16000 : 100
        };

        static TableLayoutPanel Fields(params (string Label, TextBox Box)[] entries)
        {
            var table = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(7) };
            foreach (var (label, box) in entries)
            {
                int row = table.RowCount;
                table.RowCount += 2;
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                table.RowStyles.Add(new RowStyle(box.Multiline ? SizeType.Percent : SizeType.AutoSize, 100));
                table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 6, 3, 2) }, 0, row);
                table.Controls.Add(box, 0, row + 1);
            }
            return table;
        }
    }
}
