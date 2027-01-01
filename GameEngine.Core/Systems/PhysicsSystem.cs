using GameEngine.Core.Components;
using System.Diagnostics.CodeAnalysis;

namespace GameEngine.Core.Systems
{
    public readonly struct CollisionEvent
    {
        public readonly Entity A;
        public readonly Entity B;
        public readonly Vec2 Overlap;
        public readonly Vec2 VelocityA;
        public readonly Vec2 VelocityB;

        public CollisionEvent(Entity a, Entity b, Vec2 overlap, Vec2 velocityA, Vec2 velocityB)
        {
            A = a;
            B = b;
            Overlap = overlap;
            VelocityA = velocityA;
            VelocityB = velocityB;
        }

        /// <summary>
        /// Whether this contact is between the two tags, in either order, handing the entities
        /// back in the order asked for. A contact with an entity already destroyed this frame
        /// does not match, so one pickup cannot be collected twice.
        /// </summary>
        public bool TryMatch(string firstTag, string secondTag,
            [NotNullWhen(true)] out Entity? first, [NotNullWhen(true)] out Entity? second)
        {
            (first, second) = A.Tag == firstTag && B.Tag == secondTag ? (A, B)
                : B.Tag == firstTag && A.Tag == secondTag ? (B, A)
                : ((Entity?)null, (Entity?)null);

            if (first is { Active: true } && second is { Active: true })
                return true;

            first = second = null;
            return false;
        }

        /// <summary>What an entity touched, unless either has been destroyed this frame.</summary>
        public bool TryGetOther(Entity entity, [NotNullWhen(true)] out Entity? other)
        {
            other = entity == A ? B : entity == B ? A : null;
            if (other is { Active: true } && entity.Active)
                return true;

            other = null;
            return false;
        }

        /// <summary>How fast one of the two was moving on impact, before the contact was resolved.</summary>
        public Vec2 VelocityOf(Entity entity) =>
            entity == A ? VelocityA
            : entity == B ? VelocityB
            : throw new ArgumentException($"Entity {entity.Id}:{entity.Tag} is not part of this contact.", nameof(entity));
    }

    public class PhysicsSystem : ISystem
    {
        private const double epsilon = 0.0001;

        // Use List instead of ConcurrentBag to avoid allocations
        public List<CollisionEvent> CollisionEvents { get; private set; } = new(100);

        private const double MinimumCellSize = 1.0;

        private readonly ComponentQuery<CBoundingBox, CTransform> _colliders = new();
        private readonly ComponentQuery<CGravity, CTransform> _fallers = new();

        // A cell is stamped with the frame that last put anything in it, so a still world
        // re-uses its cells without touching the dictionary and a moving one clears only what
        // it actually occupies. Cells nothing occupied this frame are dropped once the map has
        // drifted well past current demand, which is what keeps a world that travels a long
        // way from accumulating a bucket for every cell it has ever crossed. Dropped cells go
        // back to a free list, so the retained storage is a bounded high-water pool rather
        // than a per-frame allocation.
        private sealed class Cell
        {
            public readonly List<int> Items = new(8);
            public int Frame = -1;
        }

        private const int PruneSlack = 64;
        private const int MaxSweptCells = 64;

        private readonly Dictionary<long, Cell> _cells = new(1024);
        private readonly List<Cell> _occupied = new(1024);
        private readonly Stack<Cell> _freeCells = new();
        private readonly List<long> _pruneScratch = new(1024);
        private int _frame;
        private long _candidatePairs;

        private readonly List<int> _candidates = new(64);
        private readonly List<SweptContact> _sweptContacts = new(16);
        private int[] _lastPairedWith = [];
        private int[] _order = [];

        // Slot is the place in the candidate list; Direction is the way the body went along the
        // contact axis, seen from the other one.
        private readonly record struct SweptContact(int Slot, double Entry, bool OnXAxis, int Direction);

        private static readonly Comparison<SweptContact> EarliestFirst = (a, b) =>
            a.Entry != b.Entry ? a.Entry.CompareTo(b.Entry) : a.Slot.CompareTo(b.Slot);
        private double _cellSize = MinimumCellSize;

        /// <summary>Cells the broad phase keeps mapped: bounded by demand plus a fixed slack.</summary>
        public int RetainedBroadPhaseCells => _cells.Count;

        /// <summary>Cells occupied by the colliders of the frame just built.</summary>
        public int OccupiedBroadPhaseCells => _occupied.Count;

