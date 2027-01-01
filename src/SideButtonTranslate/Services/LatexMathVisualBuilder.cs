using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SideButtonTranslate.Services;

internal static class LatexMathVisualBuilder
{
    private static readonly FontFamily MathFontFamily = new("Cambria Math, Segoe UI Symbol, Times New Roman, Segoe UI");
    private static readonly FontFamily TextFontFamily = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily MonoFontFamily = new("Cascadia Mono, Consolas, Courier New");

    public static FrameworkElement Build(MathNode node, double baseFontSize, bool isDisplay)
    {
        double fontSize = isDisplay ? baseFontSize * 1.12 : baseFontSize * 1.02;
        var element = BuildNode(node, fontSize, isDisplay, MathFontStyle.Default);
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    private static FrameworkElement BuildNode(MathNode node, double fontSize, bool isDisplay, MathFontStyle inheritedStyle)
    {
        return node switch
        {
            MathSequence seq => BuildSequence(seq, fontSize, isDisplay, inheritedStyle),
            MathIdentifier id => BuildIdentifier(id, fontSize, inheritedStyle),
            MathNumber num => CreateMathTextBlock(num.Value, fontSize, FontStyles.Normal, FontWeights.Normal, inheritedStyle),
            MathOperator op => BuildOperator(op, fontSize, isDisplay, inheritedStyle),
            MathText txt => BuildText(txt, fontSize),
            MathSpace sp => new Border { Width = Math.Max(0, sp.EmWidth * fontSize), Height = 1 },
            MathFraction frac => BuildFraction(frac, fontSize, isDisplay, inheritedStyle),
            MathSqrt sqrt => BuildSqrt(sqrt, fontSize, isDisplay, inheritedStyle),
            MathScript script => BuildScript(script, fontSize, isDisplay, inheritedStyle),
            MathAccent accent => BuildAccent(accent, fontSize, isDisplay, inheritedStyle),
            MathDelimited del => BuildDelimited(del, fontSize, isDisplay, inheritedStyle),
            MathMatrix mat => BuildMatrix(mat, fontSize, isDisplay, inheritedStyle),
            MathStyled styled => BuildNode(styled.Content, fontSize, isDisplay, styled.Style),
            _ => new Border()
        };
    }

    private static FrameworkElement BuildSequence(MathSequence seq, double fontSize, bool isDisplay, MathFontStyle style)
    {
        if (seq.Items.Count == 0)
            return new Border();

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        for (int i = 0; i < seq.Items.Count; i++)
        {
            var child = BuildNode(seq.Items[i], fontSize, isDisplay, style);
            child.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(child);
        }

        return panel;
    }

    private static FrameworkElement BuildIdentifier(MathIdentifier id, double fontSize, MathFontStyle style)
    {
        string text = TransformStyledText(id.Text, style);
        FontStyle fontStyle = style switch
        {
            MathFontStyle.Roman or MathFontStyle.Blackboard or MathFontStyle.Calligraphic or MathFontStyle.Monospace => FontStyles.Normal,
            MathFontStyle.Italic => FontStyles.Italic,
            _ => id.Italic ? FontStyles.Italic : FontStyles.Normal
        };
        FontWeight weight = style == MathFontStyle.Bold ? FontWeights.Bold : FontWeights.Normal;
        return CreateMathTextBlock(text, fontSize, fontStyle, weight, style);
    }

    private static FrameworkElement BuildOperator(MathOperator op, double fontSize, bool isDisplay, MathFontStyle style)
    {
        double opSize = op.IsBigOperator
            ? (isDisplay ? fontSize * 1.45 : fontSize * 1.18)
            : fontSize;

        var tb = CreateMathTextBlock(op.Symbol, opSize, FontStyles.Normal, FontWeights.Normal, style);
        if (!op.IsBigOperator)
        {
            double sidePad = op.Symbol is "=" or "≤" or "≥" or "≠" or "≈" or "≡" or "∈" or "∉" or "→" or "⇒" or "⇔" or "⊂" or "⊆"
                ? fontSize * 0.26
                : fontSize * 0.16;
            tb.Margin = new Thickness(sidePad, 0, sidePad, 0);
        }
        else
        {
            tb.LineHeight = opSize * 1.18;
            tb.Margin = new Thickness(fontSize * 0.08, 0, fontSize * 0.10, 0);
        }
        return tb;
    }

    private static FrameworkElement BuildText(MathText txt, double fontSize)
    {
        var tb = new TextBlock
        {
            Text = txt.Text,
            FontSize = fontSize,
            FontFamily = txt.Style == MathFontStyle.Monospace ? MonoFontFamily : TextFontFamily,
            FontStyle = txt.Style == MathFontStyle.Italic ? FontStyles.Italic : FontStyles.Normal,
            FontWeight = txt.Style == MathFontStyle.Bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        return tb;
    }

    private static FrameworkElement BuildFraction(MathFraction frac, double fontSize, bool isDisplay, MathFontStyle style)
    {
        double childSize = Math.Max(8.5, fontSize * (isDisplay || frac.IsDisplayStyle ? 0.90 : 0.78));

        var numEl = BuildNode(frac.Numerator, childSize, isDisplay: false, style);
        numEl.HorizontalAlignment = HorizontalAlignment.Center;
        numEl.Margin = new Thickness(2, 0, 2, 1);

        var denEl = BuildNode(frac.Denominator, childSize, isDisplay: false, style);
        denEl.HorizontalAlignment = HorizontalAlignment.Center;
        denEl.Margin = new Thickness(2, 1, 2, 0);

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 2, 0)
        };
        stack.Children.Add(numEl);

        if (frac.ShowBar)
        {
            var bar = new Border
            {
                Height = 1.0,
                SnapsToDevicePixels = true,
                Margin = new Thickness(0, 0.5, 0, 0.5)
            };
            bar.SetResourceReference(Border.BackgroundProperty, "PrimaryTextBrush");
            stack.Children.Add(bar);
        }
        else
        {
            denEl.Margin = new Thickness(2, 2, 2, 0);
        }

        stack.Children.Add(denEl);
        return stack;
    }

