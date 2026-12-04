using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace YiMa
{
    internal sealed class SourceLines
    {
        private readonly string text;
        private readonly List<int> starts = new List<int> { 0 };
        private readonly List<int> ends = new List<int>();

        internal SourceLines(string text)
        {
            this.text = text;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\r' && text[i] != '\n') continue;
                ends.Add(i);
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                starts.Add(i + 1);
            }
            ends.Add(text.Length);
        }

        internal int Count { get { return starts.Count; } }

        internal int NumberAt(int offset)
        {
            int index = starts.BinarySearch(offset);
            return index >= 0 ? index + 1 : ~index;
        }

        internal string Numbered()
        {
            var numbered = new StringBuilder();
            for (int i = 0; i < starts.Count; i++)
            {
                if (i != 0) numbered.Append('\n');
                numbered.Append(i + 1).Append(" | ").Append(text, starts[i], ends[i] - starts[i]);
            }
            return numbered.ToString();
        }

        internal bool TrySpan(CodeRange range, out int start, out int length)
        {
            start = length = 0;
            if (range == null || range.Start < 1 || range.End < range.Start ||
                range.End > starts.Count || string.IsNullOrWhiteSpace(range.Anchor)) return false;
            start = starts[range.Start - 1];
            string anchor = range.Anchor.Trim();
            int firstLineLength = ends[range.Start - 1] - start;
            if (firstLineLength < anchor.Length ||
                text.IndexOf(anchor, start, firstLineLength, StringComparison.Ordinal) < 0) return false;
            length = ends[range.End - 1] - start;
            return length > 0;
        }
    }

    internal sealed class CodeRange
    {
        public int Start { get; set; }
        public int End { get; set; }
        public string Anchor { get; set; }

        [ScriptIgnore]
        public string Label { get { return Start == End ? "第 " + Start + " 行" : "第 " + Start + "–" + End + " 行"; } }
    }

    internal sealed class CodeModule
    {
        public string Title { get; set; }
        public string Explanation { get; set; }
        public CodeRange[] Ranges { get; set; }

        internal string Markdown()
        {
            return "## " + Title + "\n\n" + Explanation + "\n\n**相关代码**  " +
                string.Join("、", Ranges.Select(range => range.Label));
        }
    }

    internal static class CodeModules
    {
        private static readonly string Fence = new string((char)96, 3);
        private static readonly Regex Appendix = new Regex(@"(?m)^[ \t]*" + Fence +
            @"yima-modules[ \t]*\r?\n(?<data>[\s\S]*?)(?:\r?\n[ \t]*" + Fence + @"[ \t]*(?:\r?\n)?\s*)?\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        internal static readonly string Prompt =
            "输入给每一行标了编号，竖线之后是原文。说明代码的整体用途、主要流程和边界。" +
            "再识别主要功能模块，按用途归组。只列有实际代码支撑的模块，可引用多个不连续的代码片段。" +
            "在解释末尾附一个标记为 yima-modules 的代码块，代码块内是严格 JSON 数组，示例结构：" +
            "[{\"Title\":\"保存任务\",\"Explanation\":\"说明相关函数如何执行这项功能。\",\"Ranges\":[{\"Start\":12,\"End\":18,\"Anchor\":\"saveTask\"}]}]。" +
            "Start 和 End 是输入中的整数行号，包含首尾。Anchor 必须是 Start 行原文中可逐字找到的连续片段，禁止包含行号前缀。" +
            "每个模块给出具体解释和能支撑说明的行，避免把整个文件当成一个片段。" +
            "没有实际代码时保留合理的解释，并在代码块内输出空数组。";

        internal static CodeModule[] Extract(ref string answer, SourceLines lines)
        {
            var appendix = Appendix.Match(answer);
            if (!appendix.Success) return new CodeModule[0];
            string overview = answer.Substring(0, appendix.Index).TrimEnd();
            answer = overview.Length == 0 ? "模型未提供整体解释。" : overview;
            try
            {
                var modules = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }
                    .Deserialize<CodeModule[]>(appendix.Groups["data"].Value);
                return Validate(modules, lines);
            }
            catch (ArgumentException) { return new CodeModule[0]; }
            catch (InvalidOperationException) { return new CodeModule[0]; }
        }

        internal static CodeModule[] Validate(CodeModule[] modules, SourceLines lines)
        {
            var valid = new List<CodeModule>();
            foreach (var module in modules ?? new CodeModule[0])
            {
                if (module == null || string.IsNullOrWhiteSpace(module.Title) ||
                    string.IsNullOrWhiteSpace(module.Explanation) || module.Ranges == null) continue;
                var ranges = new List<CodeRange>();
                foreach (var range in module.Ranges)
                {
                    int start, length;
                    if (!lines.TrySpan(range, out start, out length) ||
                        ranges.Any(previous => previous.Start == range.Start && previous.End == range.End)) continue;
                    ranges.Add(range);
                }
                if (ranges.Count == 0) continue;
                valid.Add(new CodeModule
                {
                    Title = Regex.Replace(module.Title.Trim(), @"\s+", " "),
                    Explanation = module.Explanation.Trim(),
                    Ranges = ranges.OrderBy(range => range.Start).ThenBy(range => range.End).ToArray()
                });
            }
            return valid.ToArray();
        }

        internal static string HistoryText(HistoryEntry entry)
        {
            if (entry.Modules == null || entry.Modules.Length == 0) return entry.Result;
            var modules = Validate(entry.Modules, new SourceLines(entry.Source ?? ""));
            return modules.Length == 0 ? entry.Result :
                entry.Result + "\n\n" + string.Join("\n\n", modules.Select(module => module.Markdown()));
        }
    }
}
