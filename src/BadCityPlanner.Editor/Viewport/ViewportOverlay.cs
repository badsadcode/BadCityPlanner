using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>Everything drawn on top of the map: note pins, selection outlines, handles and tool previews.</summary>
internal sealed class ViewportOverlay(WorldViewport view) : Control
{
    private static readonly IBrush Accent = Brush.Parse("#ff5fa2"), Open = Brush.Parse("#ffb84d"),
        Done = Brush.Parse("#5fd39a"), Dark = Brush.Parse("#e61a1626"), Light = Brush.Parse("#f4f0ff");
    private static readonly IPen SelectionPen = new Pen(Accent, 2), PreviewPen = new Pen(Accent, 2, DashStyle.Dash),
        ThinPen = new Pen(Accent, 1), PinPen = new Pen(Dark, 1.5), RangePen = new Pen(Brush.Parse("#6fb7ff"), 1.5, DashStyle.Dash);
    private static readonly IPen TunnelPen = new Pen(Brush.Parse("#c0f4f0ff"), 1.5, DashStyle.Dash);
    private const double PinRadius = 9, PinHeight = 26;

    private Camera Camera => view.Camera;
    private EditorSession Session => view.Session;

    /// <summary>Clickable part of a note pin whose tip is at the given point.</summary>
    public static Rect PinBounds(Point tip) => new(tip.X - PinRadius, tip.Y - PinHeight - PinRadius, PinRadius * 2, PinHeight + PinRadius);

    public override void Render(DrawingContext context)
    {
        if (view.GraphicsFailed)
            DrawText(context, "The map cannot be drawn: OpenGL did not start. Updating the graphics driver usually helps.", new Point(20, 30));
        // Tunnels are out of sight, but not out of mind.
        foreach (var road in Session.World.All<Road>().Where(r => r.Structure == RoadStructure.Tunnel))
        {
            var line = Session.World.CurveOf(road).Sample();
            DrawLine(context, TunnelPen, Side(line, road.GetHalfDeck()));
            DrawLine(context, TunnelPen, Side(line, -road.GetHalfDeck()));
        }
        foreach (var id in Session.Selection)
            if (Session.World.TryGet<Entity>(id, out var entity)) DrawSelected(context, entity);
        DrawHandles(context);
        DrawPreview(context);
        foreach (var note in Session.World.All<Note>()) DrawNote(context, note);
        if (view.SelectionBox is { } box) context.DrawRectangle(new SolidColorBrush(Colors.White, 0.08), ThinPen, box);
    }

    private void DrawSelected(DrawingContext context, Entity entity)
    {
        switch (entity)
        {
            case WorldObject obj:
                DrawBox(context, SelectionPen, obj);
                if (obj.Properties.GetValueOrDefault("radius") is NumberValue { Value: > 0 } radius)
                    DrawOnGround(context, RangePen, Circle(obj.Position, (float)radius.Value));
                break;
            case Road road:
                var line = Session.World.CurveOf(road).Sample();
                var half = road.GetWidth() / 2;
                foreach (var side in new[] { Side(line, half), Side(line, -half) })
                    if (road.FollowsGround()) DrawOnGround(context, SelectionPen, side);
                    else DrawLine(context, SelectionPen, side);
                break;
            case Area area:
                Vector3[] outline = [.. area.Points.Append(area.Points[0]).Select(p => p.Lift(area.WaterLevel))];
                if (Session.World.Info.Library.IsLiquid(area.Surface)) DrawLine(context, SelectionPen, outline);
                else DrawOnGround(context, SelectionPen, outline);
                break;
        }
    }

    private void DrawHandles(DrawingContext context)
    {
        foreach (var handle in view.Handles())
        {
            if (Camera.Project(handle.Position) is not { } at) continue;
            if (handle.Anchor is { } anchor && Camera.Project(anchor) is { } from)
            {
                context.DrawLine(ThinPen, from, at);
                context.DrawEllipse(Dark, SelectionPen, at, 5, 5);
            }
            else context.DrawRectangle(Light, SelectionPen, new Rect(at.X - 5, at.Y - 5, 10, 10));
        }
    }