        public void Update(EntityManager entityManager, double deltaSeconds)
        {
            ReleaseOccupiedCells();
            CollisionEvents.Clear();
            _candidatePairs = 0;
            _colliders.Refresh(entityManager);
            _fallers.Refresh(entityManager);
            ProcessGravity(deltaSeconds);
            ProcessCollisions();
            DropCellsNothingOccupies();
            ScriptStats.Current?.Collided(_colliders.Items, _candidatePairs, CollisionEvents.Count);
        }

        /// <summary>
        /// Whether an entity stands on something solid: a box that blocks movement directly under its feet,
        /// while it is not on its way up. Ask this before a jump. A contact cannot answer it, because a body
        /// at rest touches the ground only every other tick: it has to sink in a little to be pushed out.
        /// </summary>
        /// <param name="entity">The one that stands, with a CBoundingBox.</param>
        /// <param name="on">Only count ground with this tag.</param>
        public bool IsStanding(Entity entity, string? on = null)
        {
            const double reach = 1;
            ArgumentNullException.ThrowIfNull(entity);
            if (!entity.TryGetComponent<CBoundingBox>(out var box) || !entity.TryGetComponent<CTransform>(out var body) || body.Velocity.Y < 0)
                return false;

            double feet = body.Position.Y + box.Size.Y, left = body.Position.X, right = left + box.Size.X;
            foreach (var (ground, solid, place) in _colliders.Items)
            {
                if (solid.BlockMovement && ground != entity && Math.Abs(place.Position.Y - feet) <= reach
                    && left < place.Position.X + solid.Size.X && right > place.Position.X && (on == null || ground.Tag == on) && ground.Active)
                    return true;
            }

            return false;
        }

        private void ProcessCollisions()
        {
            int count = _colliders.Items.Length;
            if (count < 2)
                return;

            BuildSpatialGrid();

            if (_lastPairedWith.Length < count)
                _lastPairedWith = new int[Math.Max(count, _lastPairedWith.Length * 2)];
            Array.Fill(_lastPairedWith, -1, 0, count);

            OrderColliders(count);

            for (int i = 0; i < count; i++)
            {
                (Entity entity, CBoundingBox bbox, CTransform transform) body = _colliders.Items[i];

                CollectCandidates(i, body.transform, body.bbox.Size);
                _candidates.Sort();
                _candidatePairs += _candidates.Count;

                FollowPath(i, body);

                // What was not met along the way may have been overlapping from the start.
                foreach (int j in _candidates)
                {
                    if (j < 0)
                        continue;

                    (Entity entity, CBoundingBox bbox, CTransform transform) other = _colliders.Items[j];
                    if (!QuickAABBTest(
                            body.transform.Position, body.bbox.Size, other.transform.Position, other.bbox.Size))
                        continue;

                    var (a, b) = i < j ? (body, other) : (other, body);
                    Vec2 overlap = Physics.GetOverlap(a.transform, b.transform, a.bbox, b.bbox);

                    if (overlap.X > 0.0 && overlap.Y > 0.0)
                    {
                        CollisionEvents.Add(new CollisionEvent(
                            a.entity, b.entity, overlap, a.transform.Velocity, b.transform.Velocity));

                        ResolveCollision(a.bbox, a.transform, b.bbox, b.transform);
                    }
                }
            }
        }

        // Each pair is looked at once, from the side of the body that a contact would stop, so
        // that everything it meets is taken in the order it is met. Seen from the walls instead,
        // the order would be the one they were created in, and the next floor tile could stop a
        // runner sideways before the tile underfoot had carried them.
        // Lower goes first: what is not solid before what is, then what moved before what did not,
        // then the older before the newer.
        private void OrderColliders(int count)
        {
            if (_order.Length < count)
                _order = new int[Math.Max(count, _order.Length * 2)];

            for (int i = 0; i < count; i++)
            {
                var (_, bbox, transform) = _colliders.Items[i];
                var step = transform.Position - transform.PreviousPosition;
                bool isMoving = Math.Abs(step.X) > epsilon || Math.Abs(step.Y) > epsilon;
                _order[i] = ((bbox.BlockMovement ? 2 : 0) + (isMoving ? 0 : 1)) * count + i;
            }
        }

