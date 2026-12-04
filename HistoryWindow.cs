using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace YiMa
{
    internal sealed class HistoryWindow
    {
        private readonly Window window;
        private readonly HistoryStore store;
        private readonly ListBox list;
        private readonly TextBox search, source;
        private readonly RichTextBox output;
        private readonly TextBlock title, empty, status;
        private readonly FrameworkElement detail;
        private readonly Button delete;
        private readonly Action<Window, HistoryEntry> replay;
        private HistorySnapshot snapshot;

        internal HistoryWindow(Window owner, HistoryStore store, Action<Window, HistoryEntry> replay)
        {
            this.store = store;
            this.replay = replay;
            using (var markup = App.Resource("History.xaml")) window = (Window)XamlReader.Load(markup);
            window.Owner = owner;
            window.Icon = owner.Icon;
            window.Resources.MergedDictionaries.Add(owner.Resources);
            list = Control<ListBox>("Records");
            search = Control<TextBox>("SearchBox");
            source = Control<TextBox>("RecordSource");
            output = Control<RichTextBox>("RecordOutput");
            title = Control<TextBlock>("DetailTitle");
            empty = Control<TextBlock>("Empty");
            status = Control<TextBlock>("HistoryStatus");
            detail = Control<FrameworkElement>("Detail");
            delete = Control<Button>("DeleteRecord");

            window.Loaded += async (s, e) => await Load();
            search.TextChanged += (s, e) => ApplySearch();
            list.SelectionChanged += (s, e) => ShowSelected();
            list.MouseDoubleClick += (s, e) =>
            {
                var item = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (e.ChangedButton != MouseButton.Left || item == null) return;
                e.Handled = true;
                OpenSelected();
            };
            list.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; OpenSelected(); } };
            Control<Button>("OpenRecord").Click += (s, e) => OpenSelected();
            Control<Button>("CopyRecord").Click += (s, e) => Copy();
            delete.Click += async (s, e) => await DeleteSelected();
        }

        internal bool? ShowDialog()
        {
            return window.ShowDialog();
        }

        private T Control<T>(string name) where T : FrameworkElement
        {
            return (T)window.FindName(name);
        }

        private async Task Load()
        {
            search.Focus();
            try
            {
                snapshot = await Task.Run(() => store.Read());
                ApplySearch();
            }
            catch (IOException) { empty.Text = "无法读取历史记录。"; }
            catch (UnauthorizedAccessException) { empty.Text = "没有权限读取历史记录。"; }
        }

        private void ApplySearch()
        {
            if (snapshot == null) return;
            var current = list.SelectedItem as HistoryEntry;
            string query = search.Text.Trim();
            var visible = query.Length == 0 ? snapshot.Entries :
                snapshot.Entries.Where(record =>
                    Contains(record.Source, query) || Contains(record.Result, query) ||
                    Contains(record.ImageName, query) || Contains(record.Kind, query) ||
                    Contains(record.Language, query) || (record.Modules != null && record.Modules.Any(module => module != null &&
                        (Contains(module.Title, query) || Contains(module.Explanation, query))))).ToList();
            list.ItemsSource = visible;
            if (current != null && visible.Contains(current)) list.SelectedItem = current;
            else list.SelectedIndex = visible.Count > 0 ? 0 : -1;
            empty.Text = snapshot.Entries.Count == 0 ? "完成一次翻译或解释后，记录就会出现在这里。" : "没有匹配的历史记录。";
            status.Text = query.Length == 0 ? "本机共 " + visible.Count + " 条记录" :
                "找到 " + visible.Count + " 条，共 " + snapshot.Entries.Count + " 条";
            if (snapshot.Skipped != 0) status.Text += " · " + snapshot.Skipped + " 条记录无法读取";
            ShowSelected();
        }

        private static bool Contains(string text, string query)
        {
            return text != null && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ShowSelected()
        {
            var entry = list.SelectedItem as HistoryEntry;
            empty.Visibility = entry == null ? Visibility.Visible : Visibility.Collapsed;
            detail.Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
            if (entry == null)
            {
                output.Document.Blocks.Clear();
                source.Clear();
                return;
            }
            title.Text = entry.Kind + (string.IsNullOrEmpty(entry.Language) ? "" : " → " + entry.Language);
            title.ToolTip = entry.When;
            output.Document = App.BuildDocument(CodeModules.HistoryText(entry));
            output.ScrollToHome();
            source.Text = !string.IsNullOrEmpty(entry.ImageName)
                ? entry.ImageName + "\n\n" + (string.IsNullOrEmpty(entry.Source)
                    ? "原图未保存。可在「处理结果」查看模型对图片的识别和解释。" : entry.Source)
                : entry.Source ?? "";
            source.ScrollToHome();
        }

        private void OpenSelected()
        {
            var entry = list.SelectedItem as HistoryEntry;
            if (entry != null) replay(window, entry);
        }

        private void Copy()
        {
            var entry = list.SelectedItem as HistoryEntry;
            if (entry == null) return;
            try { Clipboard.SetText(CodeModules.HistoryText(entry)); status.Text = "结果已复制。"; }
            catch (ExternalException) { status.Text = "剪贴板正在使用，请重试。"; }
        }

        private async Task DeleteSelected()
        {
            var entry = list.SelectedItem as HistoryEntry;
            if (entry == null || MessageBox.Show(window, "删除这条历史记录？", "删除历史记录", MessageBoxButton.OKCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            delete.IsEnabled = false;
            try
            {
                await Task.Run(() => store.Delete(entry.Id));
                snapshot.Entries.Remove(entry);
                ApplySearch();
                status.Text = "已删除一条记录 · 本机共 " + snapshot.Entries.Count + " 条";
            }
            catch (IOException) { status.Text = "删除失败，请重试。"; }
            catch (UnauthorizedAccessException) { status.Text = "没有权限删除这条记录。"; }
            finally { delete.IsEnabled = true; }
        }
    }
}
