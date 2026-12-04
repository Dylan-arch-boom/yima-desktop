using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace YiMa
{
    internal sealed class ApiSettings
    {
        private static readonly Regex Assignment = new Regex(@"^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$");
        private static readonly Regex DoubleQuoted = new Regex("^\"((?:\\\\[\"\\\\]|[^\"])*)\"");

        internal string Mode, Address, Key, Model, Vision, Auth, Version, MaxTokens, OcrLanguage;
        internal bool IsClaude { get { return string.Equals(Mode, "anthropic", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Mode, "claude", StringComparison.OrdinalIgnoreCase); } }

        internal static ApiSettings Load(string path)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                foreach (string line in File.ReadLines(path))
                {
                    var item = Assignment.Match(line);
                    if (!item.Success) continue;
                    string value;
                    if (TryValue(item.Groups[2].Value.Trim(), out value)) values[item.Groups[1].Value] = value;
                }
            }
            string mode = Read(values, "LLM_API_MODE");
            string common = Read(values, "LLM_BASE_URL", "OPENAI_BASE_URL", "OPENAI_API_BASE", "OPENAI_API_BASE_URL",
                "API_BASE_URL", "BASE_URL", "LLM_API_URL", "OPENAI_API_URL", "API_URL");
            if (mode.Length == 0) mode = common.Length == 0 && Read(values, "ANTHROPIC_BASE_URL").Length != 0 ? "anthropic" : "openai";
            var settings = new ApiSettings { Mode = mode };
            settings.Address = settings.IsClaude ? Read(values, "LLM_BASE_URL", "ANTHROPIC_BASE_URL", "CLAUDE_BASE_URL",
                "OPENAI_BASE_URL", "OPENAI_API_BASE", "OPENAI_API_BASE_URL", "API_BASE_URL", "BASE_URL", "LLM_API_URL", "OPENAI_API_URL", "API_URL") : common;
            settings.Key = settings.IsClaude ? Read(values, "LLM_API_KEY", "ANTHROPIC_API_KEY", "CLAUDE_API_KEY", "OPENAI_API_KEY", "API_KEY") :
                Read(values, "LLM_API_KEY", "OPENAI_API_KEY", "API_KEY");
            settings.Model = Read(values, "LLM_MODEL", settings.IsClaude ? "ANTHROPIC_MODEL" : "OPENAI_MODEL",
                "OPENAI_MODEL", "OPENAI_MODEL_NAME", "MODEL_NAME", "MODEL");
            settings.Vision = Read(values, "LLM_VISION_MODEL", settings.IsClaude ? "ANTHROPIC_VISION_MODEL" : "OPENAI_VISION_MODEL",
                "OPENAI_VISION_MODEL", "VISION_MODEL");
            settings.Auth = Read(values, "LLM_API_AUTH");
            settings.Version = Read(values, "LLM_ANTHROPIC_VERSION");
            settings.MaxTokens = Read(values, "LLM_MAX_TOKENS");
            settings.OcrLanguage = Read(values, "OCR_LANGUAGE");
            return settings;
        }

        private static bool TryValue(string raw, out string value)
        {
            value = raw;
            if (raw.StartsWith("\""))
            {
                var quote = DoubleQuoted.Match(raw);
                if (!quote.Success) return false;
                value = Regex.Replace(quote.Groups[1].Value, "\\\\([\"\\\\])", "$1");
            }
            else if (raw.StartsWith("'"))
            {
                int last = raw.IndexOf('\'', 1);
                if (last < 0) return false;
                value = raw.Substring(1, last - 1);
            }
            else value = Regex.Replace(raw, @"(^|\s+)#.*$", "").TrimEnd();
            return true;
        }

        private static string Read(Dictionary<string, string> values, string primary, params string[] aliases)
        {
            string value;
            if (values.TryGetValue(primary, out value)) return value;
            foreach (string name in aliases)
                if (values.TryGetValue(name, out value) && !string.IsNullOrWhiteSpace(value)) return value;
            return "";
        }

        internal void Save(string path)
        {
            Config.Resolve(this);
            var fields = new[]
            {
                new KeyValuePair<string,string>("LLM_API_MODE", IsClaude ? "anthropic" : "openai"),
                new KeyValuePair<string,string>("LLM_BASE_URL", Address),
                new KeyValuePair<string,string>("LLM_API_KEY", Key),
                new KeyValuePair<string,string>("LLM_MODEL", Model),
                new KeyValuePair<string,string>("LLM_VISION_MODEL", Vision),
                new KeyValuePair<string,string>("LLM_API_AUTH", Auth)
            };
            var edits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in fields) edits.Add(field.Key, Field(field.Key, field.Value));
            var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var output = new List<string>();
            if (File.Exists(path))
            {
                foreach (string line in File.ReadLines(path))
                {
                    var match = Assignment.Match(line);
                    string replacement;
                    if (match.Success && edits.TryGetValue(match.Groups[1].Value, out replacement))
                    {
                        if (emitted.Add(match.Groups[1].Value)) output.Add(replacement);
                    }
                    else output.Add(line);
                }
            }
            foreach (var field in fields)
                if (emitted.Add(field.Key)) output.Add(edits[field.Key]);

            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(temporary, output, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private static string Field(string key, string value)
        {
            value = value ?? "";
            if (value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new InvalidOperationException("API 配置字段需要填写在单行内。");
            return key + "=" + (value.Length == 0 ? "" : "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
        }
    }

    internal sealed class Config
    {
        internal Uri Endpoint { get; private set; }
        internal string Key { get; private set; }
        internal string Model { get; private set; }
        internal string Vision { get; private set; }
        internal string OcrLanguage { get; private set; }
        internal bool IsClaude { get; private set; }
        internal bool UsesBearer { get; private set; }
        internal string Version { get; private set; }
        internal int MaxTokens { get; private set; }

        internal static Config Read(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new InvalidOperationException("请在 API 配置中填写服务地址和模型。");
            return Resolve(ApiSettings.Load(path));
        }

        internal static Config Resolve(ApiSettings settings)
        {
            bool claude = settings.IsClaude;
            if (!claude && !string.Equals(settings.Mode, "openai", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择 OpenAI 或 Claude 兼容接口。");
            Uri uri;
            if (!Uri.TryCreate(settings.Address, UriKind.Absolute, out uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
                throw new InvalidOperationException("请填写以 http:// 或 https:// 开头的 API 地址。");
            if (string.IsNullOrWhiteSpace(settings.Model))
                throw new InvalidOperationException("请填写文本模型名。");
            if (Regex.IsMatch(settings.Key ?? "", @"[^\x21-\x7E]"))
                throw new InvalidOperationException("API 密钥含空格或无法用于请求头的字符。");

            var endpoint = new UriBuilder(uri);
            string path = uri.AbsolutePath.TrimEnd('/');
            bool messages = path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase);
            bool completions = path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase);
            if ((claude && completions) || (!claude && messages))
                throw new InvalidOperationException("接口地址和所选兼容模式不匹配。");
            if (claude && !messages)
                path += path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? "/messages" : "/v1/messages";
            if (!claude && !completions)
                path += path.Length == 0 && uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase)
                    ? "/v1/chat/completions" : "/chat/completions";
            endpoint.Path = path;

            string version = string.IsNullOrWhiteSpace(settings.Version) ? "2023-06-01" : settings.Version;
            DateTime parsedVersion;
            if (claude && !DateTime.TryParseExact(version, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out parsedVersion))
                throw new InvalidOperationException("LLM_ANTHROPIC_VERSION 需要使用 YYYY-MM-DD 格式。");
            int maxTokens = 8192;
            if (claude && !string.IsNullOrWhiteSpace(settings.MaxTokens) &&
                (!int.TryParse(settings.MaxTokens, NumberStyles.None, CultureInfo.InvariantCulture, out maxTokens) || maxTokens <= 0))
                throw new InvalidOperationException("LLM_MAX_TOKENS 需要填写正整数。");
            return new Config
            {
                Endpoint = endpoint.Uri, Key = settings.Key ?? "", Model = settings.Model, Vision = settings.Vision ?? "",
                OcrLanguage = settings.OcrLanguage ?? "", IsClaude = claude,
                UsesBearer = !claude || string.Equals(settings.Auth, "bearer", StringComparison.OrdinalIgnoreCase),
                Version = version, MaxTokens = maxTokens
            };
        }
    }
}
