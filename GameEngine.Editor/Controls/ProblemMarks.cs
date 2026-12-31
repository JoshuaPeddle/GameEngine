using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using GameEngine.Editor.Magic;

namespace GameEngine.Editor.Controls
{
    /// <summary>
    /// Underlines what the last build found where it is, marks the line, and says what is wrong
    /// when the mouse rests on it. The marks move along while the code around them is edited.
    /// </summary>
    public sealed class ProblemMarks : IBackgroundRenderer
    {
        private sealed class Mark : TextSegment
        {
            public required CompileDiagnostic Problem { get; init; }
        }

        private static readonly Color Error = Color.Parse("#FF8A7A");
        private static readonly Color Warning = Color.Parse("#E3AC5C");
        private static readonly IBrush ErrorLine = new SolidColorBrush(Error, 0.10);
        private static readonly IBrush WarningLine = new SolidColorBrush(Warning, 0.07);
        private static readonly Pen ErrorPen = new(new SolidColorBrush(Error), 1.4);
        private static readonly Pen WarningPen = new(new SolidColorBrush(Warning), 1.4);

        private readonly TextEditor _editor;
        private TextSegmentCollection<Mark> _marks = new();

        public ProblemMarks(TextEditor editor)
        {
            _editor = editor;
            editor.TextArea.TextView.BackgroundRenderers.Add(this);
            editor.PointerMoved += OnPointerMoved;
            editor.PointerExited += (_, _) => Say(null);
        }

        public KnownLayer Layer => KnownLayer.Selection;

        public int Count => _marks.Count;

        /// <summary>The problem at a place in the text, or null.</summary>
        public CompileDiagnostic? At(int offset) =>
            _marks.FindSegmentsContaining(offset).OrderByDescending(mark => mark.Problem.IsError).FirstOrDefault()?.Problem;

        public void Show(IEnumerable<CompileDiagnostic> problems)
        {
            var document = _editor.Document;
            _marks = new TextSegmentCollection<Mark>(document);
            foreach (var problem in problems.Where(problem => problem.Line >= 1 && problem.Line <= document.LineCount))
            {
                var line = document.GetLineByNumber(problem.Line);
                var start = Math.Min(line.Offset + Math.Max(0, problem.Column - 1), line.EndOffset);
                var end = start;
                while (end < line.EndOffset && (char.IsLetterOrDigit(document.GetCharAt(end)) || document.GetCharAt(end) == '_'))
                    end++;
                // At the end of a line there is nothing to underline but what comes before it.
                if (end == start && start == line.EndOffset && start > line.Offset)
                    start--;
                _marks.Add(new Mark { StartOffset = start, EndOffset = Math.Max(end, Math.Min(start + 1, line.EndOffset)), Problem = problem });
            }

            _editor.TextArea.TextView.InvalidateLayer(Layer);
        }

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (_marks.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
                return;

            foreach (var line in textView.VisualLines)
            {
                var (start, end) = (line.FirstDocumentLine.Offset, line.LastDocumentLine.EndOffset);
                var here = _marks.FindOverlappingSegments(start, end - start).ToList();
                if (here.Count == 0)
                    continue;

                var isError = here.Any(mark => mark.Problem.IsError);
                var top = line.VisualTop - textView.VerticalOffset;
                drawingContext.FillRectangle(isError ? ErrorLine : WarningLine, new Rect(0, top, textView.Bounds.Width, line.Height));
                drawingContext.FillRectangle((isError ? ErrorPen : WarningPen).Brush!, new Rect(0, top, 3, line.Height));
                foreach (var mark in here)
                {
                    foreach (var place in BackgroundGeometryBuilder.GetRectsForSegment(textView, mark))
                        Underline(drawingContext, mark.Problem.IsError ? ErrorPen : WarningPen, place);
                }
            }
        }

        private static void Underline(DrawingContext drawingContext, Pen pen, Rect place)
        {
            const double step = 3;
            var wave = new StreamGeometry();
            using (var path = wave.Open())
            {
                var bottom = place.Bottom - 1;
                path.BeginFigure(new Point(place.Left, bottom), isFilled: false);
                var up = true;
                for (var x = place.Left + step; x < Math.Max(place.Right, place.Left + 8) + step; x += step, up = !up)
                    path.LineTo(new Point(x, up ? bottom - step : bottom));
                path.EndFigure(false);
            }

            drawingContext.DrawGeometry(null, pen, wave);
        }

        private void OnPointerMoved(object? sender, PointerEventArgs e)
        {
            var place = _marks.Count == 0 ? null : _editor.GetPositionFromPoint(e.GetPosition(_editor));
            Say(place is { } at ? At(_editor.Document.GetOffset(at.Location)) : null);
        }

        private void Say(CompileDiagnostic? problem)
        {
            var text = problem == null ? null : $"{problem.Message} ({problem.Id})";
            if (Equals(ToolTip.GetTip(_editor), text))
                return;

            ToolTip.SetIsOpen(_editor, false);
            ToolTip.SetTip(_editor, text);
        }
    }
}
