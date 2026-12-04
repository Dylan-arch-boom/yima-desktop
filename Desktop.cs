using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Clipboard = System.Windows.Clipboard;
using DataObject = System.Windows.DataObject;
using Point = System.Drawing.Point;

namespace YiMa
{
    internal static class Desktop
    {
        internal const int HotkeyMessage = 0x0312;
        internal const int SelectionId = 1;
        internal const int ScreenshotId = 2;
        private const uint CtrlAltNoRepeat = 0x4003;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            internal uint Type;
            internal InputData Data;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputData
        {
            [FieldOffset(0)] internal MouseInput Mouse;
            [FieldOffset(0)] internal KeyInput Keyboard;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            internal int X, Y;
            internal uint MouseData, Flags, Time;
            internal UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyInput
        {
            internal ushort Key, Scan;
            internal uint Flags, Time;
            internal UIntPtr ExtraInfo;
        }

        internal static int Register(IntPtr handle, int id, char key)
        {
            return RegisterHotKey(handle, id, CtrlAltNoRepeat, key) ? 0 : Marshal.GetLastWin32Error();
        }

        internal static async Task<string> ReadSelection()
        {
            IntPtr foreground = GetForegroundWindow();
            var accessible = Task.Run(() => ReadAccessibleSelection());
            string selection = await Task.WhenAny(accessible, Task.Delay(500)) == accessible ? await accessible : null;
            if (GetForegroundWindow() != foreground) return null;
            if (!string.IsNullOrWhiteSpace(selection)) return selection;

            // 等物理快捷键松开，避免向目标程序发送 Ctrl+Alt+C。
            for (int i = 0; i < 50 && (Down(0x11) || Down(0x12) || Down('T')); i++)
                await Task.Delay(15);
            if (Down(0x11) || Down(0x12) || Down('T') || GetForegroundWindow() != foreground) return null;

            uint before = GetClipboardSequenceNumber();
            var original = Clipboard.GetDataObject();
            var saved = new DataObject();
            bool savedAny = false;
            if (original != null)
            {
                foreach (string format in original.GetFormats(false))
                {
                    object data;
                    try { data = original.GetData(format, false); }
                    catch (ExternalException) { continue; }
                    if (data == null) continue;
                    if (data is System.IO.MemoryStream)
                        data = new System.IO.MemoryStream(((System.IO.MemoryStream)data).ToArray());
                    saved.SetData(format, data, false);
                    savedAny = true;
                }
            }
            if (GetClipboardSequenceNumber() != before || GetForegroundWindow() != foreground) return null;
            var keys = new[] { Key(0x11, false), Key('C', false), Key('C', true), Key(0x11, true) };
            if (SendInput((uint)keys.Length, keys, Marshal.SizeOf(typeof(Input))) != keys.Length) return null;

            for (int i = 0; i < 28; i++)
            {
                await Task.Delay(25);
                if (GetForegroundWindow() != foreground) return null;
                uint copied = GetClipboardSequenceNumber();
                if (copied == before) continue;
                try
                {
                    return Clipboard.GetText(System.Windows.TextDataFormat.UnicodeText);
                }
                finally
                {
                    if (GetClipboardSequenceNumber() == copied)
                    {
                        if (savedAny) Clipboard.SetDataObject(saved, true);
                        else Clipboard.Clear();
                    }
                }
            }
            return null;
        }

        private static string ReadAccessibleSelection()
        {
            try
            {
                var focused = AutomationElement.FocusedElement;
                object value;
                if (focused == null || !focused.TryGetCurrentPattern(TextPattern.Pattern, out value)) return null;
                var pattern = (TextPattern)value;
                if (pattern.SupportedTextSelection == SupportedTextSelection.None) return null;
                return string.Join("\n", pattern.GetSelection().Select(range => range.GetText(100001)));
            }
            catch (ElementNotAvailableException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (COMException) { return null; }
        }

        private static bool Down(int key)
        {
            return GetAsyncKeyState(key) < 0;
        }

        private static Input Key(ushort key, bool up)
        {
            return new Input { Type = 1, Data = new InputData { Keyboard = new KeyInput { Key = key, Flags = up ? 2u : 0u } } };
        }

        internal static BitmapSource Capture()
        {
            var desktop = SystemInformation.VirtualScreen;
            using (var bitmap = new Bitmap(desktop.Width, desktop.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    foreach (var screen in Screen.AllScreens)
                    {
                        var bounds = screen.Bounds;
                        graphics.CopyFromScreen(bounds.Left, bounds.Top, bounds.Left - desktop.Left,
                            bounds.Top - desktop.Top, bounds.Size, CopyPixelOperation.SourceCopy);
                    }
                }
                using (var picker = new CaptureOverlay(bitmap, desktop))
                {
                    if (picker.ShowDialog() != DialogResult.OK) return null;
                    using (var region = bitmap.Clone(picker.Selected, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                    {
                        IntPtr handle = region.GetHbitmap();
                        try
                        {
                            var picture = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero,
                                Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            picture.Freeze();
                            return picture;
                        }
                        finally { DeleteObject(handle); }
                    }
                }
            }
        }
    }

    internal sealed class CaptureOverlay : Form
    {
        private readonly Bitmap screenshot;
        private readonly Point labelPosition;
        private Point start;
        private bool dragging;
        internal Rectangle Selected { get; private set; }

        internal CaptureOverlay(Bitmap screenshot, Rectangle desktop)
        {
            this.screenshot = screenshot;
            var monitor = Screen.FromPoint(Cursor.Position).Bounds;
            labelPosition = new Point(monitor.Left - desktop.Left + 22, monitor.Top - desktop.Top + 22);
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Cursor = Cursors.Cross;
            Bounds = desktop;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key != Keys.Escape) return base.ProcessCmdKey(ref message, key);
            DialogResult = DialogResult.Cancel;
            return true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
            if (e.Button != MouseButtons.Left) return;
            start = e.Location;
            Selected = Rectangle.Empty;
            dragging = true;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) UpdateSelection(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left) return;
            dragging = false;
            Capture = false;
            UpdateSelection(e.Location);
            if (Selected.Width >= 5 && Selected.Height >= 5) DialogResult = DialogResult.OK;
        }

        private void UpdateSelection(Point current)
        {
            Selected = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(
                Math.Min(start.X, current.X), Math.Min(start.Y, current.Y),
                Math.Max(start.X, current.X), Math.Max(start.Y, current.Y)));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.DrawImageUnscaled(screenshot, 0, 0);
            using (var dim = new SolidBrush(Color.FromArgb(122, 10, 15, 12)))
                e.Graphics.FillRectangle(dim, ClientRectangle);
            if (Selected.Width > 0 && Selected.Height > 0)
            {
                e.Graphics.DrawImage(screenshot, Selected, Selected, GraphicsUnit.Pixel);
                using (var outline = new Pen(Color.FromArgb(221, 238, 174), 2))
                    e.Graphics.DrawRectangle(outline, Selected);
            }
            const string hint = "拖动框选截图   ·   Esc 取消";
            using (var font = new Font("Microsoft YaHei UI", 12, System.Drawing.FontStyle.Bold))
            using (var badge = new SolidBrush(Color.FromArgb(36, 45, 32)))
            {
                var size = e.Graphics.MeasureString(hint, font);
                e.Graphics.FillRectangle(badge, labelPosition.X, labelPosition.Y, size.Width + 28, size.Height + 16);
                e.Graphics.DrawString(hint, font, Brushes.White, labelPosition.X + 14, labelPosition.Y + 8);
            }
        }
    }
}
