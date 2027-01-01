using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace SideButtonTranslate.Services;

internal static class RichDocumentBuilder
{
    private static readonly FontFamily UiFontFamily = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFontFamily = new("Cascadia Mono, Consolas, Courier New");

    public static FlowDocument BuildDocument(string text, double fontSize, bool isSynonyms, bool isError = false)
    {
        double clampedFont = Math.Clamp(fontSize, 11.0, 18.0);
        var doc = new FlowDocument
        {
            FontFamily = UiFontFamily,
            FontSize = clampedFont,
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, isError ? "ErrorBrush" : "PrimaryTextBrush");

        if (string.IsNullOrEmpty(text))
            return doc;

        if (isError)
        {
            var errPara = new Paragraph(new Run(text)) { Margin = new Thickness(0) };
            errPara.SetResourceReference(TextElement.ForegroundProperty, "ErrorBrush");
            doc.Blocks.Add(errPara);
            return doc;
        }

        if (isSynonyms)
        {
            var entries = MarkdownParser.ParseSynonyms(text);
            if (entries.Count > 0 && entries.Any(e => !e.IsFallbackLine))
            {
                AppendSynonymBlocks(doc, entries, clampedFont);
                return doc;
            }
        }

        var blocks = MarkdownParser.ParseBlocks(text);
        AppendMarkdownBlocks(doc.Blocks, blocks, clampedFont, isNested: false);
        return doc;
    }

    public static double EstimateIdealWidth(
        FlowDocument doc,
        double minContentWidth,
        double maxContentWidth,
        double pixelsPerDip = 1.0)
    {
        double ppd = pixelsPerDip > 0 ? pixelsPerDip : 1.0;
        double maxWidth = MeasureBlocksMaxWidth(doc.Blocks, doc.FontFamily, doc.FontSize, FontStyles.Normal, FontWeights.Normal, maxContentWidth, ppd);
        if (maxWidth <= 0)
            return minContentWidth;

        return Math.Clamp(Math.Ceiling(maxWidth + 12.0), minContentWidth, maxContentWidth);
    }

    private static double MeasureBlocksMaxWidth(
        BlockCollection blocks,
        FontFamily defaultFamily,
        double defaultFontSize,
        FontStyle defaultStyle,
        FontWeight defaultWeight,
        double maxContentWidth,
        double pixelsPerDip)
    {
        double widest = 0;
        foreach (Block block in blocks)
        {
            double w = block switch
            {
                Paragraph p => MeasureParagraphMaxLineWidth(
                    p,
                    p.FontFamily ?? defaultFamily,
                    double.IsNaN(p.FontSize) || p.FontSize <= 0 ? defaultFontSize : p.FontSize,
                    p.FontStyle,
                    p.FontWeight,
                    pixelsPerDip),
                BlockUIContainer buc => MeasureBlockUiWidth(buc, maxContentWidth),
                Section sec => MeasureBlocksMaxWidth(
                    sec.Blocks,
                    sec.FontFamily ?? defaultFamily,
                    double.IsNaN(sec.FontSize) || sec.FontSize <= 0 ? defaultFontSize : sec.FontSize,
                    sec.FontStyle,
                    sec.FontWeight,
                    maxContentWidth,
                    pixelsPerDip) + sec.Padding.Left + sec.Padding.Right + sec.BorderThickness.Left + sec.BorderThickness.Right + sec.Margin.Left + sec.Margin.Right,
                Table => maxContentWidth,
                _ => 0
            };

            if (w > widest)
                widest = w;
            if (widest >= maxContentWidth)
                return maxContentWidth;
        }
        return widest;
    }

    private static double MeasureBlockUiWidth(BlockUIContainer buc, double maxContentWidth)
    {
        if (buc.Child is null)
            return 0;

        buc.Child.Measure(new Size(maxContentWidth, double.PositiveInfinity));
        return buc.Child.DesiredSize.Width + buc.Margin.Left + buc.Margin.Right;
    }

    private static double MeasureParagraphMaxLineWidth(
        Paragraph p,
        FontFamily family,
        double fontSize,
        FontStyle style,
        FontWeight weight,
        double pixelsPerDip)
    {
        double maxLine = 0;
        double currentLine = Math.Max(0, p.Margin.Left + p.TextIndent);
        MeasureInlinesWidth(p.Inlines, family, fontSize, style, weight, pixelsPerDip, p.Margin.Left, ref currentLine, ref maxLine);
        maxLine = Math.Max(maxLine, currentLine);
        return maxLine + p.Margin.Right;
    }

