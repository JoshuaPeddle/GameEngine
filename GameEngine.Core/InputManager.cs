using System.Collections.Concurrent;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using static GameEngine.Core.Pointer;

namespace GameEngine.Core
{
    public class InputManager
    {
        internal Action? Activity { get; init; }
        internal bool HasActivity
        {
            get
            {
                lock (_pointerLock) return !heldKeys.IsEmpty || !pendingPresses.IsEmpty || queuedPointerEvents.Count > 0 || _incomingContacts.Count > 0;
            }
        }
        public ActionMapper ActionMapper { get; }
        public Vec2 RealResolution { get => _realResolution;  set => _realResolution = value; }
        public Vec2 VirtualResolution { get; set; }
        public ScalingStrategy ScalingStrategy { get; set; } = ScalingStrategy.Letterbox;

        private const int MaxQueuedPointerEvents = 256;
        private static readonly string[] PointerScopes =
            [.. Enum.GetValues<PointerEventType>().Select(type => $"Pointer {type}")];

        private readonly ConcurrentDictionary<GeKeys, byte> pendingPresses = [];
        private readonly ConcurrentDictionary<GeKeys, string> actionMap = [];
        private readonly ConcurrentDictionary<(GeKeys Key, long SourceId), byte> heldKeys = [];
        private readonly ConcurrentDictionary<string, bool> actionStates = [];
        private readonly ConcurrentDictionary<string, IReadOnlyList<Action<bool>>> actionBindings = [];
        private readonly IEnumerator<KeyValuePair<string, IReadOnlyList<Action<bool>>>> _eachBinding;
        private readonly ConcurrentDictionary<PointerEventType, IReadOnlyList<Action<PointerEvent>>> pointerActionBindings = [];
        private readonly Queue<(PointerEventType Type, PointerEvent Event)> queuedPointerEvents = new();
        private readonly object _pointerLock = new();
        private readonly Dictionary<long, PointerEvent> _incomingContacts = new();
        private readonly Dictionary<long, PointerEvent> _contacts = new();
        public IReadOnlyDictionary<long, PointerEvent> Contacts => _contacts;
        public bool ReleaseGesturesEnabled { get; set; }

        private Vec2 _realResolution;

        public InputManager()
        {
            ActionMapper = new ActionMapper(this);
            _eachBinding = actionBindings.GetEnumerator();
        }

        public void Reset()
        {
            pendingPresses.Clear();
            actionMap.Clear();
            heldKeys.Clear();
            actionStates.Clear();
            actionBindings.Clear();
            pointerActionBindings.Clear();

            lock (_pointerLock)
            {
                queuedPointerEvents.Clear();
                _incomingContacts.Clear();
            }
            _contacts.Clear();
            ReleaseGesturesEnabled = false;
        }

        public void AddAction(GeKeys key, string actionName)
        {
            if (!actionMap.ContainsKey(key))
            {
                actionMap[key] = actionName;
                actionStates[actionName] = IsAnyKeyHeldFor(actionName);
            }
        }

        /// <summary>
        /// Maps keys to one action. Unlike <see cref="AddAction"/>, which leaves a key on the
        /// action it already had, a key that drives a different action is an error.
        /// </summary>
        public void MapKeys(string actionName, params ReadOnlySpan<GeKeys> keys)
        {
            ArgumentException.ThrowIfNullOrEmpty(actionName);
            foreach (var key in keys)
            {
                if (actionMap.TryGetValue(key, out var existing) && existing != actionName)
                    throw new InvalidOperationException(
                        $"Key {key} already drives the action '{existing}', so it cannot also drive '{actionName}'. "
                        + $"Handle '{existing}' instead, or call RemoveAction(GeKeys.{key}) first.");
            }

            foreach (var key in keys)
                AddAction(key, actionName);
        }

        /// <summary>
        /// Whether the game uses this key. What shows the game leaves the others to the window
        /// around it, where Tab moves the focus and Escape closes things.
        /// </summary>
        public bool IsMapped(GeKeys key) => actionMap.ContainsKey(key);

        /// <summary>Runs a handler once each time the action starts, and not again while it is held.</summary>
        public void OnPressed(string actionName, Action handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            if (!actionMap.Values.Contains(actionName))
                throw new ArgumentException(
                    $"No key is mapped to the action '{actionName}'.{Suggest.Hint(actionName, actionMap.Values)} "
                    + "Call MapKeys first.", nameof(actionName));

            bool held = false;
            BindAction(actionName, active =>
            {
                bool pressed = active && !held;
                held = active;
                if (pressed) handler();
            });
        }

        /// <summary>Runs a handler once each time the key goes down, naming the action after the key.</summary>
        public void OnPressed(GeKeys key, Action handler)
        {
            MapKeys(key.ToString(), key);
            OnPressed(key.ToString(), handler);
        }

