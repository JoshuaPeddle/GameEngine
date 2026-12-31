using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Metadata;
using Avalonia.Styling;

namespace GameEngine.Editor.Theme
{
    /// <summary>
    /// Makes what is in it when it first comes on screen and keeps it from then on, so that opening
    /// the window does not wait for views nobody has looked at.
    /// </summary>
    public sealed class Later : Decorator
    {
        [Content]
        public ITemplate<Control?>? View { get; set; }

        /// <summary>Raised once, with what was made, before it is shown.</summary>
        public event Action<Control>? Made;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Make();
        }

        /// <summary>Makes it now, for a quiet moment before anybody asks for it.</summary>
        public void Make()
        {
            if (Child != null || View?.Build() is not { } made)
                return;

            Made?.Invoke(made);
            Child = made;
        }
    }
}
