using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace PcGuardian.Ui;

/// <summary>
/// Converte o Markdown simples das notas de release em blocos WPF. Entende
/// títulos (#, ##, ###), listas, citações, separadores, blocos de código,
/// <c>**negrito**</c>, <c>`código`</c>, links e URLs soltas. Não é um
/// renderizador completo — só o suficiente para as notas do projeto.
/// </summary>
public static partial class MarkdownView
{
    private static readonly Brush TextBrush = Freeze(0xE5, 0xE7, 0xEB);
    private static readonly Brush MutedBrush = Freeze(0x94, 0xA3, 0xB8);
    private static readonly Brush AccentBrush = Freeze(0x38, 0xBD, 0xF8);
    private static readonly Brush CodeBrush = Freeze(0xA5, 0xB4, 0xFC);
    private static readonly Brush LineBrush = Freeze(0x1F, 0x29, 0x37);
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    [GeneratedRegex(@"\*\*(?<bold>[^*]+)\*\*|`(?<code>[^`]+)`|\[(?<label>[^\]]+)\]\((?<url>[^)\s]+)\)|(?<url>https?://[^\s)]+)")]
    private static partial Regex InlinePattern();

    [GeneratedRegex(@"^\d+[.)]\s+")]
    private static partial Regex NumberedPattern();

    public static void Fill(Panel host, string markdown, Action<string>? openLink = null)
    {
        host.Children.Clear();

        if (string.IsNullOrWhiteSpace(markdown))
        {
            host.Children.Add(Paragraph("Nenhuma nota publicada para esta versão.", MutedBrush, openLink));
            return;
        }

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var inCode = false;
        var codeBuffer = new List<string>();

        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode) FlushCode();
                inCode = !inCode;
                continue;
            }

            if (inCode)
            {
                codeBuffer.Add(raw);
                continue;
            }

            if (trimmed.Length == 0)
            {
                host.Children.Add(new Border { Height = 5 });
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                host.Children.Add(new Border
                {
                    Height = 1,
                    Background = LineBrush,
                    Margin = new Thickness(0, 8, 0, 8)
                });
                continue;
            }

            if (trimmed.StartsWith('#'))
            {
                var level = trimmed.TakeWhile(c => c == '#').Count();
                var text = trimmed[level..].Trim();

                host.Children.Add(new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = level switch { 1 => 19, 2 => 15.5, _ => 12.5 },
                    FontWeight = FontWeights.SemiBold,
                    Foreground = level <= 2 ? TextBrush : AccentBrush,
                    Margin = new Thickness(0, level <= 2 ? (level == 1 ? 0 : 12) : 10, 0, 4),
                    Inlines = { new Run(text) }
                });
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                var quote = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    FontStyle = FontStyles.Italic,
                    Foreground = MutedBrush,
                    LineHeight = 18
                };
                AddInline(quote, trimmed.TrimStart('>').Trim(), openLink);

                host.Children.Add(new Border
                {
                    BorderBrush = LineBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 2, 0, 2),
                    Margin = new Thickness(0, 3, 0, 3),
                    Child = quote
                });
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                trimmed.StartsWith("* ", StringComparison.Ordinal) ||
                trimmed.StartsWith("+ ", StringComparison.Ordinal))
            {
                host.Children.Add(Bullet("•  " + trimmed[2..], openLink));
                continue;
            }

            if (NumberedPattern().IsMatch(trimmed))
            {
                host.Children.Add(Bullet(trimmed, openLink));
                continue;
            }

            host.Children.Add(Paragraph(trimmed, TextBrush, openLink));
        }

        if (inCode) FlushCode();

        void FlushCode()
        {
            if (codeBuffer.Count == 0) return;

            host.Children.Add(new Border
            {
                Background = Freeze(0x0B, 0x12, 0x20),
                BorderBrush = LineBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 5, 0, 5),
                Child = new TextBlock
                {
                    Text = string.Join(Environment.NewLine, codeBuffer),
                    FontFamily = Mono,
                    FontSize = 11,
                    Foreground = CodeBrush,
                    TextWrapping = TextWrapping.Wrap
                }
            });

            codeBuffer.Clear();
        }
    }

    private static TextBlock Paragraph(string text, Brush brush, Action<string>? openLink)
    {
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            LineHeight = 19,
            Foreground = brush,
            Margin = new Thickness(0, 0, 0, 2)
        };

        AddInline(block, text, openLink);
        return block;
    }

    private static TextBlock Bullet(string text, Action<string>? openLink)
    {
        var block = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            LineHeight = 19,
            Foreground = TextBrush,
            Margin = new Thickness(14, 0, 0, 2)
        };

        AddInline(block, text, openLink);
        return block;
    }

    private static void AddInline(TextBlock block, string text, Action<string>? openLink)
    {
        var index = 0;

        foreach (Match match in InlinePattern().Matches(text))
        {
            if (match.Index > index)
                block.Inlines.Add(new Run(text[index..match.Index]));

            if (match.Groups["bold"].Success)
            {
                block.Inlines.Add(new Run(match.Groups["bold"].Value) { FontWeight = FontWeights.Bold });
            }
            else if (match.Groups["code"].Success)
            {
                block.Inlines.Add(new Run(match.Groups["code"].Value)
                {
                    FontFamily = Mono,
                    FontSize = 11.5,
                    Foreground = CodeBrush
                });
            }
            else if (match.Groups["label"].Success)
            {
                block.Inlines.Add(Link(match.Groups["label"].Value, match.Groups["url"].Value, openLink));
            }
            else if (match.Groups["url"].Success)
            {
                block.Inlines.Add(Link(match.Groups["url"].Value, match.Groups["url"].Value, openLink));
            }

            index = match.Index + match.Length;
        }

        if (index < text.Length)
            block.Inlines.Add(new Run(text[index..]));
    }

    private static Hyperlink Link(string label, string url, Action<string>? openLink)
    {
        var link = new Hyperlink(new Run(label))
        {
            Foreground = AccentBrush,
            TextDecorations = TextDecorations.Underline,
            ToolTip = url,
            Cursor = Cursors.Hand
        };

        Uri? uri = Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed : null;
        if (uri is not null) link.NavigateUri = uri;

        link.RequestNavigate += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(url, openLink);
        };

        return link;
    }

    private static void OpenExternal(string url, Action<string>? openLink)
    {
        try
        {
            if (openLink is not null) openLink(url);
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // navegador indisponível: o link continua visível nas notas
        }
    }

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
