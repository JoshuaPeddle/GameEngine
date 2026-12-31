using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;

namespace GameEngine.Editor.Controls
{
    /// <summary>
    /// Draws lines again that were drawn before their colours were known. The colours are worked out
    /// in the background, and the library drops the news about lines that it does not know to be on
    /// screen yet. When they come in the moment between laying a line out and noting that it is
    /// visible, the line stays grey until something else redraws it.
    /// </summary>
    public sealed class ColourCheck : IVisualLineTransformer
    {
        private static readonly TimeSpan[] Waits = [.. new[] { 40, 80, 160, 320, 640, 1200 }.Select(wait => TimeSpan.FromMilliseconds(wait))];

        private readonly TextView _view;
        private readonly DispatcherTimer _timer = new();
        private readonly HashSet<int> _grey = new();
        private int _tried = Waits.Length;

        /// <summary>Has to be made after the colouring, because it looks at what that did.</summary>
        public ColourCheck(TextView view)
        {
            _view = view;
            view.LineTransformers.Add(this);
            _timer.Tick += (_, _) => DrawAgain();
        }

        /// <summary>Another text is shown. A few lines may need a second look, but not for ever: some have no colour.</summary>
        public void Expect() => _tried = 0;

        public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
        {
            if (_tried >= Waits.Length || HasColours(context, elements))
                return;

            var line = context.VisualLine.FirstDocumentLine;
            if (!context.Document.GetText(line).Any(char.IsLetter))
                return;

            _grey.Add(line.LineNumber);
            if (_timer.IsEnabled)
                return;

            _timer.Interval = Waits[_tried];
            _timer.Start();
        }

        public static bool HasColours(ITextRunConstructionContext context, IEnumerable<VisualLineElement> elements)
        {
            var plain = context.GlobalTextRunProperties.ForegroundBrush;
            return elements.Any(element => !Equals(element.TextRunProperties.ForegroundBrush, plain));
        }

        private void DrawAgain()
        {
            _timer.Stop();
            _tried++;
            var lines = _grey.ToList();
            _grey.Clear();
            foreach (var number in lines.Where(number => number <= _view.Document?.LineCount))
                _view.Redraw(_view.Document.GetLineByNumber(number));
        }
    }
}