    private static FrameworkElement BuildSqrt(MathSqrt sqrt, double fontSize, bool isDisplay, MathFontStyle style)
    {
        var grid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(1, 0, 2, 0)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Radical sign column (with optional index tucked above the hook)
        var radicalGrid = new Grid { VerticalAlignment = VerticalAlignment.Stretch };
        var radicalPath = new Path
        {
            Data = Geometry.Parse("M 0,11 L 2.5,10 L 5.2,18 L 9.5,0.5 L 11,0.5"),
            Stretch = Stretch.Fill,
            Width = Math.Max(7.5, fontSize * 0.62),
            StrokeThickness = 1.15,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Flat,
            StrokeLineJoin = PenLineJoin.Miter,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        radicalPath.SetResourceReference(Shape.StrokeProperty, "PrimaryTextBrush");
        radicalGrid.Children.Add(radicalPath);

        if (sqrt.Index is not null)
        {
            var idxEl = BuildNode(sqrt.Index, Math.Max(7.5, fontSize * 0.60), isDisplay: false, style);
            idxEl.HorizontalAlignment = HorizontalAlignment.Left;
            idxEl.VerticalAlignment = VerticalAlignment.Top;
            idxEl.Margin = new Thickness(-1, -2, 3, 0);
            radicalGrid.Children.Add(idxEl);
        }

        Grid.SetColumn(radicalGrid, 0);
        grid.Children.Add(radicalGrid);

        // Radicand with crisp vinculum top bar
        var bodyEl = BuildNode(sqrt.Radicand, fontSize, isDisplay, style);
        var vinculum = new Border
        {
            BorderThickness = new Thickness(0, 1.05, 0, 0),
            Padding = new Thickness(2, 1.5, 2, 0.5),
            Margin = new Thickness(-0.5, 0, 0, 0),
            Child = bodyEl
        };
        vinculum.SetResourceReference(Border.BorderBrushProperty, "PrimaryTextBrush");
        Grid.SetColumn(vinculum, 1);
        grid.Children.Add(vinculum);

        return grid;
    }

    private static FrameworkElement BuildScript(MathScript script, double fontSize, bool isDisplay, MathFontStyle style)
    {
        double scriptSize = Math.Max(8.0, fontSize * 0.70);

        bool stackLimits = !script.ForceNoLimits &&
            script.Base is MathOperator { IsBigOperator: true } bigOp &&
            (script.ForceLimits || (isDisplay && bigOp.PreferLimitsAboveBelow));

        if (stackLimits)
        {
            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 2, 0)
            };

            if (script.Superscript is not null)
            {
                var supEl = BuildNode(script.Superscript, scriptSize, isDisplay: false, style);
                supEl.HorizontalAlignment = HorizontalAlignment.Center;
                supEl.Margin = new Thickness(0, 0, 0, -2);
                stack.Children.Add(supEl);
            }

            var baseEl = BuildNode(script.Base, fontSize, isDisplay, style);
            baseEl.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(baseEl);

            if (script.Subscript is not null)
            {
                var subEl = BuildNode(script.Subscript, scriptSize, isDisplay: false, style);
                subEl.HorizontalAlignment = HorizontalAlignment.Center;
                subEl.Margin = new Thickness(0, -2, 0, 0);
                stack.Children.Add(subEl);
            }

            return stack;
        }

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        var mainBase = BuildNode(script.Base, fontSize, isDisplay, style);
        mainBase.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(mainBase);

