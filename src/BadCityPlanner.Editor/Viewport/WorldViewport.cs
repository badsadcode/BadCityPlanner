using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Geometry;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Editor.Viewport;

/// <summary>The map: draws the world, moves the camera and turns mouse and keys into edits.</summary>
public sealed class WorldViewport : Panel
{
    private const double DragThreshold = 4, HandleRadius = 9;
    private const float RotateStep = 15;

    private readonly GlScene _scene = new();
    private readonly ViewportOverlay _overlay;
    private EditorSession? _session;
    private int _drawnVersion = -1;

    private IDrag? _drag;
    private Point _pressedAt, _pointer;
    private bool _dragStarted;

    public WorldViewport()
    {
        Focusable = true;
        ClipToBounds = true;
        // Panels without a background do not receive pointer events.
        Background = Brushes.Transparent;
        _overlay = new ViewportOverlay(this) { IsHitTestVisible = false };
        _scene.IsHitTestVisible = false;
        _scene.Camera = Camera;
        Children.AddRange([_scene, _overlay]);
        AttachedToVisualTree += (_, _) => DispatcherTimer.RunOnce(() =>
        {
            GraphicsFailed = !_scene.HasRendered;
            _overlay.InvalidateVisual();
        }, TimeSpan.FromSeconds(4));
    }

    public Camera Camera { get; } = new();
    public EditorSession Session => _session ?? throw new InvalidOperationException("Attach a session first");
    public bool ShowGrid
    {
        get => _scene.ShowGrid;
        set { _scene.ShowGrid = value; Redraw(); }
    }

    // What the active tool is in the middle of; the overlay previews it.
    internal Vector3? Cursor3D { get; private set; }
    internal Vector3? RoadStart { get; private set; }
    internal List<Vector2> AreaPoints { get; } = [];
    internal float PlaceRotation { get; private set; }
    internal Rect? SelectionBox { get; private set; }
    internal bool GraphicsFailed { get; private set; }

    /// <summary>The cursor moved to another spot on the ground (null: off the map).</summary>
    public event Action<Vector3?>? CursorMoved;
    public event Action? ViewModeChanged;

    public void Attach(EditorSession session)
    {
        _session = session;
        var tool = session.Tool;
        session.Changed += () =>
        {
            if (session.Tool != tool) CancelDrawing();
            tool = session.Tool;
            Redraw();
        };
        session.Opened += () =>
        {
            CancelDrawing();
            Camera.Target = Vector3.Zero;
        };
        session.FocusRequested += position =>
        {
            Camera.Target = position with { Y = 0 };
            Redraw();
        };
        Redraw();
    }

    public void SetTopDown(bool topDown)
    {
        if (Camera.TopDown == topDown) return;
        Camera.TopDown = topDown;
        ViewModeChanged?.Invoke();
        Redraw();
    }

    public void FocusSelection()
    {
        var positions = Session.Selection.SelectMany(PositionsOf).ToList();
        if (positions.Count > 0) Session.Focus(positions.Aggregate(Vector3.Add) / positions.Count);
    }

    private void Redraw()
    {
        if (_session is not null && _drawnVersion != _session.WorldVersion)
        {
            _drawnVersion = _session.WorldVersion;
            _scene.SetGeometry(SceneGeometry.Build(_session.World));
        }
        _scene.RequestNextFrameRendering();
        _overlay.InvalidateVisual();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Camera.ViewSize = finalSize;
        return base.ArrangeOverride(finalSize);
    }

