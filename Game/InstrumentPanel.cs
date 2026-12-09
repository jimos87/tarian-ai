using System.Text.Json;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render.Lcd;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lcd;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;
using SE2Core;

namespace SE2TARIAN.Game;

internal sealed record InstrumentRow(string Label, string Value, double? Fill = null, string? Indicator = null);
internal sealed record PrimaryFlightDisplay(FlightAttitude Attitude, double? LiftRatio, bool LowClearance,
    string Mode, double? SpeedCap, bool GpwsEnabled, bool TcasEnabled);

internal sealed record TacticalMarker(double X, double Z, string Callsign, string Iff, bool Emergency);
internal sealed record TacticalDisplay(double ScaleMetres, TacticalMarker[] Points);
internal enum IffGraphic { Diagnostics, Civilian, Traffic, Military, Transponder, Emergency }
internal sealed record IffDisplay(IffGraphic Graphic, int Friendly = 0, int Allied = 0, int Neutral = 0, int Unknown = 0, int Hostile = 0);
internal sealed record BerthDisplay(string Lamp, string Detail);
internal sealed record InstrumentPanel(string Title, string Reading, string? Status, InstrumentRow[] Rows,
    double? Gauge = null, double? Threshold = null, string? Tone = null, TerrainRadar.Profile? Terrain = null,
    PrimaryFlightDisplay? PrimaryFlight = null, TacticalDisplay? Tactical = null, IffDisplay? Iff = null,
    int? DefconLevel = null, BerthDisplay? Berth = null, string? TurnaroundTimer = null,
    int PinnedRows = 0, long ScrollStep = 0)
{
    private const string Marker = "<!--TARIAN-PANEL ";
    private static readonly ColorSRGB Background = new(8, 20, 38);
    private static readonly ColorSRGB Track = new(35, 56, 75);
    private static readonly ColorSRGB Text = new(216, 237, 255);
    private static readonly ColorSRGB Teal = new(73, 221, 199);
    private static readonly ColorSRGB Amber = new(255, 190, 87);
    private static readonly ColorSRGB Red = new(255, 112, 111);

    private static readonly ColorSRGB[] DefconColors =
        [new(240, 91, 140), new(255, 103, 100), new(255, 150, 74), Amber, new(92, 224, 142)];

    public string Encode() => $"**Tarian · {Title}**\n\n{Reading}  \n{Status}\n\n" +
        string.Join("  \n", Rows.Select(row => $"{row.Label}  {row.Value}")) +
        (TurnaroundTimer is null ? "" : $"\n\nTurnaround · {TurnaroundTimer}") +
        $"\n\n{Marker}{JsonSerializer.Serialize(Rows.Length > 4 && PrimaryFlight is null && Tactical is null &&
            Iff is null && Terrain is null && Berth is null && DefconLevel is null && Tone != "qra" && Title != "TARIAN AI"
            ? this with { ScrollStep = Environment.TickCount64 / 5000 } : this)}-->";

    public static void Declare() => Feature.Define("TARIAN Graphical LCD Renderer", feature =>
        feature.Prefix(typeof(LcdContentRendererSessionComponent), nameof(LcdContentRendererSessionComponent.Render),
            typeof(InstrumentPanel), nameof(Draw), args: [typeof(IDrawBatch), typeof(LcdPanelSurfaceContext)]));

    private static bool Draw(IDrawBatch batch, LcdPanelSurfaceContext surface, RenderContracts ____renderContracts)
    {
        var state = surface.State;
        if (state.Text is not { } text || !text.StartsWith("**Tarian · ", StringComparison.Ordinal) ||
            !state.Font.IsValid())
            return true;
        int start = text.IndexOf(Marker, StringComparison.Ordinal);
        if (start < 0 || !text.EndsWith("-->", StringComparison.Ordinal))
            return true;
        start += Marker.Length;
        InstrumentPanel? page;
        try
        {
            page = JsonSerializer.Deserialize<InstrumentPanel>(text.AsSpan(start, text.Length - start - 3));
        }
        catch (JsonException)
        {
            return true;
        }
        if (page is null)
            return true;

        var font = ____renderContracts.GetUISystem().GetFont(state.Font);
        var size = surface.Definition.Resolution;
        bool rotated = state.Orientation is LcdScreenOrientation.Deg90 or LcdScreenOrientation.Deg270;
        float width = rotated ? size.Y : size.X;
        float height = rotated ? size.X : size.Y;
        if (width <= 0 || height <= 0)
            return true;
        float aspect = surface.Definition.AspectRatio;
        float screenAspect = float.IsFinite(aspect) && aspect > 0
            ? (rotated ? 1 / aspect : aspect)
            : width / height;
        float timerBand = 0;
        if (page.TurnaroundTimer is not null)
        {
            timerBand = height * .14f;
            height -= timerBand;
        }
        float margin = Math.Min(width, height) * .075f;
        float contentWidth = width - 2 * margin;
        ColorSRGB statusColor = page.Tone switch { "danger" => Red, "caution" => Amber, _ => Teal };

        Rect(batch, 0, 0, width, height, Background);
        if (page.TurnaroundTimer is { } timer)
        {
            Rect(batch, 0, height, width, timerBand, Track);
            DrawText($"TURNAROUND · {timer}", margin, height + timerBand * .15f,
                timerBand * .65f / height, contentWidth, timer == "STANDBY" ? Text : Amber, height + timerBand);
        }
        if (page.Berth is { } berth)
        {
            DrawBerth(berth);
            return false;
        }
        if (page.DefconLevel is int level)
        {
            DrawDefcon(Math.Clamp(level, 1, DefconColors.Length));
            return false;
        }
        if (page.Tone == "qra")
        {
            var emergency = new ColorSRGB(217, 75, 75);
            var dark = new ColorSRGB(11, 25, 34);
            Rect(batch, 0, 0, width, height, dark);
            Chamfered(batch, margin, height * .08f, contentWidth, height * .83f, height * .035f, emergency);
            float border = Math.Max(2, height * .009f);
            Chamfered(batch, margin + border, height * .08f + border, contentWidth - 2 * border,
                height * .83f - 2 * border, height * .029f, dark);
            float icon = Math.Min(height * .32f, contentWidth * .22f);
            DrawPictogram(IffGraphic.Emergency, margin + contentWidth * .045f, height * .32f, icon, emergency, dark);
            float textX = margin + contentWidth * .09f + icon;
            float textWidth = contentWidth - icon - contentWidth * .13f;
            DrawText(page.Title, textX, height * .14f, .077f, textWidth, emergency);
            DrawText(page.Reading, textX, height * .27f, .18f, textWidth, emergency);
            DrawText(page.Status ?? "", textX, height * .49f, .103f, textWidth, Text);
            for (int i = 0; i < page.Rows.Length; i++)
                DrawText(page.Rows[i].Label, textX, height * (.67f + i * .085f), .069f, textWidth, Text);
            return false;
        }
        if (page.PrimaryFlight is { } flightDisplay)
        {
            DrawPrimaryFlight(flightDisplay);
            return false;
        }
        if (page.Title == "TARIAN AI")
        {
            DrawStartup(page);
            return false;
        }
        if (page.Tactical is { } tactical)
        {
            DrawTactical(tactical);
            return false;
        }
        if (page.Iff is { } infographic)
        {
            DrawIff(page, infographic);
            return false;
        }
        if (page.Terrain is null && UseWideRows(page))
        {
            DrawWideRows(page, statusColor, new ColorSRGB(20, 42, 55), new ColorSRGB(15, 32, 45));
            return false;
        }
        Rect(batch, margin, height * .075f, height * .012f, height * .055f, Teal);
        DrawText(page.Title, margin + height * .032f, height * .065f, .052f, contentWidth - height * .032f, Text);
        if (!string.IsNullOrEmpty(page.Reading))
            DrawText(page.Reading, margin, height * .16f, .17f, contentWidth,
                page.Tone == "danger" ? statusColor : Text);
        if (!string.IsNullOrEmpty(page.Status))
            DrawText(page.Status, margin, height * .345f, .078f, contentWidth, statusColor);
        if (page.Terrain is { } terrain)
        {
            float chartTop = height * .46f, chartHeight = height * .37f;
            float pitch = contentWidth / terrain.Clearances.Length;
            double min = Math.Min(0, terrain.Minimum ?? 0);
            double max = Math.Max(80, terrain.Clearances.Max() ?? 80);
            float HeightAt(double value) => chartTop + chartHeight * (float)((max - value) / (max - min));
            Rect(batch, margin, chartTop, contentWidth, chartHeight, Track);
            for (int i = 0; i < terrain.Clearances.Length; i++)
            {
                float x = margin + i * pitch;
                if (terrain.Clearances[i] is not double clearance)
                {
                    DrawText("?", x + pitch * .34f, chartTop + chartHeight * .36f, .076f, pitch * .6f, Text);
                    continue;
                }
                float y = HeightAt(clearance);
                Rect(batch, x, y - height * .008f, pitch * .87f, height * .016f,
                    clearance < TerrainRadar.TargetClearance ? Amber : Teal);
                if (i > 0 && terrain.Clearances[i - 1] is double previous)
                {
                    float lastY = HeightAt(previous);
                    Rect(batch, x - height * .004f, Math.Min(lastY, y), height * .008f,
                        Math.Max(height * .008f, Math.Abs(y - lastY)), Teal);
                }
            }
            Rect(batch, margin, HeightAt(TerrainRadar.TargetClearance), contentWidth, height * .003f, Amber);
            DrawText($"0–{terrain.Range:0} m ahead    ·    Amber line {TerrainRadar.TargetClearance:0} m",
                margin, height * .869f, .056f, contentWidth, Text);
            return false;
        }
        if (page.Gauge is { } fill)
            DrawMeter(fill, page.Threshold, height * .46f, height * .05f, statusColor);

        float rowTop = page.Gauge is not null ? .57f :
            !string.IsNullOrEmpty(page.Status) ? .47f : string.IsNullOrEmpty(page.Reading) ? .22f : .38f;
        var visible = VisibleRows(page, (.94f - rowTop) / .074f);
        float rowHeight = (.94f - rowTop) / Math.Max(1, visible.Length);
        float rowSize = Math.Min(.084f, rowHeight * .59f);
        for (int i = 0; i < visible.Length; i++)
        {
            var row = visible[i];
            float y = height * (rowTop + i * rowHeight);
            float valueWidth = string.IsNullOrEmpty(row.Value) ? 0 : contentWidth * .48f;
            DrawText(row.Label, margin, y, rowSize, contentWidth - valueWidth, Text);
            if (valueWidth > 0)
            {
                float measured = TextWidth(row.Value, rowSize, valueWidth);
                DrawText(row.Value, width - margin - measured, y, rowSize, valueWidth, Text);
            }
            if (row.Fill is { } rowFill)
                DrawMeter(rowFill, null, y + rowHeight * height * .64f, rowHeight * height * .16f, Teal);
        }
        return false;

        InstrumentRow[] VisibleRows(InstrumentPanel panel, float availableRows)
        {
            int capacity = Math.Max(2, (int)availableRows);
            if (panel.Rows.Length <= capacity) return panel.Rows;
            int pinned = Math.Clamp(panel.PinnedRows, 0, capacity - 1);
            int window = capacity - pinned;
            int offset = (int)(panel.ScrollStep % (panel.Rows.Length - capacity + 1));
            DrawText($"{offset + 1}–{offset + window} / {panel.Rows.Length - pinned}", margin, height * .945f,
                .04f, contentWidth, Teal);
            return [.. panel.Rows.Take(pinned), .. panel.Rows.Skip(pinned + offset).Take(window)];
        }

        float Scale(string value, float relativeSize, float availableWidth)
        {
            float target = relativeSize * height / font.EmSizePx;
            float measured = font.MeasureString(value).X;
            return measured > 0 ? Math.Min(target, Math.Max(0, availableWidth) / measured) : target;
        }

        float TextWidth(string value, float relativeSize, float availableWidth) =>
            font.MeasureString(value).X * Scale(value, relativeSize, availableWidth);

        void DrawText(string value, float x, float y, float relativeSize, float availableWidth, ColorSRGB color,
            float? bottom = null)
        {
            float scale = Scale(value, relativeSize, Math.Min(availableWidth, width - x));
            float textHeight = font.MeasureString(value).Y;
            if (textHeight > 0)
                scale = Math.Min(scale, ((bottom ?? height) - y) / textHeight);
            if (scale > 0)
                batch.DrawSubstring(font, new Vector2(x, y), color, value.AsSpan(), scale, ignoreBounds: true);
        }

        void DrawBerth(BerthDisplay berth)
        {
            var cream = new ColorSRGB(255, 232, 183);
            var color = berth.Lamp switch { "green" => new ColorSRGB(120, 235, 150), "amber" => Amber, _ => Red };
            bool wide = screenAspect >= 1.65f && width >= height * 1.35f;
            float labelWidth = wide ? contentWidth * .29f : contentWidth;
            float statusX = wide ? margin + labelWidth + height * .055f : margin;
            float statusWidth = width - margin - statusX;
            float rule = Math.Max(1, height * .011f);
            Rect(batch, margin, height * .085f, contentWidth, rule, color);
            Rect(batch, margin, height * .91f, contentWidth, rule, color);
            if (wide) Rect(batch, statusX - height * .035f, height * .16f, rule, height * .67f, Track);
            DrawText(page.Title, margin, height * .18f, .095f, labelWidth, cream);
            DrawText(page.Reading, margin, height * (wide ? .37f : .29f), .31f, labelWidth, cream);
            string status = page.Status ?? "";
            if (!wide && status == "CLEARED FOR TAKEOFF")
            {
                DrawText("CLEARED FOR", statusX, height * .56f, .14f, statusWidth, color);
                DrawText("TAKEOFF", statusX, height * .72f, .14f, statusWidth, color);
            }
            else
            {
                DrawText(status, statusX, height * (wide ? .32f : .61f), wide ? .25f : .16f, statusWidth, color);
                if (berth.Detail.Length > 0)
                    DrawText(berth.Detail, statusX, height * (wide ? .66f : .81f), .085f, statusWidth, cream);
            }
        }

        void DrawDefcon(int level)
        {
            ColorSRGB accent = DefconColors[level - 1];
            bool wide = screenAspect >= 3 && width >= height * 2;
            float scaleWidth = wide ? contentWidth * .55f : Math.Min(contentWidth, height * 1.4f);
            float left = wide ? width - margin - scaleWidth : (width - scaleWidth) / 2;
            float titleWidth = wide ? contentWidth * .38f : scaleWidth;
            float titleCenter = wide ? margin + titleWidth / 2 : width / 2;
            float tileTop = wide ? .33f : .78f;
            float tileHeight = wide ? .34f : .14f;
            float gap = scaleWidth * .022f;
            float tileWidth = (scaleWidth - gap * (DefconColors.Length - 1)) / DefconColors.Length;
            float border = Math.Min(tileWidth, height) * .045f;

            DrawCentered(page.Title, titleCenter, wide ? .14f : .12f, wide ? .17f : .12f, titleWidth, Text);
            DrawCentered(level.ToString(), titleCenter, wide ? .35f : .275f, .43f, titleWidth, accent);

            for (int i = 0; i < DefconColors.Length; i++)
            {
                float x = left + i * (tileWidth + gap);
                if (i + 1 == level)
                    Rect(batch, x - border, height * tileTop - border, tileWidth + 2 * border, height * tileHeight + 2 * border, Text);
                Rect(batch, x, height * tileTop, tileWidth, height * tileHeight, DefconColors[i]);
                DrawCentered((i + 1).ToString(), x + tileWidth / 2, tileTop + tileHeight * .16f,
                    tileHeight * .64f, tileWidth * .8f, Background);
            }

            void DrawCentered(string value, float center, float top, float size, float available, ColorSRGB color)
            {
                float measured = TextWidth(value, size, available);
                DrawText(value, center - measured / 2, height * top, size, available, color);
            }
        }

        bool UseWideRows(InstrumentPanel panel) =>
            screenAspect >= 1.9f && width >= height * 1.7f && panel.Rows.Length > 0;

        void DrawWideRows(InstrumentPanel panel, ColorSRGB accent, ColorSRGB tile, ColorSRGB alternate)
        {
            float summaryWidth = Math.Min(contentWidth * .32f, height * 1.1f);
            float listX = margin + summaryWidth + height * .07f;
            float listWidth = width - margin - listX;
            float lineWidth = Math.Max(1, height * .009f);
            Rect(batch, listX - height * .045f, height * .10f, lineWidth, height * .80f, Track);
            DrawText(panel.Title, margin, height * .16f, .09f, summaryWidth, accent);
            DrawText(panel.Reading, margin, height * .34f, .15f, summaryWidth, Text);
            DrawText(panel.Status ?? "", margin, height * .57f, .085f, summaryWidth, accent);
            if (panel.Gauge is double gauge && double.IsFinite(gauge))
            {
                float meterY = height * .77f;
                Rect(batch, margin, meterY, summaryWidth, height * .07f, Track);
                Rect(batch, margin, meterY, summaryWidth * (float)Math.Clamp(gauge, 0, 1), height * .07f, accent);
                if (panel.Threshold is double threshold && double.IsFinite(threshold))
                    Rect(batch, margin + (summaryWidth - lineWidth) * (float)Math.Clamp(threshold, 0, 1),
                        meterY, lineWidth, height * .07f, Text);
            }
            var rows = VisibleRows(panel, 10);
            float wideRowHeight = height * .82f / rows.Length;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                float y = height * .09f + i * wideRowHeight;
                float inset = height * .032f;
                float valueWidth = string.IsNullOrEmpty(row.Value) ? 0 : listWidth * .34f;
                float fontScale = Math.Min(.135f, wideRowHeight / height * .67f);
                float textTop = y + wideRowHeight * (row.Fill.HasValue ? .07f : .14f);
                var color = row.Indicator is { } indicator ? IffColor(indicator) : accent;
                Rect(batch, listX, y, listWidth, wideRowHeight - height * .012f, i % 2 == 0 ? tile : alternate);
                Rect(batch, listX, y, lineWidth, wideRowHeight - height * .012f, color);
                DrawText(row.Label, listX + inset, textTop, fontScale, listWidth - valueWidth - 2 * inset, Text);
                if (row.Fill is double fill && double.IsFinite(fill))
                    Rect(batch, listX + inset, y + wideRowHeight * .77f,
                        Math.Max(0, listWidth - 2 * inset) * (float)Math.Clamp(fill, 0, 1), Math.Max(1, wideRowHeight * .09f), color);
                if (!string.IsNullOrEmpty(row.Value))
                {
                    float valueSize = TextWidth(row.Value, fontScale, valueWidth - inset);
                    DrawText(row.Value, width - margin - inset - valueSize, textTop, fontScale, valueWidth - inset, color);
                }
            }
        }

        void DrawIff(InstrumentPanel panel, IffDisplay visual)
        {
            var ink = new ColorSRGB(9, 23, 34);
            var tile = new ColorSRGB(20, 42, 55);
            var alternate = new ColorSRGB(15, 32, 45);
            var accent = visual.Graphic switch
            {
                IffGraphic.Civilian => new ColorSRGB(121, 190, 247),
                IffGraphic.Military => new ColorSRGB(225, 190, 91),
                IffGraphic.Emergency => Red,
                IffGraphic.Diagnostics when panel.Status == "QRA ACTIVE" || panel.Reading is "DEFCON 1" or "DEFCON 2" => Red,
                IffGraphic.Diagnostics when panel.Reading is "DEFCON 3" or "DEFCON 4" => Amber,
                _ => Teal
            };
            Rect(batch, 0, 0, width, height, ink);
            if (UseWideRows(panel))
            {
                DrawWideRows(panel, accent, tile, alternate);
                return;
            }
            bool compact = width <= height * 1.3f;
            Rect(batch, margin, height * .065f, height * .012f, height * .062f, accent);
            DrawText(panel.Title, margin + height * .031f, height * .071f, .059f, contentWidth - height * .031f, Text);
            Rect(batch, margin, height * .155f, contentWidth, Math.Max(1, height * .005f), Track);

            float icon = Math.Min(height * (compact ? .19f : .24f), contentWidth * .26f);
            float pictureX = width - margin - icon - height * .028f;
            float headlineWidth = Math.Max(height * .17f, pictureX - margin - height * .035f);
            float pictureHeight = height * (compact ? .226f : .283f);
            Chamfered(batch, pictureX - height * .018f, height * .19f, icon + height * .036f, pictureHeight, height * .018f, tile);
            DrawPictogram(visual.Graphic, pictureX, height * .19f + (pictureHeight - icon) / 2, icon, accent, tile);
            DrawText(panel.Reading, margin, height * .21f, .126f, headlineWidth, Text);
            if (!string.IsNullOrWhiteSpace(panel.Status))
                DrawText(panel.Status, margin, height * (compact ? .344f : .376f), .052f, headlineWidth, accent);

            (int Count, ColorSRGB Color)[] groups =
            [
                (visual.Friendly, IffColor("Friendly")), (visual.Allied, IffColor("Allied")),
                (visual.Neutral, IffColor("Neutral")), (visual.Unknown, IffColor("Unknown")), (visual.Hostile, IffColor("Hostile"))
            ];
            int total = Enumerable.Sum(groups, group => group.Count);
            float barY = height * (compact ? .44f : .506f);
            Rect(batch, margin, barY, contentWidth, height * .015f, Track);
            float nextX = margin;
            foreach (var (count, color) in groups)
            {
                if (count <= 0) continue;
                float segment = contentWidth * count / total;
                Rect(batch, nextX, barY, segment, height * .015f, color);
                nextX += segment;
            }

            float rowStart = height * (compact ? .478f : .551f);
            float rowHeight = Math.Min(height * .116f, (height * .956f - rowStart) / Math.Max(1, panel.Rows.Length));
            for (int i = 0; i < panel.Rows.Length; i++)
            {
                var row = panel.Rows[i];
                float y = rowStart + i * rowHeight;
                float marker = Math.Min(rowHeight * .26f, height * .019f);
                float inset = height * .016f;
                Rect(batch, margin, y, contentWidth, rowHeight - height * .009f, i % 2 == 0 ? tile : alternate);
                float nameX = margin + inset;
                if (row.Indicator is { } indicator)
                {
                    Shape(nameX, y + (rowHeight - marker) * .46f, marker, marker, IffColor(indicator),
                        [new(.5f, 0), new(1, .5f), new(.5f, 1), new(0, .5f)]);
                    nameX += marker + inset;
                }
                float valueWidth = string.IsNullOrEmpty(row.Value) ? 0 : contentWidth * .42f;
                float rowText = Math.Min(.056f, rowHeight / height * .61f);
                DrawText(row.Label, nameX, y + rowHeight * .17f, rowText, width - margin - inset - nameX - valueWidth, Text);
                if (valueWidth > 0)
                {
                    var color = row.Indicator is { } indicatorValue ? IffColor(indicatorValue) : accent;
                    float valueSize = TextWidth(row.Value, rowText, valueWidth - inset);
                    DrawText(row.Value, width - margin - inset - valueSize, y + rowHeight * .17f, rowText, valueWidth - inset, color);
                }
            }
        }

        void DrawTactical(TacticalDisplay tactical)
        {
            bool wide = screenAspect >= 1.55f && width >= height * 1.35f;
            var ink = new ColorSRGB(9, 23, 34);
            var plot = new ColorSRGB(13, 32, 46);
            float sideWidth = wide ? contentWidth * .275f : contentWidth;
            float left = wide ? margin + sideWidth + height * .035f : margin;
            float top = height * (wide ? .065f : .25f);
            float plotWidth = width - margin - left;
            float plotHeight = height - top - height * .065f;
            float cx = left + plotWidth * .5f, cy = top + plotHeight * .5f;
            float line = Math.Max(1, height * .004f);
            float padding = height * .06f;
            double spanX = tactical.Points.Length == 0 ? 1 : Math.Max(1, tactical.Points.Max(point => Math.Abs(point.X)));
            double spanZ = tactical.Points.Length == 0 ? 1 : Math.Max(1, tactical.Points.Max(point => Math.Abs(point.Z)));
            double pixelsPerMetre = Math.Min((plotWidth * .5f - padding) / spanX, (plotHeight * .5f - padding) / spanZ);

            Rect(batch, 0, 0, width, height, ink);
            Rect(batch, left, top, plotWidth, plotHeight, plot);
            for (int step = 1; step < 8; step++)
            {
                Rect(batch, left + plotWidth * step / 8, top, line, plotHeight, Track);
                Rect(batch, left, top + plotHeight * step / 8, plotWidth, line, Track);
            }
            float ringRadius = Math.Min(plotWidth, plotHeight) * .38f;
            for (int ring = 1; ring <= 2; ring++)
                DrawRing(cx, cy, ringRadius * ring / 2, line, Track);

            Rect(batch, cx - height * .027f, cy - line, height * .054f, line * 2, Teal);
            Rect(batch, cx - line, cy - height * .027f, line * 2, height * .054f, Teal);
            Rect(batch, margin, height * .068f, height * .012f, height * .063f, Teal);
            DrawText(page.Title, margin + height * .03f, height * .073f, .057f, sideWidth - height * .03f, Text);
            DrawText(page.Reading, margin, height * (wide ? .22f : .144f), wide ? .118f : .071f, sideWidth, Text);
            if (wide)
            {
                string[] legend = ["Friendly", "Allied", "Neutral", "Unknown", "Hostile"];
                for (int i = 0; i < legend.Length; i++)
                {
                    float y = height * (.46f + i * .074f);
                    var color = IffColor(legend[i]);
                    Shape(margin, y + line, height * .039f, height * .039f, color,
                        [new(.5f, 0), new(1, .5f), new(.5f, 1), new(0, .5f)]);
                    DrawText(legend[i].ToUpperInvariant(), margin + height * .063f, y, .046f, sideWidth - height * .063f, color);
                }
                DrawText("WORLD X/Z", margin, height * .88f, .043f, sideWidth, Teal);
            }

            float markerSize = Math.Max(4, height * .035f);
            var labels = new List<(float X, float Y)>();
            foreach (var point in tactical.Points)
            {
                float x = cx + (float)(point.X * pixelsPerMetre), y = cy + (float)(point.Z * pixelsPerMetre);
                var color = IffColor(point.Iff);
                if (point.Emergency) DrawRing(x, y, markerSize * .85f, line * 1.2f, Red);
                Shape(x - markerSize * .5f, y - markerSize * .5f, markerSize, markerSize, color,
                    [new(.5f, 0), new(1, .5f), new(.5f, 1), new(0, .5f)]);

                if (labels.Count >= 10 || labels.Any(label => Math.Abs(label.X - x) < height * .38f &&
                    Math.Abs(label.Y - y) < height * .081f)) continue;
                labels.Add((x, y));
                float available = Math.Min(plotWidth * .36f, width - margin - x - markerSize);
                string name = (point.Emergency ? "! " : "") + point.Callsign;
                if (available >= height * .14f)
                    DrawText(name, x + markerSize, y - height * .027f, .052f, available, color);
                else
                {
                    available = Math.Max(line, Math.Min(plotWidth * .36f, x - left - markerSize));
                    DrawText(name, x - markerSize - TextWidth(name, .052f, available), y - height * .027f, .052f, available, color);
                }
            }
            string scale = tactical.Points.Length == 0 ? "NO LIVE POSITIONAL TRACKS" :
                $"{ringRadius / pixelsPerMetre:0} m OUTER RING";
            DrawText(scale, left + height * .025f, top + plotHeight - height * .062f, .038f, plotWidth - height * .05f, Teal);
        }

        void DrawPictogram(IffGraphic graphic, float x, float y, float size, ColorSRGB accent, ColorSRGB tile)
        {
            switch (graphic)
            {
                case IffGraphic.Emergency:
                    Shape(x, y, size, size, accent, [new(.5f, .04f), new(.98f, .88f), new(.02f, .88f)]);
                    Rect(batch, x + size * .455f, y + size * .31f, size * .09f, size * .30f, tile);
                    Rect(batch, x + size * .455f, y + size * .69f, size * .09f, size * .09f, tile);
                    break;
                case IffGraphic.Civilian:
                    Shape(x, y, size, size, accent, [new(.5f, .04f), new(.64f, .22f), new(.67f, .49f), new(.97f, .67f),
                        new(.97f, .81f), new(.65f, .73f), new(.60f, .94f), new(.40f, .94f), new(.35f, .73f), new(.03f, .81f),
                        new(.03f, .67f), new(.33f, .49f), new(.36f, .22f)]);
                    Rect(batch, x + size * .42f, y + size * .3f, size * .16f, size * .12f, tile);
                    break;
                case IffGraphic.Military:
                    Shape(x, y, size, size, accent, [new(.5f, .06f), new(.91f, .23f), new(.85f, .60f), new(.5f, .94f),
                        new(.15f, .60f), new(.09f, .23f)]);
                    Shape(x, y, size, size, tile, [new(.5f, .24f), new(.71f, .67f), new(.5f, .56f), new(.29f, .67f)]);
                    break;
                case IffGraphic.Transponder:
                    Chamfered(batch, x + size * .08f, y + size * .17f, size * .84f, size * .66f, size * .09f, accent);
                    Rect(batch, x + size * .18f, y + size * .28f, size * .18f, size * .18f, tile);
                    for (int row = 0; row < 3; row++)
                        Rect(batch, x + size * .45f, y + size * (.29f + row * .15f), size * .35f, size * .05f, tile);
                    break;
                case IffGraphic.Diagnostics:
                    Shape(x, y, size, size, accent, [new(.01f, .54f), new(.22f, .54f), new(.37f, .15f), new(.53f, .78f),
                        new(.67f, .37f), new(.81f, .54f), new(.99f, .54f), new(.99f, .62f), new(.78f, .62f),
                        new(.69f, .51f), new(.52f, .96f), new(.36f, .36f), new(.27f, .62f), new(.01f, .62f)]);
                    break;
                default:
                    DrawRing(x + size * .5f, y + size * .5f, size * .40f, size * .047f, accent);
                    DrawRing(x + size * .5f, y + size * .5f, size * .22f, size * .035f, accent);
                    Rect(batch, x + size * .46f, y + size * .46f, size * .08f, size * .08f, accent);
                    Shape(x + size * .62f, y + size * .14f, size * .15f, size * .15f, Text,
                        [new(.5f, 0), new(1, .5f), new(.5f, 1), new(0, .5f)]);
                    break;
            }
        }

        void DrawRing(float x, float y, float radius, float stroke, ColorSRGB color)
        {
            const int sides = 16;
            float inner = Math.Max(0, radius - stroke);
            var center = new Vector2(x, y);
            var prior = new Vector2(1, 0);
            Span<QuadraticBezier2> edges = stackalloc QuadraticBezier2[4];
            for (int i = 1; i <= sides; i++)
            {
                float angle = i * MathF.Tau / sides;
                var next = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                var a = center + prior * radius;
                var b = center + prior * inner;
                var c = center + next * inner;
                var d = center + next * radius;
                edges[0] = new(a, b);
                edges[1] = new(b, c);
                edges[2] = new(c, d);
                edges[3] = new(d, a);
                batch.DrawFill(edges, color, null, ignoreBounds: true);
                prior = next;
            }
        }

        static ColorSRGB IffColor(string state) => state.ToUpperInvariant() switch
        {
            "FRIENDLY" => new ColorSRGB(138, 203, 160),
            "ALLIED" => new ColorSRGB(102, 167, 233),
            "NEUTRAL" => Text,
            "HOSTILE" or "EMERGENCY" => Red,
            _ => Amber
        };

        void DrawStartup(InstrumentPanel startup)
        {
            var cyan = new ColorSRGB(102, 226, 246);
            var green = new ColorSRGB(82, 242, 140);
            bool booting = startup.Gauge is not null;
            var accent = booting ? cyan : startup.Tone == "caution" ? Amber : green;
            float line = Math.Max(1, height * .004f);

            const string brand = "TARIAN RP  ·  REPUBLIC SYSTEMS";
            float mark = Math.Min(height * .13f, contentWidth * .18f);
            float brandWidth = TextWidth(brand, .075f, contentWidth - mark * 1.2f);
            float brandX = (width - brandWidth - mark * 1.2f) * .5f;
            float logoY = height * .062f;
            float logoHeight = height * .086f;
            Shape(brandX, logoY, mark, logoHeight, Text,
                [new(0, 0), new(1, 0), new(.88f, .19f), new(.59f, .19f), new(.59f, .72f),
                 new(.41f, .90f), new(.41f, .19f), new(0, .19f)]);
            Shape(brandX, logoY, mark, logoHeight, cyan,
                [new(.08f, .28f), new(.26f, .28f), new(.26f, .35f), new(.04f, .35f)]);
            Shape(brandX, logoY, mark, logoHeight, cyan,
                [new(.74f, .28f), new(.92f, .28f), new(.96f, .35f), new(.74f, .35f)]);
            Shape(brandX, logoY, mark, logoHeight, Amber,
                [new(.41f, .94f), new(.59f, .76f), new(.59f, .82f), new(.41f, 1)]);
            DrawText(brand, brandX + mark * 1.2f, height * .055f, .075f, contentWidth - mark * 1.2f, cyan);
            Rule(.175f, cyan);
            if (startup.Gauge is { } progress)
            {
                Center(startup.Reading, .213f, .125f, cyan);
                Center(startup.Status ?? "", .352f, .066f, Text);
                Chamfered(batch, margin, height * .428f, contentWidth, height * .126f, height * .024f, cyan);
                Chamfered(batch, margin + line, height * .428f + line, contentWidth - 2 * line,
                    height * .126f - 2 * line, height * .023f, Background);
                float meterWidth = contentWidth * .75f;
                float step = meterWidth / 16;
                float fill = (float)Math.Clamp(progress, 0, 1);
                for (int i = 0; i < 16; i++)
                {
                    float x = margin + contentWidth * .04f + step * i;
                    Vector2[] slant = [new(.34f, 0), new(1, 0), new(.66f, 1), new(0, 1)];
                    Shape(x, height * .453f, step * .93f, height * .074f, Track, slant);
                    float filled = Math.Clamp(fill * 16 - i, 0, 1);
                    if (filled > 0)
                        Shape(x, height * .453f, step * .93f * filled, height * .074f, cyan, slant);
                }
                DrawText(progress.ToString("P0"), margin + contentWidth * .82f, height * .448f, .085f, contentWidth * .15f, cyan);
            }
            else
            {
                float x = margin;
                float y = height * .246f;
                float h = height * .247f;
                float cut = Math.Min(h, contentWidth) * .16f;
                Chamfered(batch, x, y, contentWidth, h, cut, accent);
                Chamfered(batch, x + line, y + line, contentWidth - 2 * line, h - 2 * line, cut,
                    startup.Tone == "caution" ? new ColorSRGB(41, 29, 19) : new ColorSRGB(9, 43, 38));
                bool parked = startup.Reading == "PARKED";
                if (parked || startup.Reading == "FLIGHT READY")
                {
                    float iconX = x + contentWidth * .085f;
                    float iconWidth = Math.Min(contentWidth * .12f, height * .15f);
                    if (parked)
                    {
                        Chamfered(batch, iconX, height * .303f, iconWidth, height * .134f, line * 3, accent);
                        Chamfered(batch, iconX + line * 2, height * .303f + line * 2, iconWidth - line * 4,
                            height * .134f - line * 4, line * 2, new ColorSRGB(41, 29, 19));
                        DrawText("P", iconX + iconWidth * .24f, height * .31f, .105f, iconWidth * .65f, accent);
                    }
                    else
                        Shape(iconX, height * .288f, iconWidth, height * .154f, accent,
                            [new(.5f, 0), new(.72f, .25f), new(.76f, .59f), new(1, .86f),
                             new(.64f, .86f), new(.5f, 1), new(.36f, .86f), new(0, .86f),
                             new(.24f, .59f), new(.28f, .25f)]);
                    Rect(batch, x + contentWidth * .24f, height * .289f, line, height * .167f, accent);
                    DrawText(startup.Reading, x + contentWidth * .29f, height * .296f, .146f, contentWidth * .64f, accent);
                }
                else
                    Center(startup.Reading, .299f, .137f, accent, contentWidth - 4 * cut);
                Center(startup.Status ?? "", .529f, .077f, Text);
            }

            var shortcut = startup.Rows.LastOrDefault();
            int details = Math.Min(3, Math.Max(0, startup.Rows.Length - 1));
            for (int i = 0; i < details; i++)
            {
                var row = startup.Rows[i];
                float y = .615f + i * .078f;
                if (booting)
                    Chamfered(batch, margin + line * 3, height * (y + .012f), height * .036f, height * .036f, line, cyan);
                DrawText(row.Label, margin + (booting ? height * .06f : 0), height * y, .059f, contentWidth * .53f, Text);
                float valueWidth = TextWidth(row.Value, .059f, contentWidth * .40f);
                DrawText(row.Value, width - margin - valueWidth, height * y, .059f, contentWidth * .40f, accent);
                Rule(y + .071f, Track);
            }
            Rule(.866f, cyan);
            if (shortcut is not null)
                Center($"{shortcut.Value.ToUpperInvariant()}   ·   {shortcut.Label.ToUpperInvariant()}", .895f, .056f, cyan);

            void Rule(float y, ColorSRGB color) => Rect(batch, margin, height * y, contentWidth, line, color);

            void Center(string value, float y, float size, ColorSRGB color, float? maxWidth = null)
            {
                float available = maxWidth ?? contentWidth;
                float measured = TextWidth(value, size, available);
                DrawText(value, (width - measured) * .5f, height * y, size, available, color);
            }
        }

        void DrawPrimaryFlight(PrimaryFlightDisplay flight)
        {
            var attitude = flight.Attitude;
            float centerX = width * .5f;
            float line = Math.Max(1, height * .004f);
            float side = contentWidth * .24f;
            var chart = new ColorSRGB(12, 33, 54);
            var rightX = width - margin - side;
            Rect(batch, margin, height * .159f, contentWidth, line, Teal);
            DrawText("TARIAN AI / FLIGHT", margin, height * .052f, .064f, contentWidth * .53f, Text);
            var mode = flight.SpeedCap is { } cap ? $"{flight.Mode.ToUpperInvariant()} / {cap:0} KM/H" : "LIMITER OFF";
            float modeWidth = TextWidth(mode, .06f, contentWidth * .46f);
            DrawText(mode, width - margin - modeWidth, height * .053f, .06f, contentWidth * .46f, Teal);

            Field(flight.SpeedCap.HasValue ? "FORWARD / SIDE" : "SPEED",
                Angle(flight.SpeedCap.HasValue ? attitude.PlanarSpeedKph : attitude.SpeedKph, "0", " km/h"), margin, .255f);
            Field("VERTICAL SPEED", Angle(attitude.VerticalSpeed, "+0.0;-0.0;0.0", " m/s"), margin, .465f);
            Field("LIFT TWR", Angle(flight.LiftRatio, "0.00", ""), margin, .675f);
            Field("AOA EST.", Angle(attitude.AngleOfAttack), rightX, .215f);
            Field("PITCH", Angle(attitude.Pitch), rightX, .375f);
            Field("YAW", Angle(attitude.Yaw, "000"), rightX, .535f);
            Field("ROLL", Angle(attitude.Roll), rightX, .695f);

            float halfW = contentWidth * .215f;
            float halfH = height * .265f;
            float centerY = height * .51f;
            Rect(batch, centerX - halfW, centerY - halfH, halfW * 2, halfH * 2, chart);
            float roll = (float)((attitude.Roll ?? 0) * Math.PI / 180);
            float dx = MathF.Cos(roll), dy = -MathF.Sin(roll);
            float pitchOffset = (float)Math.Clamp(attitude.Pitch / 45, -.92, .92) * halfH;
            float span = Math.Min(halfW * .91f / Math.Max(.01f, Math.Abs(dx)),
                (halfH * .96f - Math.Abs(pitchOffset)) / Math.Max(.01f, Math.Abs(dy)));
            float horizonY = centerY + pitchOffset;
            Stroke(new(centerX - dx * span, horizonY - dy * span), new(centerX + dx * span, horizonY + dy * span), Teal);
            Rect(batch, centerX - halfW * .36f, centerY, halfW * .26f, line * 2, Amber);
            Rect(batch, centerX + halfW * .10f, centerY, halfW * .26f, line * 2, Amber);
            Rect(batch, centerX - line, centerY - line, line * 2, line * 3, Amber);
            string reference = attitude.GravityHorizon ? "GRAVITY HORIZON" : "WORLD HORIZON";
            float referenceWidth = TextWidth(reference, .042f, 2 * halfW);
            DrawText(reference, centerX - referenceWidth / 2, height * .797f, .042f, halfW * 2, Text);
            Rect(batch, margin, height * .885f, contentWidth, line, Teal);
            if (flight.LowClearance)
                DrawText("GPWS · LOW TERRAIN CLEARANCE", margin, height * .907f, .054f, contentWidth, Amber);
            else if (!flight.GpwsEnabled || !flight.TcasEnabled)
                DrawText($"GPWS {(flight.GpwsEnabled ? "ON" : "OFF")}   ·   TCAS {(flight.TcasEnabled ? "ON" : "OFF")}",
                    margin, height * .907f, .054f, contentWidth, Amber);
            else
                DrawText($"{PluginKeys.Label("flight-mode", "Keyboard::Numpad1")} MODE   ·   {PluginKeys.Label("cockpit-page", "Keyboard::Numpad3")} PAGES",
                    margin, height * .907f, .054f, contentWidth, Teal);

            void Field(string label, string value, float x, float y)
            {
                DrawText(label, x, height * y, .048f, side, Teal);
                DrawText(value, x, height * (y + .057f), .087f, side, Text);
            }

            void Stroke(Vector2 from, Vector2 to, ColorSRGB color)
            {
                var normal = new Vector2(-dy, dx) * line;
                Vector2 a = from - normal, b = from + normal, c = to + normal, d = to - normal;
                Span<QuadraticBezier2> edges = stackalloc QuadraticBezier2[4] { new(a, b), new(b, c), new(c, d), new(d, a) };
                batch.DrawFill(edges, color, null, ignoreBounds: true);
            }

            static string Angle(double? value, string format = "+0.0;-0.0;0.0", string unit = "°") =>
                value is double number && double.IsFinite(number) ? number.ToString(format) + unit : "—";
        }

        void Shape(float x, float y, float w, float h, ColorSRGB color, ReadOnlySpan<Vector2> points)
        {
            Span<QuadraticBezier2> edges = stackalloc QuadraticBezier2[points.Length];
            for (int i = 0; i < edges.Length; i++)
            {
                var a = points[(points.Length - i) % points.Length];
                var b = points[points.Length - i - 1];
                edges[i] = new(new Vector2(x + a.X * w, y + a.Y * h), new Vector2(x + b.X * w, y + b.Y * h));
            }
            batch.DrawFill(edges, color, null, ignoreBounds: true);
        }

        void DrawMeter(double value, double? marker, float y, float meterHeight, ColorSRGB fillColor)
        {
            const int segments = 20;
            float pitch = contentWidth / segments;
            float segmentWidth = pitch * .84f;
            for (int index = 0; index < segments; index++)
            {
                float x = margin + index * pitch;
                Rect(batch, x, y, segmentWidth, meterHeight, Track);
                float partial = (float)Math.Clamp(value * segments - index, 0, 1);
                if (partial > 0)
                    Rect(batch, x, y, segmentWidth * partial, meterHeight, fillColor);
            }
            if (marker is { } tick)
                Rect(batch, margin + (float)Math.Clamp(tick, 0, 1) * contentWidth - 1f,
                    y - meterHeight * .22f, 3f, meterHeight * 1.44f, Amber);
        }
    }

    private static void Chamfered(IDrawBatch batch, float x, float y, float width, float height, float c, ColorSRGB color)
    {
        float right = x + width, bottom = y + height;
        Span<Vector2> points = stackalloc Vector2[]
        {
            new(x + c, y), new(x, y + c), new(x, bottom - c), new(x + c, bottom),
            new(right - c, bottom), new(right, bottom - c), new(right, y + c), new(right - c, y)
        };
        Span<QuadraticBezier2> edges = stackalloc QuadraticBezier2[8];
        for (int i = 0; i < edges.Length; i++)
            edges[i] = new(points[i], points[(i + 1) % points.Length]);
        batch.DrawFill(edges, color, null, ignoreBounds: true);
    }

    internal static void Rect(IDrawBatch batch, float x, float y, float width, float height, ColorSRGB color)
    {
        Vector2 a = new(x, y), b = new(x, y + height), c = new(x + width, y + height), d = new(x + width, y);
        Span<QuadraticBezier2> edges = stackalloc QuadraticBezier2[4];
        edges[0] = new(a, b);
        edges[1] = new(b, c);
        edges[2] = new(c, d);
        edges[3] = new(d, a);
        batch.DrawFill(edges, color, null, ignoreBounds: true);
    }
}

