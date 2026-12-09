using System.Diagnostics;
using System.Media;

namespace Tarian.Companion;

internal static class StartupBrand
{
    private static Stream? Open(string file) =>
        typeof(StartupBrand).Assembly.GetManifestResourceStream($"Tarian.Branding.{file}");

    internal static Bitmap? LoadEmblem()
    {
        using var resource = Open("TarianEmblem.png");
        if (resource is null) return null;
        using var image = Image.FromStream(resource);
        return new Bitmap(image);
    }

    internal static void Play(bool playSound = true)
    {
        using var video = Open("TarianIntro.frames");
        using var audio = Open("TarianIntro.wav");
        if (video is null || audio is null) return;
        using var reader = new BinaryReader(video);
        if (reader.ReadUInt32() != 0x31505254) return;
        int fps = reader.ReadInt32();
        int count = reader.ReadInt32();
        if (fps is < 1 or > 60 || count is < 1 or > 600) return;
        var frames = new (long Offset, int Size)[count];
        for (int i = 0; i < count; i++)
        {
            int size = reader.ReadInt32();
            if (size <= 0 || size > video.Length - video.Position) return;
            frames[i] = (video.Position, size);
            video.Position += size;
        }

        using var player = new SoundPlayer(audio);
        using var window = new Form
        {
            Text = "Republic Systems · Tarian RP",
            ClientSize = new Size(960, 596),
            MinimumSize = new Size(520, 350),
            StartPosition = FormStartPosition.CenterScreen,
            BackColor = Color.FromArgb(8, 20, 38),
            KeyPreview = true,
            MinimizeBox = false,
            MaximizeBox = false,
            FormBorderStyle = FormBorderStyle.FixedDialog
        };
        using var picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(10, 7, 10, 7) };
        var skip = new Button
        {
            Text = "Skip intro", Dock = DockStyle.Right, Width = 112,
            DialogResult = DialogResult.Cancel, FlatStyle = FlatStyle.Flat, ForeColor = Color.White
        };
        footer.Controls.Add(skip);
        window.Controls.AddRange([picture, footer]);
        window.CancelButton = skip;
        using var timer = new System.Windows.Forms.Timer { Interval = 15 };
        var clock = new Stopwatch();
        int current = -1;
        void Draw(int index)
        {
            if (index == current) return;
            var (offset, size) = frames[index];
            video.Position = offset;
            using var jpeg = new MemoryStream(reader.ReadBytes(size), writable: false);
            using var image = Image.FromStream(jpeg);
            var previous = picture.Image;
            picture.Image = new Bitmap(image);
            previous?.Dispose();
            current = index;
        }

        Draw(0);
        timer.Tick += (_, _) =>
        {
            int next = (int)(clock.Elapsed.TotalSeconds * fps);
            if (next >= frames.Length) window.Close();
            else Draw(next);
        };
        window.Shown += (_, _) =>
        {
            if (playSound)
            {
                try { player.Load(); player.Play(); }
                catch (Exception error) when (error is InvalidOperationException or TimeoutException)
                {
                    // Keep the intro visible if Windows audio is unavailable.
                }
            }
            clock.Start();
            timer.Start();
        };
        try { window.ShowDialog(); }
        finally
        {
            timer.Stop();
            if (playSound) player.Stop();
            picture.Image?.Dispose();
            picture.Image = null;
        }
    }
}