        // A body fast enough to clear a wall inside one step never overlaps it at the end of
        // the step, so an overlap test alone cannot see the contact. Sweeping the two boxes
        // along the paths they took finds the moment they met. Only solid pairs are separated;
        // a pass-through still reports the contact, so a trigger or a pickup is not missed either.
        // A contact takes back the movement into the wall and leaves the movement along it, so a
        // body runs over a floor and slides down a wall. That bends the path, so what comes after
        // is swept again along the new one: it may meet something the old path missed, and may
        // no longer reach what the old one met. Whatever was met is marked in the candidate list,
        // which also ends the loop.
        private void FollowPath(int index, (Entity entity, CBoundingBox bbox, CTransform transform) body)
        {
            bool isBent = true;
            while (isBent)
            {
                isBent = false;
                SweepCandidates(body);

                for (int n = 0; n < _sweptContacts.Count && !isBent; n++)
                {
                    var contact = _sweptContacts[n];
                    isBent = Meet(index, body, contact);
                    if (!isBent)
                        continue;

                    // A wall made of several boxes is met all at once.
                    for (int m = n + 1; m < _sweptContacts.Count; m++)
                    {
                        var next = _sweptContacts[m];
                        if (next.Entry > contact.Entry + epsilon)
                            break;
                        if (next.OnXAxis == contact.OnXAxis && next.Direction == contact.Direction)
                            Meet(index, body, next);
                    }
                }
            }
        }

        private void SweepCandidates((Entity entity, CBoundingBox bbox, CTransform transform) body)
        {
            _sweptContacts.Clear();

            for (int slot = 0; slot < _candidates.Count; slot++)
            {
                if (_candidates[slot] < 0)
                    continue;

                var (_, bbox, transform) = _colliders.Items[_candidates[slot]];
                if (TrySweptContact(body.transform, body.bbox.Size, transform, bbox.Size,
                        out double entryTime, out bool onXAxis, out int direction))
                    _sweptContacts.Add(new SweptContact(slot, entryTime, onXAxis, direction));
            }

            if (_sweptContacts.Count > 1)
                _sweptContacts.Sort(EarliestFirst);
        }

        // Reports the contact and says whether it was with something solid.
        private bool Meet(int index, (Entity entity, CBoundingBox bbox, CTransform transform) body, SweptContact contact)
        {
            int otherIndex = _candidates[contact.Slot];
            _candidates[contact.Slot] = ~otherIndex;

            (Entity entity, CBoundingBox bbox, CTransform transform) other = _colliders.Items[otherIndex];
            var (a, b) = index < otherIndex ? (body, other) : (other, body);
            var velocityA = a.transform.Velocity;
            var velocityB = b.transform.Velocity;

            bool isSolid = body.bbox.BlockMovement || other.bbox.BlockMovement;
            if (isSolid)
                ResolveSweptContact(body.bbox, body.transform, other.bbox, other.transform, contact);

            CollisionEvents.Add(new CollisionEvent(
                a.entity, b.entity,
                Physics.GetOverlap(a.transform, b.transform, a.bbox, b.bbox),
                velocityA, velocityB));
            return isSolid;
        }

        // Slab sweep in the frame where B is still: the entry time is the latest axis to start
        // overlapping and the exit time the earliest to stop, so a contact needs entry <= exit
        // within this step.
        private static bool TrySweptContact(
            CTransform a, Vec2 sizeA, CTransform b, Vec2 sizeB,
            out double entryTime, out bool onXAxis, out int direction)
        {
            entryTime = 0;
            onXAxis = false;
            direction = 0;

            double relativeX = (a.Position.X - a.PreviousPosition.X) - (b.Position.X - b.PreviousPosition.X);
            double relativeY = (a.Position.Y - a.PreviousPosition.Y) - (b.Position.Y - b.PreviousPosition.Y);

            if (Math.Abs(relativeX) <= epsilon && Math.Abs(relativeY) <= epsilon)
                return false;

            if (!AxisSweep(a.PreviousPosition.X, sizeA.X, b.PreviousPosition.X, sizeB.X, relativeX,
                    out double entryX, out double exitX))
                return false;

            if (!AxisSweep(a.PreviousPosition.Y, sizeA.Y, b.PreviousPosition.Y, sizeB.Y, relativeY,
                    out double entryY, out double exitY))
                return false;

            entryTime = Math.Max(entryX, entryY);
            double exit = Math.Min(exitX, exitY);

            // Boxes that only touched when the step began and then moved apart did not meet.
            if (entryTime > exit || exit <= 0 || entryTime < 0 || entryTime >= 1)
                return false;

            onXAxis = entryX > entryY;
            direction = Math.Sign(onXAxis ? relativeX : relativeY);
            return true;
        }