    private void DrawPreview(DrawingContext context)
    {
        if (Session.Adjusting is { Outline: var outline })
            DrawOnGround(context, ThinPen, [.. outline.Append(outline[0]).Select(p => p.Lift())]);
        if (view.Cursor3D is not { } cursor) return;
        switch (Session.Tool)
        {
            case Tool.Place when Session.PlaceGroup is { } group:
                DrawGroup(context, group.At(Session.World.Ground, Session.Library, cursor.Flat(), view.PlaceRotation));
                break;
            case Tool.Place:
                if (Session.PlaceType is { } type) DrawBox(context, PreviewPen, type.Create(cursor, view.PlaceRotation));
                break;
            case Tool.Road when !Session.DrawsGrid:
                var half = Session.NewRoad.GetWidth() / 2;
                if (HeightNote(cursor).Length == 0) DrawOnGround(context, PreviewPen, Circle(cursor, half));
                else
                {
                    DrawLine(context, PreviewPen, Circle(cursor, half));
                    DrawLine(context, ThinPen, [Session.World.Ground.Drop(cursor), cursor]);
                    if (view.RoadStart is null) DrawLabel(context, cursor, HeightNote(cursor).Trim());
                }
                if (view.RoadStart is not { } start || Vector3.Distance(start, cursor) < 0.01f) break;
                var road = Session.NewRoad;
                var line = RoadCurve.Of(road, start, cursor).Sample();
                foreach (var side in new[] { Side(line, half), Side(line, -half) })
                    if (road.FollowsGround()) DrawOnGround(context, PreviewPen, side);
                    else DrawLine(context, PreviewPen, side);
                DrawLabel(context, cursor, $"{Vector2.Distance(start.Flat(), cursor.Flat()):0} m{HeightNote(cursor)}");
                break;
            case Tool.Terrain:
                DrawOnGround(context, SelectionPen, Circle(cursor, Session.BrushRadius));
                DrawOnGround(context, ThinPen, Circle(cursor, Session.BrushRadius / 2));
                DrawLabel(context, cursor, $"{cursor.Y:0.0} m high");
                break;
            case var _ when Session.DrawsOutline:
                DrawOnGround(context, PreviewPen, [.. view.AreaPoints.Select(p => p.Lift()), cursor]);
                foreach (var point in view.AreaPoints)
                    if (Camera.Project(Session.World.Ground.Drop(point)) is { } corner)
                        context.DrawRectangle(Light, SelectionPen, new Rect(corner.X - 4, corner.Y - 4, 8, 8));
                break;
        }
    }

    private string HeightNote(Vector3 position)
    {
        var height = position.Y - Session.World.Ground.Height(position);
        return Math.Abs(height) < 0.5f ? "" : height > 0 ? $"  {height:0.#} m up" : $"  {-height:0.#} m down";
    }

    private void DrawNote(DrawingContext context, Note note)
    {
        if (Camera.Project(note.Position) is not { } tip || !Bounds.Inflate(200).Contains(tip)) return;
        var selected = Session.Selection.Contains(note.Id);
        var color = note.Status == NoteStatus.Done ? Done : Open;
        var head = tip - new Point(0, PinHeight);
        context.DrawLine(new Pen(selected ? Accent : Dark, 2), tip, head);
        context.DrawEllipse(color, selected ? new Pen(Accent, 3) : PinPen, head, PinRadius, PinRadius);

        // Finished notes keep their pin but stop shouting.
        if (note.Text.Length == 0 || note.Status == NoteStatus.Done && !selected) return;
        var firstLine = note.Text.ReplaceLineEndings("\n").Split('\n')[0];
        DrawText(context, firstLine.Length > 42 ? firstLine[..40] + "…" : firstLine, head + new Point(PinRadius + 6, 0));
    }

    private void DrawLabel(DrawingContext context, Vector3 at, string text)
    {
        if (Camera.Project(at) is { } point) DrawText(context, text, point + new Point(16, -16));
    }