        if (script.Superscript is not null && script.Subscript is not null)
        {
            var scriptsStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0.5, 0, 1.5, 0)
            };

            var supEl = BuildNode(script.Superscript, scriptSize, isDisplay: false, style);
            supEl.HorizontalAlignment = HorizontalAlignment.Left;
            supEl.Margin = new Thickness(0, 0, 0, 2);

            var subEl = BuildNode(script.Subscript, scriptSize, isDisplay: false, style);
            subEl.HorizontalAlignment = HorizontalAlignment.Left;
            subEl.Margin = new Thickness(0, 2, 0, 0);

            scriptsStack.Children.Add(supEl);
            scriptsStack.Children.Add(subEl);
            row.Children.Add(scriptsStack);
        }
        else if (script.Superscript is not null)
        {
            var supEl = BuildNode(script.Superscript, scriptSize, isDisplay: false, style);
            supEl.VerticalAlignment = VerticalAlignment.Top;
            supEl.Margin = new Thickness(0.5, -fontSize * 0.22, 1, fontSize * 0.30);
            row.Children.Add(supEl);
        }
        else if (script.Subscript is not null)
        {
            var subEl = BuildNode(script.Subscript, scriptSize, isDisplay: false, style);
            subEl.VerticalAlignment = VerticalAlignment.Bottom;
            subEl.Margin = new Thickness(0.5, fontSize * 0.30, 1, -fontSize * 0.14);
            row.Children.Add(subEl);
        }

        return row;
    }

    private static FrameworkElement BuildAccent(MathAccent accent, double fontSize, bool isDisplay, MathFontStyle style)
    {
        var baseEl = BuildNode(accent.Base, fontSize, isDisplay, style);
        baseEl.HorizontalAlignment = HorizontalAlignment.Center;

        if (accent.Kind is MathAccentKind.Overline or MathAccentKind.Bar)
        {
            var border = new Border
            {
                BorderThickness = new Thickness(0, 1.0, 0, 0),
                Padding = new Thickness(0.5, 0.5, 0.5, 0),
                Margin = new Thickness(0.5, 0, 0.5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = baseEl
            };
            border.SetResourceReference(Border.BorderBrushProperty, "PrimaryTextBrush");
            return border;
        }

        if (accent.Kind == MathAccentKind.Underline)
        {
            var border = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1.0),
                Padding = new Thickness(0.5, 0, 0.5, 0.5),
                Margin = new Thickness(0.5, 0, 0.5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = baseEl
            };
            border.SetResourceReference(Border.BorderBrushProperty, "PrimaryTextBrush");
            return border;
        }

        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0.5, 0, 0.5, 0)
        };

        string mark = accent.Kind switch
        {
            MathAccentKind.Hat => "ˆ",
            MathAccentKind.Tilde => "˜",
            MathAccentKind.Vec => "→",
            MathAccentKind.Dot => "˙",
            MathAccentKind.DDot => "¨",
            MathAccentKind.Overbrace => "⏞",
            MathAccentKind.Underbrace => "⏟",
            _ => ""
        };

        var markTb = new TextBlock
        {
            Text = mark,
            FontFamily = MathFontFamily,
            FontSize = Math.Max(8.5, fontSize * (accent.Kind == MathAccentKind.Vec ? 0.72 : 0.85)),
            HorizontalAlignment = HorizontalAlignment.Center,
            LineHeight = Math.Max(7, fontSize * 0.55),
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        markTb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");

        if (accent.Kind == MathAccentKind.Underbrace)
        {
            stack.Children.Add(baseEl);
            markTb.Margin = new Thickness(0, -1, 0, 0);
            stack.Children.Add(markTb);
        }
        else
        {
            markTb.Margin = new Thickness(0, 0, 0, -2);
            stack.Children.Add(markTb);
            stack.Children.Add(baseEl);
        }

        return stack;
    }

    private static FrameworkElement BuildDelimited(MathDelimited del, double fontSize, bool isDisplay, MathFontStyle style)
    {
        var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var content = BuildNode(del.Content, fontSize, isDisplay, style);
        content.VerticalAlignment = VerticalAlignment.Center;
        content.Margin = new Thickness(1.5, 0, 1.5, 0);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);

        if (del.Left != ".")
        {
            var leftEl = BuildStretchDelimiter(del.Left, fontSize);
            Grid.SetColumn(leftEl, 0);
            grid.Children.Add(leftEl);
        }

        if (del.Right != ".")
        {
            var rightEl = BuildStretchDelimiter(del.Right, fontSize);
            Grid.SetColumn(rightEl, 2);
            grid.Children.Add(rightEl);
        }

        return grid;
    }

    private static FrameworkElement BuildMatrix(MathMatrix mat, double fontSize, bool isDisplay, MathFontStyle style)
    {
        int rowCount = mat.Rows.Count;
        int colCount = rowCount == 0 ? 0 : mat.Rows.Max(r => r.Count);
        if (rowCount == 0 || colCount == 0)
            return new Border();

        bool isAligned = mat.Environment is "aligned" or "align" or "align*" or "cases";
        double cellFontSize = isDisplay ? fontSize * 0.96 : fontSize * 0.88;

        var grid = new Grid
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 1, 3, 1)
        };

        for (int r = 0; r < rowCount; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < colCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        for (int r = 0; r < rowCount; r++)
        {
            var row = mat.Rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                var cell = BuildNode(row[c], cellFontSize, isDisplay: false, style);
                cell.VerticalAlignment = VerticalAlignment.Center;
                cell.HorizontalAlignment = isAligned
                    ? (c == 0 && mat.Environment != "cases" ? HorizontalAlignment.Right : HorizontalAlignment.Left)
                    : HorizontalAlignment.Center;
                cell.Margin = new Thickness(c == 0 ? 0 : 6, r == 0 ? 0 : 2.5, 0, 0);
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        (string left, string right) = mat.Environment switch
        {
            "pmatrix" => ("(", ")"),
            "bmatrix" => ("[", "]"),
            "Bmatrix" => ("{", "}"),
            "vmatrix" => ("|", "|"),
            "Vmatrix" => ("‖", "‖"),
            "cases" => ("{", "."),
            _ => (".", ".")
        };

        if (left == "." && right == ".")
            return grid;

        var wrapper = new Grid { VerticalAlignment = VerticalAlignment.Center };
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        wrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (left != ".")
        {
            var leftEl = BuildStretchDelimiter(left, fontSize);
            Grid.SetColumn(leftEl, 0);
            wrapper.Children.Add(leftEl);
        }

        Grid.SetColumn(grid, 1);
        wrapper.Children.Add(grid);

        if (right != ".")
        {
            var rightEl = BuildStretchDelimiter(right, fontSize);
            Grid.SetColumn(rightEl, 2);
            wrapper.Children.Add(rightEl);
        }

        return wrapper;
    }

    private static FrameworkElement BuildStretchDelimiter(string symbol, double fontSize)
    {
        string? pathData = symbol switch
        {
            "(" => "M 5,1 C 1,5 1,19 5,23",
            ")" => "M 1,1 C 5,5 5,19 1,23",
            "[" => "M 5,1 L 1.5,1 L 1.5,23 L 5,23",
            "]" => "M 1,1 L 4.5,1 L 4.5,23 L 1,23",
            "{" => "M 6,1 C 3,1 3,4 3,9 C 3,11 2,12 0.5,12 C 2,12 3,13 3,15 C 3,20 3,23 6,23",
            "}" => "M 0.5,1 C 3.5,1 3.5,4 3.5,9 C 3.5,11 4.5,12 6,12 C 4.5,12 3.5,13 3.5,15 C 3.5,20 3.5,23 0.5,23",
            "|" => "M 2,1 L 2,23",
            "‖" => "M 1.5,1 L 1.5,23 M 4.5,1 L 4.5,23",
            "⟨" => "M 5.5,1 L 1,12 L 5.5,23",
            "⟩" => "M 1,1 L 5.5,12 L 1,23",
            "⌊" => "M 1.5,1 L 1.5,23 L 5,23",
            "⌋" => "M 4.5,1 L 4.5,23 L 1,23",
            "⌈" => "M 5,1 L 1.5,1 L 1.5,23",
            "⌉" => "M 1,1 L 4.5,1 L 4.5,23",
            _ => null
        };

        if (pathData is not null)
        {
            double width = symbol is "{" or "}" or "‖" ? Math.Max(6, fontSize * 0.45) : Math.Max(4.5, fontSize * 0.34);
            var p = new Path
            {
                Data = Geometry.Parse(pathData),
                Stretch = Stretch.Fill,
                Width = width,
                StrokeThickness = 1.15,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0.5, 0, 0.5, 0)
            };
            p.SetResourceReference(Shape.StrokeProperty, "PrimaryTextBrush");
            return p;
        }

        return CreateMathTextBlock(symbol, fontSize, FontStyles.Normal, FontWeights.Normal, MathFontStyle.Roman);
    }

    private static TextBlock CreateMathTextBlock(string text, double fontSize, FontStyle fontStyle, FontWeight weight, MathFontStyle style)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontFamily = style == MathFontStyle.Monospace ? MonoFontFamily : MathFontFamily,
            FontStyle = fontStyle,
            FontWeight = weight,
            LineHeight = fontSize * 1.14,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            VerticalAlignment = VerticalAlignment.Center
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        return tb;
    }

    private static string TransformStyledText(string text, MathFontStyle style)
    {
        if (style is not (MathFontStyle.Blackboard or MathFontStyle.Calligraphic))
            return text;

        var sb = new StringBuilder(text.Length * 2);
        foreach (char ch in text)
        {
            sb.Append(style == MathFontStyle.Blackboard
                ? LatexMathParser.ToBlackboardChar(ch)
                : LatexMathParser.ToCalligraphicChar(ch));
        }
        return sb.ToString();
    }
}
