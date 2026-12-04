using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace YiMa
{
    internal sealed class HistoryEntry
    {
        public HistoryEntry() { }

        public string Id { get; set; }
        public string CreatedUtc { get; set; }
        public WorkMode Mode { get; set; }
        public string Language { get; set; }
        public string Source { get; set; }
        public string ImageName { get; set; }
        public string ImageHash { get; set; }
        public string Result { get; set; }
        public CodeModule[] Modules { get; set; }

        [ScriptIgnore]
        public string When
        {
            get
            {
                DateTime utc;
                return DateTime.TryParseExact(CreatedUtc, "o", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out utc)
                    ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
            }
        }

        [ScriptIgnore]
        public string Kind
        {
            get
            {
                string label = Mode == WorkMode.Convert ? "代码转换" :
                    Mode == WorkMode.Translate ? "技术翻译" :
                    Mode == WorkMode.ExplainModules ? "模块解释" : "代码解释";
                return string.IsNullOrWhiteSpace(ImageName) ? label : label + " · 图片";
            }
        }

        [ScriptIgnore]
        public string Summary
        {
            get
            {
                string text = !string.IsNullOrWhiteSpace(Source) ? Source : ImageName;
                if (string.IsNullOrWhiteSpace(text)) text = Result;
                text = text.TrimStart();
                if (text.Length > 100) text = text.Substring(0, 100) + "…";
                return Regex.Replace(text, @"\s+", " ");
            }
        }
    }

    internal sealed class HistorySnapshot
    {
        internal readonly List<HistoryEntry> Entries = new List<HistoryEntry>();
        internal int Skipped;
    }

    internal sealed class HistoryStore
    {
        private const int MaxJson = 24 * 1024 * 1024;
        private readonly string folder;
        private readonly object gate = new object();
        private HistorySnapshot snapshot;

        internal HistoryStore(string folder)
        {
            this.folder = folder;
        }

        internal void Add(WorkMode mode, string language, string source, string imageName,
            string imageHash, string result, CodeModule[] modules)
        {
            var record = new HistoryEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                CreatedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Mode = mode,
                Language = mode == WorkMode.Convert ? language : null,
                Source = source,
                ImageName = imageName,
                ImageHash = imageHash,
                Result = result,
                Modules = modules
            };
            lock (gate)
            {
                Directory.CreateDirectory(folder);
                string final = EntryPath(record.Id);
                string temporary = final + ".tmp";
                try
                {
                    var serializer = new JavaScriptSerializer { MaxJsonLength = MaxJson };
                    File.WriteAllText(temporary, serializer.Serialize(record), Encoding.UTF8);
                    File.Move(temporary, final);
                    if (snapshot != null) snapshot.Entries.Insert(0, record);
                }
                finally
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
            }
        }

        internal HistorySnapshot Read()
        {
            lock (gate)
            {
                var current = ReadOnce();
                var copy = new HistorySnapshot { Skipped = current.Skipped };
                copy.Entries.AddRange(current.Entries);
                return copy;
            }
        }

        internal HistoryEntry Find(WorkMode mode, string language, string text, string imageHash)
        {
            string input = imageHash == null ? NormalizeLines(text) : null;
            lock (gate)
            {
                return ReadOnce().Entries.Find(entry =>
                    entry.Mode == mode &&
                    (mode != WorkMode.Convert || string.Equals(entry.Language, language, StringComparison.OrdinalIgnoreCase)) &&
                    (imageHash != null ? entry.ImageHash == imageHash :
                        string.IsNullOrEmpty(entry.ImageName) && input == NormalizeLines(entry.Source)));
            }
        }

        private static string NormalizeLines(string input)
        {
            return (input ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private HistorySnapshot ReadOnce()
        {
            if (snapshot != null) return snapshot;
            var collection = new HistorySnapshot();
            var json = new JavaScriptSerializer { MaxJsonLength = MaxJson };
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
                {
                    string id = Path.GetFileNameWithoutExtension(file);
                    if (!IsEntryId(id)) continue;
                    try
                    {
                        var record = json.Deserialize<HistoryEntry>(File.ReadAllText(file, Encoding.UTF8));
                        if (record == null || record.Id != id || string.IsNullOrWhiteSpace(record.Result) ||
                            string.IsNullOrEmpty(record.When))
                        {
                            collection.Skipped++;
                            continue;
                        }
                        collection.Entries.Add(record);
                    }
                    catch (ArgumentException) { collection.Skipped++; }
                    catch (InvalidOperationException) { collection.Skipped++; }
                    catch (IOException) { collection.Skipped++; }
                    catch (UnauthorizedAccessException) { collection.Skipped++; }
                }
            }
            catch (DirectoryNotFoundException) { }
            collection.Entries.Sort((left, right) => string.CompareOrdinal(right.CreatedUtc, left.CreatedUtc));
            return snapshot = collection;
        }

        internal void Delete(string id)
        {
            lock (gate)
            {
                File.Delete(EntryPath(id));
                if (snapshot != null) snapshot.Entries.RemoveAll(entry => entry.Id == id);
            }
        }

        private string EntryPath(string id)
        {
            if (!IsEntryId(id)) throw new ArgumentException("无效的历史记录编号。");
            return Path.Combine(folder, id + ".json");
        }

        private static bool IsEntryId(string id)
        {
            Guid guid;
            return Guid.TryParseExact(id, "N", out guid);
        }
    }
}
