using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace InkCanvas.ReleaseManager.Services
{
    internal static class ReleaseNotesRenderer
    {
        private static readonly Regex HtmlCommentPattern = new Regex(
            "<!--.*?-->",
            RegexOptions.Singleline | RegexOptions.Compiled);

        internal static FlowDocument Render(string markdown)
        {
            var document = new FlowDocument
            {
                PagePadding = new Thickness(0),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(32, 37, 34)),
                LineHeight = 20
            };

            string text = HtmlCommentPattern.Replace(
                (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n'),
                string.Empty);
            string[] lines = text.Split('\n');
            var paragraphLines = new List<string>();
            bool inCodeBlock = false;
            var codeLines = new List<string>();

            void FlushParagraph()
            {
                if (paragraphLines.Count == 0)
                    return;
                string joined = string.Join(" ", paragraphLines).Trim();
                paragraphLines.Clear();
                if (string.IsNullOrWhiteSpace(joined))
                    return;
                var paragraph = new Paragraph
                {
                    Margin = new Thickness(0, 0, 0, 10)
                };
                AddInline(paragraph.Inlines, joined);
                document.Blocks.Add(paragraph);
            }

            foreach (string rawLine in lines)
            {
                string line = rawLine ?? string.Empty;
                string trimmed = line.Trim();

                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    if (inCodeBlock)
                    {
                        AddCodeBlock(document, codeLines);
                        codeLines.Clear();
                        inCodeBlock = false;
                    }
                    else
                    {
                        FlushParagraph();
                        inCodeBlock = true;
                    }
                    continue;
                }

                if (inCodeBlock)
                {
                    codeLines.Add(line);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    FlushParagraph();
                    continue;
                }

                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    FlushParagraph();
                    int level = 0;
                    while (level < trimmed.Length && level < 4 && trimmed[level] == '#')
                        level++;
                    string heading = trimmed.Substring(level).Trim();
                    var headingParagraph = new Paragraph
                    {
                        FontSize = level <= 1 ? 20 : level == 2 ? 16 : 14,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, level <= 1 ? 12 : 8, 0, 8)
                    };
                    AddInline(headingParagraph.Inlines, heading);
                    document.Blocks.Add(headingParagraph);
                    continue;
                }

                if (trimmed.StartsWith(">", StringComparison.Ordinal))
                {
                    FlushParagraph();
                    string quote = trimmed.TrimStart('>').Trim();
                    var quoteParagraph = new Paragraph
                    {
                        Margin = new Thickness(8, 0, 0, 8),
                        Padding = new Thickness(10, 4, 0, 4),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(180, 83, 9)),
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Foreground = new SolidColorBrush(Color.FromRgb(94, 74, 47))
                    };
                    AddInline(quoteParagraph.Inlines, quote);
                    document.Blocks.Add(quoteParagraph);
                    continue;
                }

                if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("* ", StringComparison.Ordinal))
                {
                    FlushParagraph();
                    var list = new List
                    {
                        MarkerStyle = TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 0, 0, 8),
                        Padding = new Thickness(18, 0, 0, 0)
                    };
                    var item = new ListItem();
                    var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 3) };
                    AddInline(paragraph.Inlines, trimmed.Substring(2).Trim());
                    item.Blocks.Add(paragraph);
                    list.ListItems.Add(item);
                    document.Blocks.Add(list);
                    continue;
                }

                if (trimmed.StartsWith("|", StringComparison.Ordinal) &&
                    trimmed.EndsWith("|", StringComparison.Ordinal))
                {
                    if (Regex.IsMatch(trimmed, @"^\|[\s:\-\|]+\|$"))
                        continue;
                    FlushParagraph();
                    var tableParagraph = new Paragraph
                    {
                        FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                        FontSize = 11.5,
                        Margin = new Thickness(0, 0, 0, 4),
                        Foreground = new SolidColorBrush(Color.FromRgb(61, 68, 63))
                    };
                    AddInline(tableParagraph.Inlines, trimmed);
                    document.Blocks.Add(tableParagraph);
                    continue;
                }

                paragraphLines.Add(trimmed);
            }

            FlushParagraph();
            if (inCodeBlock && codeLines.Count > 0)
                AddCodeBlock(document, codeLines);
            return document;
        }

        private static void AddCodeBlock(FlowDocument document, IReadOnlyList<string> lines)
        {
            if (lines.Count == 0)
                return;
            var paragraph = new Paragraph
            {
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(10),
                Background = new SolidColorBrush(Color.FromRgb(244, 246, 242))
            };
            paragraph.Inlines.Add(new Run(string.Join(Environment.NewLine, lines)));
            document.Blocks.Add(paragraph);
        }

        private static void AddInline(InlineCollection inlines, string text)
        {
            int index = 0;
            while (index < text.Length)
            {
                int tick = text.IndexOf('`', index);
                int bold = text.IndexOf("**", index, StringComparison.Ordinal);
                int link = text.IndexOf('[', index);
                int next = MinPositive(tick, bold, link);
                if (next < 0)
                {
                    inlines.Add(new Run(text.Substring(index)));
                    break;
                }
                if (next > index)
                    inlines.Add(new Run(text.Substring(index, next - index)));

                if (next == tick)
                {
                    int close = text.IndexOf('`', next + 1);
                    if (close > next)
                    {
                        inlines.Add(new Run(text.Substring(next + 1, close - next - 1))
                        {
                            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                            Background = new SolidColorBrush(Color.FromRgb(240, 243, 239))
                        });
                        index = close + 1;
                        continue;
                    }
                }
                else if (next == bold)
                {
                    int close = text.IndexOf("**", next + 2, StringComparison.Ordinal);
                    if (close > next)
                    {
                        var boldRun = new Bold();
                        AddInline(boldRun.Inlines, text.Substring(next + 2, close - next - 2));
                        inlines.Add(boldRun);
                        index = close + 2;
                        continue;
                    }
                }
                else if (next == link)
                {
                    int labelEnd = text.IndexOf("](", next + 1, StringComparison.Ordinal);
                    int urlEnd = labelEnd > 0
                        ? text.IndexOf(')', labelEnd + 2)
                        : -1;
                    if (labelEnd > next && urlEnd > labelEnd)
                    {
                        string label = text.Substring(next + 1, labelEnd - next - 1);
                        string url = text.Substring(labelEnd + 2, urlEnd - labelEnd - 2);
                        if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri))
                        {
                            var hyperlink = new Hyperlink(new Run(label))
                            {
                                NavigateUri = uri,
                                Foreground = new SolidColorBrush(Color.FromRgb(15, 118, 110)),
                                TextDecorations = TextDecorations.Underline
                            };
                            hyperlink.RequestNavigate += (_, args) =>
                            {
                                try
                                {
                                    Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri)
                                    {
                                        UseShellExecute = true
                                    });
                                }
                                catch
                                {
                                    // Opening external links is best-effort.
                                }
                            };
                            inlines.Add(hyperlink);
                            index = urlEnd + 1;
                            continue;
                        }
                    }
                }

                inlines.Add(new Run(text.Substring(next, 1)));
                index = next + 1;
            }
        }

        private static int MinPositive(params int[] values)
        {
            int result = -1;
            foreach (int value in values)
            {
                if (value >= 0 && (result < 0 || value < result))
                    result = value;
            }
            return result;
        }
    }
}
