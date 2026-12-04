using System;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;
using FontFamily = System.Windows.Media.FontFamily;
using Icon = System.Drawing.Icon;

namespace YiMa
{
    internal sealed class App
    {
        private static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string Prefs = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "YiMa", "env-path.txt");

        private readonly Window window;
        private readonly HistoryStore history;
        private readonly ModuleNavigator moduleNavigator;
        private readonly EditorLineNumbers lineNumbers;
        private readonly TextBox source;
        private readonly RichTextBox output;
        private readonly RadioButton explain, translate, convert;
        private readonly CheckBox moduleOption;
        private readonly ComboBox language;
        private readonly Button run, copy, save;
        private readonly Border imagePane;
        private readonly Image imagePreview;
        private readonly TextBlock sourceHint, sourceMeta, status, configState, targetMeta;
        private readonly FrameworkElement resultHint;
        private CancellationTokenSource pending;
        private bool acquiring, choosingFile;
        private BitmapSource picture;
        private string pictureName, envPath, rawResult;
        private Forms.NotifyIcon tray;
        private Icon trayIcon;
        private HwndSource handleSource;

        [STAThread]
        private static void Main()
        {
            bool created;
            using (var single = new Mutex(true, @"Local\YiMa.Desktop.1", out created))
            {
                if (!created)
                {
                    MessageBox.Show("译码已运行。请从系统托盘打开工作台。", "译码");
                    return;
                }

                try
                {
                    var application = new Application();
                    var desktop = new App();
                    application.Run(desktop.window);
                }
                catch (Exception error)
                {
                    MessageBox.Show("译码未能启动。\n" + error.GetType().Name + "  " + error.Message, "译码");
                }
            }
        }

        private App() : this(null) { }

        private App(HistoryEntry replay)
        {
            using (var markup = Resource("Main.xaml")) window = (Window)XamlReader.Load(markup);
            using (var icon = Resource("YiMa.ico"))
                window.Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            history = new HistoryStore(Path.Combine(Path.GetDirectoryName(Prefs), "history"));

            source = Control<TextBox>("SourceText");
            output = Control<RichTextBox>("ResultText");
            explain = Control<RadioButton>("ExplainMode");
            translate = Control<RadioButton>("TranslateMode");
            convert = Control<RadioButton>("ConvertMode");
            moduleOption = Control<CheckBox>("ModuleOption");
            language = Control<ComboBox>("TargetLanguage");
            run = Control<Button>("RunButton");
            copy = Control<Button>("CopyButton");
            save = Control<Button>("SaveImageButton");
            imagePane = Control<Border>("ImagePane");
            imagePreview = Control<Image>("ImagePreview");
            sourceHint = Control<TextBlock>("SourceHint");
            sourceMeta = Control<TextBlock>("SourceMeta");
            status = Control<TextBlock>("Status");
            configState = Control<TextBlock>("ConfigState");
            targetMeta = Control<TextBlock>("TargetMeta");
            resultHint = Control<FrameworkElement>("ResultHint");
            lineNumbers = new EditorLineNumbers(window, source);
            moduleNavigator = new ModuleNavigator(window, source, lineNumbers, RenderResult);
            copy.Click += (s, e) => CopyResult();
            if (replay != null)
            {
                LoadReplay(replay);
                return;
            }

            Control<Button>("ConfigButton").Click += (s, e) => SelectEnvironment();
            Control<Button>("HistoryButton").Click += (s, e) => OpenHistory();
            Control<Button>("OpenImageButton").Click += (s, e) => OpenImage();
            Control<Button>("CaptureButton").Click += async (s, e) => await Guard(CaptureImage);
            Control<Button>("PasteButton").Click += (s, e) => Paste();
            Control<Button>("ClearButton").Click += (s, e) => SetText("");
            run.Click += async (s, e) => await Guard(Run);
            save.Click += (s, e) => SaveImage();
            source.TextChanged += (s, e) => { ApplyInput(); ClearResult(); };
            explain.Checked += (s, e) => ApplyMode();
            translate.Checked += (s, e) => ApplyMode();
            convert.Checked += (s, e) => ApplyMode();
            moduleOption.Checked += (s, e) => { ApplyMode(); ClearResult(); };
            moduleOption.Unchecked += (s, e) => { ApplyMode(); ClearResult(); };
            window.PreviewKeyDown += async (s, e) =>
            {
                if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
                e.Handled = true;
                await Guard(Run);
            };
            window.SourceInitialized += (s, e) => RegisterDesktop();
            window.StateChanged += (s, e) => { if (window.WindowState == WindowState.Minimized) window.Hide(); };
            window.Closed += (s, e) => StopDesktop();

            envPath = FindEnvironment();
            ApplyInput();
            ApplyMode();
            RefreshConfig();
        }