    // ---- Mouse ----

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_drag is not null) return;
        _pressedAt = _pointer = e.GetPosition(this);
        _dragStarted = false;
        var properties = e.GetCurrentPoint(this).Properties;

        if (properties.IsMiddleButtonPressed) _drag = new CameraDrag(Camera, Orbit: false);
        else if (properties.IsRightButtonPressed) _drag = new CameraDrag(Camera, Orbit: !Camera.TopDown);
        else if (properties.IsLeftButtonPressed) PressLeft(e.KeyModifiers, e.ClickCount);
        if (_drag is not null) e.Pointer.Capture(this);
        e.Handled = true;
        Redraw();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var previous = _pointer;
        _pointer = e.GetPosition(this);
        UpdateCursor();

        if (_drag is not null)
        {
            _dragStarted |= Point.Distance(_pointer, _pressedAt) > DragThreshold;
            if (_dragStarted) _drag.Move(previous, _pointer);
        }
        Redraw();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is null) return;
        var drag = _drag;
        _drag = null;
        e.Pointer.Capture(null);
        drag.End(_dragStarted);
        // A right click that did not turn the camera finishes what is being drawn.
        if (!_dragStarted && e.InitialPressMouseButton == MouseButton.Right) FinishDrawing();
        Redraw();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = null;
        SelectionBox = null;
        Redraw();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Cursor3D = null;
        CursorMoved?.Invoke(null);
        Redraw();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Camera.Zoom(e.GetPosition(this), (float)e.Delta.Y);
        UpdateCursor();
        e.Handled = true;
        Redraw();
    }

    private void UpdateCursor()
    {
        var ground = Camera.RayAt(_pointer).HitGround();
        Cursor3D = ground is null ? null : Session.Tool switch
        {
            Tool.Road => RoadOperations.SnapPoint(Session.World, ground.Value, RoadSnapDistance) ?? Session.Snap(ground.Value),
            Tool.Note => ground,
            _ => Session.Snap(ground.Value)
        };
        CursorMoved?.Invoke(Cursor3D);
    }

    private float RoadSnapDistance => Math.Max(1, Camera.MetresPerPixel * 12);

    private void PressLeft(KeyModifiers modifiers, int clickCount)
    {
        UpdateCursor();
        if (Session.Tool == Tool.Select)
        {
            PressSelect(modifiers);
            return;
        }
        if (Session.Tool == Tool.Note)
        {
            var hit = Pick(_pointer);
            if (hit is { } picked && !Session.World.TryGet<Note>(picked.Id, out _)) Session.AddNote(picked.At, picked.Id);
            else if (Cursor3D is { } spot) Session.AddNote(spot, null);
            return;
        }
        if (Cursor3D is not { } position) return;
        switch (Session.Tool)
        {
            case Tool.Place:
                var obj = Session.PlaceType.Create(position, PlaceRotation);
                Session.Edit($"Place {Session.PlaceType.DisplayName.ToLowerInvariant()}", e => e.Put(obj));
                break;
            case Tool.Road when clickCount > 1:
                FinishDrawing();
                break;
            case Tool.Road:
                if (RoadStart is { } start && Vector3.Distance(start, position) > 1)
                    Session.Edit("Build road", e => e.Connect(e.NodeAt(start, 0.5f), e.NodeAt(position, 0.5f), Session.RoadStyle));
                RoadStart = position;
                break;
            case Tool.Area when clickCount > 1 || IsNear(_pointer, AreaPoints.Count > 2 ? AreaPoints[0].Lift() : null):
                FinishDrawing();
                break;
            case Tool.Area:
                AreaPoints.Add(position.Flat());
                break;
        }
    }

    private void PressSelect(KeyModifiers modifiers)
    {
        if (Handles().FirstOrDefault(h => IsNear(_pointer, h.Position)) is { } handle)
        {
            _drag = new HandleDrag(this, handle);
            return;
        }
        if (Pick(_pointer) is not { } hit)
        {
            _drag = new BoxSelectDrag(this, _pointer, modifiers.HasFlag(KeyModifiers.Shift));
            return;
        }
        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            Session.ToggleSelected(hit.Id);
            return;
        }
        if (!Session.Selection.Contains(hit.Id)) Session.Select(hit.Id);
        _drag = new MoveDrag(this, hit.At, PositionsOf(hit.Id).First());
    }

    private void FinishDrawing()
    {
        if (Session.Tool == Tool.Area && AreaPoints.Count >= 3)
        {
            var layer = Session.World.All<Area>().Select(a => a.Layer + 1).DefaultIfEmpty(0).Max();
            var area = new Area { Id = EntityId.New<Area>(), Surface = Session.AreaSurface, Layer = layer, Points = [.. AreaPoints] };
            Session.Edit("Draw area", e => e.Put(area));
        }
        CancelDrawing();
    }

    private void CancelDrawing()
    {
        RoadStart = null;
        AreaPoints.Clear();
    }

    // ---- Keyboard ----

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.V: Session.SetTool(Tool.Select); break;
            case Key.B: Session.SetTool(Tool.Place); break;
            case Key.R: Session.SetTool(Tool.Road); break;
            case Key.A: Session.SetTool(Tool.Area); break;
            case Key.N: Session.SetTool(Tool.Note); break;
            case Key.Q: Rotate(RotateStep); break;
            case Key.E: Rotate(-RotateStep); break;
            case Key.F: FocusSelection(); break;
            case Key.Tab: SetTopDown(!Camera.TopDown); break;
            case Key.Delete or Key.Back: Session.DeleteSelection(); break;
            case Key.Enter: FinishDrawing(); break;
            case Key.Escape: PressEscape(); break;
            default: e.Handled = false; break;
        }
        Redraw();
    }

    private void Rotate(float degrees)
    {
        if (Session.Tool == Tool.Place) PlaceRotation = (PlaceRotation + degrees + 360) % 360;
        else Session.RotateSelection(degrees);
    }

    /// <summary>Backs out one step: the drawing, then the tool, then the selection.</summary>
    private void PressEscape()
    {
        if (RoadStart is not null || AreaPoints.Count > 0) CancelDrawing();
        else if (Session.Tool != Tool.Select) Session.SetTool(Tool.Select);
        else Session.Select();
    }

    // ---- Finding things ----

    /// <summary>Something small to grab on the selected road or area.</summary>
    internal sealed record Handle(Vector3 Position, Vector3? Anchor, string Label, Action<WorldEdit, Vector3> MoveTo, bool Snaps = true);

    internal IEnumerable<Handle> Handles()
    {
        if (Session.Tool != Tool.Select || Session.Selection.Count != 1) yield break;
        var id = Session.Selection.First();
        var world = Session.World;

        if (world.TryGet<Road>(id, out var road))
        {
            var curve = world.CurveOf(road);
            yield return new(curve.P0, null, "Move junction", (e, p) => e.Move([road.StartNode], p - e.Get<RoadNode>(road.StartNode).Position));
            yield return new(curve.P3, null, "Move junction", (e, p) => e.Move([road.EndNode], p - e.Get<RoadNode>(road.EndNode).Position));
            yield return new(curve.P1, curve.P0, "Bend road", (e, p) => Bend(e, p - curve.P0, null), Snaps: false);
            yield return new(curve.P2, curve.P3, "Bend road", (e, p) => Bend(e, null, p - curve.P3), Snaps: false);

            // Bending one end pins the other handle where it is, or the road would swing around.
            void Bend(WorldEdit edit, Vector3? start, Vector3? end) => edit.Put(edit.Get<Road>(id) with
            {
                StartHandle = start ?? curve.P1 - curve.P0, EndHandle = end ?? curve.P2 - curve.P3
            });
        }
        else if (world.TryGet<Area>(id, out var area))
        {
            for (var i = 0; i < area.Points.Length; i++)
            {
                var index = i;
                yield return new(area.Points[i].Lift(), null, "Move corner", (e, p) =>
                {
                    var current = e.Get<Area>(id);
                    e.Put(current with { Points = current.Points.SetItem(index, p.Flat()) });
                });
            }
        }
    }

    /// <summary>What is under the cursor: notes first, then the closest object, then roads, then areas.</summary>
    private (string Id, Vector3 At)? Pick(Point screen)
    {
        var world = Session.World;
        var note = world.All<Note>().FirstOrDefault(n =>
            Camera.Project(n.Position) is { } p && ViewportOverlay.PinBounds(p).Contains(screen));
        if (note is not null) return (note.Id, note.Position);

        var ray = Camera.RayAt(screen);
        var hit = world.All<WorldObject>().Select(o => (o.Id, Distance: ray.HitObject(o)))
            .Where(x => x.Distance is not null).OrderBy(x => x.Distance).FirstOrDefault();
        if (hit.Id is not null) return (hit.Id, ray.Origin + ray.Direction * hit.Distance!.Value);

        if (ray.HitGround() is not { } ground) return null;
        var road = world.All<Road>().Select(r => (Road: r, world.CurveOf(r).Closest(ground).Distance))
            .Where(x => x.Distance <= Math.Max(x.Road.GetWidth() / 2, Camera.MetresPerPixel * 6)).OrderBy(x => x.Distance).FirstOrDefault();
        if (road.Road is not null) return (road.Road.Id, ground);
        var area = world.All<Area>().Where(a => Polygon.Contains(a.Points, ground.Flat())).MaxBy(a => a.Layer);
        return area is null ? null : (area.Id, ground);
    }

    internal IEnumerable<Vector3> PositionsOf(string id) => !Session.World.TryGet<Entity>(id, out var entity) ? [] : entity switch
    {
        WorldObject o => [o.Position],
        RoadNode n => [n.Position],
        Road r => [Session.World.Get<RoadNode>(r.StartNode).Position, Session.World.Get<RoadNode>(r.EndNode).Position],
        Area a => a.Points.Select(p => p.Lift()),
        Note n => [n.Position],
        _ => []
    };

    private bool IsNear(Point screen, Vector3? position) =>
        position is { } p && Camera.Project(p) is { } projected && Point.Distance(projected, screen) <= HandleRadius;

    // ---- Drags ----

    private interface IDrag
    {
        void Move(Point previous, Point current);
        void End(bool moved) { }
    }

    private sealed record CameraDrag(Camera Camera, bool Orbit) : IDrag
    {
        public void Move(Point previous, Point current)
        {
            if (!Orbit) Camera.Pan(previous, current);
            else Camera.Orbit((float)(previous.X - current.X) * 0.006f, (float)(current.Y - previous.Y) * 0.006f);
        }
    }

    /// <summary>
    /// Moves the selection. The drag runs in a plane at the height that was grabbed, so a tower
    /// held by its roof follows the cursor.
    /// </summary>
    private sealed class MoveDrag(WorldViewport view, Vector3 grabbed, Vector3 origin) : IDrag
    {
        private readonly object _mergeKey = new();
        private Vector3 _moved;

        public void Move(Point previous, Point current)
        {
            if (view.Camera.RayAt(current).HitGround(grabbed.Y) is not { } now) return;
            var total = view.Session.Snap(origin + now - grabbed) - origin;
            var step = total - _moved;
            _moved = total;
            view.Session.Edit("Move", e => e.Move(view.Session.Selection, step), _mergeKey);
        }
    }

    private sealed class HandleDrag(WorldViewport view, Handle handle) : IDrag
    {
        private readonly object _mergeKey = new();

        public void Move(Point previous, Point current)
        {
            if (view.Camera.RayAt(current).HitGround(handle.Position.Y) is not { } ground) return;
            view.Session.Edit(handle.Label, e => handle.MoveTo(e, handle.Snaps ? view.Session.Snap(ground) : ground), _mergeKey);
        }
    }

    private sealed class BoxSelectDrag(WorldViewport view, Point start, bool add) : IDrag
    {
        public void Move(Point previous, Point current) => view.SelectionBox = new Rect(start, current).Normalize();

        public void End(bool moved)
        {
            var box = view.SelectionBox;
            view.SelectionBox = null;
            // Areas are left out: a box over a neighbourhood should not grab the ground below it.
            var found = moved && box is { } b
                ? view.Session.World.Entities.Where(e => e is WorldObject or Road or Note && view.PositionsOf(e.Id)
                    .All(p => view.Camera.Project(p) is { } screen && b.Contains(screen))).Select(e => e.Id).ToList()
                : [];
            view.Session.Select(add ? [.. view.Session.Selection, .. found] : found);
        }
    }
}
