using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace YiMa
{
    internal sealed class ApiSettingsWindow
    {
        private readonly Window window;
        private readonly ComboBox protocol, auth;
        private readonly TextBox address, model, vision;
        private readonly PasswordBox key;
        private readonly TextBlock error, pathLabel, hint;
        private ApiSettings settings;

        internal string PathToEnv { get; private set; }

        internal ApiSettingsWindow(Window owner, string path)
        {
            using (var markup = App.Resource("ApiSettings.xaml")) window = (Window)XamlReader.Load(markup);
            window.Owner = owner;
            window.Icon = owner.Icon;
            window.Resources.MergedDictionaries.Add(owner.Resources);
            protocol = Control<ComboBox>("Protocol");
            auth = Control<ComboBox>("Auth");
            address = Control<TextBox>("ApiAddress");
            model = Control<TextBox>("ApiModel");
            vision = Control<TextBox>("ApiVision");
            key = Control<PasswordBox>("ApiKey");
            error = Control<TextBlock>("ErrorText");
            pathLabel = Control<TextBlock>("EnvPath");
            hint = Control<TextBlock>("ApiHint");
            protocol.SelectionChanged += (s, e) => UpdateProtocol();
            Control<Button>("LoadEnv").Click += (s, e) => ChooseFile();
            Control<Button>("SaveConfig").Click += (s, e) => Save();
            Load(path);
        }

        internal bool? ShowDialog()
        {
            return window.ShowDialog();
        }

        private T Control<T>(string id) where T : FrameworkElement
        {
            return (T)window.FindName(id);
        }

        private void Load(string path)
        {
            try
            {
                var read = ApiSettings.Load(path);
                PathToEnv = path;
                settings = read;
                pathLabel.Text = path;
                pathLabel.ToolTip = path;
                protocol.SelectedIndex = settings.IsClaude ? 1 : 0;
                auth.SelectedIndex = string.Equals(settings.Auth, "bearer", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                address.Text = settings.Address;
                model.Text = settings.Model;
                vision.Text = settings.Vision;
                key.Password = settings.Key;
                error.Visibility = Visibility.Collapsed;
            }
            catch (IOException) { ShowError("无法读取配置文件，请检查文件是否可用。"); }
            catch (UnauthorizedAccessException) { ShowError("没有权限读取该配置文件。"); }
            UpdateProtocol();
        }

        private void UpdateProtocol()
        {
            bool claude = protocol.SelectedIndex == 1;
            Control<Label>("AuthLabel").Visibility = auth.Visibility = claude ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = (claude ? "可填写 Claude 根地址或完整 /v1/messages 地址。" :
                "可填写 API 根地址或完整 /chat/completions 地址。") + "视觉模型留空时使用 Windows OCR。";
        }

        private void ChooseFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "打开现有的 .env 配置", Filter = "所有文件 (*.*)|*.*",
                FileName = ".env", InitialDirectory = Path.GetDirectoryName(PathToEnv)
            };
            if (dialog.ShowDialog(window) == true) Load(dialog.FileName);
        }

        private void Save()
        {
            if (settings == null) { ShowError("请先选择可读取的 .env 文件。"); return; }
            settings.Mode = protocol.SelectedIndex == 1 ? "anthropic" : "openai";
            settings.Auth = auth.SelectedIndex == 1 ? "bearer" : "x-api-key";
            settings.Address = address.Text.Trim();
            settings.Key = key.Password.Trim();
            settings.Model = model.Text.Trim();
            settings.Vision = vision.Text.Trim();
            try
            {
                settings.Save(PathToEnv);
                window.DialogResult = true;
            }
            catch (InvalidOperationException ex) { ShowError(ex.Message); }
            catch (IOException) { ShowError("无法写入 .env，请检查文件是否被占用。"); }
            catch (UnauthorizedAccessException) { ShowError("没有权限写入此 .env 文件。"); }
        }

        private void ShowError(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }
    }
}