        /// <summary>
        /// Steers an entity's CInput with WASD, the arrow keys and touch swipes, through the
        /// actions Up, Down, Left and Right.
        /// </summary>
        public void MapDirections(Entity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            MapKeys("Up", GeKeys.W, GeKeys.Up);
            MapKeys("Down", GeKeys.S, GeKeys.Down);
            MapKeys("Left", GeKeys.A, GeKeys.Left);
            MapKeys("Right", GeKeys.D, GeKeys.Right);
            ActionMapper.MapActionToComponent<CInput>("Up", entity, (input, held) => input.Up = held);
            ActionMapper.MapActionToComponent<CInput>("Down", entity, (input, held) => input.Down = held);
            ActionMapper.MapActionToComponent<CInput>("Left", entity, (input, held) => input.Left = held);
            ActionMapper.MapActionToComponent<CInput>("Right", entity, (input, held) => input.Right = held);
        }

        // Removes one key's mapping and nothing else. An action several keys share — D and
        // Right, say — keeps its remaining keys and every callback bound to it, and its state
        // is recomputed from the keys that are still down.
        public void RemoveAction(GeKeys key)
        {
            if (!actionMap.TryRemove(key, out string? actionName))
                return;

            pendingPresses.TryRemove(key, out _);
            foreach (var held in heldKeys.Keys.Where(held => held.Key == key)) heldKeys.TryRemove(held, out _);
            actionStates[actionName] = IsAnyKeyHeldFor(actionName);
        }

        // Removes the action itself: every key mapped to it, its state, and its callbacks.
        public void RemoveAction(string actionName)
        {
            foreach (var mapping in actionMap)
            {
                if (mapping.Value != actionName)
                    continue;

                actionMap.TryRemove(mapping.Key, out _);
                pendingPresses.TryRemove(mapping.Key, out _);
                foreach (var held in heldKeys.Keys.Where(held => held.Key == mapping.Key)) heldKeys.TryRemove(held, out _);
            }

            actionStates.TryRemove(actionName, out _);
            actionBindings.TryRemove(actionName, out _);
        }

        public void BindAction(string actionName, Action<bool> onAction)
        {
            actionBindings.AddOrUpdate(actionName,
                _ => new[] { onAction },
                (_, existing) => AppendBinding(existing, onAction));
        }

        public void BindPointerAction(PointerEventType eventType, Action<PointerEvent> onAction)
        {
            pointerActionBindings.AddOrUpdate(eventType,
                _ => new[] { onAction },
                (_, existing) => AppendBinding(existing, onAction));
        }

        private static IReadOnlyList<T> AppendBinding<T>(IReadOnlyList<T> existing, T addition)
        {
            var extended = new T[existing.Count + 1];
            for (int i = 0; i < existing.Count; i++)
                extended[i] = existing[i];
            extended[existing.Count] = addition;
            return extended;
        }

        public void HandleKeyPress(GeKeys key) => HandleKeyPress(key, 0);

        public void HandleKeyPress(GeKeys key, long sourceId)
        {
            if (actionMap.TryGetValue(key, out string? actionName))
            {
                if (actionBindings.ContainsKey(actionName) && !IsActionActive(actionName)) pendingPresses[key] = 0;
                heldKeys[(key, sourceId)] = 0;
                actionStates[actionName] = true;
                Activity?.Invoke();
            }
        }

        public void HandleKeyRelease(GeKeys key) => HandleKeyRelease(key, 0);

        public void HandleKeyRelease(GeKeys key, long sourceId)
        {
            if (actionMap.TryGetValue(key, out string? actionName))
            {
                heldKeys.TryRemove((key, sourceId), out _);
                actionStates[actionName] = IsAnyKeyHeldFor(actionName);
                Activity?.Invoke();
            }
        }

        // Several keys can share one action — WASD and the arrows, say — so releasing one of
        // them only ends the action if none of its other keys are still down.
        private bool IsAnyKeyHeldFor(string actionName)
        {
            foreach (var mapping in actionMap)
            {
                if (mapping.Value == actionName && heldKeys.Keys.Any(held => held.Key == mapping.Key))
                    return true;
            }

            return false;
        }

        public void ReleaseAllKeys()
        {
            heldKeys.Clear();
            pendingPresses.Clear();
            foreach (var action in actionStates.Keys) actionStates[action] = false;
        }

        public void HandlePointerEvent(PointerEventType eventType, PointerEvent pointerEvent)
        {
            lock (_pointerLock)
            {
                if (eventType == PointerEventType.Move && queuedPointerEvents.Count >= MaxQueuedPointerEvents)
                    return;
                var copy = new PointerEvent(pointerEvent.Position, pointerEvent.ContactId, pointerEvent.IsCaptured);
                if (eventType == PointerEventType.Press || (eventType == PointerEventType.Move && _incomingContacts.ContainsKey(copy.ContactId)))
                    _incomingContacts[copy.ContactId] = copy;
                if (eventType is PointerEventType.Release or PointerEventType.Cancel)
                    _incomingContacts.Remove(copy.ContactId);
                queuedPointerEvents.Enqueue((eventType, copy));
                Activity?.Invoke();
            }
        }