    private static void DrawText(DrawingContext context, string text, Point left)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Light);
        var origin = new Point(left.X + 7, left.Y - formatted.Height / 2);
        context.DrawRectangle(Dark, null, new RoundedRect(new Rect(left.X, origin.Y - 3, formatted.Width + 14, formatted.Height + 6), 5));
        context.DrawText(formatted, origin);
    }

    private void DrawGroup(DrawingContext context, Group group)
    {
        // Large groups are drawn on every move of the mouse, so they get by with less.
        const int maxBoxes = 150;
        foreach (var area in group.Areas) DrawOnGround(context, ThinPen, [.. area.Points.Append(area.Points[0]).Select(p => p.Lift())]);
        var nodes = group.RoadNodes.ToDictionary(n => n.Id, n => n.Position);
        foreach (var road in group.Roads)
        {
            var line = RoadCurve.Of(road, nodes[road.StartNode], nodes[road.EndNode]).Sample();
            foreach (var side in new[] { Side(line, road.GetWidth() / 2), Side(line, -road.GetWidth() / 2) })
                if (road.FollowsGround()) DrawOnGround(context, PreviewPen, side);
                else DrawLine(context, PreviewPen, side);
        }
        foreach (var obj in group.Objects)
            if (group.Objects.Length <= maxBoxes) DrawBox(context, ThinPen, obj);
            else if (Footprint.Of(obj).Corners() is var c) DrawLine(context, ThinPen, [.. c.Append(c[0]).Select(p => p.Lift(obj.Position.Y))]);
    }

    private void DrawBox(DrawingContext context, IPen pen, WorldObject obj)
    {
        var placement = Matrix4x4.CreateRotationY(float.DegreesToRadians(obj.Rotation)) * Matrix4x4.CreateTranslation(obj.Position);
        Vector3[] bottom = [Corner(-1, -1), Corner(1, -1), Corner(1, 1), Corner(-1, 1), Corner(-1, -1)];
        var top = bottom.Select(p => p + new Vector3(0, obj.Size.Y, 0)).ToArray();
        DrawLine(context, pen, bottom);
        DrawLine(context, pen, top);
        for (var i = 0; i < 4; i++) DrawLine(context, pen, [bottom[i], top[i]]);

        Vector3 Corner(int x, int z) => Vector3.Transform(new Vector3(x * obj.Size.X / 2, 0, z * obj.Size.Z / 2), placement);
    }

    private void DrawLine(DrawingContext context, IPen pen, IReadOnlyList<Vector3> points)
    {
        for (var i = 1; i < points.Count; i++)
            if (Camera.Project(points[i - 1]) is { } a && Camera.Project(points[i]) is { } b) context.DrawLine(pen, a, b);
    }

    /// <summary>Lets a line follow the hills, by adding points wherever it could bend.</summary>
    private void DrawOnGround(DrawingContext context, IPen pen, IReadOnlyList<Vector3> points)
    {
        var ground = Session.World.Ground;
        var result = new List<Vector3> { ground.Drop(points[0]) };
        for (var i = 1; i < points.Count; i++)
        {
            Vector2 from = points[i - 1].Flat(), to = points[i].Flat();
            var steps = ground.TilesUnder(Vector2.Min(from, to), Vector2.Max(from, to)).Count == 0 ? 1
                : Math.Max(1, (int)(Vector2.Distance(from, to) / TerrainTile.CellSize));
            for (var step = 1; step <= steps; step++) result.Add(ground.Drop(Vector2.Lerp(from, to, step / (float)steps)));
        }
        DrawLine(context, pen, result);
    }

    private static Vector3[] Circle(Vector3 center, float radius) => [.. Enumerable.Range(0, 49).Select(i =>
        center + new Vector3(MathF.Cos(i * MathF.Tau / 48), 0, MathF.Sin(i * MathF.Tau / 48)) * radius)];

    private static Vector3[] Side(Vector3[] line, float offset) => [.. line.Select((p, i) =>
    {
        var along = line[Math.Min(i + 1, line.Length - 1)] - line[Math.Max(i - 1, 0)];
        return along.LengthSquared() < 1e-8f ? p : p + Vector3.Normalize(new(-along.Z, 0, along.X)) * offset;
    })];
}