    private static void MeasureInlinesWidth(
        InlineCollection inlines,
        FontFamily family,
        double fontSize,
        FontStyle style,
        FontWeight weight,
        double pixelsPerDip,
        double wrappedLineLeftMargin,
        ref double currentLine,
        ref double maxLine)
    {
        foreach (Inline inline in inlines)
        {
            switch (inline)
            {
                case LineBreak:
                    maxLine = Math.Max(maxLine, currentLine);
                    currentLine = Math.Max(0, wrappedLineLeftMargin);
                    break;

                case Run r:
                {
                    if (string.IsNullOrEmpty(r.Text))
                        break;

                    FontFamily rf = r.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue ? r.FontFamily : family;
                    double rfs = r.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue ? r.FontSize : fontSize;
                    FontStyle rsty = r.ReadLocalValue(TextElement.FontStyleProperty) != DependencyProperty.UnsetValue ? r.FontStyle : style;
                    FontWeight rw = r.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue ? r.FontWeight : weight;

                    var ft = new FormattedText(
                        r.Text,
                        CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight,
                        new Typeface(rf, rsty, rw, FontStretches.Normal),
                        rfs,
                        Brushes.Black,
                        pixelsPerDip);
                    currentLine += ft.WidthIncludingTrailingWhitespace;
                    break;
                }

                case Span span:
                {
                    FontFamily sf = span.ReadLocalValue(TextElement.FontFamilyProperty) != DependencyProperty.UnsetValue ? span.FontFamily : family;
                    double sfs = span.ReadLocalValue(TextElement.FontSizeProperty) != DependencyProperty.UnsetValue ? span.FontSize : fontSize;
                    FontStyle ssty = span is Italic ? FontStyles.Italic : (span.ReadLocalValue(TextElement.FontStyleProperty) != DependencyProperty.UnsetValue ? span.FontStyle : style);
                    FontWeight sw = span is Bold ? FontWeights.Bold : (span.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue ? span.FontWeight : weight);
                    MeasureInlinesWidth(span.Inlines, sf, sfs, ssty, sw, pixelsPerDip, wrappedLineLeftMargin, ref currentLine, ref maxLine);
                    break;
                }

                case InlineUIContainer iuc when iuc.Child is not null:
                {
                    iuc.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    currentLine += iuc.Child.DesiredSize.Width;
                    break;
                }
            }
        }
    }

    private static void AppendSynonymBlocks(FlowDocument doc, IReadOnlyList<SynonymEntry> entries, double fontSize)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            bool isLast = i == entries.Count - 1;
            double bottomGap = isLast ? 0 : 3.0;

            if (entry.IsFallbackLine)
            {
                var fbPara = new Paragraph
                {
                    Margin = new Thickness(0, 0, 0, bottomGap),
                    LineHeight = fontSize * 1.32
                };
                AppendInlines(fbPara.Inlines, MarkdownParser.ParseInlines(entry.Explanation), fontSize);
                doc.Blocks.Add(fbPara);
                continue;
            }

            // Compact hanging-indented entry: accent bullet + Accent SemiBold word + balanced tag pill + crisp explanation
            var para = new Paragraph
            {
                Margin = new Thickness(11, 0, 0, bottomGap),
                TextIndent = -11,
                LineHeight = fontSize * 1.28
            };

            var bulletRun = new Run("• ")
            {
                FontWeight = FontWeights.Bold
            };
            bulletRun.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            para.Inlines.Add(bulletRun);

            var wordRun = new Run(entry.Word)
            {
                FontWeight = FontWeights.SemiBold,
                FontSize = fontSize + 0.5
            };
            wordRun.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            para.Inlines.Add(wordRun);

            bool hasTag = !string.IsNullOrWhiteSpace(entry.Tag);
            if (hasTag)
            {
                para.Inlines.Add(new Run(" "));
                para.Inlines.Add(CreateTagPill(entry.Tag!, fontSize));
            }

