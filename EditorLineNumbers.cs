using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace YiMa
{
    internal sealed class EditorLineNumbers
    {
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(156, 175, 161));
        private readonly TextBox source;
        private readonly Canvas gutter;
        private readonly ColumnDefinition column;
        private bool drawQueued;

        internal SourceLines Lines { get; private set; }

        internal EditorLineNumbers(Window window, TextBox source)
        {
            this.source = source;
            gutter = (Canvas)window.FindName("SourceLineNumbers");
            column = (ColumnDefinition)window.FindName("SourceLineColumn");
            source.TextChanged += (s, e) => UpdateText();
            source.IsVisibleChanged += (s, e) => UpdateWidth();
            source.SizeChanged += (s, e) => QueueDraw();
            source.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((s, e) => QueueDraw()));
            window.Loaded += (s, e) => UpdateWidth();
            UpdateText();
        }

        private void UpdateText()
        {
            Lines = new SourceLines(source.Text);
            UpdateWidth();
        }

        private void UpdateWidth()
        {
            column.Width = new GridLength(source.Visibility == Visibility.Visible
                ? 21 + Math.Max(2, Lines.Count.ToString(CultureInfo.InvariantCulture).Length) * 8 : 0);
            QueueDraw();
        }

        private void QueueDraw()
        {
            if (drawQueued) return;
            drawQueued = true;
            source.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                drawQueued = false;
                Draw();
            }));
        }

        private void Draw()
        {
            gutter.Children.Clear();
            if (!source.IsVisible || source.ActualHeight <= 0) return;
            int first = source.GetFirstVisibleLineIndex();
            int last = source.GetLastVisibleLineIndex();
            if (first < 0 || last < first) return;

            int previousNumber = 0;
            for (int row = first; row <= last; row++)
            {
                int offset = source.GetCharacterIndexFromLineIndex(row);
                if (offset < 0) continue;
                int number = Lines.NumberAt(offset);
                if (previousNumber == number) continue;
                previousNumber = number;
                Rect position = source.GetRectFromCharacterIndex(offset);
                if (position.IsEmpty || position.Bottom <= 0 || position.Top >= source.ActualHeight) continue;
                var label = new TextBlock
                {
                    Text = number.ToString(CultureInfo.InvariantCulture),
                    FontFamily = source.FontFamily, FontSize = 12,
                    Foreground = Ink, Width = Math.Max(0, gutter.ActualWidth - 9),
                    TextAlignment = TextAlignment.Right
                };
                label.Measure(new Size(label.Width, double.PositiveInfinity));
                Point origin = source.TranslatePoint(new Point(0, position.Top), gutter);
                Canvas.SetTop(label, origin.Y + (position.Height - label.DesiredSize.Height) / 2);
                gutter.Children.Add(label);
            }
        }
    }
}
