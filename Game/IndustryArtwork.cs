using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SE2TARIAN.Game;

internal sealed class IndustryArtwork(string name) : Control
{
    private static readonly IBrush White = new SolidColorBrush(Color.Parse("#E9F3FA"));
    private static readonly IBrush Cyan = new SolidColorBrush(Color.Parse("#27C5EA"));
    private static readonly Pen Guide = new(new SolidColorBrush(Color.Parse("#34546A")), .65);
    private static readonly Pen Wire = new(new SolidColorBrush(Color.Parse("#C6DCEB")), 1.2);
    private static readonly Dictionary<string, (Geometry Shape, Geometry Accent)> Icons = new()
    {
        ["Production"] = (Geometry.Parse("M8,3 H16 V7 H8 Z M5,8 H19 V12 H5 Z M3,20 L6,17 H9 L8,19 H16 L15,17 H18 L21,20 V22 H3 Z"),
            Geometry.Parse("M11,13 H13 V15 H16 L12,18 L8,15 H11 Z")),
        ["Construction"] = (Geometry.Parse("M2,8 L13,2 L18,4 L7,10 Z M2,9 L7,11 L18,5 V7 L9,12 V14 L12,15 V16 L7,18 L2,16 V15 L5,16 L7,15 V12 L2,10 Z M10,15 L18,10 L23,12 L15,17 Z M10,16 L15,18 L23,13 V15 L19,17 V20 L21,21 L17,23 L12,21 V20 L15,21 L17,20 V18 L15,19 L10,17 Z"),
            Geometry.Parse("M16,10 L17,7 L18,7 L17,10 Z M18,10 L21,8 L22,9 L19,11 Z")),
        ["Logistics"] = (Geometry.Parse("M2,14 L7,10 H10 L5,14 Z M6,14 L11,10 H14 L9,14 Z M10,14 L15,10 H18 L13,14 Z M14,14 L19,10 H22 V15 L20,17 V13 L18,15 V20 H16 V17 H11 V20 H9 V17 H4 V20 H2 V15 H17 Z"),
            Geometry.Parse("M12,4 H14 L17,6 L14,8 H12 L15,6 Z M17,4 H19 L22,6 L19,8 H17 L20,6 Z"))
    };

    private static readonly Geometry Frame = Geometry.Parse(
        "M11,211 L81,191 152,213 152,241 94,267 11,243 Z M11,211 L94,236 152,213 M94,236 V267 " +
        "M19,102 L19,210 35,215 35,105 M26,104 V211 M111,120 V224 L125,228 V116 M119,119 V225 " +
        "M145,107 V206 M52,112 V192 M94,121 V217 M22,86 L66,52 145,78 145,106 109,123 22,99 Z " +
        "M22,86 L110,108 145,78 M110,108 V123 M12,93 L12,74 62,39 62,52 M12,74 L22,78 " +
        "M26,81 L26,44 38,36 38,18 63,7 97,18 97,39 130,49 134,75 M38,18 L73,30 97,18 M73,30 V48 " +
        "M38,36 L73,48 97,39 M31,52 L66,31 M42,31 L42,23 67,31 67,38 " +
        "M38,58 L67,67 67,83 38,75 Z M78,54 L106,62 106,75 78,67 Z M115,68 L129,64 V78 " +
        "M46,186 L80,173 137,189 104,205 Z M46,186 V202 L104,221 137,203 V189 M104,205 V221 " +
        "M52,189 L82,181 130,191 103,199 Z M69,123 L88,129 88,157 69,152 Z M76,154 V175 L85,177 V157 " +
        "M39,110 L52,129 39,166 Z M129,114 L143,131 129,159 Z M19,223 L82,242 V251 L19,233 Z " +
        "M102,239 L143,221 V230 L102,248 Z M34,216 L55,224 M62,222 L83,229 M50,83 L86,94 M64,78 L96,86");

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        if (Icons.TryGetValue(name, out var icon))
        {
            using var scale = context.PushTransform(Matrix.CreateScale(Bounds.Width / 24, Bounds.Height / 24));
            context.DrawGeometry(White, null, icon.Shape);
            context.DrawGeometry(Cyan, null, icon.Accent);
            return;
        }

        double fit = Math.Min(Bounds.Width / 160, Bounds.Height / 275);
        using var placement = context.PushTransform(Matrix.CreateScale(fit, fit) *
            Matrix.CreateTranslation((Bounds.Width - 160 * fit) / 2, (Bounds.Height - 275 * fit) / 2));
        for (int y = 16; y < 270; y += 18)
            context.DrawLine(Guide, new Point(0, y), new Point(160, y));
        for (int x = 10; x < 160; x += 18)
            context.DrawLine(Guide, new Point(x, 0), new Point(x, 275));
        context.DrawGeometry(null, Wire, Frame);
    }
}