        // Boxes that touch are not inside each other. Rounding can say otherwise by a hair, and a
        // body that stands on a floor would then count as in it and be stopped by the next tile.
        private static bool AxisSweep(
            double startA, double sizeA, double startB, double sizeB, double relativeDelta,
            out double entry, out double exit)
        {
            double toLowSide = startB - (startA + sizeA);
            double toHighSide = startB + sizeB - startA;
            if (Math.Abs(toLowSide) <= epsilon) toLowSide = 0;
            if (Math.Abs(toHighSide) <= epsilon) toHighSide = 0;

            if (Math.Abs(relativeDelta) <= epsilon)
            {
                entry = double.NegativeInfinity;
                exit = double.PositiveInfinity;
                return toLowSide < 0 && toHighSide > 0;
            }

            entry = Math.Min(toLowSide / relativeDelta, toHighSide / relativeDelta);
            exit = Math.Max(toLowSide / relativeDelta, toHighSide / relativeDelta);
            return true;
        }

        private static void ResolveSweptContact(
            CBoundingBox boxA, CTransform a, CBoundingBox boxB, CTransform b, SweptContact contact)
        {
            double deltaA = contact.OnXAxis ? a.Position.X - a.PreviousPosition.X : a.Position.Y - a.PreviousPosition.Y;
            double deltaB = contact.OnXAxis ? b.Position.X - b.PreviousPosition.X : b.Position.Y - b.PreviousPosition.Y;

            GetSeparationShares(boxA.BlockMovement, boxB.BlockMovement, deltaA, deltaB,
                out double shareA, out double shareB);

            // Who gives way alone ends up against the face of the other, wherever that one went.
            // Two that give way stop where they met.
            if (shareA > 0 && shareB > 0)
            {
                StopAt(a, contact.OnXAxis, (contact.OnXAxis ? a.PreviousPosition.X : a.PreviousPosition.Y) + deltaA * contact.Entry);
                StopAt(b, contact.OnXAxis, (contact.OnXAxis ? b.PreviousPosition.X : b.PreviousPosition.Y) + deltaB * contact.Entry);
            }
            else if (shareA > 0)
            {
                StopAt(a, contact.OnXAxis, contact.OnXAxis
                    ? contact.Direction > 0 ? b.Position.X - boxA.Size.X : b.Position.X + boxB.Size.X
                    : contact.Direction > 0 ? b.Position.Y - boxA.Size.Y : b.Position.Y + boxB.Size.Y);
            }
            else
            {
                StopAt(b, contact.OnXAxis, contact.OnXAxis
                    ? contact.Direction > 0 ? a.Position.X + boxA.Size.X : a.Position.X - boxB.Size.X
                    : contact.Direction > 0 ? a.Position.Y + boxA.Size.Y : a.Position.Y - boxB.Size.Y);
            }
        }

        private static void StopAt(CTransform transform, bool onXAxis, double place)
        {
            transform.Position = onXAxis ? new Vec2(place, transform.Position.Y) : new Vec2(transform.Position.X, place);
            transform.Velocity = onXAxis ? new Vec2(0, transform.Velocity.Y) : new Vec2(transform.Velocity.X, 0);
        }

        private void BuildSpatialGrid()
        {
            _cellSize = ChooseCellSize();

            for (int i = 0; i < _colliders.Items.Length; i++)
            {
                var (_, bbox, transform) = _colliders.Items[i];
                SweptCellRange(transform, bbox.Size, out int minX, out int minY, out int maxX, out int maxY);

                for (int cellY = minY; cellY <= maxY; cellY++)
                {
                    for (int cellX = minX; cellX <= maxX; cellX++)
                        BucketFor(CellKey(cellX, cellY)).Add(i);
                }
            }
        }

        private void ReleaseOccupiedCells()
        {
            _occupied.Clear();
            _frame++;
        }

        private List<int> BucketFor(long key)
        {
            if (!_cells.TryGetValue(key, out var cell))
            {
                cell = _freeCells.Count > 0 ? _freeCells.Pop() : new Cell();
                _cells[key] = cell;
            }

            if (cell.Frame != _frame)
            {
                cell.Items.Clear();
                cell.Frame = _frame;
                _occupied.Add(cell);
            }

            return cell.Items;
        }