            if (!string.IsNullOrWhiteSpace(entry.Explanation))
            {
                para.Inlines.Add(new Run(hasTag ? " " : "  "));

                var expSpan = new Span { FontSize = Math.Max(10.5, fontSize - 0.5) };
                expSpan.SetResourceReference(TextElement.ForegroundProperty, "PrimaryTextBrush");
                AppendInlines(expSpan.Inlines, MarkdownParser.ParseInlines(entry.Explanation), Math.Max(10.5, fontSize - 0.5));
                para.Inlines.Add(expSpan);
            }

            doc.Blocks.Add(para);
        }
    }

    private static InlineUIContainer CreateTagPill(string tag, double fontSize)
    {
        double tagFontSize = Math.Max(9.0, fontSize - 2.5);
        var tb = new TextBlock
        {
            Text = tag,
            FontFamily = UiFontFamily,
            FontSize = tagFontSize,
            LineHeight = Math.Round(tagFontSize * 1.05, 1),
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Margin = new Thickness(0, 0.5, 0, -1.0),
            VerticalAlignment = VerticalAlignment.Center
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");

        var badge = new Border
        {
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4.5, 2.0, 4.5, 1.5),
            Margin = new Thickness(1, 0, 1, 0),
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new TranslateTransform(0, 1.2),
            Child = tb
        };
        badge.SetResourceReference(Border.BackgroundProperty, "SidebarSelectedBrush");

        return new InlineUIContainer(badge)
        {
            BaselineAlignment = BaselineAlignment.Center
        };
    }

    private static void AppendMarkdownBlocks(BlockCollection target, IReadOnlyList<MdBlock> blocks, double fontSize, bool isNested)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            bool isLast = i == blocks.Count - 1;
            double bottomGap = isLast ? 0 : (isNested ? 4.0 : 6.0);

            switch (blocks[i])
            {
                case MdParagraph p:
                {
                    var para = new Paragraph
                    {
                        Margin = new Thickness(0, 0, 0, bottomGap),
                        LineHeight = fontSize * 1.45
                    };
                    AppendInlines(para.Inlines, p.Inlines, fontSize);
                    target.Add(para);
                    break;
                }

                case MdHeading h:
                {
                    double scale = h.Level switch
                    {
                        1 => 1.28,
                        2 => 1.18,
                        3 => 1.08,
                        _ => 1.02
                    };
                    var para = new Paragraph
                    {
                        Margin = new Thickness(0, i == 0 ? 0 : 4, 0, isLast ? 0 : 4),
                        FontSize = Math.Round(fontSize * scale, 1),
                        FontWeight = FontWeights.SemiBold,
                        LineHeight = fontSize * scale * 1.35
                    };
                    para.SetResourceReference(TextElement.ForegroundProperty, "PrimaryTextBrush");
                    AppendInlines(para.Inlines, h.Inlines, para.FontSize);
                    target.Add(para);
                    break;
                }

                case MdCodeBlock code:
                {
                    target.Add(CreateCodeBlockContainer(code, fontSize, bottomGap));
                    break;
                }

                case MdMathBlock math:
                {
                    target.Add(CreateDisplayMathContainer(math.Latex, fontSize, bottomGap));
                    break;
                }

                case MdBlockquote quote:
                {
                    var sec = new Section
                    {
                        Margin = new Thickness(0, 2, 0, bottomGap),
                        Padding = new Thickness(8, 2, 0, 2),
                        BorderThickness = new Thickness(2.5, 0, 0, 0)
                    };
                    sec.SetResourceReference(Section.BorderBrushProperty, "AccentBrush");
                    sec.SetResourceReference(TextElement.ForegroundProperty, "SecondaryTextBrush");
                    AppendMarkdownBlocks(sec.Blocks, quote.Blocks, fontSize, isNested: true);
                    target.Add(sec);
                    break;
                }

                case MdList list:
                {
                    for (int idx = 0; idx < list.Items.Count; idx++)
                    {
                        bool lastItem = idx == list.Items.Count - 1;
                        double itemGap = lastItem ? bottomGap : 3.0;
                        string marker = list.Ordered ? $"{list.StartNumber + idx}. " : "• ";
                        double indent = list.Ordered ? 18.0 : 12.0;

                        var itemPara = new Paragraph
                        {
                            Margin = new Thickness(indent, 0, 0, itemGap),
                            TextIndent = -indent,
                            LineHeight = fontSize * 1.44
                        };

                        var markerRun = new Run(marker)
                        {
                            FontWeight = list.Ordered ? FontWeights.Medium : FontWeights.Bold
                        };
                        markerRun.SetResourceReference(TextElement.ForegroundProperty, "SecondaryTextBrush");
                        itemPara.Inlines.Add(markerRun);

                        AppendInlines(itemPara.Inlines, list.Items[idx], fontSize);
                        target.Add(itemPara);
                    }
                    break;
                }

                case MdHorizontalRule:
                {
                    var hr = new Border
                    {
                        Height = 1,
                        Margin = new Thickness(0, 3, 0, Math.Max(3, bottomGap)),
                        SnapsToDevicePixels = true
                    };
                    hr.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
                    target.Add(new BlockUIContainer(hr) { Margin = new Thickness(0) });
                    break;
                }

                case MdTable table:
                {
                    target.Add(CreateTable(table, fontSize, bottomGap));
                    break;
                }
            }
        }
    }

    private static BlockUIContainer CreateCodeBlockContainer(MdCodeBlock code, double fontSize, double bottomGap)
    {
        var stack = new StackPanel();

        if (!string.IsNullOrWhiteSpace(code.Language))
        {
            var langTb = new TextBlock
            {
                Text = code.Language,
                FontFamily = UiFontFamily,
                FontSize = Math.Max(9.5, fontSize - 2.5),
                Margin = new Thickness(0, 0, 0, 3)
            };
            langTb.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            stack.Children.Add(langTb);
        }

        var codeTb = new TextBlock
        {
            Text = code.Code,
            FontFamily = MonoFontFamily,
            FontSize = Math.Max(10.0, fontSize - 1.0),
            TextWrapping = TextWrapping.Wrap
        };
        codeTb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        stack.Children.Add(codeTb);

        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Child = stack
        };
        border.SetResourceReference(Border.BackgroundProperty, "InputBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrushColor");

        return new BlockUIContainer(border)
        {
            Margin = new Thickness(0, 2, 0, bottomGap)
        };
    }

    private static BlockUIContainer CreateDisplayMathContainer(string latex, double fontSize, double bottomGap)
    {
        FrameworkElement visual;
        try
        {
            MathNode ast = LatexMathParser.Parse(latex);
            visual = LatexMathVisualBuilder.Build(ast, fontSize, isDisplay: true);
        }
        catch
        {
            var fallback = new TextBlock
            {
                Text = latex,
                FontFamily = MonoFontFamily,
                FontSize = fontSize,
                TextWrapping = TextWrapping.Wrap
            };
            fallback.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            visual = fallback;
        }

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = visual
        };

        var container = new Border
        {
            Padding = new Thickness(4, 3, 4, 3),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = viewbox
        };

        return new BlockUIContainer(container)
        {
            Margin = new Thickness(0, 2, 0, bottomGap)
        };
    }

    private static Table CreateTable(MdTable mdTable, double fontSize, double bottomGap)
    {
        var table = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 2, 0, bottomGap),
            FontSize = Math.Max(10.5, fontSize - 0.5)
        };
        table.SetResourceReference(Table.BorderBrushProperty, "BorderBrushColor");
        table.BorderThickness = new Thickness(0.5);

        int cols = Math.Max(
            mdTable.Headers.Count,
            mdTable.Rows.Count > 0 ? mdTable.Rows.Max(r => r.Count) : 0);

        for (int c = 0; c < cols; c++)
            table.Columns.Add(new TableColumn());

        var headerGroup = new TableRowGroup();
        var headerRow = new TableRow();
        headerRow.SetResourceReference(TableRow.BackgroundProperty, "InputBackgroundBrush");
        for (int c = 0; c < cols; c++)
        {
            var cellPara = new Paragraph { Margin = new Thickness(0), FontWeight = FontWeights.SemiBold };
            if (c < mdTable.Headers.Count)
                AppendInlines(cellPara.Inlines, mdTable.Headers[c], table.FontSize);

            var cell = new TableCell(cellPara)
            {
                Padding = new Thickness(6, 4, 6, 4),
                BorderThickness = new Thickness(0.5)
            };
            cell.SetResourceReference(TableCell.BorderBrushProperty, "DividerBrush");
            headerRow.Cells.Add(cell);
        }
        headerGroup.Rows.Add(headerRow);
        table.RowGroups.Add(headerGroup);

        var bodyGroup = new TableRowGroup();
        foreach (var row in mdTable.Rows)
        {
            var tr = new TableRow();
            for (int c = 0; c < cols; c++)
            {
                var cellPara = new Paragraph { Margin = new Thickness(0) };
                if (c < row.Count)
                    AppendInlines(cellPara.Inlines, row[c], table.FontSize);

                var cell = new TableCell(cellPara)
                {
                    Padding = new Thickness(6, 3.5, 6, 3.5),
                    BorderThickness = new Thickness(0.5)
                };
                cell.SetResourceReference(TableCell.BorderBrushProperty, "DividerBrush");
                tr.Cells.Add(cell);
            }
            bodyGroup.Rows.Add(tr);
        }
        table.RowGroups.Add(bodyGroup);
        return table;
    }

    private static void AppendInlines(InlineCollection target, IReadOnlyList<MdInline> inlines, double fontSize)
    {
        foreach (MdInline item in inlines)
        {
            switch (item)
            {
                case MdText t:
                    target.Add(new Run(t.Text));
                    break;

                case MdLineBreak:
                    target.Add(new LineBreak());
                    break;

                case MdBold b:
                {
                    var bold = new Bold();
                    AppendInlines(bold.Inlines, b.Children, fontSize);
                    target.Add(bold);
                    break;
                }

                case MdItalic it:
                {
                    var italic = new Italic();
                    AppendInlines(italic.Inlines, it.Children, fontSize);
                    target.Add(italic);
                    break;
                }

                case MdBoldItalic bi:
                {
                    var bold = new Bold();
                    var italic = new Italic();
                    AppendInlines(italic.Inlines, bi.Children, fontSize);
                    bold.Inlines.Add(italic);
                    target.Add(bold);
                    break;
                }

                case MdStrikethrough st:
                {
                    var span = new Span { TextDecorations = TextDecorations.Strikethrough };
                    span.SetResourceReference(TextElement.ForegroundProperty, "SecondaryTextBrush");
                    AppendInlines(span.Inlines, st.Children, fontSize);
                    target.Add(span);
                    break;
                }

                case MdInlineCode ic:
                {
                    double codeFontSize = Math.Max(10.0, fontSize - 1.0);
                    var tb = new TextBlock
                    {
                        Text = ic.Code,
                        FontFamily = MonoFontFamily,
                        FontSize = codeFontSize,
                        LineHeight = Math.Round(codeFontSize * 1.08, 1),
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        Margin = new Thickness(0, 0.5, 0, -1.0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");

                    var pill = new Border
                    {
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(4.5, 2.0, 4.5, 1.5),
                        Margin = new Thickness(1.5, 0, 1.5, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        RenderTransform = new TranslateTransform(0, 1.2),
                        Child = tb
                    };
                    pill.SetResourceReference(Border.BackgroundProperty, "SidebarSelectedBrush");

                    target.Add(new InlineUIContainer(pill) { BaselineAlignment = BaselineAlignment.Center });
                    break;
                }

                case MdInlineMath im:
                {
                    try
                    {
                        MathNode ast = LatexMathParser.Parse(im.Latex);
                        var visual = LatexMathVisualBuilder.Build(ast, fontSize, isDisplay: false);
                        visual.Margin = new Thickness(1.5, 0, 1.5, 0);
                        visual.RenderTransform = new TranslateTransform(0, 1.0);
                        target.Add(new InlineUIContainer(visual)
                        {
                            BaselineAlignment = BaselineAlignment.Center
                        });
                    }
                    catch
                    {
                        target.Add(new Run(im.Latex));
                    }
                    break;
                }

                case MdLink link:
                {
                    if (Uri.TryCreate(link.Url, UriKind.Absolute, out Uri? uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        var hl = new Hyperlink(new Run(link.Label))
                        {
                            NavigateUri = uri,
                            Cursor = Cursors.Hand
                        };
                        hl.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
                        hl.RequestNavigate += (_, e) =>
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = e.Uri.AbsoluteUri,
                                    UseShellExecute = true
                                });
                            }
                            catch
                            {
                                // Ignore shell launch errors.
                            }
                            e.Handled = true;
                        };
                        target.Add(hl);
                    }
                    else
                    {
                        var span = new Span(new Run(link.Label));
                        span.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
                        target.Add(span);
                    }
                    break;
                }
            }
        }
    }
}
