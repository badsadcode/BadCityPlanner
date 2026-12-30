using System.Diagnostics;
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
    public const float MinBrushRadius = 5, MaxBrushRadius = 200, MaxPointHeight = 200;

    private readonly GlScene _scene = new();
    private readonly ViewportOverlay _overlay;
    private EditorSession? _session;
    private readonly SceneBuilder _builder = new();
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
        Camera.GroundHeight = p => _session?.World.Ground.Height(p) ?? 0;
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
            // The ground below a resting mouse may have moved.
            if (Cursor3D is not null) UpdateCursor();
            Redraw();
        };
        session.Opened += () =>
        {
            CancelDrawing();
            Camera.LookAt(Vector3.Zero);
        };
        session.FocusRequested += position =>
        {
            Camera.LookAt(position);
            Redraw();
        };
        Redraw();
    }

    public void SetTopDown(bool topDown)
    {
        if (Camera.TopDown == topDown) return;
        Camera.TopDown = topDown;
        Camera.LookAt(Camera.Target);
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
            _scene.SetGeometry(_builder.Build(_session.World));
        }
        _scene.ShowContours = _session?.Tool == Tool.Terrain;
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

        if (properties.IsRightButtonPressed && !Camera.TopDown) _drag = new OrbitDrag(Camera);
        else if (properties.IsMiddleButtonPressed || properties.IsRightButtonPressed) _drag = new PanDrag(Camera, GroundAt(_pressedAt));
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
        // Before letting go of the pointer, because losing it clears the selection box.
        drag.End(_dragStarted);
        e.Pointer.Capture(null);
        // A right click that did not turn the camera finishes what is being drawn.
        if (!_dragStarted && e.InitialPressMouseButton == MouseButton.Right) FinishDrawing();
        Redraw();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag?.End(false);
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
        var at = e.GetPosition(this);
        Camera.Zoom(GroundAt(at), at, (float)e.Delta.Y);
        UpdateCursor();
        e.Handled = true;
        Redraw();
    }

    private void UpdateCursor()
    {
        var ground = GroundAt(_pointer);
        var deck = Session.Tool == Tool.Place && Session.PlaceGroup is null || Session.Tool is Tool.Note or Tool.Road && !Session.DrawsOutline ? DeckAt(_pointer) : null;
        Cursor3D = Session.Tool switch
        {
            Tool.Road when Session.DrawsGrid => ground is { } at ? RoadOperations.SnapPoint(Session.World, at, RoadSnapDistance) ?? SnapOnGround(at) : null,
            Tool.Road => RoadPoint(ground, deck),
            Tool.Note => deck?.At ?? ground,
            Tool.Place when deck is { } d => SnapOnDeck(d.At),
            _ when ground is null => null,
            Tool.Terrain => ground,
            _ => SnapOnGround(ground.Value)
        };
        CursorMoved?.Invoke(Cursor3D);
    }

    /// <summary>
    /// Where the next road point goes. The ends and decks of visible bridges come first, because
    /// the ground behind them is not what the user is pointing at.
    /// </summary>
    private Vector3? RoadPoint(Vector3? ground, (string Id, Vector3 At)? deck)
    {
        var world = Session.World;
        var raisedNode = world.All<RoadNode>().Where(n => !world.Ground.Carries(n.Position) && IsNear(_pointer, n.Position))
            .OrderBy(n => Vector3.Distance(n.Position, Camera.Eye)).FirstOrDefault();
        if (raisedNode is not null) return raisedNode.Position;
        if (deck is { } d) return world.CurveOf(world.Get<Road>(d.Id)).Closest(d.At).Point;
        if (ground is null) return null;

        var point = SnapOnGround(ground.Value);
        if (Session.RoadStructure != RoadStructure.Ground && Session.PointHeight != 0)
        {
            point.Y = Session.RoadStructure == RoadStructure.Bridge
                ? world.SurfaceHeight(point.Flat()) + Session.PointHeight : point.Y - Session.PointHeight;
            return RoadOperations.SnapPoint(world, point, RoadSnapDistance) ?? point;
        }
        return RoadOperations.SnapPoint(world, ground.Value, RoadSnapDistance) ?? point;
    }

    /// <summary>The bridge deck under the cursor, unless the ground is in front of it.</summary>
    private (string Id, Vector3 At)? DeckAt(Point screen)
    {
        var ray = Camera.RayAt(screen);
        var limit = Session.World.Ground.Hit(ray) is { } ground ? Vector3.Distance(ray.Origin, ground) : float.MaxValue;
        return RoadsHit(ray, RoadStructure.Bridge).Where(h => h.Distance < limit).Select(h => ((string, Vector3)?)(h.Id, h.At)).FirstOrDefault();
    }

    /// <summary>Bridges or tunnels hit by a ray, the closest first.</summary>
    private IEnumerable<(string Id, Vector3 At, float Distance)> RoadsHit(Ray ray, RoadStructure structure) =>
        from road in Session.World.All<Road>()
        where road.Structure == structure
        let hit = Session.World.CurveOf(road).Hit(ray, road.GetHalfDeck())
        where hit is not null
        let distance = Vector3.Distance(ray.Origin, hit.Value)
        orderby distance
        select (road.Id, hit.Value, distance);

    private Vector3 SnapOnDeck(Vector3 position)
    {
        var snapped = Session.Snap(position);
        return new WorldEdit(Session.World).DeckUnder(snapped) is { } height ? snapped with { Y = height } : position;
    }

    private Vector3? GroundAt(Point screen) => Session.World.Ground.Hit(Camera.RayAt(screen));
    private Vector3 SnapOnGround(Vector3 position) => Session.World.Ground.Drop(Session.Snap(position));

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
            case Tool.Terrain:
                _drag = new BrushDrag(this, position, invert: modifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Tool.Place when Session.PlaceGroup is { } group:
                Session.Edit($"Place {group.Name}", e => e.PlaceGroup(group, position.Flat(), PlaceRotation, Session.LevelGround));
                break;
            case Tool.Place:
                if (Session.PlaceType is not { } type) break;
                var obj = type.Create(position, PlaceRotation);
                Session.Edit($"Place {type.Name.ToLowerInvariant()}", e =>
                {
                    e.Put(obj);
                    if (Session.LevelGround && type.LevelGround && e.Ground.Carries(position)) e.LevelUnder([obj.Id]);
                });
                break;
            case var _ when Session.DrawsOutline && (clickCount > 1 || IsNear(_pointer, AreaPoints.Count > 2 ? Session.World.Ground.Drop(AreaPoints[0]) : null)):
                FinishDrawing();
                break;
            case var _ when Session.DrawsOutline:
                if (AreaPoints.Count == 0) Session.StopAdjusting();
                AreaPoints.Add(position.Flat());
                break;
            case Tool.Road when clickCount > 1:
                FinishDrawing();
                break;
            case Tool.Road:
                if (RoadStart is { } start && Vector3.Distance(start, position) > 1)
                    Session.Edit("Build road", e =>
                    {
                        var roads = e.Connect(e.NodeAt(start, 0.5f, start.Y), e.NodeAt(position, 0.5f, position.Y), Session.NewRoad);
                        if (Session.LevelGround) e.LevelUnder(roads);
                    });
                RoadStart = position;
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
        // Areas are often the land that everything stands on. Only a selected one moves, so that a box can start anywhere.
        if (Session.World.TryGet<Area>(hit.Id, out _) && (modifiers.HasFlag(KeyModifiers.Shift) || !Session.Selection.Contains(hit.Id)))
        {
            _drag = new BoxSelectDrag(this, _pointer, modifiers.HasFlag(KeyModifiers.Shift), hit.Id);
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
            var area = new Area
            {
                Id = EntityId.New<Area>(), Surface = Session.AreaSurface.Key, Layer = layer, Points = [.. AreaPoints],
                WaterLevel = Session.World.LevelForWater(AreaPoints)
            };
            Session.Edit("Draw area", e => e.Put(area));
        }
        if (Session.Tool == Tool.Fill && AreaPoints.Count >= 3) Session.Fill.Start(AreaPoints);
        if (Session.Tool == Tool.Road && AreaPoints.Count >= 3) Session.Grid.Start(AreaPoints);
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
            case Key.L: Session.SetTool(Tool.Fill); break;
            case Key.T: Session.SetTool(Tool.Terrain); break;
            case Key.G: Session.LevelUnderSelection(); break;
            case Key.PageUp: ChangeHeight(1); break;
            case Key.PageDown: ChangeHeight(-1); break;
            case Key.OemOpenBrackets: ResizeBrush(1 / 1.2f); break;
            case Key.OemCloseBrackets: ResizeBrush(1.2f); break;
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

    private void ChangeHeight(float metres)
    {
        if (Session.Tool != Tool.Road)
        {
            Session.LiftSelection(metres);
            return;
        }
        // Up is up: for a tunnel that means less deep.
        var change = Session.RoadStructure == RoadStructure.Tunnel ? -metres : metres;
        Session.PointHeight = Math.Clamp(Session.PointHeight + change, 0, MaxPointHeight);
        Session.NotifyChanged();
    }

    private void ResizeBrush(float factor)
    {
        Session.BrushRadius = Math.Clamp(MathF.Round(Session.BrushRadius * factor), MinBrushRadius, MaxBrushRadius);
        Session.NotifyChanged();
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
        else if (Session.Adjusting is not null)
        {
            Session.StopAdjusting();
            Session.NotifyChanged();
        }
        else if (Session.Tool != Tool.Select) Session.SetTool(Tool.Select);
        else Session.Select();
    }

    // ---- Finding things ----

    /// <summary>Something small to grab on the selected road or area.</summary>
    /// <param name="Position">Where it is drawn.</param>
    /// <param name="Anchor">What it is tied to, for curve handles.</param>
    /// <param name="Label">Name of the edit.</param>
    /// <param name="MoveTo">Makes the edit.</param>
    /// <param name="Snaps">Whether it snaps to the grid.</param>
    /// <param name="IsRaised">Moves level at its own height instead of over the ground.</param>
    internal sealed record Handle(
        Vector3 Position, Vector3? Anchor, string Label, Action<WorldEdit, Vector3> MoveTo, bool Snaps = true, bool IsRaised = false);

    internal IEnumerable<Handle> Handles()
    {
        if (Session.Tool != Tool.Select || Session.Selection.Count != 1) yield break;
        var id = Session.Selection.First();
        var world = Session.World;
        var ground = world.Ground;

        if (world.TryGet<Road>(id, out var road))
        {
            var curve = world.CurveOf(road);
            var raised = !road.FollowsGround();
            // Without the arch, which the road adds by itself.
            Vector3 toStart = road.StartHandle ?? (curve.P3 - curve.P0) / 3, toEnd = road.EndHandle ?? (curve.P0 - curve.P3) / 3;
            yield return new(Place(curve.P0), null, "Move junction", (e, p) => MoveNode(e, road.StartNode, p),
                IsRaised: raised && !ground.Carries(curve.P0));
            yield return new(Place(curve.P3), null, "Move junction", (e, p) => MoveNode(e, road.EndNode, p),
                IsRaised: raised && !ground.Carries(curve.P3));
            // Handles only steer sideways: they leave the height alone.
            yield return new(Place(curve.P1), Place(curve.P0), "Bend road",
                (e, p) => Bend(e, (p - curve.P0) with { Y = toStart.Y }, null), Snaps: false, IsRaised: raised);
            yield return new(Place(curve.P2), Place(curve.P3), "Bend road",
                (e, p) => Bend(e, null, (p - curve.P3) with { Y = toEnd.Y }), Snaps: false, IsRaised: raised);

            Vector3 Place(Vector3 p) => raised ? p : ground.Drop(p);

            void MoveNode(WorldEdit edit, string node, Vector3 to) =>
                edit.Move([node], (to - edit.Get<RoadNode>(node).Position) with { Y = 0 });

            // Bending one end pins the other handle where it is, or the road would swing around.
            void Bend(WorldEdit edit, Vector3? start, Vector3? end) => edit.Put(edit.Get<Road>(id) with
            {
                StartHandle = start ?? toStart, EndHandle = end ?? toEnd
            });
        }
        else if (world.TryGet<Area>(id, out var area))
        {
            for (var i = 0; i < area.Points.Length; i++)
            {
                var index = i;
                yield return new(ground.Drop(area.Points[i]), null, "Move corner", (e, p) =>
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
        var ground = world.Ground.Hit(ray);
        // Hills hide what is behind them. The slack lets you grab things that are sunk into a slope.
        var limit = ground is { } spot ? Vector3.Distance(ray.Origin, spot) + 5 : float.MaxValue;
        var hit = world.All<WorldObject>().Select(o => (o.Id, Distance: ray.HitObject(o)))
            .Where(x => x.Distance < limit).OrderBy(x => x.Distance).FirstOrDefault();
        if (DeckAt(screen) is { } deck && (hit.Id is null || Vector3.Distance(ray.Origin, deck.At) < hit.Distance)) return deck;
        if (hit.Id is not null) return (hit.Id, ray.Origin + ray.Direction * hit.Distance!.Value);

        if (ground is not { } onGround) return null;
        var road = world.All<Road>().Where(r => r.FollowsGround()).Select(r => (Road: r, world.CurveOf(r).Closest(onGround).Distance))
            .Where(x => x.Distance <= Math.Max(x.Road.GetWidth() / 2, Camera.MetresPerPixel * 6)).OrderBy(x => x.Distance).FirstOrDefault();
        if (road.Road is not null) return (road.Road.Id, onGround);
        // Tunnels are drawn as outlines, so they can be clicked through the ground.
        foreach (var tunnel in RoadsHit(ray, RoadStructure.Tunnel)) return (tunnel.Id, tunnel.At);
        var area = world.All<Area>().Where(a => Polygon.Contains(a.Points, onGround.Flat())).MaxBy(a => a.Layer);
        return area is null ? null : (area.Id, onGround);
    }

    internal IEnumerable<Vector3> PositionsOf(string id) => !Session.World.TryGet<Entity>(id, out var entity) ? [] : entity switch
    {
        WorldObject o => [o.Position],
        RoadNode n => [n.Position],
        Road r => [Session.World.Get<RoadNode>(r.StartNode).Position, Session.World.Get<RoadNode>(r.EndNode).Position],
        Area a => a.Points.Select(Session.World.Ground.Drop),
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

    private sealed class OrbitDrag(Camera camera) : IDrag
    {
        public void Move(Point previous, Point current) =>
            camera.Orbit((float)(previous.X - current.X) * 0.006f, (float)(current.Y - previous.Y) * 0.006f);
    }

    private sealed class PanDrag(Camera camera, Vector3? grabbed) : IDrag
    {
        public void Move(Point previous, Point current)
        {
            if (grabbed is { } spot) camera.Pan(spot, current);
        }
    }

    /// <summary>Keeps shaping the ground for as long as the button is down, also when the mouse rests.</summary>
    private sealed class BrushDrag : IDrag
    {
        private readonly WorldViewport _view;
        private readonly bool _invert;
        private readonly float _startHeight;
        private readonly object _mergeKey = new();
        private readonly DispatcherTimer _timer;
        private long _lastTick = Stopwatch.GetTimestamp();

        public BrushDrag(WorldViewport view, Vector3 start, bool invert)
        {
            (_view, _invert, _startHeight) = (view, invert, start.Y);
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Input, (_, _) => Tick());
            _timer.Start();
        }

        public void Move(Point previous, Point current) { }
        public void End(bool moved) => _timer.Stop();

        private void Tick()
        {
            // A slow frame should not turn into a sudden cliff.
            var seconds = Math.Min((float)Stopwatch.GetElapsedTime(_lastTick).TotalSeconds, 0.1f);
            _lastTick = Stopwatch.GetTimestamp();
            _view.UpdateCursor();
            if (_view.Cursor3D is not { } cursor) return;

            var session = _view.Session;
            var (center, radius) = (cursor.Flat(), session.BrushRadius);
            var amount = session.BrushStrength * seconds;
            var share = Math.Min(1, amount / 2);
            session.Edit($"{session.TerrainMode} ground", e =>
            {
                switch (session.TerrainMode)
                {
                    case TerrainMode.Smooth: e.Smooth(center, radius, share); break;
                    case TerrainMode.Flatten: e.Flatten(center, radius, _startHeight, share); break;
                    default: e.Raise(center, radius, session.TerrainMode == TerrainMode.Raise != _invert ? amount : -amount); break;
                }
            }, _mergeKey);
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
            var target = handle.IsRaised ? view.Camera.RayAt(current).HitGround(handle.Position.Y) : view.GroundAt(current);
            if (target is not { } ground) return;
            view.Session.Edit(handle.Label, e => handle.MoveTo(e, handle.Snaps ? view.Session.Snap(ground) : ground), _mergeKey);
        }
    }

    /// <param name="clicked">The area below the start, which is what a click without a drag is about.</param>
    private sealed class BoxSelectDrag(WorldViewport view, Point start, bool add, string? clicked = null) : IDrag
    {
        public void Move(Point previous, Point current) => view.SelectionBox = new Rect(start, current).Normalize();

        public void End(bool moved)
        {
            var box = view.SelectionBox;
            view.SelectionBox = null;
            if (!moved && clicked is not null)
            {
                if (add) view.Session.ToggleSelected(clicked);
                else view.Session.Select(clicked);
                return;
            }
            // Areas are left out: a box over a neighbourhood should not grab the ground below it.
            var found = moved && box is { } b
                ? view.Session.World.Entities.Where(e => e is WorldObject or Road or Note && view.PositionsOf(e.Id)
                    .All(p => view.Camera.Project(p) is { } screen && b.Contains(screen))).Select(e => e.Id).ToList()
                : [];
            view.Session.Select(add ? [.. view.Session.Selection, .. found] : found);
        }
    }
}