        private void DropCellsNothingOccupies()
        {
            if (_cells.Count <= 2 * _occupied.Count + PruneSlack)
                return;

            foreach (var pair in _cells)
            {
                if (pair.Value.Frame != _frame)
                    _pruneScratch.Add(pair.Key);
            }

            foreach (var key in _pruneScratch)
            {
                if (_cells.Remove(key, out var cell))
                    _freeCells.Push(cell);
            }

            _pruneScratch.Clear();
        }

        private double ChooseCellSize()
        {
            double largestExtent = MinimumCellSize;

            foreach (var (_, bbox, _) in _colliders.Items)
            {
                if (bbox.Size.X > largestExtent) largestExtent = bbox.Size.X;
                if (bbox.Size.Y > largestExtent) largestExtent = bbox.Size.Y;
            }

            return largestExtent;
        }

        private void CollectCandidates(int index, CTransform transform, Vec2 size)
        {
            _candidates.Clear();
            int order = _order[index];
            SweptCellRange(transform, size, out int minX, out int minY, out int maxX, out int maxY);

            for (int cellY = minY; cellY <= maxY; cellY++)
            {
                for (int cellX = minX; cellX <= maxX; cellX++)
                {
                    if (!_cells.TryGetValue(CellKey(cellX, cellY), out var cell) || cell.Frame != _frame)
                        continue;

                    foreach (int other in cell.Items)
                    {
                        if (_order[other] <= order || _lastPairedWith[other] == index)
                            continue;

                        _lastPairedWith[other] = index;
                        _candidates.Add(other);
                    }
                }
            }
        }

        // The cells a body touched anywhere along this step, so a fast mover and the wall it
        // crossed land in a shared cell and become a candidate pair. A body that was teleported
        // would otherwise claim every cell between where it was and where it is, so a sweep
        // covering more cells than the budget falls back to its current footprint — a jump that
        // long is a teleport rather than motion, and a teleport cannot tunnel through anything.
        private void SweptCellRange(CTransform transform, Vec2 size, out int minX, out int minY, out int maxX, out int maxY)
        {
            var from = transform.PreviousPosition;
            var to = transform.Position;

            double width = Math.Max(size.X, 0);
            double height = Math.Max(size.Y, 0);

            minX = (int)Math.Floor(Math.Min(from.X, to.X) / _cellSize);
            minY = (int)Math.Floor(Math.Min(from.Y, to.Y) / _cellSize);
            maxX = (int)Math.Floor((Math.Max(from.X, to.X) + width) / _cellSize);
            maxY = (int)Math.Floor((Math.Max(from.Y, to.Y) + height) / _cellSize);

            if (((long)maxX - minX + 1) * ((long)maxY - minY + 1) <= MaxSweptCells)
                return;

            CellRange(to, size, out minX, out minY, out maxX, out maxY);
        }

        private void CellRange(Vec2 position, Vec2 size, out int minX, out int minY, out int maxX, out int maxY)
        {
            minX = (int)Math.Floor(position.X / _cellSize);
            minY = (int)Math.Floor(position.Y / _cellSize);
            maxX = (int)Math.Floor((position.X + Math.Max(size.X, 0)) / _cellSize);
            maxY = (int)Math.Floor((position.Y + Math.Max(size.Y, 0)) / _cellSize);
        }

        // A long hashes to its two halves combined, so packing the coordinates alone gives
        // every cell on a diagonal the same hash. The odd multiplier spreads them and stays
        // reversible, so no two cells share a key.
        private const ulong CellKeySpread = 0x9E3779B97F4A7C15;

        private static long CellKey(int cellX, int cellY) =>
            (long)((((ulong)(uint)cellX << 32) | (uint)cellY) * CellKeySpread);

        private static bool QuickAABBTest(Vec2 pos1, Vec2 size1, Vec2 pos2, Vec2 size2)
        {
            return pos1.X < pos2.X + size2.X &&
                   pos1.X + size1.X > pos2.X &&
                   pos1.Y < pos2.Y + size2.Y &&
                   pos1.Y + size1.Y > pos2.Y;
        }

        private void ProcessGravity(double deltaSeconds)
        {
            foreach ((Entity entity, CGravity gravity, CTransform transform) in _fallers.Items)
            {
                transform.Velocity += new Vec2(0, gravity.Acceleration * deltaSeconds);
            }
        }

