using System;
using Unit = ReactiveUI.Primitives.RxVoid;

namespace GameEngine.Editor.Theme
{
    // For running a command whose result nobody waits for.
    internal sealed class Nothing : IObserver<Unit>
    {
        public static readonly Nothing Instance = new();

        public void OnNext(Unit value) { }

        public void OnError(Exception error) { }

        public void OnCompleted() { }
    }
}
