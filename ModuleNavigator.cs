using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace YiMa
{
    internal sealed class ModuleNavigator
    {
        private static readonly Brush Link = new SolidColorBrush(Color.FromRgb(111, 150, 52));
        private static readonly Brush SecondaryLink = new SolidColorBrush(Color.FromRgb(128, 151, 96));
        private static readonly Brush Highlight = new SolidColorBrush(Color.FromArgb(61, 166, 204, 90));
        private static readonly Brush SecondaryHighlight = new SolidColorBrush(Color.FromArgb(38, 166, 204, 90));
        private static readonly Brush BadgeBackground = new SolidColorBrush(Color.FromRgb(41, 56, 34));
        private static readonly Brush BadgeText = new SolidColorBrush(Color.FromRgb(222, 238, 198));
        private readonly TextBox source;
        private readonly EditorLineNumbers lineNumbers;
        private readonly FrameworkElement panel;
        private readonly FrameworkElement settings;
        private readonly ListBox modules;
        private readonly ComboBox ranges;
        private readonly Canvas overlay;
        private readonly Action<string> render;
        private string overview;
        private int? highlightedStart;
        private bool drawQueued;

        internal string CurrentText { get; private set; }
        internal bool HasModules { get { return overview != null; } }

        internal ModuleNavigator(Window window, TextBox source, EditorLineNumbers lineNumbers, Action<string> render)
        {
            this.source = source;
            this.lineNumbers = lineNumbers;
            this.render = render;
            panel = (FrameworkElement)window.FindName("ModulePanel");
            settings = (FrameworkElement)window.FindName("TaskSettings");
            modules = (ListBox)window.FindName("ModuleList");
            ranges = (ComboBox)window.FindName("ModuleRanges");
            overlay = (Canvas)window.FindName("ModuleLinks");
            modules.SelectionChanged += (s, e) => { if (e.OriginalSource == modules) SelectModule(); };
            ranges.SelectionChanged += (s, e) => { if (e.OriginalSource == ranges) SelectRange(); };
            ((Button)window.FindName("ModuleOverview")).Click += (s, e) => modules.SelectedIndex = -1;
            overlay.SizeChanged += (s, e) => QueueLink();
            source.SizeChanged += (s, e) => QueueLink();
            modules.SizeChanged += (s, e) => QueueLink();
            source.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => QueueLink()));
            modules.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => QueueLink()));
        }

        internal void Reset(string answer, CodeModule[] available)
        {
            overview = null;
            CurrentText = null;
            modules.ItemsSource = null;
            ranges.ItemsSource = null;
            ranges.Visibility = Visibility.Collapsed;
            ClearLink();
            overview = available != null && available.Length > 0 ? answer : null;
            panel.Visibility = HasModules ? Visibility.Visible : Visibility.Collapsed;
            settings.Visibility = HasModules ? Visibility.Collapsed : Visibility.Visible;
            if (HasModules) modules.ItemsSource = available;
        }

        internal void SelectFirst()
        {
            if (modules.Items.Count != 0) modules.SelectedIndex = 0;
        }

        private void SelectModule()
        {
            var module = modules.SelectedItem as CodeModule;
            if (module == null)
            {
                ranges.Visibility = Visibility.Collapsed;
                ranges.ItemsSource = null;
                CurrentText = null;
                ClearLink();
                if (overview != null) render(overview);
                return;
            }
            CurrentText = module.Markdown();
            render(CurrentText);
            ranges.ItemsSource = module.Ranges;
            ranges.Visibility = Visibility.Visible;
            ranges.SelectedIndex = 0;
        }

        private void SelectRange()
        {
            var range = ranges.SelectedItem as CodeRange;
            int start, length;
            if (range == null || !HasModules || !lineNumbers.Lines.TrySpan(range, out start, out length))
            {
                ClearLink();
                return;
            }
            source.UpdateLayout();
            int displayLine = source.GetLineIndexFromCharacterIndex(start);
            source.Select(start, length);
            if (displayLine >= 0) source.ScrollToLine(displayLine);
            highlightedStart = start;
            QueueLink();
        }

        private void ClearLink()
        {
            if (highlightedStart.HasValue && source.SelectionStart == highlightedStart.Value && !source.IsKeyboardFocusWithin)
                source.Select(source.SelectionStart, 0);
            highlightedStart = null;
            overlay.Children.Clear();
        }

        private void QueueLink()
        {
            if (modules.SelectedItem == null || drawQueued) return;
            drawQueued = true;
            overlay.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                drawQueued = false;
                DrawLink();
            }));
        }

        private void DrawLink()
        {
            overlay.Children.Clear();
            var selected = modules.SelectedItem as CodeModule;
            if (selected == null || !source.IsVisible || !modules.IsVisible) return;
            int firstRow = source.GetFirstVisibleLineIndex(), lastRow = source.GetLastVisibleLineIndex();
            if (firstRow < 0 || lastRow < firstRow) return;
            int firstOffset = source.GetCharacterIndexFromLineIndex(firstRow);
            int endOffset = lastRow + 1 < source.LineCount ?
                source.GetCharacterIndexFromLineIndex(lastRow + 1) : source.Text.Length;
            var marks = GetMarks(selected, firstOffset, endOffset);
            var row = modules.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem;
            bool rowVisible = row != null && row.IsVisible;
            if (rowVisible)
            {
                double y = row.TranslatePoint(new Point(0, row.ActualHeight / 2), modules).Y;
                rowVisible = y >= 0 && y <= modules.ActualHeight;
            }
            var scroll = source.Template.FindName("PART_ContentHost", source) as ScrollViewer;
            double rightPadding = scroll != null && scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible
                ? SystemParameters.VerticalScrollBarWidth + 1 : 2;

            int above = marks.Count(mark => mark.Edge < 0), below = marks.Count(mark => mark.Edge > 0);
            int aboveIndex = 0, belowIndex = 0;
            var current = ranges.SelectedItem as CodeRange;
            foreach (var mark in marks)
            {
                if (mark.Edge == 0)
                    DrawHighlight(mark.Top, mark.Bottom, rightPadding, ReferenceEquals(mark.Range, current));
            }
            for (int i = 0; i < marks.Count; i++)
            {
                var mark = marks[i];
                bool active = ReferenceEquals(mark.Range, current);
                double y = mark.Top + Math.Min(9, (mark.Bottom - mark.Top) / 2);
                if (mark.Edge < 0)
                    y = EdgeOffset(aboveIndex++, above);
                else if (mark.Edge > 0)
                    y = source.ActualHeight - EdgeOffset(below - ++belowIndex, below);
                if (!rowVisible) continue;
                double rowY = 3 + Math.Max(1, row.ActualHeight - 6) * (i + 1) / (marks.Count + 1);
                Point first = source.TranslatePoint(new Point(source.ActualWidth + 4, y), overlay);
                Point last = row.TranslatePoint(new Point(-3, rowY), overlay);
                DrawCurve(first, last, active);
                if (mark.Edge == 0) DrawDot(first, active);
                else DrawEdgeLabel(first, mark, active);
            }
        }

        private sealed class RangeMark
        {
            internal CodeRange Range;
            internal int Edge;
            internal double Top, Bottom;
        }

        private List<RangeMark> GetMarks(CodeModule module, int firstOffset, int endOffset)
        {
            var marks = new List<RangeMark>();
            foreach (var range in module.Ranges)
            {
                int offset, length;
                if (!lineNumbers.Lines.TrySpan(range, out offset, out length)) continue;
                int end = offset + length;
                var mark = new RangeMark { Range = range };
                if (end <= firstOffset) mark.Edge = -1;
                else if (offset >= endOffset) mark.Edge = 1;
                else
                {
                    Rect start = offset < firstOffset ? Rect.Empty : source.GetRectFromCharacterIndex(offset);
                    Rect finish = end > endOffset ? Rect.Empty : source.GetRectFromCharacterIndex(end);
                    mark.Top = start.IsEmpty ? 0 : Math.Max(0, start.Top);
                    mark.Bottom = finish.IsEmpty ? source.ActualHeight : Math.Min(source.ActualHeight, finish.Bottom);
                    if (mark.Bottom <= 0) mark.Edge = -1;
                    else if (mark.Top >= source.ActualHeight) mark.Edge = 1;
                    else if (mark.Bottom <= mark.Top) continue;
                }
                marks.Add(mark);
            }
            return marks;
        }

        private double EdgeOffset(int index, int count)
        {
            return Math.Min(8, source.ActualHeight / 4) + index * Math.Min(17, source.ActualHeight / (3 * count));
        }

        private void DrawHighlight(double top, double bottom, double rightPadding, bool active)
        {
            Point left = source.TranslatePoint(new Point(0, top), overlay);
            var band = new Rectangle
            {
                Fill = active ? Highlight : SecondaryHighlight,
                Height = bottom - top, Width = Math.Max(0, source.ActualWidth - rightPadding)
            };
            Canvas.SetLeft(band, left.X);
            Canvas.SetTop(band, left.Y);
            overlay.Children.Add(band);
        }

        private void DrawCurve(Point first, Point last, bool active)
        {
            double middle = (first.X + last.X) / 2;
            var curve = new PathFigure { StartPoint = first, IsFilled = false };
            curve.Segments.Add(new BezierSegment(new Point(middle, first.Y), new Point(middle, last.Y), last, true));
            var geometry = new PathGeometry();
            geometry.Figures.Add(curve);
            overlay.Children.Add(new Path
            {
                Data = geometry, Stroke = active ? Link : SecondaryLink,
                StrokeThickness = active ? 2 : 1.3
            });
            DrawDot(last, active);
        }

        private void DrawEdgeLabel(Point point, RangeMark mark, bool active)
        {
            var badge = new Border
            {
                Background = BadgeBackground, CornerRadius = new CornerRadius(3),
                BorderBrush = active ? Link : SecondaryLink, BorderThickness = new Thickness(1),
                Padding = new Thickness(3, 0, 3, 0),
                Child = new TextBlock
                {
                    Text = (mark.Edge < 0 ? "↑ " : "↓ ") + mark.Range.Start,
                    Foreground = BadgeText, FontSize = 10
                }
            };
            badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(badge, point.X - badge.DesiredSize.Width);
            Canvas.SetTop(badge, point.Y - badge.DesiredSize.Height / 2);
            overlay.Children.Add(badge);
        }

        private void DrawDot(Point point, bool active)
        {
            double size = active ? 6 : 4;
            var dot = new Ellipse { Width = size, Height = size, Fill = active ? Link : SecondaryLink };
            Canvas.SetLeft(dot, point.X - size / 2);
            Canvas.SetTop(dot, point.Y - size / 2);
            overlay.Children.Add(dot);
        }
    }
}