        private static void ResolveCollision(
            CBoundingBox boxA, CTransform transformA,
            CBoundingBox boxB, CTransform transformB)
        {
            if (!boxA.BlockMovement && !boxB.BlockMovement)
                return;

            double deltaX = transformA.Position.X - transformA.PreviousPosition.X
                          - (transformB.Position.X - transformB.PreviousPosition.X);
            double deltaY = transformA.Position.Y - transformA.PreviousPosition.Y
                          - (transformB.Position.Y - transformB.PreviousPosition.Y);

            // Intersection width/height is not a penetration depth when one rectangle can
            // contain the other (for example SceneBasic's 50x80 Jeep and 20x20 grenades).
            // Compute the actual signed distance to each exit edge instead.
            double separationX = MinimumAxisSeparation(
                transformA.Position.X, boxA.Size.X,
                transformB.Position.X, boxB.Size.X,
                deltaX);
            double separationY = MinimumAxisSeparation(
                transformA.Position.Y, boxA.Size.Y,
                transformB.Position.Y, boxB.Size.Y,
                deltaY);

            double magnitudeX = Math.Abs(separationX);
            double magnitudeY = Math.Abs(separationY);
            bool separateOnX = magnitudeX < magnitudeY
                || (Math.Abs(magnitudeX - magnitudeY) <= epsilon
                    && Math.Abs(deltaX) > Math.Abs(deltaY));

            if (separateOnX)
                SeparateOnX(transformA, boxA.BlockMovement, transformB, boxB.BlockMovement, separationX);
            else
                SeparateOnY(transformA, boxA.BlockMovement, transformB, boxB.BlockMovement, separationY);
        }

        private static double MinimumAxisSeparation(
            double positionA, double sizeA,
            double positionB, double sizeB,
            double relativeDelta)
        {
            double towardNegative = positionB - (positionA + sizeA);
            double towardPositive = positionB + sizeB - positionA;
            double negativeMagnitude = Math.Abs(towardNegative);
            double positiveMagnitude = Math.Abs(towardPositive);

            if (negativeMagnitude < positiveMagnitude)
                return towardNegative;
            if (positiveMagnitude < negativeMagnitude)
                return towardPositive;

            // Equal-depth containment is ambiguous from the current rectangles alone.
            // Back out against relative motion; stationary coincident bodies use centers.
            if (relativeDelta > epsilon)
                return towardNegative;
            if (relativeDelta < -epsilon)
                return towardPositive;

            double centerA = positionA + sizeA * 0.5;
            double centerB = positionB + sizeB * 0.5;
            return centerA <= centerB ? towardNegative : towardPositive;
        }

        private static void GetSeparationShares(
            bool aSolid, bool bSolid, double deltaA, double deltaB,
            out double shareA, out double shareB)
        {
            if (bSolid && !aSolid) { shareA = 1.0; shareB = 0.0; return; }
            if (aSolid && !bSolid) { shareA = 0.0; shareB = 1.0; return; }

            bool movedA = Math.Abs(deltaA) > epsilon;
            bool movedB = Math.Abs(deltaB) > epsilon;

            if (movedA && !movedB) { shareA = 1.0; shareB = 0.0; return; }
            if (movedB && !movedA) { shareA = 0.0; shareB = 1.0; return; }

            shareA = 0.5;
            shareB = 0.5;
        }

        private static void SeparateOnX(CTransform a, bool aSolid, CTransform b, bool bSolid, double separationA)
        {
            double deltaA = a.Position.X - a.PreviousPosition.X;
            double deltaB = b.Position.X - b.PreviousPosition.X;

            GetSeparationShares(aSolid, bSolid, deltaA, deltaB, out double shareA, out double shareB);

            if (shareA > 0)
            {
                a.Position += new Vec2(separationA * shareA, 0);
                a.Velocity = new Vec2(0, a.Velocity.Y);
            }

            if (shareB > 0)
            {
                b.Position += new Vec2(-separationA * shareB, 0);
                b.Velocity = new Vec2(0, b.Velocity.Y);
            }
        }

        private static void SeparateOnY(CTransform a, bool aSolid, CTransform b, bool bSolid, double separationA)
        {
            double deltaA = a.Position.Y - a.PreviousPosition.Y;
            double deltaB = b.Position.Y - b.PreviousPosition.Y;

            GetSeparationShares(aSolid, bSolid, deltaA, deltaB, out double shareA, out double shareB);

            if (shareA > 0)
            {
                a.Position += new Vec2(0, separationA * shareA);
                a.Velocity = new Vec2(a.Velocity.X, 0);
            }

            if (shareB > 0)
            {
                b.Position += new Vec2(0, -separationA * shareB);
                b.Velocity = new Vec2(b.Velocity.X, 0);
            }
        }
    }
}