        internal static Stream Resource(string name)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        }

        private T Control<T>(string name) where T : FrameworkElement
        {
            return (T)window.FindName(name);
        }

        private WorkMode Mode
        {
            get
            {
                if (convert.IsChecked == true) return WorkMode.Convert;
                if (translate.IsChecked == true) return WorkMode.Translate;
                return moduleOption.IsChecked == true && picture == null ? WorkMode.ExplainModules : WorkMode.Explain;
            }
        }

        private void RegisterDesktop()
        {
            handleSource = (HwndSource)PresentationSource.FromVisual(window);
            handleSource.AddHook(HandleMessage);
            int text = Desktop.Register(handleSource.Handle, Desktop.SelectionId, 'T');
            int image = Desktop.Register(handleSource.Handle, Desktop.ScreenshotId, 'S');
            if (text != 0 || image != 0)
                Control<TextBlock>("ShortcutHint").Text = ShortcutLabel("划词", 'T', text) + "     " +
                    ShortcutLabel("截图", 'S', image);

            using (var iconStream = Resource("YiMa.ico"))
            using (var originalIcon = new Icon(iconStream))
                trayIcon = (Icon)originalIcon.Clone();
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开译码", null, (s, e) => Reveal());
            menu.Items.Add("框选截图", null, async (s, e) => await Guard(CaptureImage));
            menu.Items.Add("退出", null, (s, e) => window.Close());
            tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "译码", ContextMenuStrip = menu, Visible = true };
            tray.DoubleClick += (s, e) => Reveal();
        }

        private static string ShortcutLabel(string label, char key, int error)
        {
            if (error == 0) return label + " Ctrl + Alt + " + key;
            return label + (error == 1409 ? "快捷键已被占用" : "快捷键注册失败");
        }

        private void StopDesktop()
        {
            if (pending != null) pending.Cancel();
            if (handleSource != null && !handleSource.IsDisposed)
            {
                Desktop.UnregisterHotKey(handleSource.Handle, Desktop.SelectionId);
                Desktop.UnregisterHotKey(handleSource.Handle, Desktop.ScreenshotId);
                handleSource.RemoveHook(HandleMessage);
            }
            if (tray == null) return;
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            trayIcon.Dispose();
        }

        private IntPtr HandleMessage(IntPtr windowHandle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != Desktop.HotkeyMessage) return IntPtr.Zero;
            handled = true;
            if (!choosingFile)
            {
                Func<Task> handler = wParam.ToInt32() == Desktop.SelectionId
                    ? (Func<Task>)UseSelection : CaptureImage;
                window.Dispatcher.BeginInvoke(new Action(async () => await Guard(handler)));
            }
            return IntPtr.Zero;
        }

        private void Reveal()
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        private async Task UseSelection()
        {
            if (acquiring || pending != null || choosingFile) return;
            acquiring = true;
            string selected;
            try
            {
                selected = window.IsActive && source.IsKeyboardFocused ? source.SelectedText : await Desktop.ReadSelection();
            }
            finally { acquiring = false; }
            Reveal();
            if (string.IsNullOrWhiteSpace(selected))
            {
                Say("未获取到选中文字。请先划词，或复制后使用“粘贴”。");
                return;
            }
            SetText(selected);
            await Run();
        }

        private async Task CaptureImage()
        {
            if (acquiring || pending != null || choosingFile) return;
            acquiring = true;
            bool wasVisible = window.IsVisible;
            if (wasVisible) window.Hide();
            try
            {
                await Task.Delay(160);
                var captured = Desktop.Capture();
                if (captured == null)
                {
                    if (wasVisible) { Reveal(); Say("已取消截图。"); }
                    return;
                }
                Reveal();
                SetImage(captured, "截图");
                Say("已框选截图，可处理图片或保存。");
            }
            catch
            {
                Reveal();
                throw;
            }
            finally { acquiring = false; }
        }

        private static string FindEnvironment()
        {
            try
            {
                if (File.Exists(Prefs))
                {
                    string saved = File.ReadAllText(Prefs).Trim();
                    if (File.Exists(saved)) return saved;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            string adjacent = Path.Combine(Home, ".env");
            if (File.Exists(adjacent)) return adjacent;
            string working = Path.Combine(Environment.CurrentDirectory, ".env");
            return File.Exists(working) ? working : adjacent;
        }

        private bool RefreshConfig()
        {
            try
            {
                var config = Config.Read(envPath);
                configState.Text = (config.IsClaude ? "Claude" : "OpenAI 兼容") + "  /  " + config.Model;
                configState.ToolTip = config.Endpoint.Host + "\n图片识别：" +
                    (config.Vision.Length == 0 ? "Windows OCR" : config.Vision);
                return true;
            }
            catch (InvalidOperationException error)
            {
                configState.Text = "API 待配置";
                configState.ToolTip = error.Message;
                Say(error.Message);
            }
            catch (IOException) { Say("无法读取 .env 文件。"); }
            catch (UnauthorizedAccessException) { Say("无法访问 .env 文件。"); }
            return false;
        }

        private void SelectEnvironment()
        {
            var dialog = new ApiSettingsWindow(window, envPath);
            if (!ShowDialog(dialog.ShowDialog)) return;
            envPath = dialog.PathToEnv;
            if (!RefreshConfig()) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Prefs));
                File.WriteAllText(Prefs, envPath);
                Say("API 配置已保存到 .env。");
            }
            catch (IOException) { Say("配置已保存，无法记住所选文件路径。"); }
            catch (UnauthorizedAccessException) { Say("配置已保存，无法记住所选文件路径。"); }
        }

        private bool ShowDialog(Func<bool?> show)
        {
            choosingFile = true;
            try { return show() == true; }
            finally { choosingFile = false; }
        }

        private void OpenHistory()
        {
            if (acquiring || pending != null || choosingFile) return;
            var viewer = new HistoryWindow(window, history, ReplayHistory);
            ShowDialog(viewer.ShowDialog);
        }

        private static void ReplayHistory(Window owner, HistoryEntry entry)
        {
            var replay = new App(entry);
            replay.window.Owner = owner;
            replay.window.ShowDialog();
        }

        private void LoadReplay(HistoryEntry entry)
        {
            window.Title = "译码 · 历史回放";
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.ShowInTaskbar = false;
            foreach (string name in new[] { "ConfigButton", "HistoryButton", "ModeBar", "PasteButton",
                "ClearButton", "ShortcutHint", "RunButton" })
                Control<FrameworkElement>(name).Visibility = Visibility.Collapsed;
            configState.Text = entry.Kind + "  /  " + entry.When;
            if (entry.Mode == WorkMode.Convert)
            {
                convert.IsChecked = true;
                language.Text = entry.Language ?? "";
                language.IsEnabled = false;
            }
            else if (entry.Mode == WorkMode.Translate) translate.IsChecked = true;
            else moduleOption.IsChecked = entry.Mode == WorkMode.ExplainModules;
            source.IsReadOnly = true;
            SetText(entry.Source ?? "");
            if (!string.IsNullOrEmpty(entry.ImageName))
            {
                sourceMeta.Text = entry.ImageName;
                sourceHint.Text = "这条图片记录保留了处理结果。";
            }
            var modules = entry.Mode == WorkMode.ExplainModules ?
                CodeModules.Validate(entry.Modules, lineNumbers.Lines) : null;
            ShowResult(entry.Result, modules);
            if (!moduleNavigator.HasModules)
            {
                Control<TextBlock>("TaskSettingsTitle").Text = entry.Kind;
                Control<TextBlock>("TaskSettingsText").Text = entry.Mode == WorkMode.Convert ? "目标语言" : entry.When;
            }
            Say("正在查看本机历史记录。");
            window.Loaded += (s, e) => moduleNavigator.SelectFirst();
        }

        private void OpenImage()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开待识别的图片", Filter = "图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff"
            };
            if (!ShowDialog(() => dialog.ShowDialog(window))) return;
            try
            {
                using (var file = File.OpenRead(dialog.FileName))
                {
                    if (file.Length > 24 * 1024 * 1024) throw new InvalidOperationException("图片文件超过 24 MB。");
                    SetImage(Images.Read(file), Path.GetFileName(dialog.FileName));
                }
                Say("图片已载入。");
            }
            catch (InvalidOperationException error) { Say(error.Message); }
            catch (Exception) { Say("无法读取这张图片，请检查文件格式。"); }
        }

        private void Paste()
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    var bitmap = Clipboard.GetImage();
                    if (bitmap == null) return;
                    if ((long)bitmap.PixelWidth * bitmap.PixelHeight > 36000000)
                    {
                        Say("图片像素过多，请缩小后再粘贴。");
                        return;
                    }
                    bitmap.Freeze();
                    SetImage(bitmap, "剪贴板图片");
                }
                else if (Clipboard.ContainsText())
                {
                    SetText(Clipboard.GetText());
                    source.Focus();
                }
                else Say("剪贴板中没有文字或图片。");
            }
            catch (ExternalException) { Say("剪贴板正在使用，请重试。"); }
        }

        private void SaveImage()
        {
            if (picture == null) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存图片", Filter = "PNG 图片 (*.png)|*.png", DefaultExt = ".png",
                FileName = "YiMa-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png"
            };
            if (!ShowDialog(() => dialog.ShowDialog(window))) return;
            try
            {
                File.WriteAllBytes(dialog.FileName, Images.Png(picture, int.MaxValue));
                Say("图片已保存。");
            }
            catch (IOException) { Say("无法保存图片，请检查目标位置。"); }
            catch (UnauthorizedAccessException) { Say("没有目标位置的写入权限。"); }
        }

        private void SetText(string text)
        {
            picture = null;
            imagePreview.Source = null;
            source.Text = text;
            ApplyInput();
            ClearResult();
        }

        private void SetImage(BitmapSource bitmap, string name)
        {
            picture = bitmap;
            pictureName = name;
            imagePreview.Source = bitmap;
            source.Clear();
            ApplyInput();
            ClearResult();
        }

        private void ApplyInput()
        {
            bool hasPicture = picture != null;
            imagePane.Visibility = save.Visibility = hasPicture ? Visibility.Visible : Visibility.Collapsed;
            source.Visibility = hasPicture ? Visibility.Collapsed : Visibility.Visible;
            sourceHint.Visibility = !hasPicture && source.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            sourceMeta.Text = hasPicture ? pictureName + "  ·  " + picture.PixelWidth + " × " + picture.PixelHeight :
                source.Text.Length == 0 ? "文本输入" : lineNumbers.Lines.Count + " 行  ·  " + source.Text.Length + " 字符";
            ApplyMode();
        }

        private void ApplyMode()
        {
            var mode = Mode;
            bool converting = mode == WorkMode.Convert;
            moduleOption.Visibility = explain.IsChecked == true && picture == null ? Visibility.Visible : Visibility.Collapsed;
            if (moduleOption.Visibility != Visibility.Visible && moduleNavigator.HasModules) ClearResult();
            language.Visibility = converting ? Visibility.Visible : Visibility.Collapsed;
            Control<TextBlock>("TaskSettingsTitle").Text = converting || mode == WorkMode.Translate ? "处理选项" : "功能模块";
            Control<TextBlock>("TaskSettingsText").Text = converting ? "目标编程语言" :
                mode == WorkMode.Translate ? "目标语言  ·  简体中文" :
                picture != null ? "模块定位适用于文本代码。" :
                mode == WorkMode.ExplainModules ? "运行后在此选择模块，查看相关代码。" :
                "勾选「识别功能模块」可查看代码与功能的对应关系。";
            targetMeta.Text = converting ? "目标编程语言" : "简体中文";
            if (pending != null) return;
            run.Content = converting ? (picture == null ? "转换代码" : "识别并转换") :
                mode == WorkMode.Translate ? (picture == null ? "翻译技术内容" : "识别并翻译") :
                picture == null ? (mode == WorkMode.ExplainModules ? "识别并解释模块" : "解释代码") : "识别并解释";
        }

        private void ClearResult()
        {
            rawResult = null;
            moduleNavigator.Reset(null, null);
            output.Document.Blocks.Clear();
            resultHint.Visibility = Visibility.Visible;
            copy.IsEnabled = false;
        }

        private void CopyResult()
        {
            if (rawResult == null) return;
            try { Clipboard.SetText(moduleNavigator.CurrentText ?? rawResult); Say("结果已复制。"); }
            catch (ExternalException) { Say("剪贴板正在使用，请重试。"); }
        }

        private async Task Run()
        {
            if (pending != null) { pending.Cancel(); return; }
            if (acquiring || choosingFile) return;
            var mode = Mode;
            string target = language.Text.Trim();
            string input = source.Text;
            var selectedPicture = picture;
            if (selectedPicture == null && string.IsNullOrWhiteSpace(input)) { Say("请先输入文本或图片。"); return; }
            if (input.Length > 100000) { Say("文本超过 10 万字符，请分段处理。"); return; }
            if (mode == WorkMode.Convert && (target.Length == 0 || target.Length > 50))
            {
                Say("请选择或输入目标编程语言。");
                return;
            }
            var job = new CancellationTokenSource();
            pending = job;
            ClearResult();
            SetBusy(true);
            try
            {
                Say("正在查找历史记录…");
                string imageHash = selectedPicture == null ? null :
                    await Task.Run(() => Images.PixelHash(selectedPicture, job.Token), job.Token);
                var existing = await FindHistory(mode, target, input, imageHash, job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (existing != null)
                {
                    var cachedModules = mode == WorkMode.ExplainModules ?
                        CodeModules.Validate(existing.Modules, new SourceLines(input)) : null;
                    ShowResult(existing.Result, cachedModules);
                    Say("已复用历史记录（" + existing.When + "）。");
                    return;
                }

                if (!RefreshConfig()) return;
                var config = Config.Read(envPath);
                byte[] image = null;
                bool ocr = selectedPicture != null && config.Vision.Length == 0;
                if (ocr)
                {
                    Say("Windows 正在识别图片…");
                    input = await Images.ReadText(selectedPicture, config.OcrLanguage, job.Token);
                    if (string.IsNullOrWhiteSpace(input)) { Say("未识别到文字。请尝试清晰的截图或配置视觉模型。"); return; }
                }
                else if (selectedPicture != null)
                {
                    Say("正在准备图片…");
                    image = await Task.Run(() => Images.Png(selectedPicture, 2048), job.Token);
                }
                Say("等待模型响应…");
                var lines = mode == WorkMode.ExplainModules ? new SourceLines(input) : null;
                string answer = await Llm.Run(config, mode, target, lines == null ? input : lines.Numbered(), image, ocr, job.Token);
                job.Token.ThrowIfCancellationRequested();
                if (answer == Llm.ScopeReply)
                {
                    ShowResult(answer, null);
                    Say("内容超出编程范围。");
                    return;
                }
                var modules = lines == null ? null : CodeModules.Extract(ref answer, lines);
                ShowResult(answer, modules);

                string imageLabel = selectedPicture == null ? null : pictureName;
                bool saved = await SaveHistory(mode, target, input, imageLabel, imageHash, answer, modules);
                string completion = modules == null ? (ocr ? "已完成本地识字" : "处理完成") :
                    (modules.Length == 0 ? "未找到可定位的功能模块，已显示整体解释" : "已识别 " + modules.Length + " 个功能模块");
                Say(completion + (saved ? "，结果已存入历史记录。" : "，无法写入历史记录。"));
            }
            catch (OperationCanceledException) { Say(job.IsCancellationRequested ? "已取消。" : "接口响应超时，请重试。"); }
            catch (HttpRequestException) { Say("无法连接 API，请检查接口地址和服务状态。"); }
            catch (ArgumentException) { Say("图片或 OCR 语言配置有误，请检查输入。"); }
            finally
            {
                pending = null;
                job.Dispose();
                SetBusy(false);
            }
        }

        private async Task<HistoryEntry> FindHistory(WorkMode mode, string target, string input,
            string imageHash, CancellationToken cancellation)
        {
            try { return await Task.Run(() => history.Find(mode, target, input, imageHash), cancellation); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private void ShowResult(string answer, CodeModule[] modules)
        {
            rawResult = answer;
            RenderResult(answer);
            moduleNavigator.Reset(answer, modules);
            resultHint.Visibility = Visibility.Collapsed;
            copy.IsEnabled = true;
        }

        private void RenderResult(string answer)
        {
            output.Document = BuildDocument(answer);
            output.Selection.Select(output.Document.ContentStart, output.Document.ContentStart);
            output.ScrollToHome();
        }

        private async Task<bool> SaveHistory(WorkMode mode, string target, string input,
            string imageLabel, string imageHash, string answer, CodeModule[] modules)
        {
            try
            {
                await Task.Run(() => history.Add(mode, target, input, imageLabel, imageHash, answer, modules));
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private void SetBusy(bool busy)
        {
            foreach (string name in new[] { "ConfigButton", "HistoryButton", "OpenImageButton", "CaptureButton", "PasteButton", "ClearButton" })
                Control<Button>(name).IsEnabled = !busy;
            explain.IsEnabled = translate.IsEnabled = convert.IsEnabled = language.IsEnabled = !busy;
            moduleOption.IsEnabled = !busy;
            source.IsReadOnly = busy;
            if (busy) run.Content = "取消";
            else ApplyMode();
        }

        internal static FlowDocument BuildDocument(string text)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0, 5, 4, 0), FontSize = 14 };
            bool code = false;
            Paragraph codeBlock = null;
            foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (line.TrimStart().StartsWith(new string((char)96, 3)))
                {
                    code = !code;
                    if (code)
                    {
                        codeBlock = new Paragraph
                        {
                            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(235, 239, 229)),
                            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"), FontSize = 13,
                            Padding = new Thickness(9), Margin = new Thickness(0, 3, 0, 10)
                        };
                        document.Blocks.Add(codeBlock);
                    }
                    continue;
                }
                if (code)
                {
                    if (codeBlock.Inlines.Count > 0) codeBlock.Inlines.Add(new LineBreak());
                    codeBlock.Inlines.Add(new Run(line));
                    continue;
                }
                if (string.IsNullOrWhiteSpace(line)) continue;
                var title = Regex.Match(line, @"^#{1,6}\s+(.+)$");
                var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 8), LineHeight = 22 };
                if (title.Success)
                {
                    paragraph.FontWeight = FontWeights.Bold;
                    paragraph.FontSize = 16;
                }
                string body = title.Success ? title.Groups[1].Value : Regex.Replace(line, @"^\s*[-*]\s+", "•  ");
                string codeMark = ((char)96).ToString();
                foreach (string part in Regex.Split(body, @"(\*\*.+?\*\*|" + codeMark + "[^" + codeMark + "]+" + codeMark + ")"))
                {
                    if (part.StartsWith("**") && part.EndsWith("**") && part.Length > 4)
                        paragraph.Inlines.Add(new Bold(new Run(part.Substring(2, part.Length - 4))));
                    else if (part.StartsWith(codeMark) && part.EndsWith(codeMark) && part.Length > 2)
                        paragraph.Inlines.Add(new Run(part.Substring(1, part.Length - 2)) { FontFamily = new FontFamily("Consolas") });
                    else paragraph.Inlines.Add(new Run(part));
                }
                document.Blocks.Add(paragraph);
            }
            return document;
        }

        private async Task Guard(Func<Task> action)
        {
            try { await action(); }
            catch (ExternalException) { Say("Windows 无法读取屏幕或剪贴板，请重试。"); }
            catch (IOException) { Say("无法读取所需文件，请检查访问权限。"); }
            catch (InvalidOperationException error) { Say(error.Message); }
            catch (Exception) { Say("处理失败，请检查 Windows OCR 或 API 配置后重试。"); }
        }

        private void Say(string message)
        {
            status.Text = message;
            status.ToolTip = message;
        }
    }
}
