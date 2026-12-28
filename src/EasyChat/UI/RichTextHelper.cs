using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using EasyChat.Services;

namespace EasyChat.UI;

/// <summary>
/// Attached property helper that populates a WPF TextBlock with plain text and clickable HTTP/HTTPS Hyperlinks.
/// </summary>
public static class RichTextHelper
{
    public static readonly DependencyProperty FormattedTextProperty =
        DependencyProperty.RegisterAttached(
            "FormattedText",
            typeof(string),
            typeof(RichTextHelper),
            new PropertyMetadata(string.Empty, OnFormattedTextChanged));

    public static readonly DependencyProperty LinkForegroundProperty =
        DependencyProperty.RegisterAttached(
            "LinkForeground",
            typeof(Brush),
            typeof(RichTextHelper),
            new PropertyMetadata(null, OnFormattedTextChanged));

    public static string GetFormattedText(DependencyObject obj) => (string)obj.GetValue(FormattedTextProperty);
    public static void SetFormattedText(DependencyObject obj, string value) => obj.SetValue(FormattedTextProperty, value);

    public static Brush? GetLinkForeground(DependencyObject obj) => (Brush?)obj.GetValue(LinkForegroundProperty);
    public static void SetLinkForeground(DependencyObject obj, Brush? value) => obj.SetValue(LinkForegroundProperty, value);

    private static void OnFormattedTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock textBlock)
        {
            return;
        }

        textBlock.Inlines.Clear();
        var text = GetFormattedText(textBlock);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var linkBrush = GetLinkForeground(textBlock);

        foreach (var segment in UrlParser.ParseSegments(text))
        {
            if (segment.IsLink && segment.LinkUri is not null)
            {
                var hyperlink = new Hyperlink(new Run(segment.Text))
                {
                    NavigateUri = segment.LinkUri,
                    ToolTip = segment.LinkUri.AbsoluteUri
                };

                if (linkBrush is not null)
                {
                    hyperlink.Foreground = linkBrush;
                }

                hyperlink.RequestNavigate += (_, args) =>
                {
                    try
                    {
                        if (args.Uri.Scheme == Uri.UriSchemeHttp || args.Uri.Scheme == Uri.UriSchemeHttps)
                        {
                            Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
                        }
                    }
                    catch
                    {
                        // Ignore browser launch failures.
                    }

                    args.Handled = true;
                };

                textBlock.Inlines.Add(hyperlink);
            }
            else
            {
                textBlock.Inlines.Add(new Run(segment.Text));
            }
        }
    }
}