        public void CancelAllContacts()
        {
            lock (_pointerLock)
            {
                foreach (var contact in _incomingContacts.Values)
                    queuedPointerEvents.Enqueue((PointerEventType.Cancel, contact));
                _incomingContacts.Clear();
            }
        }

        public void DispatchPointerEvents()
        {
            while (true)
            {
                (PointerEventType Type, PointerEvent Event) queued;
                lock (_pointerLock)
                {
                    if (!queuedPointerEvents.TryDequeue(out queued)) break;
                }
                var source = queued.Event;
                var transform = ViewportTransform.Create(_realResolution, VirtualResolution, ScalingStrategy);
                bool mapped = transform.TryToVirtual(source.Position, out var position);
                bool terminal = queued.Type is PointerEventType.Release or PointerEventType.Cancel;
                bool active = _contacts.TryGetValue(source.ContactId, out var previous);
                if (!mapped)
                {
                    if (!terminal && (!active || !source.IsCaptured)) continue;
                    position = transform.IsValid
                        ? new Vec2((source.Position.X - transform.OffsetX) / transform.ScaleX, (source.Position.Y - transform.OffsetY) / transform.ScaleY)
                        : previous?.Position ?? Vec2.Zero;
                }
                var remapped = new PointerEvent(position, source.ContactId, source.IsCaptured);
                if (queued.Type == PointerEventType.Press || (queued.Type == PointerEventType.Move && active))
                    _contacts[source.ContactId] = remapped;
                if (terminal) _contacts.Remove(source.ContactId);
                if (!pointerActionBindings.TryGetValue(queued.Type, out var actions)) continue;
                var stats = ScriptStats.Current;
                int outer = stats?.Enter(PointerScopes[(int)queued.Type], ScriptScopeKind.Input) ?? 0;
                for (int i = 0; i < actions.Count; i++) actions[i](remapped);
                stats?.ExitTo(outer);
            }
        }

        public void DoActions()
        {
            var stats = ScriptStats.Current;
            // One enumerator for good: foreach makes one per frame wherever the JIT cannot keep it on the stack.
            _eachBinding.Reset();
            while (_eachBinding.MoveNext())
            {
                var binding = _eachBinding.Current;
                bool isActive = actionStates.TryGetValue(binding.Key, out bool state) && state;
                if (!pendingPresses.IsEmpty)
                    foreach (var pending in pendingPresses)
                        if (actionMap.TryGetValue(pending.Key, out var name) && name == binding.Key && pendingPresses.TryRemove(pending.Key, out _)) isActive = true;
                var actions = binding.Value;

                int outer = stats?.Enter(binding.Key, ScriptScopeKind.Input) ?? 0;
                for (int i = 0; i < actions.Count; i++)
                    actions[i](isActive);
                stats?.ExitTo(outer);
            }
        }

        public bool IsActionActive(string actionName) =>
            actionStates.TryGetValue(actionName, out bool isActive) && isActive;
    }

    // A binding names an entity and a component type, not one component instance: replacing
    // the component leaves the mapping driving the replacement, and removing it leaves the
    // mapping inert rather than writing to something the entity no longer holds. The entity
    // must already have the component when the mapping is made, so a wrong type is still a
    // mistake reported at the call site.
    public class ActionMapper
    {
        private readonly InputManager inputManager;

        public ActionMapper(InputManager inputManager)
        {
            this.inputManager = inputManager;
        }

        /// <summary>
        /// Feeds an action's state to a component every frame. With oneShot it is told only when
        /// that state changes, so the callback still runs twice per press: true, then false.
        /// Use <see cref="InputManager.OnPressed(string, Action)"/> to run something once.
        /// </summary>
        public void MapActionToComponent<T>(
            string actionName,
            Entity entity,
            Action<T, bool> updateAction,
            bool oneShot = false
        ) where T : Component
        {
            _ = entity.GetComponent<T>();
            bool previouslyActive = false;

            inputManager.BindAction(actionName, isActive =>
            {
                if (!entity.TryGetComponent<T>(out var component))
                    return;

                if (!oneShot)
                {
                    updateAction(component, isActive);
                }
                else
                {
                    if (!previouslyActive && isActive)
                    {
                        updateAction(component, true);
                    }
                    else if (previouslyActive && !isActive)
                    {
                        updateAction(component, false);
                    }
                }

                previouslyActive = isActive;
            });
        }

        public void MapPointerActionToComponent<T>(
             PointerEventType eventType,
             Entity entity,
             Action<T, PointerEvent> updateAction
        ) where T : Component
        {
            _ = entity.GetComponent<T>();

            inputManager.BindPointerAction(eventType, pointerEvent =>
            {
                if (entity.TryGetComponent<T>(out var component))
                    updateAction(component, pointerEvent);
            });
        }

    }
}
